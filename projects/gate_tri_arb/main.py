# -*- coding: utf-8 -*-
"""
Gate.io(芝麻开门) 现货三角套利机器人 —— 主循环

用法：
    python main.py --check          # 只看当前机会，不下单
    python main.py --dry-run        # 全自动跑，但只模拟不真下单
    python main.py --live           # 全自动实盘
    python main.py --live --once    # 只跑一轮

已取消的限制（代码里没有对应分支）：
    移动止损、单币冷却、跟单模式、日内亏损熔断、每小时下单次数上限、最大持仓上限。
"""

import argparse
import logging
import os
import signal
import sys
import time
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal

import market
import scanner
import configloader
from executor import Executor, ExecutionError
from fees import FeeCache
from gate_api import GateAPIError, GateClient, RateLimited

D = Decimal

log = logging.getLogger("tri_arb")
_stop = {"flag": False}


def setup_console():
    """Windows 控制台默认是 GBK，中文日志会变成乱码，这里切到 UTF-8。"""
    if os.name != "nt":
        return
    try:
        import ctypes
        k32 = ctypes.windll.kernel32
        k32.SetConsoleOutputCP(65001)
        k32.SetConsoleCP(65001)
    except Exception:
        pass
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass


def setup_logging(cfg):
    level = getattr(logging, str(cfg.get("log_level", "INFO")).upper(), logging.INFO)
    fmt = "%(asctime)s %(levelname)-5s %(message)s"
    handlers = [logging.StreamHandler(sys.stdout)]
    log_file = configloader.resolve_path(cfg, "log_file")
    if log_file:
        handlers.append(logging.FileHandler(log_file, encoding="utf-8"))
    logging.basicConfig(level=level, format=fmt, handlers=handlers)


def _on_signal(signum, _frame):
    log.warning("收到信号 %s，本轮结束后退出", signum)
    _stop["flag"] = True


class Engine:
    def __init__(self, cfg):
        self.cfg = cfg
        self.hub = cfg["hub"]
        self.client = GateClient(cfg["api_key"], cfg["api_secret"], cfg["host"])
        self.fees = FeeCache(self.client, cfg, log)
        self.pairs = {}
        self.triangles = []
        self._pairs_ts = 0.0
        self.executor = None
        self.stats = {"rounds": 0, "trades": 0, "wins": 0, "pnl": D(0)}

    # ---------------- 初始化 ----------------

    def refresh_pairs(self, force=False):
        now = time.time()
        if not force and self.pairs and now - self._pairs_ts < self.cfg["refresh_pairs_seconds"]:
            return
        self.pairs = market.load_pairs(self.client)
        self.triangles = scanner.build_triangles(
            self.pairs, self.hub, self.cfg.get("exclude_bases"))
        self._pairs_ts = now
        self.executor = Executor(self.client, self.cfg, self.pairs, self.fees, log)
        log.info("载入 %d 个现货对，%d 个三角（hub=%s）",
                 len(self.pairs), len(self.triangles), self.hub)

    # ---------------- 找机会 ----------------

    def find_best(self):
        ticks = {t["currency_pair"]: t for t in self.client.tickers()}

        scored = []
        for tri in self.triangles:
            est = scanner.ticker_estimate(tri, ticks, self.fees, self.cfg["start_quote_amount"])
            if est is not None:
                scored.append((est, tri))
        if not scored:
            return None

        scored.sort(key=lambda x: x[0], reverse=True)
        top = scored[: int(self.cfg["max_candidates"])]

        # 候选用到的所有交易对一次并发拉完，避免串行请求把机会等没
        needed = set()
        for _, tri in top:
            needed.update((tri.p_ah.pair, tri.p_ab.pair, tri.p_bh.pair))

        levels = int(self.cfg["max_orderbook_levels"])

        def fetch(pair):
            try:
                return pair, market.parse_book(self.client.order_book(pair, levels))
            except GateAPIError as exc:
                log.debug("取盘口失败 %s", exc)
                return pair, None

        workers = max(1, int(self.cfg.get("io_workers", 16)))
        with ThreadPoolExecutor(max_workers=workers) as pool:
            books_cache = dict(pool.map(fetch, needed))

        plans = []
        for _, tri in top:
            snapshot = {}
            missing = False
            for p in (tri.p_ah.pair, tri.p_ab.pair, tri.p_bh.pair):
                book = books_cache.get(p)
                if book is None:
                    missing = True
                    break
                snapshot[p] = book
            if missing:
                continue
            plan = scanner.evaluate(tri, snapshot, self.cfg["start_quote_amount"], self.fees)
            if plan:
                plans.append(plan)

        if not plans:
            return None
        plans.sort(key=lambda p: p.profit_pct, reverse=True)
        return plans[0]

    # ---------------- 一轮 ----------------

    def cycle(self, mode):
        self.refresh_pairs()
        plan = self.find_best()

        if plan is None:
            log.info("本轮无可用三角")
            return None

        threshold = D(str(self.cfg["min_profit_pct"]))
        log.info("最优 %s", plan)

        if mode == "check":
            return plan

        if plan.profit_pct < threshold:
            log.info("净利 %.4f%% < 门槛 %.4f%%，不下单",
                     plan.profit_pct * 100, threshold * 100)
            return plan

        self.stats["rounds"] += 1
        try:
            result = self.executor.run(plan, dry_run=(mode == "dry-run"))
        except (ExecutionError, GateAPIError) as exc:
            log.error("下单失败: %s", exc)
            return plan

        self.stats["trades"] += 1
        self.stats["pnl"] += result["pnl"]
        if result["ok"]:
            self.stats["wins"] += 1
        log.info("累计：%d 笔，胜 %d，PnL %+.6f %s",
                 self.stats["trades"], self.stats["wins"], self.stats["pnl"], self.hub)
        return plan

    def run(self, mode, once=False):
        while not _stop["flag"]:
            t0 = time.time()
            try:
                self.cycle(mode)
            except RateLimited:
                log.warning("触发限频，退避 3 秒")
                time.sleep(3)
                continue
            except GateAPIError as exc:
                log.error("API 错误: %s", exc)
            except Exception as exc:                      # 单轮异常不结束进程
                log.exception("未预期错误: %s", exc)

            if once:
                break
            cost = time.time() - t0
            sleep = float(self.cfg["scan_interval"]) - cost
            if sleep > 0:
                time.sleep(sleep)


def interactive_menu():
    print("=" * 58)
    print("  Gate.io 现货三角套利机器人")
    print("=" * 58)
    print("  1) 扫描机会（只计算，不下单）")
    print("  2) 模拟运行（全自动，但不真实下单）")
    print("  3) 实盘运行（全自动真实下单）")
    print("  0) 退出")
    print("-" * 58)
    while True:
        choice = input("请选择> ").strip()
        if choice == "1":
            return "check"
        if choice == "2":
            return "dry-run"
        if choice == "3":
            return "live"
        if choice in ("0", "q", "Q", ""):
            return None
        print("输入 0-3")


def main():
    setup_console()
    ap = argparse.ArgumentParser(description="Gate.io 现货三角套利机器人")
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--check", action="store_true", help="只扫描不下单")
    g.add_argument("--dry-run", action="store_true", help="全自动模拟，不真实下单")
    g.add_argument("--live", action="store_true", help="全自动实盘")
    ap.add_argument("--once", action="store_true", help="只跑一轮")
    args = ap.parse_args()

    cfg = configloader.load_config()
    setup_logging(cfg)

    if args.check:
        mode = "check"
    elif args.dry_run:
        mode = "dry-run"
    elif args.live:
        mode = "live"
    elif sys.stdin and sys.stdin.isatty():
        # 双击 exe 启动，给个菜单
        mode = interactive_menu()
        if mode is None:
            return 0
    else:
        mode = "dry-run" if cfg.get("dry_run") else "live"

    if mode == "live" and (not cfg.get("api_key") or not cfg.get("api_secret")):
        log.error("实盘需要 api_key / api_secret，请在 config.py 里填")
        return 2

    signal.signal(signal.SIGINT, _on_signal)
    try:
        signal.signal(signal.SIGTERM, _on_signal)
    except (AttributeError, ValueError):
        pass

    eng = Engine(cfg)
    log.info("模式=%s  hub=%s  每轮预算=%s  门槛=%.4f%%  冷却=%ss  移动止损=%s",
             mode, cfg["hub"], cfg["start_quote_amount"],
             float(cfg["min_profit_pct"]) * 100,
             cfg.get("cooldown_seconds", 0), cfg.get("trailing_stop_pct", 0))

    if mode == "check":
        eng.refresh_pairs(force=True)
        # check 模式把所有三角按 ticker 顶档价粗估一遍，打前 20 个
        ticks = {t["currency_pair"]: t for t in eng.client.tickers()}
        scored = []
        for tri in eng.triangles:
            est = scanner.ticker_estimate(tri, ticks, eng.fees, cfg["start_quote_amount"])
            if est is not None:
                scored.append((est, tri))
        scored.sort(key=lambda x: x[0], reverse=True)
        for est, tri in scored[:20]:
            print(f"  {est * 100:+7.4f}%  {tri.path_text()}")
        print(f"\n共 {len(scored)} 个三角，上面按 ticker 顶档价粗估排序。")
        return 0

    eng.run(mode, once=args.once)
    log.info("退出。统计：%s", eng.stats)
    return 0


if __name__ == "__main__":
    sys.exit(main())
