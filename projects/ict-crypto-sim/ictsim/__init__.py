"""ict-crypto-sim: an ICT (Inner Circle Trader) crypto trading simulator."""

from __future__ import annotations

__version__ = "1.0.0"

from .backtest import BacktestEngine, Result, Trade  # noqa: E402
from .config import (  # noqa: E402
    DEFAULT_COSTS,
    DEFAULT_ICT,
    DEFAULT_RUN,
    DEFAULT_STRATEGY,
    CostConfig,
    ICTConfig,
    RunConfig,
    StrategyConfig,
)
from .data import fetch_binance, load_csv, save_csv, synthetic_ohlcv  # noqa: E402
from .ict import ICTContext  # noqa: E402
from .metrics import Metrics, compute_metrics  # noqa: E402
from .report import build_html  # noqa: E402
from .strategy import EntryOrder, ICTStrategy  # noqa: E402

__all__ = [
    "__version__",
    "BacktestEngine",
    "Result",
    "Trade",
    "ICTConfig",
    "StrategyConfig",
    "CostConfig",
    "RunConfig",
    "DEFAULT_ICT",
    "DEFAULT_STRATEGY",
    "DEFAULT_COSTS",
    "DEFAULT_RUN",
    "ICTContext",
    "ICTStrategy",
    "EntryOrder",
    "Metrics",
    "compute_metrics",
    "build_html",
    "synthetic_ohlcv",
    "load_csv",
    "save_csv",
    "fetch_binance",
]
