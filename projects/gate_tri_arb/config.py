# -*- coding: utf-8 -*-
"""
Gate.io(芝麻开门) 现货三角套利机器人 —— 运行配置

注意：本文件里 "限制类" 参数全部默认关闭（0 / False）。
      移动止损、单币冷却、跟单模式、日内亏损熔断、每小时下单次数上限，
      全部取消，代码里也没有对应分支。
"""

CONFIG = {
    # ============ 交易所 / 账号 ============
    "host": "https://api.gateio.ws",          # API v4 根域名
    "api_key": "",                            # 只读+现货交易权限，不要开提现
    "api_secret": "",

    # ============ 套利标的 ============
    "hub": "USDT",                            # 三角的起点/终点计价币
    "exclude_bases": ["USDT", "USDC", "DAI", "TUSD", "FDUSD"],  # 稳定币之间不套

    # ============ 下单 ============
    "start_quote_amount": 100.0,              # 每一轮投入的 hub 数量
    "min_profit_pct": 0.0065,                 # 净收益率门槛（含手续费+滑点+让价）
    "slippage_buffer_pct": 0.0004,            # 限价单额外让价，防 IOC 部分成交
    "max_orderbook_levels": 20,               # 每次拉多少档盘口
    "order_time_in_force": "ioc",             # IOC：吃不到就撤，绝不挂单等
    "trade_account": "spot",

    # ============ 手续费 ============
    "auto_fee": True,                         # 自动从 /spot/fee 拉取账户实际费率
    "default_taker_fee": 0.002,               # 拉不到时用的兜底 taker 费率
    "fee_cache_seconds": 3600,

    # ============ 扫描 ============
    "scan_interval": 0.3,                     # 每轮扫描间隔（秒）
    "max_candidates": 12,                     # 每轮最多用盘口复核多少个三角
    "io_workers": 16,                         # 并发拉盘口的线程数
    "refresh_pairs_seconds": 21600,           # 交易对列表刷新周期（6 小时）
    "max_parallel_trades": 1,                 # 同时持仓的套利轮数

    # ============ 以下为「全部取消」的旧限制，保持 0 / False ============
    "cooldown_seconds": 0,                    # 全局下单冷却：0 = 无
    "cooldown_per_coin_seconds": 0,           # 单币冷却：0 = 无
    "trailing_stop_pct": 0,                   # 移动止损：0 = 无
    "stop_loss_pct": 0,                       # 固定止损：0 = 无
    "take_profit_pct": 0,                     # 止盈：0 = 无（三角本身即时结算，无持仓）
    "max_loss_per_day": 0,                    # 日内亏损熔断：0 = 无
    "max_trades_per_hour": 0,                 # 每小时下单上限：0 = 无
    "follow_mode": False,                     # 跟单模式：False = 关
    "follow_target": "",                      # 跟单地址（关掉后不使用）
    "max_position_usdt": 0,                   # 最大持仓上限：0 = 无

    # ============ 运行 ============
    "dry_run": False,                         # True = 只算单不下单
    "log_file": "tri_arb.log",
    "log_level": "INFO",
}
