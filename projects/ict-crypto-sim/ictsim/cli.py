"""Command line interface for the ICT crypto simulator."""

from __future__ import annotations

import argparse
import os
import sys
import time
from dataclasses import replace

import pandas as pd

from .backtest import BacktestEngine, Result
from .config import (
    DEFAULT_COSTS,
    DEFAULT_ICT,
    DEFAULT_RUN,
    DEFAULT_STRATEGY,
    CostConfig,
    ICTConfig,
    RunConfig,
    StrategyConfig,
)
from .data import fetch_binance, load_csv, save_csv, synthetic_ohlcv
from .ict import ICTContext
from .metrics import compute_metrics
from .report import build_html
from .strategy import ICTStrategy

BAR = "─" * 74


def _c(text: str, code: str) -> str:
    if os.environ.get("NO_COLOR") or not sys.stdout.isatty():
        return text
    return f"\033[{code}m{text}\033[0m"


def green(t: str) -> str:
    return _c(t, "32")


def red(t: str) -> str:
    return _c(t, "31")


def cyan(t: str) -> str:
    return _c(t, "36")


def dim(t: str) -> str:
    return _c(t, "2")


def color_pct(v: float, digits: int = 2) -> str:
    s = f"{v * 100:+.{digits}f}%"
    return green(s) if v > 0 else (red(s) if v < 0 else s)


def run_backtest(
    df: pd.DataFrame,
    run: RunConfig,
    ict_cfg: ICTConfig | None = None,
    strat_cfg: StrategyConfig | None = None,
    costs: CostConfig | None = None,
):
    ctx = ICTContext(df, ict_cfg or DEFAULT_ICT)
    strategy = ICTStrategy(ctx, strat_cfg or DEFAULT_STRATEGY)
    engine = BacktestEngine(ctx, strategy, costs or DEFAULT_COSTS, run)
    result = engine.run()
    metrics = compute_metrics(result.equity, result.trades, ctx.t, run.initial_equity)
    return ctx, result, metrics


def _summary(ctx: ICTContext, result: Result, metrics, run: RunConfig) -> None:
    st = ctx.stats()
    print(BAR)
    print(f" {cyan('ICT')} · {run.symbol} {run.interval} · {st['bars']} bars · {ctx.df.attrs.get('source','')}")
    print(f" {dim(str(ctx.t[0])[:16])} → {dim(str(ctx.t[-1])[:16])}")
    print(BAR)
    rows = [
        ("期末权益", f"{metrics.final:,.2f} USDT", "总收益", color_pct(metrics.total_return)),
        ("年化收益", color_pct(metrics.cagr), "最大回撤", red(f"{metrics.max_dd*100:.2f}%")),
        ("夏普比率", f"{metrics.sharpe:.2f}", "卡玛比率", f"{metrics.calmar:.2f}"),
        ("交易数", str(metrics.trades), "胜率", f"{metrics.win_rate*100:.1f}%"),
        ("盈亏比", f"{metrics.profit_factor:.2f}", "期望R", f"{metrics.avg_r:+.3f}R"),
        ("平均持仓", f"{metrics.avg_bars} bars", "持仓占比", f"{metrics.exposure*100:.1f}%"),
    ]
    for a, b, c, d in rows:
        print(f" {a:<10}{b:>22}   {c:<10}{d:>18}")
    print(BAR)
    print(
        f" 结构 {dim('·')} 摆动点 {st['swings']} {dim('·')} 扫单 {st['sweeps']} "
        f"{dim('·')} BOS {st['bos']} {dim('·')} MSS {st['mss']} "
        f"{dim('·')} FVG {st['fvgs']} {dim('·')} OB {st['order_blocks']} "
        f"{dim('·')} 流动性 {st['liquidity']}"
    )
    print(
        f" 订单 {dim('·')} 创建 {result.orders_created} {dim('·')} "
        f"过期/作废 {result.orders_expired} {dim('·')} 成交 {len(result.trades)}"
    )
    if result.rejected:
        parts = ", ".join(f"{k}×{v}" for k, v in sorted(result.rejected.items(), key=lambda kv: -kv[1]))
        print(f" 过滤 {dim('·')} {dim(parts)}")


def _write_outputs(ctx, result, metrics, run, strat_cfg: StrategyConfig | None = None) -> dict:
    os.makedirs(run.outdir, exist_ok=True)
    report_path = os.path.join(run.outdir, "report.html")
    build_html(ctx, result, metrics, run, strat_cfg or DEFAULT_STRATEGY, report_path)

    trades_path = os.path.join(run.outdir, "trades.csv")
    if result.trades:
        pd.DataFrame([t.as_dict() for t in result.trades]).to_csv(
            trades_path, index=False, encoding="utf-8-sig"
        )
    else:
        pd.DataFrame(
            columns=["tid", "direction", "entry_time", "entry", "exit", "pnl", "r", "exit_reason"]
        ).to_csv(trades_path, index=False, encoding="utf-8-sig")

    equity_path = os.path.join(run.outdir, "equity.csv")
    pd.DataFrame({"time": ctx.t, "equity": result.equity, "close": ctx.c}).to_csv(
        equity_path, index=False, encoding="utf-8-sig"
    )

    return {"report": report_path, "trades": trades_path, "equity": equity_path}


def cmd_demo(args) -> int:
    run = RunConfig(
        symbol=args.symbol,
        interval=args.interval,
        bars=args.bars,
        seed=args.seed,
        initial_equity=args.equity,
        outdir=args.outdir,
    )
    print(dim(f"[data] generating {args.bars} synthetic {args.interval} bars (seed={args.seed})…"))
    t0 = time.perf_counter()
    df = synthetic_ohlcv(run.symbol, run.interval, run.bars, run.seed, base_price=args.price)
    ctx, result, metrics = run_backtest(df, run, _ict_cfg(args), _strat_cfg(args))
    elapsed = time.perf_counter() - t0
    _summary(ctx, result, metrics, run)
    paths = _write_outputs(ctx, result, metrics, run, _strat_cfg(args))
    print(f" 耗时 {elapsed:.2f}s {dim('·')} 报告 {cyan(paths['report'])} {dim('·')} 明细 {paths['trades']}")
    print(BAR)
    return 0


def cmd_fetch(args) -> int:
    df = fetch_binance(args.symbol, args.interval, args.bars)
    if df is None:
        print(red("[data] 无法连接交易所接口，可改用 demo（合成数据）或 --csv 本地数据"))
        return 2
    os.makedirs(os.path.dirname(os.path.abspath(args.out)) or ".", exist_ok=True)
    save_csv(df, args.out)
    print(f"[data] {len(df)} bars → {args.out}")
    return 0


def cmd_run(args) -> int:
    run = RunConfig(
        symbol=args.symbol,
        interval=args.interval,
        bars=args.bars,
        seed=args.seed,
        initial_equity=args.equity,
        outdir=args.outdir,
    )
    if args.csv:
        df = load_csv(args.csv)
        run.symbol = args.symbol or os.path.splitext(os.path.basename(args.csv))[0]
        run.interval = df.attrs.get("interval", run.interval)
        if args.bars and args.bars < len(df):
            df = df.tail(args.bars)
    else:
        df = fetch_binance(run.symbol, run.interval, args.bars)
        if df is None:
            print(red("[data] 交易所接口不可达，回退到合成数据"))
            df = synthetic_ohlcv(run.symbol, run.interval, args.bars, run.seed, base_price=args.price)
    print(dim(f"[data] {len(df)} bars · {df.index[0]} → {df.index[-1]}"))
    ctx, result, metrics = run_backtest(df, run, _ict_cfg(args), _strat_cfg(args))
    _summary(ctx, result, metrics, run)
    paths = _write_outputs(ctx, result, metrics, run, _strat_cfg(args))
    print(f" 报告 {cyan(paths['report'])} {dim('·')} 明细 {paths['trades']}")
    print(BAR)
    return 0


def cmd_scan(args) -> int:
    """Rerun the same configuration over several seeds to gauge robustness."""
    print(BAR)
    print(f" 多随机种子稳健性扫描 · {args.interval} · {args.bars} bars")
    print(BAR)
    print(f" {'seed':>4}  {'trades':>6}  {'return':>9}  {'maxDD':>8}  {'win':>6}  {'PF':>6}  {'avgR':>7}")
    totals = []
    for seed in range(1, args.seeds + 1):
        run = RunConfig(
            symbol=args.symbol,
            interval=args.interval,
            bars=args.bars,
            seed=seed,
            initial_equity=args.equity,
            outdir=args.outdir,
        )
        df = synthetic_ohlcv(run.symbol, run.interval, run.bars, seed, base_price=args.price)
        _, result, m = run_backtest(df, run, _ict_cfg(args), _strat_cfg(args))
        totals.append((m.total_return, m.trades, m.win_rate, m.profit_factor, m.avg_r))
        print(
            f" {seed:>4}  {m.trades:>6}  {color_pct(m.total_return):>9}  "
            f"{red(f'{m.max_dd*100:7.2f}%'):>8}  {m.win_rate*100:5.1f}%  "
            f"{m.profit_factor:6.2f}  {m.avg_r:+7.3f}"
        )
    arr = [t[0] for t in totals]
    print(BAR)
    print(f" 平均收益 {sum(arr)/len(arr)*100:+.2f}%   正收益种子 {sum(1 for a in arr if a>0)}/{len(arr)}")
    print(BAR)
    return 0


def _ict_cfg(args) -> ICTConfig:
    cfg = replace(DEFAULT_ICT)
    if getattr(args, "displacement", None) is not None:
        cfg.displacement_atr = args.displacement
    if getattr(args, "swing_strength", None) is not None:
        cfg.swing_strength = args.swing_strength
    return cfg


def _strat_cfg(args) -> StrategyConfig:
    cfg = replace(DEFAULT_STRATEGY)
    if getattr(args, "risk", None) is not None:
        cfg.risk_pct = args.risk
    if getattr(args, "ote", None):
        lo, hi = (float(x) for x in args.ote.split(","))
        cfg.ote_low, cfg.ote_high = lo, hi
    if getattr(args, "sessions", None):
        cfg.sessions = tuple(s.strip() for s in args.sessions.split(",") if s.strip())
    if getattr(args, "min_rr", None) is not None:
        cfg.min_rr = args.min_rr
    if getattr(args, "no_short", False):
        cfg.allow_short = False
    return cfg


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="ict-crypto-sim",
        description="ICT 交易系统 · 模拟炒币回测（流动性扫单 / 结构转换 / OTE）",
    )
    sub = p.add_subparsers(dest="cmd")

    def common(sp):
        sp.add_argument("--symbol", default="BTCUSDT")
        sp.add_argument("--interval", default="15m")
        sp.add_argument("--bars", type=int, default=17280)
        sp.add_argument("--seed", type=int, default=6)
        sp.add_argument("--price", type=float, default=42000.0, help="合成数据起始价")
        sp.add_argument("--equity", type=float, default=10_000.0)
        sp.add_argument("--outdir", default="out")
        sp.add_argument("--risk", type=float, default=None, help="每笔风险比例，如 0.01")
        sp.add_argument("--ote", default=None, help="OTE 区间，如 0.62,0.79")
        sp.add_argument("--sessions", default=None, help="时段过滤：london,ny_am,ny_pm")
        sp.add_argument("--min-rr", type=float, default=None)
        sp.add_argument("--displacement", type=float, default=None)
        sp.add_argument("--swing-strength", type=int, default=None)
        sp.add_argument("--no-short", action="store_true")

    demo = sub.add_parser("demo", help="合成数据 + 回测 + 报告")
    common(demo)
    demo.set_defaults(func=cmd_demo)

    runp = sub.add_parser("run", help="真实/本地数据回测（失败自动回退合成数据）")
    common(runp)
    runp.add_argument("--csv", default=None)
    runp.set_defaults(func=cmd_run)

    fetch = sub.add_parser("fetch", help="下载交易所 K 线到 CSV")
    fetch.add_argument("--symbol", default="BTCUSDT")
    fetch.add_argument("--interval", default="15m")
    fetch.add_argument("--bars", type=int, default=1000)
    fetch.add_argument("--out", default="out/BTCUSDT_15m.csv")
    fetch.set_defaults(func=cmd_fetch)

    scan = sub.add_parser("scan", help="多随机种子稳健性扫描")
    common(scan)
    scan.add_argument("--seeds", type=int, default=6)
    scan.set_defaults(func=cmd_scan)

    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if not getattr(args, "cmd", None):
        args = parser.parse_args(["demo"])
    return int(args.func(args) or 0)


if __name__ == "__main__":
    raise SystemExit(main())
