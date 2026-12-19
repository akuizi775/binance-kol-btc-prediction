using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace PredictionBacktester;

public static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--cli")
        {
            AttachConsole(AttachParentProcess);
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
            return Cli.Run(args.Skip(1).ToArray());
        }

        var logPath = System.IO.Path.Combine(AppContext.BaseDirectory, "startup.log");
        try
        {
            System.IO.File.AppendAllText(logPath, $"{DateTime.Now:O} enter-gui{Environment.NewLine}");
            ApplicationConfiguration.Initialize();
            System.IO.File.AppendAllText(logPath, $"{DateTime.Now:O} after-init{Environment.NewLine}");
            var form = new MainForm();
            System.IO.File.AppendAllText(logPath, $"{DateTime.Now:O} form-created{Environment.NewLine}");
            Application.Run(form);
            System.IO.File.AppendAllText(logPath, $"{DateTime.Now:O} closed{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.AppendAllText(logPath, $"{DateTime.Now:O} CRASH{Environment.NewLine}{ex}{Environment.NewLine}");
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(AppContext.BaseDirectory, "crash.log"),
                    $"{DateTime.Now:O}{Environment.NewLine}{ex}");
            }
            catch { }
            throw;
        }
        return 0;
    }
}

/// <summary>Console mode: run the whole grade and print the leaderboard.</summary>
public static class Cli
{
    public static int Run(string[] args)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            bool hasVal = i + 1 < args.Length && !args[i + 1].StartsWith("--");
            kv[key] = hasVal ? args[++i] : "true";
        }

        string predPath = kv.TryGetValue("predictions", out var pp) && pp != "true"
            ? pp
            : (System.IO.File.Exists(Market.DefaultBinancePath())
                ? Market.DefaultBinancePath()
                : (System.IO.File.Exists(Market.DefaultRealtimePath())
                    ? Market.DefaultRealtimePath()
                    : Market.DefaultPredictionsPath()));
        string candlePath = kv.TryGetValue("candles", out var cp) && cp != "true"
            ? cp : Market.DefaultCandlesPath();
        int minSamples = kv.TryGetValue("min", out var ms) && int.TryParse(ms, out var m) ? m : 5;

        Console.WriteLine($"行情: {candlePath}");
        Console.WriteLine($"预测: {predPath}");

        var bars = Market.LoadCsv(candlePath);
        Console.WriteLine($"  {bars.Count} 根 K 线 · {bars[0].Time:yyyy-MM-dd HH:mm} → {bars[^1].Time:yyyy-MM-dd HH:mm}");

        // 加载 data/candles/ 下的所有其他币行情
        var barsBySymbol = new Dictionary<string, List<Bar>>(StringComparer.OrdinalIgnoreCase);
        if (bars.Count > 0) barsBySymbol["BTCUSDT"] = bars;
        var candlesDir = System.IO.Path.Combine(Market.DataDir(), "candles");
        int extra = 0;
        if (System.IO.Directory.Exists(candlesDir))
        {
            foreach (var f in System.IO.Directory.GetFiles(candlesDir, "*_1h.csv"))
            {
                var sym = System.IO.Path.GetFileName(f).Replace("_1h.csv", "").ToUpperInvariant();
                if (sym.Length == 0 || barsBySymbol.ContainsKey(sym)) continue;
                try
                {
                    var bb = Market.LoadCsv(f);
                    if (bb.Count >= 2) { barsBySymbol[sym] = bb; extra++; }
                }
                catch { }
            }
        }
        Console.WriteLine($"  其他币行情: {extra} 个");

        var preds = Predictions.LoadFromFile(predPath);
        Console.WriteLine($"  {preds.Count} 条预测 · {preds.Select(p => p.Author).Distinct().Count()} 位作者");

        var outcomes = Evaluator.Evaluate(preds, barsBySymbol, out var warnings, "BTCUSDT");
        foreach (var w in warnings) Console.WriteLine($"  ! {w}");

        var stats = Evaluator.Aggregate(outcomes);
        Console.WriteLine();
        Console.WriteLine($"{"作者",-14}{"平台",-8}{"样本",5}{"正确",5}{"准确率",8}{"平均收益",10}{"最近预测",18}");
        Console.WriteLine(new string('─', 76));

        foreach (var s in stats)
        {
            string mark = s.Total >= minSamples && s.HitRate >= 0.5 ? " *" : "";
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-14}{1,-8}{2,5}{3,5}{4,7:0.0}%{5,9:+0.00;-0.00;0.00}%{6,18:MM-dd HH:mm}{7}",
                s.Author, Predictions.PlatformLabel(s.Platform), s.Total, s.Correct,
                s.HitRate * 100, s.AvgReturn, s.LastPublished, mark));
        }

        Console.WriteLine(new string('─', 76));
        Console.WriteLine($"标记 * = 样本 ≥ {minSamples} 且准确率 ≥ 50%");

        var best = stats.Where(s => s.Total >= minSamples).OrderByDescending(s => Evaluator.Score(s)).FirstOrDefault();
        if (best?.Latest is not null)
        {
            Console.WriteLine();
            Console.WriteLine($"最稳作者：{best.Author}（{Predictions.PlatformLabel(best.Platform)}）· 准确率 {best.HitRate:P0}");
            Console.WriteLine($"  最新预测 {best.Latest.PublishedAt:yyyy-MM-dd HH:mm} · {best.Latest.DirectionLabel} " +
                              $"· 目标 {best.Latest.TargetPrice:0.##} · {best.Latest.HorizonHours}h");
            Console.WriteLine($"  「{best.Latest.Text}」");
        }
        return 0;
    }
}
