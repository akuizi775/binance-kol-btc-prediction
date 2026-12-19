using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace IctTrader;

/// <summary>Entry point: GUI by default, --cli for the console workflow.</summary>
public static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == "--cli" || args[0] == "/cli"))
        {
            AttachConsole(AttachParentProcess);
            var rest = args.Skip(1).ToArray();
            try
            {
                return CliRunner.Run(rest);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                return 1;
            }
        }

        var logPath = Path.Combine(AppContext.BaseDirectory, "startup.log");
        try
        {
            File.AppendAllText(logPath, $"{DateTime.Now:O} enter-gui{Environment.NewLine}");
            ApplicationConfiguration.Initialize();
            File.AppendAllText(logPath, $"{DateTime.Now:O} after-init{Environment.NewLine}");
            var form = new MainForm();
            File.AppendAllText(logPath, $"{DateTime.Now:O} form-created{Environment.NewLine}");
            Application.Run(form);
            File.AppendAllText(logPath, $"{DateTime.Now:O} closed{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(logPath, $"{DateTime.Now:O} CRASH{Environment.NewLine}{ex}{Environment.NewLine}");
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"),
                    $"time: {DateTime.Now:O}{Environment.NewLine}{ex}");
            }
            catch
            {
                // ignore logging failures
            }
            throw;
        }
        return 0;
    }
}

/// <summary>Console mode: sample / run / fetch / chart / shot.</summary>
public static class CliRunner
{
    public static int Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
        }
        catch
        {
            // console may be detached; output still goes to the attached handle
        }

        string cmd = args.Length > 0 ? args[0] : "sample";
        var kv = ParseArgs(args.Skip(1).ToArray());

        string Str(string k, string d) => kv.TryGetValue(k, out var v) ? v : d;
        int Int(string k, int d) => kv.TryGetValue(k, out var v) && int.TryParse(v, out var n) ? n : d;
        double Dbl(string k, double d) => kv.TryGetValue(k, out var v)
            && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : d;

        var run = new RunConfig
        {
            Symbol = Str("symbol", "BTCUSDT"),
            Interval = Str("interval", "15m"),
            Bars = Int("bars", 17280),
            InitialEquity = Dbl("equity", 10000.0),
            OutDir = Str("outdir", "out"),
        };

        var ict = new IctConfig();
        if (kv.ContainsKey("displacement")) ict.DisplacementAtr = Dbl("displacement", 0.9);
        if (kv.ContainsKey("swing-strength")) ict.SwingStrength = Int("swing-strength", 3);

        var strat = new StrategyConfig();
        if (kv.ContainsKey("risk")) strat.RiskPct = Dbl("risk", 0.01);
        if (kv.TryGetValue("ote", out var ote))
        {
            var parts = ote.Split(',');
            if (parts.Length == 2)
            {
                strat.OteLow = double.Parse(parts[0], CultureInfo.InvariantCulture);
                strat.OteHigh = double.Parse(parts[1], CultureInfo.InvariantCulture);
            }
        }
        if (kv.TryGetValue("sessions", out var sess))
            strat.Sessions = sess.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (kv.ContainsKey("min-rr")) strat.MinRr = Dbl("min-rr", 2.0);
        if (kv.ContainsKey("no-short")) strat.AllowShort = false;

        switch (cmd)
        {
            case "sample":
            {
                var series = DataFeed.LoadBundledSample();
                if (series is null)
                {
                    Console.Error.WriteLine($"[data] 缺少内置样本 {DataFeed.SampleRelativePath}");
                    return 2;
                }

                Console.WriteLine($"[data] 内置真实样本 · {series.Count:N0} 根 · {series.Source}");
                return RunAndReport(series, run, ict, strat);
            }
            case "run":
            {
                var series = ResolveSeries(kv, run);
                if (series is null) return 2;
                return RunAndReport(series, run, ict, strat);
            }
            case "chart":
            {
                var series = ResolveSeries(kv, run);
                if (series is null) return 2;

                var (ctx, result, m) = Pipeline.Run(series, run, ict, strat);
                if (result.Trades.Count == 0)
                {
                    Console.WriteLine("[chart] 本次回测没有成交，无法定位买卖点。");
                    return 3;
                }

                int tid = Int("tid", -1);
                bool all = kv.ContainsKey("all");
                Trade? focus = all
                    ? null
                    : tid > 0
                        ? result.Trades.FirstOrDefault(t => t.Tid == tid)
                          ?? result.Trades.OrderByDescending(t => t.R).First()
                        : result.Trades.OrderByDescending(t => t.R).First();

                var view = new ChartView { Ctx = ctx, Result = result, Focus = focus };
                if (focus is null)
                {
                    view.Start = 0;
                    view.End = ctx.N;
                }
                else
                {
                    var (start, end) = ChartRenderer.WindowFor(ctx, focus);
                    view.Start = start;
                    view.End = end;
                }

                int width = Math.Clamp(Int("width", 1600), 640, 3840);
                int height = Math.Clamp(Int("height", 900), 400, 2400);
                string png = Str("out", Path.Combine("out", "chart.png"));
                if (!Path.IsPathRooted(png)) png = Path.Combine(AppContext.BaseDirectory, png);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png)) ?? ".");

                using (var bmp = new ChartRenderer().RenderToBitmap(view, width, height))
                    bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);

                PrintSummary(ctx, result, m, run);
                Console.WriteLine($" 图表 {png}" + (focus is null ? "（全部 K 线）"
                    : $"（#{focus.Tid} {focus.EntryTime} · {focus.EntryIdx}→{focus.ExitIdx} 根）"));
                return 0;
            }
            case "shot":
            {
                ApplicationConfiguration.Initialize();

                var shotSeries = ResolveSeries(kv, run);
                if (shotSeries is null) return 2;

                var (ctx, result, m) = Pipeline.Run(shotSeries, run, ict, strat);
                if (result.Trades.Count == 0)
                {
                    Console.WriteLine("[shot] 本次回测没有成交，无法生成界面截图。");
                    return 3;
                }

                int width = Math.Clamp(Int("width", 1360), 900, 2560);
                int height = Math.Clamp(Int("height", 960), 600, 1600);

                using var form = new MainForm
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-4000, -4000),
                    Size = new Size(width, height),
                };
                form.Show();
                Application.DoEvents();
                if (kv.TryGetValue("csv", out var shotCsvPath)) form.UseCsvSource(shotCsvPath);
                form.ApplyResult(shotSeries, ctx, result, m, strat);
                form.AppendLog($"数据源 {shotSeries.Source} · {shotSeries.Count:N0} 根 K 线");
                form.AppendLog($"结构: 摆动 {ctx.Swings.Count} · 扫单 {ctx.Sweeps.Count} · BOS {ctx.Events.Count(e => e.Kind == "BOS")} · MSS {ctx.Events.Count(e => e.Kind == "MSS")} · FVG {ctx.Fvgs.Count} · OB {ctx.OrderBlocks.Count}");
                form.AppendLog($"订单: 创建 {result.OrdersCreated} · 过期 {result.OrdersExpired} · 成交 {result.Trades.Count}");
                form.AppendLog("提示: 点击 ▲▼ 或表格行可切换单笔逻辑；滚轮缩放，拖拽平移");
                int focusTid = Int("tid", -1);
                if (focusTid > 0) form.SelectTrade(focusTid);

                if (kv.ContainsKey("live"))
                {
                    // 演示一次盯盘刷新（会触发「回测末根」之外的真实信号逻辑与日志）
                    var refresh = form.LiveRefreshOnceAsync();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (!refresh.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(30))
                    {
                        Application.DoEvents();
                        Thread.Sleep(30);
                    }
                }

                if (kv.TryGetValue("tab", out var tabArg) && int.TryParse(tabArg, out var tabIndex))
                    form.ShowTab(tabIndex);

                form.Update();
                Application.DoEvents();

                string png = Str("out", Path.Combine("out", "gui.png"));
                if (!Path.IsPathRooted(png)) png = Path.Combine(AppContext.BaseDirectory, png);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png)) ?? ".");

                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Close();

                PrintSummary(ctx, result, m, run);
                Console.WriteLine($" 界面截图 {png} ({form.Width}×{form.Height})");
                return 0;
            }
            case "live":
            {
                var symbols = new List<string>();
                if (kv.TryGetValue("symbols", out var listArg) && listArg.Trim().Length > 0)
                    symbols.AddRange(listArg.Split(new[] { ',', '，', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                else
                    symbols.Add(run.Symbol);

                var rows = new List<(string Sym, LiveSignal? Sig, string Err)>();
                foreach (var sym in symbols)
                {
                    run.Symbol = sym.Trim().ToUpperInvariant();
                    run.Bars = Math.Clamp(run.Bars, 120, 1500);
                    var series = ResolveSeries(kv, run, allowSampleFallback: false);
                    if (series is null)
                    {
                        rows.Add((run.Symbol, null, DataFeed.LastFetchError));
                        if (rows.All(r => r.Sig is null) && rows.Count >= 2) break;
                        continue;
                    }

                    var monitor = new LiveMonitor(() => Task.FromResult<CandleSeries?>(series))
                    {
                        Window = Int("window", 1500),
                    };
                    var signal = monitor.RefreshAsync(strat).GetAwaiter().GetResult();
                    if (signal is null) rows.Add((run.Symbol, null, "行情不足（至少 120 根）"));
                    else rows.Add((run.Symbol, signal, ""));
                }

                Console.WriteLine(new string('─', 96));
                Console.WriteLine($" 实时盯盘 · {rows.Count} 个标的 · {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC");
                Console.WriteLine(new string('─', 96));
                Console.WriteLine($" {"标的",-10} {"状态",-8} {"现价",12} {"挂单/入场",12} {"止损",12} {"目标",12} {"RR",5} {"剩",4}");
                foreach (var (sym, sig, err) in rows)
                {
                    if (sig is null)
                    {
                        string brief = err.Split('|')[0].Trim();
                        if (brief.Length > 70) brief = brief[..70] + "…";
                        Console.WriteLine($" {sym,-10} {"获取失败",-8} {brief}");
                        continue;
                    }

                    string state = sig.Kind switch
                    {
                        "pending" => sig.Direction == 1 ? "买入挂单" : "卖出挂单",
                        "open" => sig.Direction == 1 ? "持多单" : "持空单",
                        _ => "无信号",
                    };
                    string F(double v) => sig.Kind == "none" ? "-" : ChartRenderer.FmtPrice(v);
                    Console.WriteLine($" {sym,-10} {state,-8} {ChartRenderer.FmtPrice(sig.LastPrice),12} {F(sig.Entry),12} {F(sig.Stop),12} {F(sig.Target),12} {(sig.Kind == "none" ? "-" : $"{sig.Rr:0.0}"),5} {(sig.Kind == "pending" ? $"{sig.ExpiresInBars}" : "-"),4}" +
                                      (sig.IsStale ? "  ⚠ " + sig.DataNote : ""));
                }

                var actionable = rows.Where(r => r.Sig is { HasAction: true }).OrderBy(r => r.Sig!.Kind == "pending" ? 0 : 1).ToList();
                if (actionable.Count == 0)
                {
                    Console.WriteLine(" 当前没有挂单/持仓信号（无信号是常态）");
                }
                else
                {
                    foreach (var (sym, sig, _) in actionable)
                    {
                        Console.WriteLine();
                        Console.WriteLine($" ▸ {sym} {sig!.ActionText}");
                        Console.WriteLine($"   {sig.Summary}");
                        var (size, notional) = sig.SuggestSize(run.InitialEquity, strat.RiskPct);
                        if (sig.Kind == "pending" && size > 0)
                            Console.WriteLine($"   建议仓位 {sig.SizeText(size)}（名义 {notional:N0} USDT，风险 {run.InitialEquity * strat.RiskPct:N0} USDT）");
                        if (sig.ExpiresAt is { } at)
                            Console.WriteLine($"   挂单有效至 {at:yyyy-MM-dd HH:mm} UTC（剩 {sig.ExpiresInBars} 根）");
                        if (sig.Reason.Length > 0) Console.WriteLine($"   理由 {sig.Reason}");
                    }
                }
                Console.WriteLine(new string('─', 96));
                return 0;
            }
            case "fetch":
            {
                string fetchProxy = kv.TryGetValue("proxy", out var fp) ? fp : "";
                var series = DataFeed.FetchBinanceAsync(Str("symbol", "BTCUSDT"), Str("interval", "15m"),
                    Int("bars", 1000), fetchProxy).GetAwaiter().GetResult();
                if (series is null)
                {
                    Console.Error.WriteLine($"[data] 无法连接交易所接口：{DataFeed.LastFetchError}");
                    return 2;
                }
                string outPath = Str("out", "out/BTCUSDT_15m.csv");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".");
                DataFeed.SaveCsv(series, outPath);
                Console.WriteLine($"[data] {series.Count} bars → {outPath}");
                return 0;
            }
            case "scan":
            {
                Console.Error.WriteLine("[scan] 已移除：它扫描的是合成行情的随机种子，合成数据源已删除。");
                return 1;
            }
            case "papertest":
            {
                return PaperSelfTest.Run();
            }
            default:
                Console.WriteLine("用法: IctTrader --cli [sample|run|live|fetch|chart|shot|papertest] [--csv 文件] [--symbol ..] [--interval ..] [--bars ..] [--proxy http://127.0.0.1:7897]");
                return 1;
        }
    }

    /// <summary>
    /// Pick the data source once: --csv file, else Binance public API, else the bundled real sample.
    /// No synthetic data any more — everything downstream is real OHLCV.
    /// </summary>
    private static CandleSeries? ResolveSeries(Dictionary<string, string> kv, RunConfig run, bool allowSampleFallback = true)
    {
        if (kv.TryGetValue("csv", out var csv))
        {
            var s = DataFeed.LoadCsv(csv);
            run.Symbol = kv.TryGetValue("symbol", out var sym) ? sym : Path.GetFileNameWithoutExtension(csv);
            run.Interval = s.Interval;
            s.Symbol = run.Symbol;              // title/legend show the file's name, not "CSV"
            if (s.Count > run.Bars) s.Bars = s.Bars.Skip(s.Count - run.Bars).ToList();
            Console.WriteLine($"[data] 本地 CSV · {s.Count:N0} 根 · {s.Source}");
            return s;
        }

        string proxy = kv.TryGetValue("proxy", out var proxyArg) ? proxyArg : "";
        Console.WriteLine($"[data] 连接币安公开接口 · {run.Symbol} {run.Interval} · {run.Bars} 根 · {DataFeed.ResolveProxy(proxy) ?? "直连"}…");
        var fetched = DataFeed.FetchBinanceAsync(run.Symbol, run.Interval, run.Bars, proxy).GetAwaiter().GetResult();
        if (fetched is not null) return fetched;

        Console.WriteLine($"[data] 交易所接口不可达：{DataFeed.LastFetchError}");
        if (!allowSampleFallback)
        {
            Console.Error.WriteLine("[data] 实时盯盘不做数据回退：请检查代理/网络后重试，或用 --csv 明确回放某个文件。");
            return null;
        }

        var sample = DataFeed.LoadBundledSample();
        if (sample is null)
        {
            Console.Error.WriteLine($"[data] 也没有内置样本 {DataFeed.SampleRelativePath}，请用 --csv 指定本地行情文件。");
            return null;
        }

        run.Symbol = sample.Symbol;
        run.Interval = sample.Interval;
        Console.WriteLine($"[data] 改用内置真实样本 · {sample.Count:N0} 根 · {sample.Source}");
        return sample;
    }

    private static int RunAndReport(CandleSeries series, RunConfig run, IctConfig ict, StrategyConfig strat)
    {
        var (ctx, result, m) = Pipeline.Run(series, run, ict, strat, null, Console.WriteLine);
        PrintSummary(ctx, result, m, run);
        var paths = Pipeline.WriteOutputs(ctx, result, m, run, strat);
        Console.WriteLine($" 报告 {paths["report"]}");
        return 0;
    }

    private static void PrintSummary(IctContext ctx, BacktestResult result, Metrics m, RunConfig run)
    {
        var st = ctx.Stats();
        Console.WriteLine(new string('─', 74));
        Console.WriteLine($" ICT · {run.Symbol} {run.Interval} · {st["bars"]} bars · {ctx.Data.Source}");
        Console.WriteLine($" {ctx.T[0]:yyyy-MM-dd HH:mm} → {ctx.T[^1]:yyyy-MM-dd HH:mm}");
        Console.WriteLine(new string('─', 74));
        Console.WriteLine($" 期末权益 {m.Final,14:N2} USDT   总收益 {m.TotalReturn * 100,8:+0.00;-0.00;0.00}%");
        Console.WriteLine($" 年化收益 {m.Cagr * 100,14:N2}%        最大回撤 {m.MaxDd * 100,6:0.00}%");
        Console.WriteLine($" 夏普比率 {m.Sharpe,14:0.00}         卡玛比率 {m.Calmar,6:0.00}");
        Console.WriteLine($" 交易数   {m.Trades,14}         胜率     {m.WinRate * 100,6:0.0}%");
        Console.WriteLine($" 盈亏比   {m.ProfitFactor,14:0.00}         期望R    {m.AvgR,6:+0.000;-0.000;0.000}R");
        Console.WriteLine($" 平均持仓 {m.AvgBars,14} bars      持仓占比 {m.Exposure * 100,6:0.0}%");
        Console.WriteLine(new string('─', 74));
        Console.WriteLine($" 结构 · 摆动点 {st["swings"]} · 扫单 {st["sweeps"]} · BOS {st["bos"]} · MSS {st["mss"]} " +
                          $"· FVG {st["fvgs"]} · OB {st["order_blocks"]} · 流动性 {st["liquidity"]}");
        Console.WriteLine($" 订单 · 创建 {result.OrdersCreated} · 过期/作废 {result.OrdersExpired} · 成交 {result.Trades.Count}");
        if (result.Rejected.Count > 0)
            Console.WriteLine(" 过滤 · " + string.Join(", ", result.Rejected
                .OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}×{kv.Value}")));
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--")) continue;
            var key = a[2..];
            bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--");
            if (hasValue) kv[key] = args[++i];
            else kv[key] = "true";
        }
        return kv;
    }
}
