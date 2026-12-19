"""Configuration objects for the ICT crypto simulator."""

from __future__ import annotations

from dataclasses import asdict, dataclass, field

# ---------------------------------------------------------------------------
# Sessions (UTC hours, [start, end)).  ICT killzones converted to UTC:
#   Asia  01:00-05:00   London 07:00-10:00   NY AM 12:00-15:00   NY PM 18:00-21:00
# ---------------------------------------------------------------------------
SESSIONS: dict[str, tuple[int, int]] = {
    "asia": (1, 5),
    "london": (7, 10),
    "ny_am": (12, 15),
    "ny_pm": (18, 21),
}

SESSION_LABELS = {
    "asia": "亚洲盘",
    "london": "伦敦盘",
    "ny_am": "纽约早盘",
    "ny_pm": "纽约午后",
}


@dataclass
class ICTConfig:
    """Tunables for the ICT structure engine."""

    swing_strength: int = 3          # fractal pivot strength (bars each side)
    warmup: int = 60                 # bars before structure events may fire
    eq_tolerance_atr: float = 0.12   # equal highs/lows tolerance in ATR
    eq_max_gap: int = 90             # max bars between two equal swing points
    fvg_min_atr: float = 0.06        # minimum imbalance size in ATR
    fvg_max_scan: int = 240          # how far ahead to look for gap fill
    ob_lookback: int = 12            # bars back to search for the order block
    ob_use_body: bool = False        # use candle body instead of full range
    displacement_atr: float = 0.9    # body/ATR required to accept a displacement
    target_buffer_atr: float = 0.15  # stay this far in front of a liquidity target


@dataclass
class StrategyConfig:
    """ICT OTE + liquidity-sweep + market-structure-shift model."""

    sessions: tuple[str, ...] = ("london", "ny_am", "ny_pm")
    killzone_role: str = "mss"       # "mss" | "sweep" | "either"
    allow_long: bool = True
    allow_short: bool = True

    # OTE entry band, expressed as retracement of the displacement leg
    ote_low: float = 0.62
    ote_high: float = 0.79

    arm_window: int = 16             # bars allowed between sweep and MSS
    entry_valid_bars: int = 20       # lifetime of the resting limit order
    min_sweep_atr: float = 0.0       # ignore micro wicks
    min_liq_age: int = 0             # liquidity must have rested this long
    range_lookback: int = 24         # "external" liquidity = extreme of N bars
    require_range_extreme: bool = False
    min_leg_atr: float = 1.4         # leg must be at least this many ATR
    stop_buffer_atr: float = 1.3     # stop placed beyond the sweep extreme
    min_risk_atr: float = 0.25       # reject absurdly tight stops
    min_rr: float = 2.0
    max_rr: float = 8.0
    rr_fallback: float = 2.5         # target when no opposing liquidity exists

    require_pd_array: bool = True    # require an FVG or OB inside the OTE band
    pd_lookback: int = 40            # arrays may be this old relative to the sweep

    htf_bias: bool = True            # only trade with the higher-timeframe bias
    htf_timeframe: str = "4h"
    htf_ema: int = 20

    tp1_r: float = 2.0               # first partial take-profit in R
    tp1_frac: float = 0.5            # fraction closed at TP1
    be_at_r: float = 2.0             # move stop to break-even at this R
    time_stop_bars: int = 64         # close the trade after N bars

    cooldown_bars: int = 3
    max_trades_per_day: int = 4

    risk_pct: float = 0.01           # equity risked per trade
    leverage_cap: float = 3.0        # max notional / equity


@dataclass
class CostConfig:
    fee_bps: float = 4.0             # taker fee, basis points, per side
    slippage_bps: float = 1.5        # adverse slippage per side


@dataclass
class RunConfig:
    symbol: str = "BTCUSDT"
    interval: str = "15m"
    bars: int = 17280                # ~180 days of 15m candles
    seed: int = 6
    start_price: float = 42000.0
    initial_equity: float = 10_000.0
    outdir: str = "out"
    title: str = ""

    def to_dict(self) -> dict:
        return asdict(self)


DEFAULT_ICT = ICTConfig()
DEFAULT_STRATEGY = StrategyConfig()
DEFAULT_COSTS = CostConfig()
DEFAULT_RUN = RunConfig()
