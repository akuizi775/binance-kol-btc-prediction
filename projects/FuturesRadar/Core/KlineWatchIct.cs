using System.Globalization;
using KlineWatch;

namespace FuturesRadar;

/// <summary>KlineWatch ICT 引擎在最新一根 K 线给出的状态。</summary>
public sealed class KwIctSignal
{
    public string Symbol = "";
    public string Interval = "";
    public string State = "无信号";          // 挂单 / 持仓 / 无信号
    public string DirectionText = "—";
    public int Direction;
    public double Entry, Stop, Target, Rr, UnrealizedR;
    public int ExpiresInBars;
    public string Detail = "";
    public string Reason = "";
    public string Tags = "";
    public DateTime BarTime;
    public double LastPrice;
    public bool IsStale;
}

/// <summary>
/// KlineWatch ICT 结构引擎（扫单 → MSS → OTE）的实时封装。
/// 数据=币安现货；沿用 KlineWatch 的 1500 根窗口和默认策略参数。
/// </summary>
public static class KlineWatchIct
{
    /// <summary>KlineWatch 独立版 ICT 的默认篮子。</summary>
    public static readonly string[] Basket = { "BTCUSDT", "ETHUSDT" };

    public static async Task<KwIctSignal?> AnalyzeAsync(BinanceSpot spot, string symbol, string interval, CancellationToken ct)
    {
        // KlineWatch 的 ICT 实时页用的是含当前 K 线的 1500 根窗口
        var bars = await spot.GetKlinesAsync(symbol, interval, 1500, ct);
        if (bars is null || bars.Count < 120) return null;

        var series = new CandleSeries { Symbol = symbol, Interval = interval, Source = "binance:spot" };
        foreach (var k in bars)
        {
            series.Bars.Add(new Bar(k.Time,
                (double)k.Open, (double)k.High, (double)k.Low, (double)k.Close, (double)k.Volume));
        }

        return await Task.Run(() => AnalyzeSeries(series), ct);
    }

    /// <summary>对一段 K 线序列运行同一套 ICT 引擎（也用于本地回放/测试）。</summary>
    public static KwIctSignal? AnalyzeSeries(CandleSeries series)
    {
        if (series is null || series.Count < 120) return null;
        var ctx = new IctContext(series, new IctConfig());
        var strategy = new IctStrategy(ctx, new StrategyConfig());
        var run = new RunConfig
        {
            Symbol = series.Symbol,
            Interval = series.Interval,
            Bars = series.Count,
            InitialEquity = 10000,
            OutDir = "",
        };
        var result = new BacktestEngine(ctx, strategy, new CostConfig(), run).Run();
        return Build(ctx, result);
    }

    private static KwIctSignal Build(IctContext ctx, BacktestResult result)
    {
        int last = ctx.N - 1;
        var sig = new KwIctSignal
        {
            Symbol = ctx.Data.Symbol,
            Interval = ctx.Data.Interval,
            BarTime = ctx.T[last],
            LastPrice = ctx.C[last],
        };

        double barMinutes = ctx.N >= 2
            ? Math.Max(1.0, (ctx.T[last] - ctx.T[last - 1]).TotalMinutes)
            : 15.0;
        double ageMinutes = Math.Max(0, (DateTime.UtcNow - sig.BarTime).TotalMinutes);
        if (ageMinutes > barMinutes * 3)
        {
            sig.IsStale = true;
            sig.Detail = $"⚠ 数据落后：最后一根 {sig.BarTime:MM-dd HH:mm}";
        }

        var live = result.Live;
        if (live?.Pending is { } order)
        {
            sig.State = "挂单";
            sig.Direction = order.Direction;
            sig.DirectionText = order.Direction == 1 ? "多" : "空";
            sig.Entry = order.Limit;
            sig.Stop = order.Stop;
            sig.Target = order.Target;
            sig.Rr = order.RiskUnit > 0
                ? Math.Abs(order.Target - order.Limit) / order.RiskUnit
                : 0;
            sig.ExpiresInBars = Math.Max(0, live.ExpiresInBars);
            sig.Reason = order.Reason ?? "";
            sig.Tags = string.Join(" · ", order.Confluences ?? Array.Empty<string>());
            string side = order.Direction == 1 ? "买入挂单" : "卖出挂单";
            double gap = sig.LastPrice != 0 ? (order.Limit - sig.LastPrice) / sig.LastPrice * 100.0 : 0;
            string baseTxt = $"{side} @{F(order.Limit)}（距现价 {gap:+0.00;-0.00;0.00}%）· " +
                             $"止损 {F(order.Stop)} · 目标 {F(order.Target)} · RR {sig.Rr:0.0} · 剩 {sig.ExpiresInBars} 根";
            sig.Detail = sig.IsStale ? sig.Detail + " · " + baseTxt : baseTxt;
        }
        else if (live is { Direction: not 0 })
        {
            sig.State = "持仓";
            sig.Direction = live.Direction;
            sig.DirectionText = live.Direction == 1 ? "多" : "空";
            sig.Entry = live.Entry;
            sig.Stop = live.Stop;
            sig.Target = live.Target;
            sig.Rr = live.Rr;
            sig.UnrealizedR = live.UnrealizedR;
            string baseTxt = $"持仓中（{sig.DirectionText}）@{F(live.Entry)} · 浮盈 {live.UnrealizedR:+0.00;-0.00;0.00}R · " +
                             $"止损 {F(live.Stop)} · 目标 {F(live.Target)}";
            sig.Detail = sig.IsStale ? sig.Detail + " · " + baseTxt : baseTxt;
        }
        else
        {
            sig.State = "无信号";
            sig.DirectionText = "—";
            string baseTxt = "无信号 · 等 扫单 → MSS → OTE 回撤";
            sig.Detail = sig.IsStale ? sig.Detail + " · " + baseTxt : baseTxt;
        }

        return sig;
    }

    public static string F(double v)
    {
        double a = Math.Abs(v);
        if (a >= 1000) return v.ToString("N2", CultureInfo.InvariantCulture);
        if (a >= 1) return v.ToString("0.####", CultureInfo.InvariantCulture);
        if (a >= 0.01) return v.ToString("0.######", CultureInfo.InvariantCulture);
        return v.ToString("0.########", CultureInfo.InvariantCulture);
    }
}
