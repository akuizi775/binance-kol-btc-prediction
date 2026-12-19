"""Parameter exploration harness (not needed at runtime).

Usage:
    python tools/tune.py            # try the built-in variants
    python tools/tune.py --seeds 8
"""

from __future__ import annotations

import argparse
import itertools
import os
import sys
from dataclasses import replace

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from ictsim.backtest import BacktestEngine
from ictsim.config import DEFAULT_COSTS, DEFAULT_ICT, DEFAULT_STRATEGY, RunConfig
from ictsim.data import synthetic_ohlcv
from ictsim.ict import ICTContext
from ictsim.metrics import compute_metrics
from ictsim.strategy import ICTStrategy


def one(seed: int, bars: int, overrides: dict) -> dict:
    cfg = replace(DEFAULT_STRATEGY, **overrides)
    ict_cfg = DEFAULT_ICT
    df = synthetic_ohlcv(bars=bars, seed=seed)
    ctx = ICTContext(df, ict_cfg)
    strat = ICTStrategy(ctx, cfg)
    run = RunConfig(bars=bars, seed=seed)
    res = BacktestEngine(ctx, strat, DEFAULT_COSTS, run).run()
    m = compute_metrics(res.equity, res.trades, ctx.t, run.initial_equity)
    return {
        "trades": len(res.trades),
        "orders": res.orders_created,
        "ret": m.total_return,
        "dd": m.max_dd,
        "win": m.win_rate,
        "pf": m.profit_factor,
        "avgr": m.avg_r,
        "rej": res.rejected,
    }


def evaluate(seeds: int, bars: int, overrides: dict) -> dict:
    rows = [one(s, bars, overrides) for s in range(1, seeds + 1)]
    trades = [r["trades"] for r in rows]
    rets = [r["ret"] for r in rows]
    pf = [r["pf"] for r in rows if np.isfinite(r["pf"])]
    return {
        "trades": float(np.mean(trades)),
        "total": sum(trades),
        "ret": float(np.mean(rets)),
        "ret_sum": float(np.sum(rets)),
        "win": float(np.mean([r["win"] for r in rows])),
        "pf": float(np.mean(pf)) if pf else 0.0,
        "avgr": float(np.mean([r["avgr"] for r in rows])),
        "pos": sum(1 for r in rets if r > 0),
        "orders": float(np.mean([r["orders"] for r in rows])),
        "rej": rows[0]["rej"],
    }


BASE_LOOSE = {
    "require_range_extreme": False,
    "min_liq_age": 0,
    "min_sweep_atr": 0.0,
    "arm_window": 24,
    "sessions": ("london", "ny_am", "ny_pm"),
}

VARIANTS = [
    ("baseline", {}),
    ("loose", dict(BASE_LOOSE)),
    ("loose rr1.5 noTP", dict(BASE_LOOSE, min_rr=1.5, rr_fallback=1.5, tp1_frac=0.0)),
    ("loose rr2.0 noTP", dict(BASE_LOOSE, min_rr=2.0, rr_fallback=2.0, tp1_frac=0.0)),
    ("loose rr2.5 noTP", dict(BASE_LOOSE, min_rr=2.5, rr_fallback=2.5, tp1_frac=0.0)),
    ("loose tp2@2R", dict(BASE_LOOSE, min_rr=2.0, rr_fallback=2.0, tp1_r=2.0, tp1_frac=0.5, be_at_r=2.0)),
    ("loose tp1.5@1.5R", dict(BASE_LOOSE, min_rr=2.0, rr_fallback=2.0, tp1_r=1.5, tp1_frac=0.5, be_at_r=1.5)),
    ("loose rr1.5 tp1.5", dict(BASE_LOOSE, min_rr=1.5, rr_fallback=1.5, tp1_r=1.5, tp1_frac=0.5, be_at_r=1.5)),
    ("loose rr1.5 tp2", dict(BASE_LOOSE, min_rr=1.5, rr_fallback=1.5, tp1_r=2.0, tp1_frac=0.5, be_at_r=2.0)),
]


def _grid_variants():
    variants = []
    grid = {
        "min_rr": [1.5, 2.0, 2.5],
        "tp1_frac": [0.0, 0.5],
        "tp1_r": [1.0, 2.0],
        "arm_window": [16, 24],
    }
    keys = list(grid)
    for combo in itertools.product(*(grid[k] for k in keys)):
        d = dict(zip(keys, combo))
        d.update({"require_range_extreme": False, "min_liq_age": 0, "min_sweep_atr": 0.0,
                  "sessions": ("london", "ny_am", "ny_pm"), "rr_fallback": d["min_rr"]})
        name = " ".join(f"{k}={v}" for k, v in combo_dict(d, keys).items())
        variants.append((name, d))
    return variants


def combo_dict(d, keys):
    return {k: d[k] for k in keys}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", type=int, default=6)
    ap.add_argument("--bars", type=int, default=3000)
    ap.add_argument("--full", action="store_true", help="grid over exit settings")
    args = ap.parse_args()

    variants = _grid_variants() if args.full else VARIANTS

    print(f"{'variant':<58} {'trd':>5} {'tot':>4} {'ret':>8} {'win':>6} {'PF':>6} {'avgR':>7} {'pos':>3}")
    for name, ov in variants:
        r = evaluate(args.seeds, args.bars, ov)
        print(
            f"{name[:58]:<58} {r['trades']:>5.1f} {r['total']:>4} "
            f"{r['ret']*100:>7.2f}% {r['win']*100:>5.1f}% {r['pf']:>6.2f} "
            f"{r['avgr']:>7.3f} {r['pos']:>2}/{args.seeds}"
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
