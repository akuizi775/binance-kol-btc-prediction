"""Market data: deterministic synthetic generator, CSV loader, Binance public klines.

The synthetic generator is a *fixture*: it produces 24/7 crypto-like price action
with regime changes, session volatility and periodic liquidity raids so that the
ICT engine has something realistic to work with offline.
"""

from __future__ import annotations

import csv
import json
import math
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone

import numpy as np
import pandas as pd

INTERVAL_SEC = {
    "1m": 60,
    "3m": 180,
    "5m": 300,
    "15m": 900,
    "30m": 1800,
    "1h": 3600,
    "2h": 7200,
    "4h": 14400,
    "1d": 86400,
}

PANDAS_FREQ = {
    "1m": "1min",
    "3m": "3min",
    "5m": "5min",
    "15m": "15min",
    "30m": "30min",
    "1h": "1h",
    "2h": "2h",
    "4h": "4h",
    "1d": "1D",
}

# Relative volatility by UTC hour: quiet Asia, busy London / NY.
SESSION_VOL = {
    0: 0.62, 1: 0.55, 2: 0.52, 3: 0.55, 4: 0.60,
    5: 0.70, 6: 0.78, 7: 1.15, 8: 1.25, 9: 1.20,
    10: 0.95, 11: 0.85, 12: 1.25, 13: 1.40, 14: 1.45,
    15: 1.15, 16: 0.95, 17: 0.85, 18: 0.95, 19: 1.00,
    20: 0.90, 21: 0.80, 22: 0.70, 23: 0.65,
}

REGIME_LEN = {0: (50, 120), 1: (45, 95), 2: (40, 85)}  # 0 range, 1 up, 2 down
REGIME_TRANS = {
    0: (0.45, 0.30, 0.25),
    1: (0.42, 0.40, 0.18),
    2: (0.44, 0.18, 0.38),
}
REGIME_DRIFT = {0: 0.0, 1: 0.00028, 2: -0.00028}


def _floor_dt(dt: datetime, step: int) -> datetime:
    epoch = int(dt.timestamp())
    return datetime.fromtimestamp(epoch - epoch % step, tz=timezone.utc)


def synthetic_ohlcv(
    symbol: str = "BTCUSDT",
    interval: str = "15m",
    bars: int = 3000,
    seed: int = 7,
    start: datetime | str | None = None,
    base_price: float = 42000.0,
) -> pd.DataFrame:
    """Generate a deterministic OHLCV frame with regime + session behaviour.

    Besides regime trends and session volatility the feed embeds "Power of 3"
    episodes: a liquidity raid (manipulation) followed by a displacement leg,
    a retracement into the OTE band and an expansion leg.  Roughly a third of
    the raids fail (price keeps going with the raid), which keeps the fixture
    honest instead of handing the strategy free wins.
    """
    if interval not in INTERVAL_SEC:
        raise ValueError(f"unsupported interval {interval!r}")
    step = INTERVAL_SEC[interval]
    bars = int(bars)
    rng = np.random.default_rng(seed)

    if start is None:
        # anchor to the start of the current UTC day: same seed -> same bars
        today = datetime.now(timezone.utc).replace(hour=0, minute=0, second=0, microsecond=0)
        start_dt = today - timedelta(seconds=step * bars)
    elif isinstance(start, str):
        start_dt = datetime.fromisoformat(start)
        if start_dt.tzinfo is None:
            start_dt = start_dt.replace(tzinfo=timezone.utc)
    else:
        start_dt = start

    index = pd.date_range(start=start_dt, periods=bars, freq=PANDAS_FREQ[interval], tz="UTC")
    hours = index.hour.to_numpy()
    sess = np.array([SESSION_VOL.get(int(h), 1.0) for h in hours], dtype=float)

    scale = math.sqrt(step / 900.0)  # 15m is the reference bar
    bar_scale = max(1, int(round(900.0 / step)))
    base_sigma = 0.0016 * scale
    base_drift = 0.00022 * scale

    # --- regime chain -------------------------------------------------------
    regime = np.empty(bars, dtype=np.int8)
    i = 0
    cur = 0
    while i < bars:
        lo, hi = REGIME_LEN[cur]
        length = max(6, int(rng.integers(lo, hi) * bar_scale))
        regime[i : i + length] = cur
        i += length
        cur = int(rng.choice([0, 1, 2], p=REGIME_TRANS[cur]))
    drift = np.array([REGIME_DRIFT[int(r)] for r in regime]) * (base_drift / 0.00028)

    # --- volatility clustering (AR(1) on log-vol) --------------------------
    sigma = np.empty(bars)
    lv = 0.0
    for k in range(bars):
        lv = 0.93 * lv + 0.07 * rng.normal(0.0, 0.55)
        sigma[k] = base_sigma * math.exp(lv)

    rets = drift + rng.normal(0.0, 1.0, bars) * sigma * sess
    rets -= 0.5 * (sigma * sess) ** 2

    # --- schedule liquidity raids ------------------------------------------
    raids: list[tuple[int, int]] = []
    k = int(rng.integers(30, 70))
    while k < bars - 60:
        if int(hours[k]) in (1, 2, 3, 7, 8, 9, 12, 13, 14, 18, 19):
            raids.append((k, 1 if rng.random() < 0.5 else -1))
        k += int(rng.integers(34, 78))

    raid_volume = np.ones(bars)
    for (k, d) in raids:
        # the raid candle itself: wick through the extreme, close back inside
        rets[k] = -d * rng.uniform(0.0008, 0.0020)
        raid_volume[k] = 1.6 + 1.4 * rng.random()
        if rng.random() < 0.62:
            # manipulation -> distribution (reversal leg)
            impulse = rng.uniform(0.012, 0.030) * (1.0 + 0.5 * (sess[k] - 1.0))
            for j in range(1, 4):
                rets[k + j] = -d * impulse / 3.0 + rng.normal(0, sigma[k + j] * 0.35)
                raid_volume[k + j] = 1.4 + 1.8 * rng.random()
            retrace = impulse * rng.uniform(0.55, 0.85)
            for j in range(4, 12):
                rets[k + j] = d * retrace / 8.0 + rng.normal(0, sigma[k + j] * 0.75)
            cont = impulse * rng.uniform(0.9, 2.1)
            for j in range(12, 28):
                if k + j >= bars:
                    break
                rets[k + j] = -d * cont / 16.0 + rng.normal(0, sigma[k + j] * 0.85)
        else:
            # failed raid: price keeps going with the manipulation
            for j in range(1, 9):
                if k + j >= bars:
                    break
                rets[k + j] += d * rng.uniform(0.0004, 0.0011)

    # --- build candles from the return path --------------------------------
    o = np.empty(bars)
    h = np.empty(bars)
    l = np.empty(bars)
    c = np.empty(bars)
    price = float(base_price)
    for k in range(bars):
        o[k] = price
        c[k] = price * math.exp(rets[k])
        s = sigma[k] * sess[k]
        span = abs(rets[k]) + s * (0.30 + 1.10 * rng.random())
        hi = max(o[k], c[k]) * (1.0 + span * 0.55 * rng.random())
        lo = min(o[k], c[k]) * (1.0 - span * 0.55 * rng.random())
        h[k] = hi
        l[k] = lo
        price = c[k]

    # --- force the raid wick beyond the recent extreme ---------------------
    for (k, d) in raids:
        lo_i = max(0, k - 24)
        if d == 1:
            level = float(h[lo_i:k].max()) if k > lo_i else h[k]
            h[k] = max(h[k], level * (1.0 + 0.0006 + 0.0014 * rng.random()))
        else:
            level = float(l[lo_i:k].min()) if k > lo_i else l[k]
            l[k] = min(l[k], level * (1.0 - 0.0006 - 0.0014 * rng.random()))
        h[k] = max(h[k], o[k], c[k])
        l[k] = min(l[k], o[k], c[k])

    # --- volume --------------------------------------------------------------
    vol = (
        120.0
        * sess
        * (1.0 + 3.5 * np.abs(rets) / np.maximum(sigma * sess, 1e-9))
        * np.exp(rng.normal(0.0, 0.25, bars))
        * raid_volume
    )

    df = pd.DataFrame(
        {"open": o, "high": h, "low": l, "close": c, "volume": vol},
        index=index,
    )
    df.index.name = "time"
    df.attrs["symbol"] = symbol
    df.attrs["interval"] = interval
    df.attrs["source"] = f"synthetic(seed={seed})"
    return _clean(df)


def _clean(df: pd.DataFrame) -> pd.DataFrame:
    df = df.sort_index()
    df = df[~df.index.duplicated(keep="last")]
    df = df.dropna(subset=["open", "high", "low", "close"])
    df["high"] = df[["open", "high", "low", "close"]].max(axis=1)
    df["low"] = df[["open", "high", "low", "close"]].min(axis=1)
    return df


def load_csv(path: str) -> pd.DataFrame:
    """Load a generic OHLCV csv (flexible column names / timestamp units)."""
    raw = pd.read_csv(path)
    if raw.empty:
        raise ValueError(f"{path} is empty")
    lower = {str(c).strip().lower(): c for c in raw.columns}

    def pick(*candidates: str) -> str:
        for name in candidates:
            if name in lower:
                return lower[name]
        raise KeyError(f"none of {candidates} found in {list(raw.columns)}")

    tcol = pick("time", "timestamp", "datetime", "date", "open_time", "ts", "open time")
    ocol = pick("open", "o")
    hcol = pick("high", "h")
    lcol = pick("low", "l")
    ccol = pick("close", "c")
    vcol = next((lower[k] for k in ("volume", "vol", "v", "base_volume") if k in lower), None)

    ts = raw[tcol]
    if pd.api.types.is_numeric_dtype(ts):
        biggest = float(pd.to_numeric(ts, errors="coerce").abs().max())
        unit = "ms" if biggest > 1e11 else ("us" if biggest > 1e14 else "s")
        idx = pd.to_datetime(ts, unit=unit, utc=True)
    else:
        idx = pd.to_datetime(ts, utc=True, format="mixed")

    df = pd.DataFrame(
        {
            "open": pd.to_numeric(raw[ocol], errors="coerce").to_numpy(float),
            "high": pd.to_numeric(raw[hcol], errors="coerce").to_numpy(float),
            "low": pd.to_numeric(raw[lcol], errors="coerce").to_numpy(float),
            "close": pd.to_numeric(raw[ccol], errors="coerce").to_numpy(float),
            "volume": (
                pd.to_numeric(raw[vcol], errors="coerce").to_numpy(float)
                if vcol is not None
                else np.zeros(len(raw))
            ),
        },
        index=pd.DatetimeIndex(idx, name="time"),
    )
    df.attrs["source"] = f"csv:{path}"
    df.attrs["symbol"] = "CSV"
    df.attrs["interval"] = _infer_interval(df.index)
    return _clean(df)


def _infer_interval(index: pd.DatetimeIndex) -> str:
    if len(index) < 3:
        return "unknown"
    delta = int(pd.Series(index).diff().dt.total_seconds().mode().iloc[0])
    for name, sec in INTERVAL_SEC.items():
        if delta == sec:
            return name
    return f"{delta}s"


def _infer_interval_from_ms(ms: int) -> str:
    for name, sec in INTERVAL_SEC.items():
        if ms == sec * 1000:
            return name
    return "15m"


def fetch_binance(
    symbol: str = "BTCUSDT",
    interval: str = "15m",
    bars: int = 1000,
    base_url: str = "https://api.binance.com",
    timeout: float = 15.0,
) -> pd.DataFrame | None:
    """Fetch public klines. Returns None when the endpoint is unreachable."""
    if interval not in INTERVAL_SEC:
        raise ValueError(f"unsupported interval {interval!r}")
    rows: list[list] = []
    end_time: int | None = None
    try:
        while len(rows) < bars:
            want = min(1000, bars - len(rows))
            params = {"symbol": symbol.upper(), "interval": interval, "limit": want}
            if end_time is not None:
                params["endTime"] = end_time
            url = f"{base_url}/api/v3/klines?" + urllib.parse.urlencode(params)
            req = urllib.request.Request(url, headers={"User-Agent": "ict-crypto-sim/1.0"})
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                chunk = json.loads(resp.read().decode("utf-8"))
            if not chunk:
                break
            rows = chunk + rows
            if len(chunk) < want:
                break
            end_time = int(chunk[0][0]) - 1
    except Exception as exc:  # noqa: BLE001 - offline is an expected outcome
        print(f"[data] binance fetch failed ({exc.__class__.__name__}: {exc})")
        return None

    if not rows:
        return None
    arr = np.array(rows, dtype=object)
    idx = pd.to_datetime(arr[:, 0].astype("int64"), unit="ms", utc=True)
    df = pd.DataFrame(
        {
            "open": arr[:, 1].astype(float),
            "high": arr[:, 2].astype(float),
            "low": arr[:, 3].astype(float),
            "close": arr[:, 4].astype(float),
            "volume": arr[:, 5].astype(float),
        },
        index=pd.DatetimeIndex(idx, name="time"),
    )
    df = df.tail(bars)
    df.attrs["symbol"] = symbol.upper()
    df.attrs["interval"] = interval
    df.attrs["source"] = f"binance:{base_url}"
    return _clean(df)


def save_csv(df: pd.DataFrame, path: str) -> None:
    out = df.copy()
    out.index = out.index.strftime("%Y-%m-%dT%H:%M:%SZ")
    out.to_csv(path, index_label="time", quoting=csv.QUOTE_MINIMAL, float_format="%.8f")
