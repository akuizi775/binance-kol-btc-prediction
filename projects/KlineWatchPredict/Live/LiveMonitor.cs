using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace KlineWatch;

/// <summary>What the ICT engine would do <b>right now</b>: wait, work a limit order, or hold.</summary>
public sealed class LiveSignal
{
    public string Symbol = "";
    public string Interval = "";
    public DateTime BarTime;
    public double LastPrice;

    public string Kind = "none";          // none | pending | open
    public int Direction;
    public double Entry, Stop, Target, Rr;
    public double UnrealizedR;
    public double GapPercent;             // (挂单价 - 现价) / 现价
    public int ExpiresInBars;
    public DateTime? ExpiresAt;           // 限价单最后有效的一根 K 线时间
    public double BarMinutes = 15;        // 一根 K 线多少分钟
    public double AgeMinutes;             // 最后一根离现在多久
    public bool IsStale;                  // 落后超过 3 根 → 不是实时数据
    public string DataNote = "";          // 非实时时的提示文案
    public string Reason = "";
    public string[] Tags = Array.Empty<string>();

    public bool HasAction => Kind != "none";

    /// <summary>Alert de-duplication: same setup does not beep twice.</summary>
    public string Key => $"{Symbol}|{Kind}|{Direction}|{Entry:F2}|{Stop:F2}";

    public string Text = "";

    /// <summary>买入挂单 / 卖出挂单 / 持仓中 多单 / 持仓中 空单 / 无信号。</summary>
    public string ActionText = "无信号";

    public string SideText => Direction == 1 ? "多单" : Direction == 0 ? "空仓" : "空单";

    /// <summary>按「资金 × 风险% ÷ 每单位风险」反推建议仓位（和回测里的口径一致）。</summary>
    public (double Size, double Notional) SuggestSize(double equity, double riskPct)
    {
        double riskUnit = Math.Abs(Entry - Stop);
        if (riskUnit <= 0 || equity <= 0) return (0, 0);
        double size = equity * riskPct / riskUnit;
        return (size, size * Entry);
    }

    /// <summary>标的里的基础币：BTCUSDT → BTC；CSV 文件名这种看不出币种的返回空串。</summary>
    public string BaseAsset
    {
        get
        {
            foreach (var quote in new[] { "USDT", "USDC", "BUSD", "FDUSD", "USD" })
                if (Symbol.EndsWith(quote, StringComparison.OrdinalIgnoreCase) && Symbol.Length > quote.Length)
                    return Symbol[..^quote.Length];
            return "";
        }
    }

    /// <summary>仓位数量的显示：有币种就带单位，否则只给数字。</summary>
    public string SizeText(double size) => BaseAsset.Length > 0 ? $"{size:0.####} {BaseAsset}" : $"{size:0.####}";

    /// <summary>一行摘要，日志/气泡/状态栏共用。</summary>
    public string Summary => Kind switch
    {
        "pending" => $"{ActionText} @{ChartRenderer.FmtPrice(Entry)}（距现价 {GapPercent:+0.00;-0.00;0.00}%）" +
                     $" · 止损 {ChartRenderer.FmtPrice(Stop)}" +
                     $" · 目标 {ChartRenderer.FmtPrice(Target)}" +
                     $" · RR {Rr:0.0} · 剩 {ExpiresInBars} 根",
        "open" => $"{ActionText} @{ChartRenderer.FmtPrice(Entry)}" +
                  $" · 浮盈 {UnrealizedR:+0.00;-0.00;0.00}R" +
                  $" · 止损 {ChartRenderer.FmtPrice(Stop)}" +
                  $" · 目标 {ChartRenderer.FmtPrice(Target)}",
        _ => "无信号 · 等扫单 → MSS → OTE 回撤",
    };
}

/// <summary>Pulls the latest bars and turns the engine's last-bar state into a signal.</summary>
public sealed class LiveMonitor
{
    private readonly Func<Task<CandleSeries?>> _provider;

    /// <summary>Bars handed to the engine each poll (enough warmup, cheap to recompute).</summary>
    public int Window = 1500;

    public LiveMonitor(Func<Task<CandleSeries?>> provider) => _provider = provider;

    /// <summary>一次扫描的完整产物：信号 + 这次滚动回测的上下文/结果，界面可以直接拿去画图。</summary>
    public sealed class Scan
    {
        public LiveSignal Signal = null!;
        public IctContext Ctx = null!;
        public BacktestResult Result = null!;
        public Metrics Metrics = null!;
    }

    public async Task<LiveSignal?> RefreshAsync(StrategyConfig strat)
    {
        var scan = await ScanAsync(strat);
        return scan?.Signal;
    }

    public async Task<Scan?> ScanAsync(StrategyConfig strat)
    {
        var series = await _provider();
        if (series is null || series.Count < 120) return null;

        if (series.Count > Window)
            series.Bars = series.Bars.Skip(series.Count - Window).ToList();

        var run = new RunConfig
        {
            Symbol = series.Symbol,
            Interval = series.Interval,
            Bars = series.Count,
            OutDir = "out",
        };

        var (ctx, result, metrics) = await Task.Run(() => Pipeline.Run(series, run, null, strat));
        return new Scan
        {
            Signal = ToSignal(ctx, result),
            Ctx = ctx,
            Result = result,
            Metrics = metrics,
        };
    }

    /// <summary>Format the engine state at the last bar.</summary>
    public static LiveSignal ToSignal(IctContext ctx, BacktestResult result)
    {
        int last = ctx.N - 1;
        var sig = new LiveSignal
        {
            Symbol = ctx.Data.Symbol,
            Interval = ctx.Data.Interval,
            BarTime = ctx.T[last],
            LastPrice = ctx.C[last],
        };

        // 数据新鲜度：最后一根比自己周期落后 3 根以上，就一定不是实时行情（CSV 回放 / 网络卡住）
        double barMinutes = ctx.N >= 2 ? Math.Max(1.0, (ctx.T[last] - ctx.T[last - 1]).TotalMinutes) : 15.0;
        sig.BarMinutes = barMinutes;
        sig.AgeMinutes = Math.Max(0, (DateTime.UtcNow - sig.BarTime).TotalMinutes);
        sig.IsStale = sig.AgeMinutes > barMinutes * 3;
        if (sig.IsStale)
        {
            string age = sig.AgeMinutes >= 1440
                ? $"{sig.AgeMinutes / 1440:0.#} 天"
                : sig.AgeMinutes >= 60
                    ? $"{sig.AgeMinutes / 60:0.#} 小时"
                    : $"{sig.AgeMinutes:0} 分钟";
            sig.DataNote = $"⚠ 最后一根 {sig.BarTime:MM-dd HH:mm}，落后 {age} —— 不是实时数据";
        }

        var live = result.Live;
        if (live?.Pending is { } order)
        {
            sig.Kind = "pending";
            sig.Direction = order.Direction;
            sig.Entry = order.Limit;
            sig.Stop = order.Stop;
            sig.Target = order.Target;
            sig.Rr = order.RiskUnit > 0 ? Math.Abs(order.Target - order.Limit) / order.RiskUnit : 0;
            sig.ExpiresInBars = Math.Max(0, live.ExpiresInBars);
            sig.Reason = order.Reason;
            sig.Tags = order.Confluences;

            double gap = sig.LastPrice != 0 ? (order.Limit - sig.LastPrice) / sig.LastPrice * 100.0 : 0;
            sig.GapPercent = gap;
            sig.ActionText = order.Direction == 1 ? "买入挂单" : "卖出挂单";

            double barMin = sig.BarMinutes;
            sig.ExpiresAt = ctx.T[last].AddMinutes(barMin * sig.ExpiresInBars);

            string side = order.Direction == 1 ? "买入" : "卖出";
            sig.Text = $"{side}挂单 @{ChartRenderer.FmtPrice(order.Limit)}（距现价 {gap:+0.00;-0.00;0.00}%）" +
                       $" · 止损 {ChartRenderer.FmtPrice(order.Stop)}" +
                       $" · 目标 {ChartRenderer.FmtPrice(order.Target)}" +
                       $" · RR {sig.Rr:0.0} · 剩 {sig.ExpiresInBars} 根";
        }
        else if (live is { Direction: not 0 })
        {
            sig.Kind = "open";
            sig.Direction = live.Direction;
            sig.Entry = live.Entry;
            sig.Stop = live.Stop;
            sig.Target = live.Target;
            sig.Rr = live.Rr;
            sig.UnrealizedR = live.UnrealizedR;
            sig.ActionText = live.Direction == 1 ? "持仓中 多单" : "持仓中 空单";
            sig.Text = $"{sig.ActionText} @{ChartRenderer.FmtPrice(live.Entry)}" +
                       $" · 浮盈 {live.UnrealizedR:+0.00;-0.00;0.00}R" +
                       $" · 止损 {ChartRenderer.FmtPrice(live.Stop)}" +
                       $" · 目标 {ChartRenderer.FmtPrice(live.Target)}";
        }
        else
        {
            sig.Kind = "none";
            sig.ActionText = "无信号";
            sig.Text = "无信号 · 等扫单 → MSS → OTE 回撤";
        }

        return sig;
    }
}
