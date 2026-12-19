"""ICT (Inner Circle Trader) market structure engine.

Implements, on any OHLCV frame:

  * fractal swing points and market structure (BOS / MSS)
  * Fair Value Gaps (imbalance) with fill tracking
  * Order Blocks (last opposing candle before displacement)
  * liquidity pools: equal highs/lows, swing extremes, PDH/PDL, Asian range
  * liquidity sweeps (stop raids: wick through a level, close back inside)
  * premium / discount dealing ranges and OTE retracement bands
  * killzone (session) classification

Everything is precomputed per bar index so that a strategy can treat the state
at bar ``i`` as "known" without look-ahead.
"""

from __future__ import annotations

from collections import defaultdict
from dataclasses import dataclass, field

import numpy as np
import pandas as pd

from .config import ICTConfig, SESSIONS
from .indicators import atr, fill_forward


# ---------------------------------------------------------------------------
# Data records
# ---------------------------------------------------------------------------
@dataclass
class Swing:
    idx: int
    price: float
    kind: str          # "H" | "L"
    confirm_idx: int   # bar at which the pivot becomes known


@dataclass
class FVG:
    idx: int           # index of the third candle (formation bar)
    start_idx: int     # idx - 2
    kind: str          # "bull" | "bear"
    top: float
    bottom: float
    filled_idx: int = -1
    fill_frac: float = 0.0
    first_touch_idx: int = -1

    @property
    def mid(self) -> float:
        return 0.5 * (self.top + self.bottom)

    @property
    def height(self) -> float:
        return self.top - self.bottom


@dataclass
class OrderBlock:
    idx: int           # candle index
    kind: str          # "bull" | "bear"
    top: float
    bottom: float
    created_idx: int   # structure break that validated it
    mitigated_idx: int = -1

    @property
    def mid(self) -> float:
        return 0.5 * (self.top + self.bottom)


@dataclass
class Liquidity:
    price: float
    kind: str          # "high" | "low"
    source: str        # eqh | eql | swing_high | pdh | pdl | asia_high | asia_low
    idx: int           # bar at which the level becomes usable
    swept_idx: int = -1


@dataclass
class StructureEvent:
    idx: int
    kind: str          # "BOS" (continuation) | "MSS" (change of character)
    direction: int     # +1 bullish break, -1 bearish break
    level: float
    swing_idx: int
    displacement: float  # candle body / ATR
    ob: OrderBlock | None = None
    fvg: FVG | None = None


@dataclass
class Sweep:
    idx: int
    liq: Liquidity
    depth: float       # penetration beyond the level, in ATR


# ---------------------------------------------------------------------------
# Engine
# ---------------------------------------------------------------------------
class ICTContext:
    """Precomputed ICT state for one instrument / timeframe."""

    def __init__(self, df: pd.DataFrame, cfg: ICTConfig | None = None):
        self.cfg = cfg or ICTConfig()
        self.df = df
        self.n = len(df)
        if self.n < 100:
            raise ValueError("need at least 100 bars of OHLCV data")
        self.t: pd.DatetimeIndex = df.index
        self.o = df["open"].to_numpy(dtype=float)
        self.h = df["high"].to_numpy(dtype=float)
        self.l = df["low"].to_numpy(dtype=float)
        self.c = df["close"].to_numpy(dtype=float)
        self.v = df["volume"].to_numpy(dtype=float)
        self.hours = self.t.hour.to_numpy()
        self.atr = fill_forward(atr(self.h, self.l, self.c, 14))

        self.swings: list[Swing] = []
        self.fvgs: list[FVG] = []
        self.order_blocks: list[OrderBlock] = []
        self.liquidity: list[Liquidity] = []
        self.events: list[StructureEvent] = []
        self.sweeps: list[Sweep] = []

        self.events_by_bar: dict[int, list[StructureEvent]] = defaultdict(list)
        self.sweeps_by_bar: dict[int, list[Sweep]] = defaultdict(list)
        self.fvgs_by_bar: dict[int, list[FVG]] = defaultdict(list)

        self.build()

    # -- construction ------------------------------------------------------
    def build(self) -> None:
        self._detect_swings()
        self._detect_fvgs()
        self._detect_structure()
        self._detect_liquidity()
        self._detect_sweeps()
        for ev in self.events:
            self.events_by_bar[ev.idx].append(ev)
        for sw in self.sweeps:
            self.sweeps_by_bar[sw.idx].append(sw)
        for f in self.fvgs:
            self.fvgs_by_bar[f.idx].append(f)

    def _detect_swings(self) -> None:
        k = int(self.cfg.swing_strength)
        h, l = self.h, self.l
        out: list[Swing] = []
        for i in range(k, self.n - k):
            left_h = h[i - k : i]
            right_h = h[i + 1 : i + k + 1]
            pivot = h[i]
            if pivot >= left_h.max() and pivot >= right_h.max() and (
                pivot > left_h.max() or pivot > right_h.max()
            ):
                out.append(Swing(i, float(pivot), "H", i + k))
            left_l = l[i - k : i]
            right_l = l[i + 1 : i + k + 1]
            pivot = l[i]
            if pivot <= left_l.min() and pivot <= right_l.min() and (
                pivot < left_l.min() or pivot < right_l.min()
            ):
                out.append(Swing(i, float(pivot), "L", i + k))
        out.sort(key=lambda s: s.idx)
        self.swings = out

    def _detect_fvgs(self) -> None:
        cfg = self.cfg
        o, h, l, c = self.o, self.h, self.l, self.c
        out: list[FVG] = []
        for i in range(2, self.n):
            ref_atr = self.atr[i]
            if h[i - 2] < l[i]:
                gap = l[i] - h[i - 2]
                if gap >= cfg.fvg_min_atr * ref_atr:
                    out.append(FVG(i, i - 2, "bull", float(l[i]), float(h[i - 2])))
            elif l[i - 2] > h[i]:
                gap = l[i - 2] - h[i]
                if gap >= cfg.fvg_min_atr * ref_atr:
                    out.append(FVG(i, i - 2, "bear", float(l[i - 2]), float(h[i])))

        # fill tracking (partial + full)
        for f in out:
            height = max(f.height, 1e-12)
            stop = min(self.n, f.idx + cfg.fvg_max_scan)
            for j in range(f.idx + 1, stop):
                if f.kind == "bull":
                    if f.first_touch_idx < 0 and self.l[j] <= f.top:
                        f.first_touch_idx = j
                    reached = min(self.l[j], f.top)
                    f.fill_frac = max(f.fill_frac, (f.top - reached) / height)
                    if self.l[j] <= f.bottom:
                        f.filled_idx = j
                        f.fill_frac = 1.0
                        break
                else:
                    if f.first_touch_idx < 0 and self.h[j] >= f.bottom:
                        f.first_touch_idx = j
                    reached = max(self.h[j], f.bottom)
                    f.fill_frac = max(f.fill_frac, (reached - f.bottom) / height)
                    if self.h[j] >= f.top:
                        f.filled_idx = j
                        f.fill_frac = 1.0
                        break
        self.fvgs = out

    def _detect_structure(self) -> None:
        cfg = self.cfg
        hi = [s for s in self.swings if s.kind == "H"]
        lo = [s for s in self.swings if s.kind == "L"]
        fvg_by_idx = {f.idx: f for f in self.fvgs}
        events: list[StructureEvent] = []
        bias = 0
        hp = lp = -1
        for i in range(cfg.warmup, self.n):
            while hp + 1 < len(hi) and hi[hp + 1].confirm_idx <= i:
                hp += 1
            while lp + 1 < len(lo) and lo[lp + 1].confirm_idx <= i:
                lp += 1

            ev = None
            if hp >= 0:
                s = hi[hp]
                if self.c[i] > s.price >= self.c[i - 1]:
                    ev = self._make_event(i, "H", s, bias, +1, fvg_by_idx)
            if ev is None and lp >= 0:
                s = lo[lp]
                if self.c[i] < s.price <= self.c[i - 1]:
                    ev = self._make_event(i, "L", s, bias, -1, fvg_by_idx)

            if ev is not None:
                events.append(ev)
                bias = ev.direction
        self.events = events
        self._detect_ob_mitigation()

    def _make_event(
        self,
        i: int,
        swing_kind: str,
        swing: Swing,
        bias: int,
        direction: int,
        fvg_by_idx: dict[int, FVG],
    ) -> StructureEvent | None:
        cfg = self.cfg
        body = abs(self.c[i] - self.o[i])
        disp = float(body / self.atr[i]) if self.atr[i] > 0 else 0.0
        kind = "BOS" if (bias == 0 or bias == direction) else "MSS"
        ev = StructureEvent(
            idx=i,
            kind=kind,
            direction=direction,
            level=float(swing.price),
            swing_idx=swing.idx,
            displacement=disp,
        )
        if disp >= cfg.displacement_atr:
            ev.fvg = fvg_by_idx.get(i)
            ev.ob = self._find_order_block(i, direction)
            if ev.ob is not None:
                self.order_blocks.append(ev.ob)
        return ev

    def _find_order_block(self, i: int, direction: int) -> OrderBlock | None:
        cfg = self.cfg
        start = max(0, i - cfg.ob_lookback)
        for j in range(i - 1, start - 1, -1):
            bullish_candle = self.c[j] > self.o[j]
            if direction == 1 and not bullish_candle:
                top, bot = (max(self.o[j], self.c[j]), min(self.o[j], self.c[j])) if cfg.ob_use_body else (self.h[j], self.l[j])
                return OrderBlock(j, "bull", float(top), float(bot), i)
            if direction == -1 and bullish_candle:
                top, bot = (max(self.o[j], self.c[j]), min(self.o[j], self.c[j])) if cfg.ob_use_body else (self.h[j], self.l[j])
                return OrderBlock(j, "bear", float(top), float(bot), i)
        return None

    def _detect_ob_mitigation(self) -> None:
        for ob in self.order_blocks:
            for j in range(ob.created_idx + 1, self.n):
                if ob.kind == "bull":
                    if self.l[j] <= ob.bottom:
                        ob.mitigated_idx = j
                        break
                else:
                    if self.h[j] >= ob.top:
                        ob.mitigated_idx = j
                        break

    def _detect_liquidity(self) -> None:
        """Equal highs/lows, swing extremes, PDH/PDL, Asian range."""
        cfg = self.cfg
        out: list[Liquidity] = []

        # swing extremes as individual pools (wick raids of prior pivots)
        for s in self.swings:
            if s.kind == "H":
                out.append(Liquidity(float(s.price), "high", "swing_high", s.confirm_idx))
            else:
                out.append(Liquidity(float(s.price), "low", "swing_low", s.confirm_idx))

        # equal highs / lows (liquidity resting above two matching pivots)
        hi = [s for s in self.swings if s.kind == "H"]
        lo = [s for s in self.swings if s.kind == "L"]
        for seq, kind in ((hi, "high"), (lo, "low")):
            for a, b in zip(seq, seq[1:]):
                if b.confirm_idx - a.confirm_idx > cfg.eq_max_gap:
                    continue
                ref_atr = self.atr[b.confirm_idx]
                tol = cfg.eq_tolerance_atr * ref_atr
                if abs(a.price - b.price) <= tol:
                    price = max(a.price, b.price) if kind == "high" else min(a.price, b.price)
                    out.append(Liquidity(float(price), kind, "eqh" if kind == "high" else "eql", b.confirm_idx))

        # session / daily levels
        days = self.t.normalize()
        day_codes, _ = pd.factorize(days)
        day_bounds: dict[int, list[int]] = defaultdict(list)
        for i, code in enumerate(day_codes):
            day_bounds[int(code)].append(i)

        prev_hi = prev_lo = None
        for code in sorted(day_bounds):
            bars_idx = day_bounds[code]
            first = bars_idx[0]
            if prev_hi is not None:
                out.append(Liquidity(prev_hi, "high", "pdh", first))
                out.append(Liquidity(prev_lo, "low", "pdl", first))
            asia = [i for i in bars_idx if SESSIONS["asia"][0] <= self.hours[i] < SESSIONS["asia"][1]]
            if asia:
                a_hi = float(self.h[asia].max())
                a_lo = float(self.l[asia].min())
                avail = asia[-1] + 1
                if avail < self.n:
                    out.append(Liquidity(a_hi, "high", "asia_high", avail))
                    out.append(Liquidity(a_lo, "low", "asia_low", avail))
            prev_hi = float(self.h[bars_idx].max())
            prev_lo = float(self.l[bars_idx].min())

        out.sort(key=lambda x: x.idx)
        self.liquidity = out

    def _detect_sweeps(self) -> None:
        out: list[Sweep] = []
        liqs = sorted(self.liquidity, key=lambda x: x.idx)
        active: list[Liquidity] = []
        ptr = 0
        for i in range(self.n):
            while ptr < len(liqs) and liqs[ptr].idx <= i:
                active.append(liqs[ptr])
                ptr += 1
            if not active:
                continue
            a = self.atr[i]
            for liq in active:
                if liq.swept_idx != -1 or i <= liq.idx:
                    continue
                if liq.kind == "high":
                    if self.h[i] > liq.price and self.c[i] < liq.price:
                        liq.swept_idx = i
                        out.append(Sweep(i, liq, float((self.h[i] - liq.price) / a)))
                else:
                    if self.l[i] < liq.price and self.c[i] > liq.price:
                        liq.swept_idx = i
                        out.append(Sweep(i, liq, float((liq.price - self.l[i]) / a)))
        self.sweeps = out

    # -- queries -----------------------------------------------------------
    def session_at(self, i: int) -> str | None:
        hour = int(self.hours[i])
        for name, (start, end) in SESSIONS.items():
            if start <= hour < end:
                return name
        return None

    def in_sessions(self, i: int, sessions) -> bool:
        name = self.session_at(i)
        return name is not None and name in sessions

    def dealing_range(self, i: int, lookback: int = 60) -> tuple[float, float]:
        start = max(0, i - lookback)
        return float(self.l[start : i + 1].min()), float(self.h[start : i + 1].max())

    def premium_discount(self, i: int, lookback: int = 60) -> float:
        """0 = deep discount, 1 = deep premium."""
        lo, hi = self.dealing_range(i, lookback)
        if hi <= lo:
            return 0.5
        return float((self.c[i] - lo) / (hi - lo))

    def arrays_in_zone(
        self,
        kind: str,
        lo: float,
        hi: float,
        from_idx: int,
        to_idx: int,
    ) -> list:
        """FVGs / order blocks of ``kind`` overlapping [lo, hi] and still fresh."""
        hits: list = []
        for f in self.fvgs:
            if f.idx < from_idx or f.idx > to_idx or f.kind != kind:
                continue
            if f.filled_idx != -1 and f.filled_idx <= to_idx:
                continue
            if min(f.top, hi) >= max(f.bottom, lo):
                hits.append(f)
        for ob in self.order_blocks:
            if ob.kind != kind or ob.idx < from_idx or ob.idx > to_idx:
                continue
            if min(ob.top, hi) >= max(ob.bottom, lo):
                hits.append(ob)
        return hits

    def next_target(self, direction: int, entry: float, i: int, min_price: float) -> float | None:
        """Nearest unswept opposing liquidity beyond ``min_price``."""
        best = None
        for liq in self.liquidity:
            if liq.idx > i:
                continue
            if liq.swept_idx != -1 and liq.swept_idx <= i:
                continue
            if direction == 1 and liq.kind != "high":
                continue
            if direction == -1 and liq.kind != "low":
                continue
            if direction == 1 and liq.price <= min_price:
                continue
            if direction == -1 and liq.price >= min_price:
                continue
            if best is None:
                best = liq.price
            elif direction == 1:
                best = min(best, liq.price)
            else:
                best = max(best, liq.price)
        return best

    def stats(self) -> dict:
        return {
            "bars": self.n,
            "swings": len(self.swings),
            "fvgs": len(self.fvgs),
            "order_blocks": len(self.order_blocks),
            "liquidity": len(self.liquidity),
            "sweeps": len(self.sweeps),
            "events": len(self.events),
            "bos": sum(1 for e in self.events if e.kind == "BOS"),
            "mss": sum(1 for e in self.events if e.kind == "MSS"),
        }
