"""Signal generation: liquidity sweep -> displacement MSS -> OTE pullback entry.

This is the classic ICT "Silver Bullet / OTE" sequence:

1. price raids a liquidity pool (equal highs/lows, prior day high/low,
   Asian range, or a prior swing) and closes back inside;
2. displacement creates a market structure shift (or BOS) in the opposite
   direction of the raid, leaving an imbalance / order block behind;
3. price retraces into the 62%-79% OTE band of that displacement leg;
4. stop sits beyond the raid extreme, target is the next resting liquidity.

The setup is assembled *at the MSS bar* by looking back for the raid that
originated the reversal, which is how the sequence is read on a chart.
"""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np
import pandas as pd

from .config import StrategyConfig
from .ict import ICTContext


@dataclass
class EntryOrder:
    created_idx: int
    direction: int          # +1 long, -1 short
    limit: float
    stop: float
    target: float
    expires_idx: int
    reason: str
    confluences: tuple[str, ...]
    sweep_idx: int
    mss_idx: int
    leg_low: float
    leg_high: float
    ote_zone: tuple[float, float]
    liquidity_source: str
    risk_unit: float

    @property
    def rr(self) -> float:
        return abs(self.target - self.limit) / max(self.risk_unit, 1e-12)


@dataclass
class _Arm:
    idx: int
    direction: int
    extreme: float
    liq_price: float
    source: str
    depth: float


class ICTStrategy:
    def __init__(self, ctx: ICTContext, cfg: StrategyConfig | None = None):
        self.ctx = ctx
        self.cfg = cfg or StrategyConfig()
        self.last_entry_bar = -10**9
        self.order_pending = False
        self.day_key = None
        self.day_count = 0
        self.setups = 0
        self.rejected: dict[str, int] = {}
        self.bias = self._htf_bias()

    # -- higher timeframe bias --------------------------------------------
    def _htf_bias(self) -> np.ndarray:
        """+1/-1 from the close vs EMA on a higher timeframe (default 4h)."""
        cfg = self.cfg
        if not cfg.htf_bias:
            return np.ones(self.ctx.n, dtype=np.int8)
        s = pd.Series(self.ctx.c, index=self.ctx.t)
        htf = s.resample(cfg.htf_timeframe).last().dropna()
        ema = htf.ewm(span=cfg.htf_ema, adjust=False).mean()
        sign = np.where(htf.to_numpy() >= ema.to_numpy(), 1, -1).astype(np.int8)
        mapped = pd.Series(sign, index=htf.index).reindex(s.index, method="ffill")
        return mapped.fillna(1).to_numpy().astype(np.int8)

    # -- lifecycle hooks used by the engine --------------------------------
    def notify_entry(self, bar: int) -> None:
        self.last_entry_bar = bar
        self.order_pending = False
        day = self.ctx.t[bar].date()
        if day != self.day_key:
            self.day_key = day
            self.day_count = 0
        self.day_count += 1

    def notify_cancel(self, bar: int) -> None:
        self.order_pending = False

    def notify_exit(self, bar: int) -> None:
        self.last_entry_bar = max(self.last_entry_bar, bar)

    def _reject(self, why: str) -> None:
        self.rejected[why] = self.rejected.get(why, 0) + 1

    # -- main entry point --------------------------------------------------
    def maybe_order(self, i: int) -> EntryOrder | None:
        ctx, cfg = self.ctx, self.cfg
        if i < ctx.cfg.warmup or self.order_pending:
            return None

        day = ctx.t[i].date()
        if day != self.day_key:
            self.day_key = day
            self.day_count = 0
        if self.day_count >= cfg.max_trades_per_day:
            return None
        if i - self.last_entry_bar < cfg.cooldown_bars:
            return None

        events = ctx.events_by_bar.get(i, [])
        if not events:
            return None

        for ev in events:
            if ev.displacement < ctx.cfg.displacement_atr:
                continue
            if ev.ob is None and ev.fvg is None:
                continue
            if self.bias[i] != ev.direction:
                self._reject("htf_bias")
                continue

            arm = self._find_arm(i, ev.direction)
            if arm is None:
                continue

            mss_ok = ctx.in_sessions(i, cfg.sessions)
            sweep_ok = ctx.in_sessions(arm.idx, cfg.sessions)
            if cfg.killzone_role == "mss" and not mss_ok:
                continue
            if cfg.killzone_role == "sweep" and not sweep_ok:
                continue
            if cfg.killzone_role == "either" and not (mss_ok or sweep_ok):
                continue

            self.setups += 1
            order = self._build_order(i, arm, ev)
            if order is not None:
                return order
        return None

    # -- step 1: locate the raid that started the reversal -----------------
    def _find_arm(self, i: int, direction: int) -> _Arm | None:
        ctx, cfg = self.ctx, self.cfg
        want = "low" if direction == 1 else "high"
        best: _Arm | None = None
        start = max(0, i - cfg.arm_window)
        for j in range(i, start - 1, -1):
            best = None
            for sw in ctx.sweeps_by_bar.get(j, []):
                if sw.liq.kind != want:
                    continue
                if sw.depth < cfg.min_sweep_atr:
                    continue
                if j - sw.liq.idx < cfg.min_liq_age:
                    continue
                if cfg.require_range_extreme:
                    lo = max(0, j - cfg.range_lookback)
                    if direction == 1:
                        if sw.liq.price > float(ctx.l[lo:j].min()) + 1e-12:
                            continue
                    else:
                        if sw.liq.price < float(ctx.h[lo:j].max()) - 1e-12:
                            continue
                if direction == 1:
                    extreme = float(ctx.l[j])
                else:
                    extreme = float(ctx.h[j])
                cand = _Arm(j, direction, extreme, float(sw.liq.price), sw.liq.source, float(sw.depth))
                if best is None or cand.depth > best.depth:
                    best = cand
            if best is not None:
                return best   # most recent qualifying raid wins
        return None

    # -- step 2-4: leg, OTE band, order ------------------------------------
    def _build_order(self, i: int, arm: _Arm, ev) -> EntryOrder | None:
        ctx, cfg = self.ctx, self.cfg
        if ev.idx < arm.idx:
            return None
        a = float(ctx.atr[i])

        leg_low = float(ctx.l[arm.idx : i + 1].min())
        leg_high = float(ctx.h[arm.idx : i + 1].max())
        rng = leg_high - leg_low
        if rng < cfg.min_leg_atr * a:
            self._reject("leg_too_small")
            return None

        if arm.direction == 1:
            zone_hi = leg_high - cfg.ote_low * rng
            zone_lo = leg_high - cfg.ote_high * rng
            limit = zone_hi
            stop = min(arm.extreme, leg_low) - cfg.stop_buffer_atr * a
        else:
            zone_lo = leg_low + cfg.ote_low * rng
            zone_hi = leg_low + cfg.ote_high * rng
            limit = zone_lo
            stop = max(arm.extreme, leg_high) + cfg.stop_buffer_atr * a

        risk = abs(limit - stop)
        if risk < cfg.min_risk_atr * a or risk <= 0:
            self._reject("risk_too_tight")
            return None
        if risk / limit > 0.05:
            self._reject("risk_too_wide")
            return None

        # entry must still be a *pullback* (limit in front of price)
        if arm.direction == 1 and limit >= ctx.c[i]:
            self._reject("no_pullback")
            return None
        if arm.direction == -1 and limit <= ctx.c[i]:
            self._reject("no_pullback")
            return None

        kind = "bull" if arm.direction == 1 else "bear"
        arrays = ctx.arrays_in_zone(kind, zone_lo, zone_hi, arm.idx - cfg.pd_lookback, i)
        if cfg.require_pd_array and not arrays:
            self._reject("no_pd_array")
            return None

        conf: list[str] = []
        if ev.fvg is not None:
            conf.append("FVG")
        if any(type(x).__name__ == "FVG" for x in arrays):
            conf.append("FVG-zone")
        if ev.ob is not None:
            conf.append("OB")
        if any(type(x).__name__ == "OrderBlock" for x in arrays):
            conf.append("OB-zone")
        conf.append(f"sweep:{arm.source}")
        conf.append(f"struct:{ev.kind}")
        conf.append(f"disp:{ev.displacement:.1f}A")

        min_target = limit + cfg.min_rr * risk if arm.direction == 1 else limit - cfg.min_rr * risk
        liq_target = ctx.next_target(arm.direction, limit, i, min_target)
        if liq_target is not None:
            target = liq_target - arm.direction * ctx.cfg.target_buffer_atr * a
        else:
            target = (
                limit + cfg.rr_fallback * risk
                if arm.direction == 1
                else limit - cfg.rr_fallback * risk
            )

        if arm.direction == 1:
            target = max(target, limit + cfg.min_rr * risk)
            target = min(target, limit + cfg.max_rr * risk)
            if target <= leg_high:
                target = leg_high + 0.5 * a
        else:
            target = min(target, limit - cfg.min_rr * risk)
            target = max(target, limit - cfg.max_rr * risk)
            if target >= leg_low:
                target = leg_low - 0.5 * a

        reason = (
            f"{'buy' if arm.direction == 1 else 'sell'} {arm.source} raid → "
            f"{ev.kind} {ev.displacement:.1f}×ATR → OTE {cfg.ote_low:.0%}-{cfg.ote_high:.0%}"
        )

        self.order_pending = True
        return EntryOrder(
            created_idx=i,
            direction=arm.direction,
            limit=float(limit),
            stop=float(stop),
            target=float(target),
            expires_idx=i + cfg.entry_valid_bars,
            reason=reason,
            confluences=tuple(dict.fromkeys(conf)),
            sweep_idx=arm.idx,
            mss_idx=i,
            leg_low=leg_low,
            leg_high=leg_high,
            ote_zone=(zone_lo, zone_hi),
            liquidity_source=arm.source,
            risk_unit=float(risk),
        )
