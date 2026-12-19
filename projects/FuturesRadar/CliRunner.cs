using System.Globalization;
using System.IO;
using System.Text;

namespace FuturesRadar;

/// <summary>
/// 命令行模式：--cli 后接参数。
///   futuresradar --cli --top 30 --interval 15m [--proxy http://127.0.0.1:7897]
///   futuresradar --cli --csv data\INITUSDT_15m.csv --symbol INITUSDT   （用真实 CSV 自检）
/// </summary>
public static class CliRunner
{
    public static int Run(string[] args)
    {
        var kv = Parse(args);

        if (kv.ContainsKey("account"))
            return ShowAccount(kv);

        if (kv.ContainsKey("minsize"))
            return ShowMinSize(kv);

        if (kv.TryGetValue("csv", out var csv) && csv != "true")
            return kv.ContainsKey("backtest") ? RunBacktestCsv(kv, csv) : EvalCsv(kv, csv);

        if (kv.ContainsKey("backtest"))
            return RunBacktest(kv);

        return LiveScan(kv);
    }

    // ------------------------------------------------------------ backtest from CSV

    private static int RunBacktestCsv(Dictionary<string, string> kv, string path)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"找不到 CSV：{path}");
            return 1;
        }

        var opts = OptionsFrom(kv);
        opts.Funding = false;
        var bars = LoadCsv(path);
        if (bars.Count < 122)
        {
            Console.Error.WriteLine($"K 线不够（{bars.Count} 根）");
            return 1;
        }

        int hold = int.TryParse(Key(kv, "hold"), out var h) ? h : 0;
        string symbol = kv.TryGetValue("symbol", out var sy) && sy != "true"
            ? sy
            : Path.GetFileNameWithoutExtension(path);

        var trades = Backtester.Run(bars, symbol, opts, hold);
        var st = Backtester.Summarize(symbol, trades);

        string holdText = hold <= 0 ? "到止损/止盈" : $"{hold} 根";
        Console.WriteLine($"回测 {symbol} · {bars.Count} 根真实 K 线 · 持有 {holdText} · 手续费 0.05%/边");
        Console.WriteLine($"交易 {st.Trades} 笔 · 胜率 {st.WinRate:0.0}% · 总R {st.TotalR:+0.00;-0.00;0.00} · " +
                          $"平均 {st.AvgR:+0.00;-0.00;0.00}R · 最大回撤 {st.MaxDdR:0.00}R · 多 {st.Longs} 空 {st.Shorts}");
        string pfText = double.IsInfinity(st.ProfitFactor) ? "∞" : st.ProfitFactor.ToString("0.00", CultureInfo.InvariantCulture);
        Console.WriteLine($"盈利 {st.Wins} 笔 · 亏损 {st.Trades - st.Wins} 笔 · 平均盈利 {st.AvgWin:+0.00;-0.00;0.00}R · " +
                          $"平均亏损 {st.AvgLoss:+0.00;-0.00;0.00}R · 盈利因子 {pfText}");

        foreach (var t in trades.OrderBy(t => t.EntryTime))
            Console.WriteLine($"  {(t.Direction > 0 ? "多" : "空")} {t.Strategy,-8} {t.EntryTime:MM-dd HH:mm} " +
                              $"{t.Entry:0.######} → {t.Exit:0.000000}  {t.ExitReason}  {t.R:+0.00;-0.00;0.00}R  持{t.HoldBars}根");
        return 0;
    }

    // ------------------------------------------------------------ account check

    private static string Key(Dictionary<string, string> kv, string name)
        => kv.TryGetValue(name, out var v) && v != "true" ? v : "";

    private static string Proxy(Dictionary<string, string> kv) => Key(kv, "proxy");

    private static int ShowAccount(Dictionary<string, string> kv)
    {
        using var api = new BinanceFapi(Proxy(kv), Key(kv, "api-key"), Key(kv, "api-secret"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var (info, err) = api.GetAccountAsync(cts.Token).GetAwaiter().GetResult();
        if (info is null)
        {
            Console.Error.WriteLine("账户连接失败: " + err);
            return 2;
        }

        Console.WriteLine($"钱包余额 {info.TotalWalletBalance:0.##} USDT · 可用 {info.AvailableBalance:0.##} USDT");
        Console.WriteLine($"可交易 canTrade = {info.CanTrade} · 当前持仓 {info.OpenPositions} 个");
        return 0;
    }

    // ------------------------------------------------------------ backtest

    private static int RunBacktest(Dictionary<string, string> kv)
    {
        var opts = OptionsFrom(kv);
        opts.Funding = false;      // 回测不取历史费率，资金费率策略不参与

        int top = int.TryParse(Key(kv, "top"), out var t) ? t : 30;
        int bars = int.TryParse(Key(kv, "bars"), out var b) ? b : 1000;
        int hold = int.TryParse(Key(kv, "hold"), out var h) ? h : 0;
        string interval = Key(kv, "interval");
        if (interval.Length == 0) interval = "15m";
        string proxy = Proxy(kv);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(300));
        using var api = new BinanceFapi(proxy);
        int limit = Math.Min(1500, Math.Max(300, bars) + 1);

        var perps = api.GetPerpetualSymbolsAsync(cts.Token).GetAwaiter().GetResult();
        var vols = api.Get24hQuoteVolumeAsync(cts.Token).GetAwaiter().GetResult();

        List<string> symbols;
        var given = Key(kv, "symbols");
        if (given.Length > 0)
            symbols = given.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                           .Select(x => x.Trim().ToUpperInvariant()).ToList();
        else
            symbols = perps.Where(vols.ContainsKey).OrderByDescending(s => vols[s]).Take(top).ToList();

        string holdLabel = hold <= 0 ? "到止损/止盈" : $"{hold} 根";
        Console.WriteLine($"回测：{symbols.Count} 个币 · {interval} · {limit - 1} 根 K 线 · 持有 {holdLabel} · 手续费 0.05%/边 · 4h过滤 {(kv.ContainsKey("no-htf") ? "关" : "开")}");
        Console.WriteLine("资金费率策略不参与（需要历史费率）");
        if (opts.Pattern)
            Console.WriteLine($"KlineWatch形态参与 · 置信度 ≥ {opts.PatternMinConfidence:0}（统计只用信号后第5根收盘的已结算样本）");
        else
            Console.WriteLine("KlineWatch形态不参与（加 --pattern 开启）");
        Console.WriteLine();
        Console.WriteLine($"{"币种",-16}{"交易",4}{"胜率",8}{"总R",9}{"平均R",9}{"最大回撤R",10}{"多",4}{"空",4}");
        Console.WriteLine(new string('─', 80));

        var all = new List<TradeResult>();
        var stats = new List<SymbolBacktest>();
        int failed = 0;
        using var sem = new SemaphoreSlim(4);

        var tasks = symbols.Select(async sym =>
        {
            await sem.WaitAsync(cts.Token);
            try
            {
                var raw = api.GetKlinesAsync(sym, interval, limit, cts.Token).GetAwaiter().GetResult();
                if (raw.Count >= 2) raw.RemoveAt(raw.Count - 1);
                if (raw.Count < 122) return;

                bool useHtf = !kv.ContainsKey("no-htf");
                List<Kline>? h4 = null;
                if (useHtf)
                {
                    var h4raw = api.GetKlinesAsync(sym, "4h", 200, cts.Token).GetAwaiter().GetResult();
                    if (h4raw.Count >= 2) h4raw.RemoveAt(h4raw.Count - 1);
                    if (h4raw.Count >= 60) h4 = h4raw;
                }

                var trades = Backtester.Run(raw, sym, opts, hold, 0.0005, h4, useHtf);
                var st = Backtester.Summarize(sym, trades);
                lock (stats)
                {
                    stats.Add(st);
                    all.AddRange(trades);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { Interlocked.Increment(ref failed); }
            finally { sem.Release(); }
        }).ToList();

        Task.WhenAll(tasks).GetAwaiter().GetResult();

        stats.Sort((x, y) => y.TotalR.CompareTo(x.TotalR));
        foreach (var s in stats.Where(s => s.Trades > 0))
            Console.WriteLine($"{s.Symbol,-16}{s.Trades,4}{s.WinRate,7:0.0}%{s.TotalR,9:+0.00;-0.00;0.00}{s.AvgR,9:+0.00;-0.00;0.00}{s.MaxDdR,10:0.00}{s.Longs,4}{s.Shorts,4}");

        var tot = Backtester.Summarize("合计", all);
        Console.WriteLine(new string('─', 80));
        Console.WriteLine($"合计 {tot.Trades} 笔 · 胜率 {tot.WinRate:0.0}% · 总R {tot.TotalR:+0.00;-0.00;0.00} · " +
                          $"平均 {tot.AvgR:+0.00;-0.00;0.00}R · 最大回撤 {tot.MaxDdR:0.00}R · 失败 {failed}");
        string pfText = double.IsInfinity(tot.ProfitFactor) ? "∞" : tot.ProfitFactor.ToString("0.00", CultureInfo.InvariantCulture);
        Console.WriteLine($"盈利 {tot.Wins} 笔 · 亏损 {tot.Trades - tot.Wins} 笔 · 平均盈利 {tot.AvgWin:+0.00;-0.00;0.00}R · " +
                          $"平均亏损 {tot.AvgLoss:+0.00;-0.00;0.00}R · 盈利因子 {pfText}");

        foreach (var g in all.GroupBy(t => t.Strategy).OrderByDescending(g => g.Sum(t => t.R)))
        {
            int n = g.Count();
            int w = g.Count(t => t.R > 0);
            Console.WriteLine($"  {g.Key,-8} {n,4} 笔 · 胜率 {w * 100.0 / n,5:0.0}% · 总R {g.Sum(t => t.R):+0.00;-0.00;0.00}");
        }
        return 0;
    }

    // ------------------------------------------------------------ min order size

    private static int ShowMinSize(Dictionary<string, string> kv)
    {
        using var api = new BinanceFapi(Proxy(kv));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var filters = api.GetSymbolFiltersAsync(cts.Token).GetAwaiter().GetResult();

        var symbols = new List<string>();
        var given = Key(kv, "symbols");
        if (given.Length > 0)
            symbols = given.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                           .Select(x => x.Trim().ToUpperInvariant()).ToList();
        else
        {
            int top = int.TryParse(Key(kv, "top"), out var t) ? t : 20;
            var vols = api.Get24hQuoteVolumeAsync(cts.Token).GetAwaiter().GetResult();
            symbols = filters.Keys.Where(vols.ContainsKey).OrderByDescending(s => vols[s]).Take(top).ToList();
        }

        Console.WriteLine($"{"币种",-16}{"现价",12}{"步长",12}{"最小数量",12}{"最小名义",11}{"下单数量",14}{"名义USDT",12}");
        Console.WriteLine(new string('─', 92));
        foreach (var sym in symbols)
        {
            if (!filters.TryGetValue(sym, out var f)) continue;
            var price = api.GetTickerPriceAsync(sym, cts.Token).GetAwaiter().GetResult();
            var qty = OrderSizing.MinQty(f, price);
            Console.WriteLine($"{sym,-16}{price,12:0.########}{f.Step,12:0.########}{f.MinQty,12:0.########}{f.MinNotional,11:0.##}{qty,14:0.########}{qty * price,12:0.##}");
        }
        return 0;
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            bool has = i + 1 < args.Length && !args[i + 1].StartsWith("--");
            kv[key] = has ? args[++i] : "true";
        }
        return kv;
    }

    private static StrategyOptions OptionsFrom(Dictionary<string, string> kv)
    {
        var o = new StrategyOptions();
        if (kv.ContainsKey("no-trend")) o.Trend = false;
        if (kv.ContainsKey("no-pullback")) o.Pullback = false;
        if (kv.ContainsKey("no-rsi")) o.Rsi = false;
        if (kv.ContainsKey("no-funding")) o.Funding = false;
        if (kv.ContainsKey("pattern")) o.Pattern = true;
        if (kv.ContainsKey("no-pattern")) o.Pattern = false;

        if (kv.TryGetValue("pattern-conf", out var pc) &&
            double.TryParse(pc, NumberStyles.Float, CultureInfo.InvariantCulture, out var pcv))
            o.PatternMinConfidence = pcv;

        if (kv.TryGetValue("min-rr", out var mr) &&
            double.TryParse(mr, NumberStyles.Float, CultureInfo.InvariantCulture, out var mrv))
            o.MinRr = mrv;

        if (kv.TryGetValue("funding", out var f) &&
            double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv))
            o.FundingThreshold = fv;

        return o;
    }

    // ------------------------------------------------------------ live scan

    private static int LiveScan(Dictionary<string, string> kv)
    {
        string proxy = kv.TryGetValue("proxy", out var p) && p != "true" ? p : "";
        int top = int.TryParse(kv.GetValueOrDefault("top"), out var t) ? t : 30;
        string interval = kv.TryGetValue("interval", out var iv) && iv != "true" ? iv : "15m";
        var opts = OptionsFrom(kv);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        using var api = new BinanceFapi(proxy);

        Console.WriteLine($"扫描币安 USDT 永续合约 · 前 {top} 名 · {interval} · 真实行情");
        Console.WriteLine($"接口 {BinanceFapi_Base} · 代理 {(string.IsNullOrEmpty(proxy) ? "系统默认" : proxy)}");

        var perps = api.GetPerpetualSymbolsAsync(cts.Token).GetAwaiter().GetResult();
        var vols = api.Get24hQuoteVolumeAsync(cts.Token).GetAwaiter().GetResult();
        var fund = api.GetFundingAsync(cts.Token).GetAwaiter().GetResult();

        List<string> symbols;
        if (kv.TryGetValue("symbols", out var ss) && ss != "true")
            symbols = ss.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
        else
            symbols = perps.Where(s => vols.ContainsKey(s)).OrderByDescending(s => vols[s]).Take(top).ToList();

        Console.WriteLine($"永续合约 {perps.Count} 个 · 本次扫描 {symbols.Count} 个 · 资金费率 {fund.Count} 个");
        if (opts.Pattern)
            Console.WriteLine($"KlineWatch形态：开 · 置信度 ≥ {opts.PatternMinConfidence:0} · 数据=币安永续（与其它策略同一份 K 线）");
        Console.WriteLine();

        bool useHtf = !kv.ContainsKey("no-htf");
        var signals = new List<ScanSignal>();
        int failed = 0;
        using var sem = new SemaphoreSlim(4);
        var tasks = symbols.Select(async sym =>
        {
            await sem.WaitAsync(cts.Token);
            try
            {
                var bars = api.GetKlinesAsync(sym, interval, 300, cts.Token).GetAwaiter().GetResult();
                if (bars.Count >= 121) bars.RemoveAt(bars.Count - 1);
                if (bars.Count < 120) return;

                double fr = fund.TryGetValue(sym, out var v) ? v : 0;
                var ss = Strategies.Evaluate(sym, bars, opts, fr);

                if (useHtf && ss.Count > 0)
                {
                    var h4 = api.GetKlinesAsync(sym, "4h", 200, cts.Token).GetAwaiter().GetResult();
                    if (h4.Count >= 2) h4.RemoveAt(h4.Count - 1);
                    if (h4.Count >= 60)
                    {
                        var hc = new double[h4.Count];
                        for (int k = 0; k < h4.Count; k++) hc[k] = h4[k].Close;
                        var ema50 = Indicators.Ema(hc, 50);
                        int bias = hc[^1] >= ema50[^1] ? 1 : -1;
                        ss = ss.Where(x => x.Direction == bias).ToList();
                    }
                }

                lock (signals) signals.AddRange(ss);
            }
            catch
            {
                Interlocked.Increment(ref failed);
            }
            finally
            {
                sem.Release();
            }
        }).ToList();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        PrintSignals(signals, $"扫描 {symbols.Count} 个 · 失败 {failed} 个");
        return 0;
    }

    private const string BinanceFapi_Base = "https://fapi.binance.com";

    // ------------------------------------------------------------ CSV self-test

    private static int EvalCsv(Dictionary<string, string> kv, string path)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"找不到 CSV：{path}");
            return 1;
        }

        var bars = LoadCsv(path);
        if (bars.Count < 121)
        {
            Console.Error.WriteLine($"K 线不够（{bars.Count} 根，需要 ≥121）");
            return 1;
        }

        var opts = OptionsFrom(kv);
        string symbol = kv.TryGetValue("symbol", out var sy) && sy != "true"
            ? sy
            : Path.GetFileNameWithoutExtension(path);

        int hold = int.TryParse(kv.GetValueOrDefault("hold"), out var h) ? h : 8;       // 信号后持有几根
        int coolBars = int.TryParse(kv.GetValueOrDefault("cool"), out var cb) ? cb : 4; // 同一策略同方向的最短间隔

        Console.WriteLine($"CSV 真实数据：{Path.GetFileName(path)} · {bars.Count} 根 · 最后 {bars[^1].Time:yyyy-MM-dd HH:mm} UTC");
        Console.WriteLine($"统计：信号后持有 {hold} 根 · 同策略同方向间隔 ≥ {coolBars} 根");

        var counts = new Dictionary<string, int>();
        var totals = new Dictionary<string, int>();
        var wins = new Dictionary<string, int>();
        var lastSeen = new Dictionary<string, int>();
        List<ScanSignal> lastSignals = new();

        for (int i = 120; i < bars.Count; i++)
        {
            var sub = bars.GetRange(0, i + 1);
            var ss = Strategies.Evaluate(symbol, sub, opts, 0);
            bool lastBar = i == bars.Count - 1;

            foreach (var s in ss)
            {
                var key = s.Strategy + "|" + s.Direction;
                if (lastSeen.TryGetValue(key, out var li) && i - li < coolBars) continue;
                lastSeen[key] = i;

                counts[s.Strategy] = counts.GetValueOrDefault(s.Strategy) + 1;

                if (i + hold < bars.Count)
                {
                    double fwd = bars[i + hold].Close;
                    bool win = s.Direction > 0 ? fwd > s.Entry : fwd < s.Entry;
                    totals[s.Strategy] = totals.GetValueOrDefault(s.Strategy) + 1;
                    if (win) wins[s.Strategy] = wins.GetValueOrDefault(s.Strategy) + 1;
                }

                if (lastBar) lastSignals.Add(s);
            }
        }

        Console.WriteLine($"共 {bars.Count - 120} 根可测区间，唯一信号数：" +
                          (counts.Count == 0 ? "0" : string.Join(" · ", counts.Select(x => $"{x.Key} {x.Value}"))));
        foreach (var k in totals.Keys)
            Console.WriteLine($"  {k,-8} 方向命中率 {wins.GetValueOrDefault(k) * 100.0 / totals[k]:0.0}%（{wins.GetValueOrDefault(k)}/{totals[k]}）");
        Console.WriteLine();

        PrintSignals(lastSignals, "最后一根 K 线上的信号");
        return 0;
    }

    private static void PrintSignals(List<ScanSignal> signals, string summary)
    {
        Console.WriteLine($"── {summary} ──");
        if (signals.Count == 0)
        {
            Console.WriteLine("  当前没有信号（无信号是常态）");
            return;
        }

        foreach (var s in signals.OrderBy(x => x.Direction > 0 ? 0 : 1).ThenBy(x => x.Symbol))
        {
            Console.WriteLine($"  {s.Symbol,-14} {s.DirectionText}  {s.Strategy,-8} 入场 {P(s.Entry)}  止损 {P(s.Stop)}  目标 {P(s.Target)}  RR {s.Rr:0.0}");
            Console.WriteLine($"      {s.Reason}   ({s.BarTime:MM-dd HH:mm} UTC)");
        }
    }

    private static string P(double v) => v >= 100 ? v.ToString("0.##") : v.ToString("0.######");

    // ------------------------------------------------------------ CSV parser

    private static List<Kline> LoadCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        var bars = new List<Kline>();
        if (lines.Length < 2) return bars;

        var header = lines[0].Split(',').Select(x => x.Trim().Trim('"').ToLowerInvariant()).ToArray();
        int Col(params string[] names)
        {
            for (int i = 0; i < header.Length; i++)
                if (names.Contains(header[i])) return i;
            return -1;
        }

        int ti = Col("time", "timestamp", "datetime", "open_time", "ts");
        int oi = Col("open", "o"), hi = Col("high", "h"), li = Col("low", "l"), ci = Col("close", "c"), vi = Col("volume", "v");
        if (ti < 0 || oi < 0 || hi < 0 || li < 0 || ci < 0) return bars;

        for (int r = 1; r < lines.Length; r++)
        {
            var line = lines[r];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(',');
            int need = Math.Max(Math.Max(ci, ti), Math.Max(Math.Max(oi, hi), Math.Max(li, vi)));
            if (parts.Length <= need) continue;

            var ts = parts[ti].Trim().Trim('"');
            if (!DateTime.TryParse(ts, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                continue;

            double D(int idx) => idx < parts.Length &&
                                 double.TryParse(parts[idx], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d
                : 0;

            bars.Add(new Kline
            {
                Time = t,
                Open = D(oi), High = D(hi), Low = D(li), Close = D(ci),
                Volume = vi >= 0 ? D(vi) : 0,
            });
        }

        bars.Sort((a, b) => a.Time.CompareTo(b.Time));
        return bars;
    }
}
