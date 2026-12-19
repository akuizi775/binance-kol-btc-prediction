using System;
using System.Collections.Generic;

namespace KlineWatch;

/// <summary>
/// UTC killzones, [start, end) in hours.
/// Asia 01-05 · London 07-10 · NY AM 12-15 · NY PM 18-21.
/// </summary>
public static class Sessions
{
    public static readonly Dictionary<string, (int Start, int End)> Map = new()
    {
        ["asia"] = (1, 5),
        ["london"] = (7, 10),
        ["ny_am"] = (12, 15),
        ["ny_pm"] = (18, 21),
    };

    public static readonly Dictionary<string, string> Labels = new()
    {
        ["asia"] = "亚洲盘",
        ["london"] = "伦敦盘",
        ["ny_am"] = "纽约早盘",
        ["ny_pm"] = "纽约午后",
    };

    public static string? At(int hour)
    {
        foreach (var kv in Map)
            if (hour >= kv.Value.Start && hour < kv.Value.End)
                return kv.Key;
        return null;
    }
}

/// <summary>Tunables for the ICT structure engine.</summary>
public sealed class IctConfig
{
    public int SwingStrength { get; set; } = 3;
    public int Warmup { get; set; } = 60;
    public double EqToleranceAtr { get; set; } = 0.12;
    public int EqMaxGap { get; set; } = 90;
    public double FvgMinAtr { get; set; } = 0.06;
    public int FvgMaxScan { get; set; } = 240;
    public int ObLookback { get; set; } = 12;
    public bool ObUseBody { get; set; } = false;
    public double DisplacementAtr { get; set; } = 0.9;
    public double TargetBufferAtr { get; set; } = 0.15;
}

/// <summary>ICT OTE + liquidity-sweep + market-structure-shift model.</summary>
public sealed class StrategyConfig
{
    public string[] Sessions { get; set; } = { "london", "ny_am", "ny_pm" };
    public string KillzoneRole { get; set; } = "mss";     // mss | sweep | either
    public bool AllowLong { get; set; } = true;
    public bool AllowShort { get; set; } = true;

    public double OteLow { get; set; } = 0.62;
    public double OteHigh { get; set; } = 0.79;

    public int ArmWindow { get; set; } = 16;
    public int EntryValidBars { get; set; } = 20;
    public double MinSweepAtr { get; set; } = 0.0;
    public int MinLiqAge { get; set; } = 0;
    public int RangeLookback { get; set; } = 24;
    public bool RequireRangeExtreme { get; set; } = false;
    public double MinLegAtr { get; set; } = 1.4;
    public double StopBufferAtr { get; set; } = 1.3;
    public double MinRiskAtr { get; set; } = 0.25;
    public double MinRr { get; set; } = 2.0;
    public double MaxRr { get; set; } = 8.0;
    public double RrFallback { get; set; } = 2.5;

    public bool RequirePdArray { get; set; } = true;
    public int PdLookback { get; set; } = 40;

    public bool HtfBias { get; set; } = true;
    public string HtfTimeframe { get; set; } = "4h";
    public int HtfEma { get; set; } = 20;

    public double Tp1R { get; set; } = 2.0;
    public double Tp1Frac { get; set; } = 0.5;
    public double BeAtR { get; set; } = 2.0;
    public int TimeStopBars { get; set; } = 64;

    public int CooldownBars { get; set; } = 3;
    public int MaxTradesPerDay { get; set; } = 4;

    public double RiskPct { get; set; } = 0.01;
    public double LeverageCap { get; set; } = 3.0;
}

/// <summary>Trading costs.</summary>
public sealed class CostConfig
{
    public double FeeBps { get; set; } = 4.0;
    public double SlippageBps { get; set; } = 1.5;
}

/// <summary>Run-level settings.</summary>
public sealed class RunConfig
{
    public string Symbol { get; set; } = "BTCUSDT";
    public string Interval { get; set; } = "15m";
    public int Bars { get; set; } = 17280;
    public double InitialEquity { get; set; } = 10_000.0;
    public string OutDir { get; set; } = "out";
    public string Title { get; set; } = "";
}
