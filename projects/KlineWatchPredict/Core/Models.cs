using System;
using System.Collections.Generic;

namespace KlineWatch;

/// <summary>One OHLCV bar. Time is UTC.</summary>
public sealed class Bar
{
    public DateTime Time;
    public double Open, High, Low, Close, Volume;

    public Bar(DateTime time, double o, double h, double l, double c, double v)
    {
        Time = time; Open = o; High = h; Low = l; Close = c; Volume = v;
    }
}

/// <summary>An OHLCV series with helpers used across the engine.</summary>
public sealed class CandleSeries
{
    public string Symbol = "BTCUSDT";
    public string Interval = "15m";
    public string Source = "";
    public List<Bar> Bars = new();

    public int Count => Bars.Count;
    public DateTime this[int i] => Bars[i].Time;

    public double[] Open => _o ??= Bars.ConvertAll(b => b.Open).ToArray();
    public double[] High => _h ??= Bars.ConvertAll(b => b.High).ToArray();
    public double[] Low => _l ??= Bars.ConvertAll(b => b.Low).ToArray();
    public double[] Close => _c ??= Bars.ConvertAll(b => b.Close).ToArray();
    public double[] Volume => _v ??= Bars.ConvertAll(b => b.Volume).ToArray();

    private double[]? _o, _h, _l, _c, _v;

    public void Invalidate()
    {
        _o = _h = _l = _c = _v = null;
    }
}

/// <summary>Fractal pivot.</summary>
public sealed class Swing
{
    public int Idx;
    public double Price;
    public string Kind;       // "H" | "L"
    public int ConfirmIdx;

    public Swing(int idx, double price, string kind, int confirmIdx)
    {
        Idx = idx; Price = price; Kind = kind; ConfirmIdx = confirmIdx;
    }
}

/// <summary>Three-candle imbalance with fill tracking.</summary>
public sealed class Fvg
{
    public int Idx;
    public int StartIdx;
    public string Kind;       // bull | bear
    public double Top;
    public double Bottom;
    public int FilledIdx = -1;
    public double FillFrac;
    public int FirstTouchIdx = -1;

    public double Mid => 0.5 * (Top + Bottom);
    public double Height => Top - Bottom;

    public Fvg(int idx, int startIdx, string kind, double top, double bottom)
    {
        Idx = idx; StartIdx = startIdx; Kind = kind; Top = top; Bottom = bottom;
    }
}

/// <summary>Last opposing candle before a displacement.</summary>
public sealed class OrderBlock
{
    public int Idx;
    public string Kind;       // bull | bear
    public double Top;
    public double Bottom;
    public int CreatedIdx;
    public int MitigatedIdx = -1;

    public double Mid => 0.5 * (Top + Bottom);

    public OrderBlock(int idx, string kind, double top, double bottom, int createdIdx)
    {
        Idx = idx; Kind = kind; Top = top; Bottom = bottom; CreatedIdx = createdIdx;
    }
}

/// <summary>Resting liquidity level.</summary>
public sealed class Liquidity
{
    public double Price;
    public string Kind;       // high | low
    public string Source;     // eqh | eql | swing_high | swing_low | pdh | pdl | asia_high | asia_low
    public int Idx;
    public int SweptIdx = -1;

    public Liquidity(double price, string kind, string source, int idx)
    {
        Price = price; Kind = kind; Source = source; Idx = idx;
    }
}

/// <summary>BOS / MSS break event.</summary>
public sealed class StructureEvent
{
    public int Idx;
    public string Kind = "";  // BOS | MSS
    public int Direction;     // +1 bullish, -1 bearish
    public double Level;
    public int SwingIdx;
    public double Displacement;
    public OrderBlock? Ob;
    public Fvg? Fvg;
}

/// <summary>A stop raid through a liquidity pool.</summary>
public sealed class Sweep
{
    public int Idx;
    public Liquidity Liq;
    public double Depth;

    public Sweep(int idx, Liquidity liq, double depth)
    {
        Idx = idx; Liq = liq; Depth = depth;
    }
}

/// <summary>A resting limit entry.</summary>
public sealed class EntryOrder
{
    public int CreatedIdx;
    public int Direction;
    public double Limit;
    public double Stop;
    public double Target;
    public int ExpiresIdx;
    public string Reason = "";
    public string[] Confluences = Array.Empty<string>();
    public int SweepIdx;
    public int MssIdx;
    public double LegLow;
    public double LegHigh;
    public double OteLo;
    public double OteHi;
    public string LiquiditySource = "";
    public double RiskUnit;

    // geometry of the raid: extreme of the sweep bar and how deep it went (ATR multiples)
    public double LiqPrice;      // the liquidity level that was raided
    public double SweepPrice;
    public double SweepDepth;
    public double MssDisplacement;

    public double Rr => Math.Abs(Target - Limit) / Math.Max(RiskUnit, 1e-12);
}

/// <summary>A completed round-trip trade.</summary>
public sealed class Trade
{
    public int Tid;
    public int Direction;
    public int EntryIdx;
    public int ExitIdx;
    public string EntryTime = "";
    public string ExitTime = "";
    public double Entry, Exit, Stop, Target;
    public double Size, Notional, Pnl, Fees;
    public double R, MaeR, MfeR;
    public int Bars;
    public string ExitReason = "";
    public string[] Confluences = Array.Empty<string>();
    public string Reason = "";
    public double EquityAfter;

    // ---- ICT logic trace (drives the buy/sell chart) --------------------
    public int OrderIdx = -1;        // bar where the limit order was armed
    public int SweepIdx = -1;        // bar that raided the liquidity pool
    public int MssIdx = -1;          // bar of the displacement / structure break
    public double LegLow, LegHigh;   // displacement leg used for the OTE math
    public double OteLo, OteHi;      // OTE retracement band
    public double SweepPrice;        // extreme of the raid bar
    public double SweepDepth;        // raid depth in ATR multiples
    public double MssDisplacement;   // break candle body in ATR multiples
    public string LiquiditySource = "";
    public double Tp1Price;          // first partial (0 = disabled)
    public double RiskUnit;
    public double LiqPrice;          // the liquidity level that was raided
    public double HoldMinutes;       // entry → exit, in minutes
}

/// <summary>Human labels for the machine exit-reason codes stored on a trade.</summary>
public static class ExitReasons
{
    /// <summary>stop / target / time / tp1 → 中文.</summary>
    public static string Cn(string code) => code switch
    {
        "stop" => "止损",
        "target" => "止盈",
        "time" => "时间止损",
        "tp1" => "部分止盈",
        _ => code,
    };

    /// <summary>中文标签，时间止损额外带持仓时长，例如「时间止损·16小时」。</summary>
    public static string Describe(Trade t)
    {
        string label = Cn(t.ExitReason);
        if (t.ExitReason == "time" && t.HoldMinutes > 0)
            return $"{label}·{Duration(t.HoldMinutes)}";
        return label;
    }

    public static string Duration(double minutes) =>
        minutes >= 120 ? $"{minutes / 60:0.#}小时" : $"{minutes:0}分钟";
}

/// <summary>Where the engine stood at the last bar of a run (feeds the live monitor).</summary>
public sealed class LiveState
{
    public int Bar;
    public int Direction;                 // +1 long, -1 short, 0 flat
    public int EntryIdx = -1;
    public double Entry, Stop, Target;
    public double Rr;
    public double UnrealizedR;
    public EntryOrder? Pending;           // still-live limit order, null when none
    public int ExpiresInBars;
}

/// <summary>Backtest output.</summary>
public sealed class BacktestResult
{
    public List<Trade> Trades = new();
    public double[] Equity = Array.Empty<double>();
    public DateTime[] Times = Array.Empty<DateTime>();
    public double InitialEquity;
    public Dictionary<string, int> Rejected = new();
    public int OrdersCreated;
    public int OrdersExpired;
    public LiveState? Live;
}
