using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace KlineWatch;

/// <summary>Shared pipeline: series -> structure -> strategy -> engine -> metrics.</summary>
public static class Pipeline
{
    public static (IctContext Ctx, BacktestResult Result, Metrics Metrics) Run(
        CandleSeries series, RunConfig run,
        IctConfig? ictCfg = null, StrategyConfig? stratCfg = null, CostConfig? costs = null,
        Action<string>? log = null)
    {
        log?.Invoke($"构建 ICT 结构 · {series.Count:N0} 根 K 线");
        var ctx = new IctContext(series, ictCfg ?? new IctConfig());

        log?.Invoke($"运行策略 · 扫单/结构/OTE");
        var strategy = new IctStrategy(ctx, stratCfg ?? new StrategyConfig());

        log?.Invoke("逐根撮合回测");
        var engine = new BacktestEngine(ctx, strategy, costs ?? new CostConfig(), run);
        var result = engine.Run();

        var metrics = MetricsCalculator.Compute(result.Equity, result.Trades, ctx.T, run.InitialEquity);
        return (ctx, result, metrics);
    }

    public static Dictionary<string, string> WriteOutputs(IctContext ctx, BacktestResult result,
        Metrics m, RunConfig run, StrategyConfig strat)
    {
        // relative "out" must land next to the executable, not in the CWD
        // (explorer launches the app with a system32 working directory)
        if (!Path.IsPathRooted(run.OutDir))
            run.OutDir = Path.Combine(AppContext.BaseDirectory, run.OutDir);

        Directory.CreateDirectory(run.OutDir);
        var paths = new Dictionary<string, string>();

        string report = Path.Combine(run.OutDir, "report.html");
        ReportBuilder.BuildHtml(ctx, result, m, run, strat, report);
        paths["report"] = report;

        string trades = Path.Combine(run.OutDir, "trades.csv");
        var sb = new StringBuilder();
        sb.AppendLine("tid,direction,entry_time,exit_time,entry,exit,stop,target,size,pnl,fees,r,mae_r,mfe_r,bars,exit_reason,confluences," +
                      "entry_idx,exit_idx,sweep_idx,mss_idx,sweep_price,liq_price,ote_lo,ote_hi,tp1,hold_minutes");
        foreach (var t in result.Trades)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4:F2},{5:F2},{6:F2},{7:F2},{8:F6},{9:F2},{10:F2},{11:F4},{12:F3},{13:F3},{14},{15},\"{16}\"," +
                "{17},{18},{19},{20},{21:F2},{22:F2},{23:F2},{24:F2},{25:F2},{26:0}",
                t.Tid, t.Direction == 1 ? "long" : "short", t.EntryTime, t.ExitTime,
                t.Entry, t.Exit, t.Stop, t.Target, t.Size, t.Pnl, t.Fees, t.R,
                t.MaeR, t.MfeR, t.Bars, t.ExitReason, string.Join(" · ", t.Confluences),
                t.EntryIdx, t.ExitIdx, t.SweepIdx, t.MssIdx, t.SweepPrice, t.LiqPrice, t.OteLo, t.OteHi, t.Tp1Price,
                t.HoldMinutes));
        }
        File.WriteAllText(trades, sb.ToString(), new UTF8Encoding(true));
        paths["trades"] = trades;

        string equity = Path.Combine(run.OutDir, "equity.csv");
        var eb = new StringBuilder();
        eb.AppendLine("time,equity,close");
        for (int i = 0; i < ctx.N; i++)
            eb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-ddTHH:mm:ssZ},{1:F2},{2:F2}",
                ctx.T[i], result.Equity[i], ctx.C[i]));
        File.WriteAllText(equity, eb.ToString(), new UTF8Encoding(true));
        paths["equity"] = equity;

        return paths;
    }
}
