"""Smoke tests: `python tests/test_smoke.py` (also pytest-compatible)."""

from __future__ import annotations

import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from ictsim.backtest import BacktestEngine
from ictsim.config import DEFAULT_COSTS, DEFAULT_ICT, DEFAULT_STRATEGY, RunConfig
from ictsim.data import synthetic_ohlcv
from ictsim.ict import ICTContext
from ictsim.metrics import compute_metrics
from ictsim.report import build_html
from ictsim.strategy import ICTStrategy

BARS = 2500


def test_data_is_deterministic_and_valid():
    a = synthetic_ohlcv(bars=BARS, seed=11)
    b = synthetic_ohlcv(bars=BARS, seed=11)
    assert len(a) == BARS
    assert a["close"].equals(b["close"]), "same seed must reproduce the same bars"
    assert (a["high"] >= a[["open", "close"]].max(axis=1)).all()
    assert (a["low"] <= a[["open", "close"]].min(axis=1)).all()
    assert (a["high"] > a["low"]).all()
    assert np.isfinite(a["close"]).all() and (a["close"] > 0).all()


def test_ict_context_detects_structure():
    df = synthetic_ohlcv(bars=BARS, seed=11)
    ctx = ICTContext(df, DEFAULT_ICT)
    st = ctx.stats()
    assert st["swings"] > 50
    assert st["fvgs"] > 50
    assert st["sweeps"] > 20
    assert st["events"] > 10
    # every FVG must be a real 3-candle gap
    for f in ctx.fvgs[:200]:
        if f.kind == "bull":
            assert f.bottom < f.top
            assert ctx.l[f.idx] > ctx.h[f.idx - 2]
        else:
            assert ctx.h[f.idx] < ctx.l[f.idx - 2]


def test_backtest_invariants():
    df = synthetic_ohlcv(bars=BARS, seed=11)
    ctx = ICTContext(df, DEFAULT_ICT)
    run = RunConfig(bars=BARS, seed=11, initial_equity=10_000.0)
    result = BacktestEngine(ctx, ICTStrategy(ctx, DEFAULT_STRATEGY), DEFAULT_COSTS, run).run()

    assert len(result.equity) == ctx.n
    assert np.isfinite(result.equity).all()
    m = compute_metrics(result.equity, result.trades, ctx.t, run.initial_equity)
    assert m.final > 0
    assert m.trades == len(result.trades)
    assert m.wins + m.losses == m.trades

    for t in result.trades:
        assert t.exit_idx >= t.entry_idx
        assert t.bars >= 0
        if t.direction == 1:
            assert t.stop < t.entry < t.target
        else:
            assert t.target < t.entry < t.stop
        assert t.r == t.r  # not NaN

    if result.trades:
        total = sum(t.pnl for t in result.trades)
        assert abs((m.final - m.initial) - total) < 1e-6


def test_report_builds():
    df = synthetic_ohlcv(bars=BARS, seed=11)
    ctx = ICTContext(df, DEFAULT_ICT)
    run = RunConfig(bars=BARS, seed=11)
    result = BacktestEngine(ctx, ICTStrategy(ctx, DEFAULT_STRATEGY), DEFAULT_COSTS, run).run()
    m = compute_metrics(result.equity, result.trades, ctx.t, run.initial_equity)
    outdir = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "out")
    os.makedirs(outdir, exist_ok=True)
    path = os.path.join(outdir, "_smoke_report.html")
    try:
        build_html(ctx, result, m, run, DEFAULT_STRATEGY, path)
        html = open(path, encoding="utf-8").read()
    finally:
        if os.path.exists(path):
            os.remove(path)
    assert "ICT" in html and "canvas" in html
    assert '"candles"' in html
    assert len(html) > 100_000
    assert "__PAYLOAD__" not in html


def main() -> int:
    tests = [v for k, v in sorted(globals().items()) if k.startswith("test_")]
    for fn in tests:
        fn()
        print(f"ok  {fn.__name__}")
    print(f"{len(tests)} tests passed")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
