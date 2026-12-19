"""Small technical indicator helpers (numpy only, no talib)."""

from __future__ import annotations

import numpy as np


def true_range(high: np.ndarray, low: np.ndarray, close: np.ndarray) -> np.ndarray:
    prev_close = np.concatenate(([close[0]], close[:-1]))
    tr = np.maximum(
        high - low,
        np.maximum(np.abs(high - prev_close), np.abs(low - prev_close)),
    )
    tr[0] = high[0] - low[0]
    return tr


def atr(high: np.ndarray, low: np.ndarray, close: np.ndarray, period: int = 14) -> np.ndarray:
    """Wilder ATR. Leading values are NaN."""
    tr = true_range(high, low, close)
    n = len(tr)
    out = np.full(n, np.nan)
    if n < period:
        return out
    out[period - 1] = tr[:period].mean()
    k = 1.0 / period
    for i in range(period, n):
        out[i] = out[i - 1] + k * (tr[i] - out[i - 1])
    return out


def fill_forward(values: np.ndarray) -> np.ndarray:
    """Forward (then backward) fill NaNs - keeps ATR usable during warmup."""
    out = values.copy()
    last = np.nan
    for i in range(len(out)):
        if np.isnan(out[i]):
            out[i] = last
        else:
            last = out[i]
    if np.isnan(out[0]):
        first_valid = None
        for i in range(len(out)):
            if not np.isnan(out[i]):
                first_valid = out[i]
                break
        if first_valid is None:
            out[:] = 1.0
        else:
            out[: np.argmax(~np.isnan(values))] = first_valid
    return out


def ema(values: np.ndarray, period: int) -> np.ndarray:
    alpha = 2.0 / (period + 1.0)
    out = np.empty(len(values))
    out[0] = values[0]
    for i in range(1, len(values)):
        out[i] = alpha * values[i] + (1 - alpha) * out[i - 1]
    return out


def rsi(close: np.ndarray, period: int = 14) -> np.ndarray:
    delta = np.diff(close, prepend=close[0])
    gain = np.clip(delta, 0, None)
    loss = np.clip(-delta, 0, None)
    avg_gain = ema(gain, period)
    avg_loss = ema(loss, period)
    rs = avg_gain / np.where(avg_loss == 0, 1e-12, avg_loss)
    return 100.0 - (100.0 / (1.0 + rs))


def rolling_max(values: np.ndarray, window: int) -> np.ndarray:
    out = np.full(len(values), np.nan)
    for i in range(len(values)):
        out[i] = values[max(0, i - window + 1) : i + 1].max()
    return out


def rolling_min(values: np.ndarray, window: int) -> np.ndarray:
    out = np.full(len(values), np.nan)
    for i in range(len(values)):
        out[i] = values[max(0, i - window + 1) : i + 1].min()
    return out
