"""Bar-by-bar execution engine with fees, slippage and conservative fills."""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np
import pandas as pd

from .config import CostConfig, RunConfig, StrategyConfig
from .ict import ICTContext
from .strategy import EntryOrder, ICTStrategy


@dataclass
class Trade:
    tid: int
    direction: int
    entry_idx: int
    exit_idx: int
    entry_time: str
    exit_time: str
    entry: float
    exit: float
    stop: float
    target: float
    size: float
    notional: float
    pnl: float
    fees: float
    r: float
    mae_r: float
    mfe_r: float
    bars: int
    exit_reason: str
    confluences: tuple[str, ...]
    reason: str
    equity_after: float

    def as_dict(self) -> dict:
        d = self.__dict__.copy()
        d["confluences"] = " · ".join(self.confluences)
        return d


@dataclass
class _Position:
    direction: int
    entry: float
    stop: float
    initial_stop: float
    target: float
    size: float
    remaining: float
    entry_idx: int
    risk_unit: float
    risk_cash: float
    tp1_done: bool = False
    realized: float = 0.0
    fees: float = 0.0
    mae_r: float = 0.0
    mfe_r: float = 0.0


@dataclass
class Result:
    trades: list[Trade]
    equity: np.ndarray
    times: pd.DatetimeIndex
    initial_equity: float
    stats: dict = field(default_factory=dict)
    rejected: dict = field(default_factory=dict)
    orders_created: int = 0
    orders_expired: int = 0


class BacktestEngine:
    def __init__(
        self,
        ctx: ICTContext,
        strategy: ICTStrategy,
        costs: CostConfig | None = None,
        run: RunConfig | None = None,
    ):
        self.ctx = ctx
        self.strategy = strategy
        self.costs = costs or CostConfig()
        self.run_cfg = run or RunConfig()
        self.fee = self.costs.fee_bps / 10_000.0
        self.slip = self.costs.slippage_bps / 10_000.0

    # -- helpers -----------------------------------------------------------
    def _slip_price(self, price: float, direction: int) -> float:
        """Adverse fill price for an exit in ``direction``."""
        return price * (1 - direction * self.slip)

    def _entry_fill(self, order: EntryOrder, i: int) -> float | None:
        c = self.ctx
        if order.direction == 1:
            if c.l[i] > order.limit:
                return None
            raw = min(order.limit, float(c.o[i]))
            return raw * (1 + self.slip)
        if c.h[i] < order.limit:
            return None
        raw = max(order.limit, float(c.o[i]))
        return raw * (1 - self.slip)

    def _order_dead(self, order: EntryOrder, i: int) -> bool:
        c = self.ctx
        if i > order.expires_idx:
            return True
        if order.direction == 1 and c.l[i] <= order.stop:
            return True
        if order.direction == -1 and c.h[i] >= order.stop:
            return True
        return False

    # -- main loop ---------------------------------------------------------
    def run(self) -> Result:
        c = self.ctx
        n = c.n
        eq = float(self.run_cfg.initial_equity)
        curve = np.zeros(n)
        pos: _Position | None = None
        order: EntryOrder | None = None
        trades: list[Trade] = []
        orders_created = 0
        orders_expired = 0

        for i in range(n):
            # --- 1. manage an open position ---------------------------------
            if pos is not None:
                hi, lo, cl = c.h[i], c.l[i], c.c[i]
                if pos.direction == 1:
                    pos.mfe_r = max(pos.mfe_r, (hi - pos.entry) / pos.risk_unit)
                    pos.mae_r = min(pos.mae_r, (lo - pos.entry) / pos.risk_unit)
                    stop_hit, tp_hit = lo <= pos.stop, hi >= pos.target
                    tp1_hit = hi >= pos.entry + self.strategy.cfg.tp1_r * pos.risk_unit
                else:
                    pos.mfe_r = max(pos.mfe_r, (pos.entry - lo) / pos.risk_unit)
                    pos.mae_r = min(pos.mae_r, (pos.entry - hi) / pos.risk_unit)
                    stop_hit, tp_hit = hi >= pos.stop, lo <= pos.target
                    tp1_hit = lo <= pos.entry - self.strategy.cfg.tp1_r * pos.risk_unit

                exit_price = None
                exit_reason = ""

                if stop_hit:
                    exit_price, exit_reason = pos.stop, "stop"
                elif (not pos.tp1_done) and self.strategy.cfg.tp1_frac > 0 and tp1_hit:
                    frac = min(self.strategy.cfg.tp1_frac, 1.0)
                    px = pos.entry + pos.direction * self.strategy.cfg.tp1_r * pos.risk_unit
                    px = self._slip_price(px, pos.direction)
                    qty = pos.size * frac
                    gross = (px - pos.entry) * qty * pos.direction
                    fee = px * qty * self.fee
                    pos.realized += gross - fee
                    pos.fees += fee
                    pos.remaining -= frac
                    pos.tp1_done = True
                    if self.strategy.cfg.be_at_r <= self.strategy.cfg.tp1_r:
                        pos.stop = pos.entry
                    if pos.remaining <= 1e-9:
                        exit_price, exit_reason = px, "tp1"
                elif tp_hit:
                    exit_price, exit_reason = pos.target, "target"
                elif i - pos.entry_idx >= self.strategy.cfg.time_stop_bars:
                    exit_price, exit_reason = cl, "time"

                if exit_price is not None:
                    px = exit_price if exit_reason in ("tp1",) else self._slip_price(exit_price, pos.direction)
                    qty = pos.size * pos.remaining
                    gross = (px - pos.entry) * qty * pos.direction
                    fee = px * qty * self.fee
                    pos.realized += gross - fee
                    pos.fees += fee
                    pos.remaining = 0.0
                    eq += pos.realized
                    trades.append(
                        Trade(
                            tid=len(trades) + 1,
                            direction=pos.direction,
                            entry_idx=pos.entry_idx,
                            exit_idx=i,
                            entry_time=str(c.t[pos.entry_idx]),
                            exit_time=str(c.t[i]),
                            entry=pos.entry,
                            exit=px,
                            stop=pos.initial_stop,
                            target=pos.target,
                            size=pos.size,
                            notional=pos.entry * pos.size,
                            pnl=pos.realized,
                            fees=pos.fees,
                            r=pos.realized / pos.risk_cash if pos.risk_cash else 0.0,
                            mae_r=pos.mae_r,
                            mfe_r=pos.mfe_r,
                            bars=i - pos.entry_idx,
                            exit_reason=exit_reason,
                            confluences=self._last_confluences,
                            reason=self._last_reason,
                            equity_after=eq,
                        )
                    )
                    pos = None
                    self.strategy.notify_exit(i)

            # --- 2. work a resting limit order ------------------------------
            if pos is None and order is not None:
                if self._order_dead(order, i):
                    order = None
                    orders_expired += 1
                    self.strategy.notify_cancel(i)
                else:
                    fill = self._entry_fill(order, i)
                    if fill is not None:
                        pos = self._open(order, i, eq, fill)
                        if pos is not None:
                            order = None
                            self.strategy.notify_entry(i)

            # --- 3. look for a new setup ------------------------------------
            if pos is None and order is None:
                new_order = self.strategy.maybe_order(i)
                if new_order is not None:
                    order = new_order
                    orders_created += 1
                    self._last_confluences = new_order.confluences
                    self._last_reason = new_order.reason

            # --- 4. mark to market -------------------------------------------
            unreal = 0.0
            if pos is not None:
                unreal = (c.c[i] - pos.entry) * pos.size * pos.remaining * pos.direction
                unreal += pos.realized
            curve[i] = eq + unreal

        result = Result(
            trades=trades,
            equity=curve,
            times=c.t,
            initial_equity=self.run_cfg.initial_equity,
            rejected=dict(self.strategy.rejected),
            orders_created=orders_created,
            orders_expired=orders_expired,
        )
        return result

    def _open(self, order: EntryOrder, i: int, eq: float, fill: float) -> _Position | None:
        cfg = self.strategy.cfg
        risk_unit = abs(fill - order.stop)
        if risk_unit <= 0:
            return None
        risk_cash = eq * cfg.risk_pct
        size = risk_cash / risk_unit
        max_size = eq * cfg.leverage_cap / fill
        size = min(size, max_size)
        if size <= 0:
            return None
        fee = fill * size * self.fee
        return _Position(
            direction=order.direction,
            entry=fill,
            stop=order.stop,
            initial_stop=order.stop,
            target=order.target,
            size=size,
            remaining=1.0,
            entry_idx=i,
            risk_unit=risk_unit,
            risk_cash=risk_cash,
            fees=fee,
            realized=-fee,
        )

    _last_confluences: tuple[str, ...] = ()
    _last_reason: str = ""
