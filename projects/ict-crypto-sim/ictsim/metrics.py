"""Performance statistics for equity curves and trade lists."""

from __future__ import annotations

import math
from dataclasses import dataclass

import numpy as np
import pandas as pd

from .backtest import Trade


@dataclass
class Metrics:
    initial: float
    final: float
    total_return: float
    cagr: float
    max_dd: float
    dd_bars: int
    sharpe: float
    sortino: float
    calmar: float
    trades: int
    wins: int
    losses: int
    win_rate: float
    profit_factor: float
    avg_r: float
    expectancy: float
    best_r: float
    worst_r: float
    avg_bars: int
    exposure: float
    fees: float
    bars: int
    bars_per_year: float

    def as_dict(self) -> dict:
        return self.__dict__.copy()


def bars_per_year(index: pd.DatetimeIndex) -> float:
    if len(index) < 3:
        return 365.0
    delta = float(pd.Series(index).diff().dt.total_seconds().median())
    if delta <= 0:
        return 365.0
    return 365.0 * 24 * 3600 / delta


def drawdown_series(equity: np.ndarray) -> np.ndarray:
    peak = np.maximum.accumulate(equity)
    with np.errstate(divide="ignore", invalid="ignore"):
        return np.where(peak > 0, equity / peak - 1.0, 0.0)


def compute_metrics(
    equity: np.ndarray,
    trades: list[Trade],
    index: pd.DatetimeIndex,
    initial: float,
) -> Metrics:
    equity = np.asarray(equity, dtype=float)
    bpy = bars_per_year(index)
    final = float(equity[-1]) if len(equity) else initial
    total_return = final / initial - 1.0

    n = len(equity)
    years = n / bpy if bpy else 0.0
    if years > 0 and final > 0 and initial > 0:
        cagr = (final / initial) ** (1.0 / years) - 1.0
    else:
        cagr = 0.0

    dd = drawdown_series(equity)
    max_dd = float(dd.min()) if len(dd) else 0.0

    # longest underwater stretch
    dd_bars = 0
    cur = 0
    for v in dd:
        if v < -1e-9:
            cur += 1
            dd_bars = max(dd_bars, cur)
        else:
            cur = 0

    rets = np.diff(equity) / np.maximum(equity[:-1], 1e-9)
    if len(rets) > 2 and rets.std() > 0:
        sharpe = float(rets.mean() / rets.std() * math.sqrt(bpy))
    else:
        sharpe = 0.0
    downside = rets[rets < 0]
    if len(downside) > 2 and downside.std() > 0:
        sortino = float(rets.mean() / downside.std() * math.sqrt(bpy))
    else:
        sortino = 0.0
    calmar = float(cagr / abs(max_dd)) if max_dd < 0 else 0.0

    r_multiples = np.array([t.r for t in trades], dtype=float)
    wins = int((r_multiples > 0).sum())
    losses = int((r_multiples <= 0).sum())
    win_rate = wins / len(trades) if trades else 0.0

    gross_win = float(r_multiples[r_multiples > 0].sum()) if wins else 0.0
    gross_loss = float(-r_multiples[r_multiples <= 0].sum()) if losses else 0.0
    profit_factor = gross_win / gross_loss if gross_loss > 0 else (float("inf") if gross_win > 0 else 0.0)

    avg_r = float(r_multiples.mean()) if len(r_multiples) else 0.0
    expectancy = float(np.mean([t.pnl for t in trades])) if trades else 0.0

    exposure_bars = sum(t.bars for t in trades)
    exposure = exposure_bars / n if n else 0.0

    return Metrics(
        initial=initial,
        final=final,
        total_return=total_return,
        cagr=cagr,
        max_dd=max_dd,
        dd_bars=dd_bars,
        sharpe=sharpe,
        sortino=sortino,
        calmar=calmar,
        trades=len(trades),
        wins=wins,
        losses=losses,
        win_rate=win_rate,
        profit_factor=profit_factor,
        avg_r=avg_r,
        expectancy=expectancy,
        best_r=float(r_multiples.max()) if len(r_multiples) else 0.0,
        worst_r=float(r_multiples.min()) if len(r_multiples) else 0.0,
        avg_bars=int(np.mean([t.bars for t in trades])) if trades else 0,
        exposure=exposure,
        fees=float(sum(t.fees for t in trades)),
        bars=n,
        bars_per_year=bpy,
    )


def monthly_returns(equity: np.ndarray, index: pd.DatetimeIndex) -> list[dict]:
    series = pd.Series(equity, index=index)
    month_end = series.resample("ME").last()
    month_first = series.resample("ME").first()
    if month_end.empty:
        return []
    rows = []
    prev = series.iloc[0]
    for ts, val in month_end.items():
        ret = float(val / prev - 1.0) if prev else 0.0
        rows.append(
            {
                "month": ts.strftime("%Y-%m"),
                "return": ret,
                "equity": float(val),
                "trades": 0,
            }
        )
        prev = val
    return rows


def trades_by_month(trades: list[Trade]) -> dict[str, int]:
    out: dict[str, int] = {}
    for t in trades:
        key = t.entry_time[:7]
        out[key] = out.get(key, 0) + 1
    return out
