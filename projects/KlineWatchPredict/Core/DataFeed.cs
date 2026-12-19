using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace KlineWatch;

/// <summary>Market data: bundled real sample, CSV loader, Binance public klines.</summary>
public static class DataFeed
{
    public static readonly Dictionary<string, int> IntervalSec = new()
    {
        ["1m"] = 60, ["3m"] = 180, ["5m"] = 300, ["15m"] = 900, ["30m"] = 1800,
        ["1h"] = 3600, ["2h"] = 7200, ["4h"] = 14400, ["1d"] = 86400,
    };

    /// <summary>Real BTCUSDT 15m sample shipped with the app (Binance public klines).</summary>
    public const string SampleRelativePath = "data/BTCUSDT_15m_sample.csv";

    public static string SamplePath => Path.Combine(AppContext.BaseDirectory, "data", "BTCUSDT_15m_sample.csv");

    /// <summary>The bundled sample, or null when it is missing from the deployment.</summary>
    public static CandleSeries? LoadBundledSample()
    {
        var path = SamplePath;
        if (!File.Exists(path)) return null;
        var s = LoadCsv(path);
        s.Symbol = "BTCUSDT";
        s.Source = $"sample:{Path.GetFileName(path)}";
        return s;
    }

    public static void Clean(CandleSeries s)
    {
        s.Bars.Sort((a, b) => a.Time.CompareTo(b.Time));
        var dedup = new List<Bar>();
        foreach (var b in s.Bars)
        {
            if (dedup.Count > 0 && dedup[^1].Time == b.Time) dedup[^1] = b;
            else dedup.Add(b);
        }
        s.Bars = dedup;
        foreach (var b in s.Bars)
        {
            b.High = Math.Max(Math.Max(b.Open, b.High), Math.Max(b.Low, b.Close));
            b.Low = Math.Min(Math.Min(b.Open, b.Low), Math.Min(b.High, b.Close));
        }
        s.Invalidate();
    }

    /// <summary>Relative paths resolve against the working directory first, then the app folder.</summary>
    public static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        if (File.Exists(path)) return Path.GetFullPath(path);
        return Path.Combine(AppContext.BaseDirectory, path);
    }

    public static CandleSeries LoadCsv(string path)
    {
        string full = ResolvePath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException($"找不到 CSV 文件: {path}", full);

        var lines = File.ReadAllLines(full);
        if (lines.Length < 2) throw new ArgumentException($"{path} is empty");

        char sep = lines[0].Contains(';') && !lines[0].Contains(',') ? ';' : ',';
        var header = lines[0].Split(sep).Select(x => x.Trim().Trim('"').ToLowerInvariant()).ToArray();

        int Col(params string[] names)
        {
            foreach (var n in names)
            {
                int i = Array.IndexOf(header, n);
                if (i >= 0) return i;
            }
            return -1;
        }

        int ti = Col("time", "timestamp", "datetime", "date", "open_time", "ts", "open time");
        int oi = Col("open", "o");
        int hi = Col("high", "h");
        int li = Col("low", "l");
        int ci = Col("close", "c");
        int vi = Col("volume", "vol", "v", "base_volume");

        if (ti < 0 || oi < 0 || hi < 0 || li < 0 || ci < 0)
            throw new KeyNotFoundException("csv needs time/open/high/low/close columns");

        var s = new CandleSeries { Symbol = "CSV", Source = $"csv:{Path.GetFileName(full)}" };

        for (int r = 1; r < lines.Length; r++)
        {
            var line = lines[r];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(sep);
            if (parts.Length <= Math.Max(ci, Math.Max(ti, vi))) continue;

            double P(int i) => double.TryParse(parts[i].Trim().Trim('"'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

            double o = P(oi), h = P(hi), l = P(li), c = P(ci);
            if (double.IsNaN(o) || double.IsNaN(h) || double.IsNaN(l) || double.IsNaN(c)) continue;
            double v = vi >= 0 ? P(vi) : 0;
            if (double.IsNaN(v)) v = 0;

            var raw = parts[ti].Trim().Trim('"');
            DateTime t;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            {
                double abs = Math.Abs(num);
                if (abs > 1e14) t = DateTime.UnixEpoch.AddMilliseconds(num / 1000.0);
                else if (abs > 1e11) t = DateTime.UnixEpoch.AddMilliseconds(num);
                else t = DateTime.UnixEpoch.AddSeconds(num);
            }
            else if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                     DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
            {
                continue;
            }

            s.Bars.Add(new Bar(DateTime.SpecifyKind(t, DateTimeKind.Utc), o, h, l, c, v));
        }

        Clean(s);
        s.Interval = InferInterval(s.Bars);
        return s;
    }

    public static string InferInterval(List<Bar> bars)
    {
        if (bars.Count < 3) return "unknown";
        var diffs = new Dictionary<long, int>();
        for (int i = 1; i < bars.Count; i++)
        {
            long d = (long)(bars[i].Time - bars[i - 1].Time).TotalSeconds;
            diffs[d] = diffs.TryGetValue(d, out var n) ? n + 1 : 1;
        }
        long mode = diffs.OrderByDescending(kv => kv.Value).First().Key;
        foreach (var kv in IntervalSec)
            if (kv.Value == mode) return kv.Key;
        return $"{mode}s";
    }

    /// <summary>最后一次抓取失败的原因（界面/CLI 直接展示）。</summary>
    public static string LastFetchError = "";

    /// <summary>币安公开接口的备用域名：主站被拦时挨个试。</summary>
    private static readonly string[] BinanceHosts =
    {
        "https://api.binance.com",
        "https://api1.binance.com",
        "https://api2.binance.com",
        "https://api3.binance.com",
        "https://api4.binance.com",
        "https://data-api.binance.vision",
    };

    /// <summary>代理优先级：显式参数 → 环境变量（HTTPS_PROXY/HTTP_PROXY/ALL_PROXY）→ Windows 系统代理。</summary>
    public static string? ResolveProxy(string? explicitProxy = null)
    {
        string? candidate = explicitProxy;
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = Environment.GetEnvironmentVariable("HTTPS_PROXY")
                        ?? Environment.GetEnvironmentVariable("HTTP_PROXY")
                        ?? Environment.GetEnvironmentVariable("ALL_PROXY");
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = ReadWindowsProxy();
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = ProbeLocalProxy();
        if (string.IsNullOrWhiteSpace(candidate)) return null;

        candidate = candidate.Trim().Trim('"');
        if (!candidate.Contains("://")) candidate = "http://" + candidate;
        return candidate;
    }

    private static string? ReadWindowsProxy()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key?.GetValue("ProxyEnable") is int enabled && enabled == 1 &&
                key.GetValue("ProxyServer") is string server && server.Length > 0)
            {
                if (!server.Contains('=')) return server;

                string? http = null;
                foreach (var part in server.Split(';'))
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2) continue;
                    var name = kv[0].Trim();
                    if (name.Equals("https", StringComparison.OrdinalIgnoreCase)) return kv[1].Trim();
                    if (name.Equals("http", StringComparison.OrdinalIgnoreCase)) http = kv[1].Trim();
                }
                return http;
            }
        }
        catch
        {
            // 读不到注册表就直连
        }
        return null;
    }

    /// <summary>本机常见代理端口（Clash / v2ray / SS）谁在监听就用谁。</summary>
    private static string? ProbeLocalProxy()
    {
        foreach (var port in new[] { 7897, 7890, 10809, 10808, 1080, 8889, 8888 })
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                var task = client.ConnectAsync("127.0.0.1", port);
                if (task.Wait(120) && client.Connected)
                    return $"http://127.0.0.1:{port}";
            }
            catch
            {
                // 端口没开就试下一个
            }
        }
        return null;
    }

    public static async Task<CandleSeries?> FetchBinanceAsync(string symbol = "BTCUSDT",
        string interval = "15m", int bars = 1000, string? proxy = null, int timeoutSec = 6)
    {
        var (series, _) = await TryFetchBinanceAsync(symbol, interval, bars, proxy, timeoutSec);
        return series;
    }

    /// <summary>抓取并带回失败原因；逐个域名 + 代理重试。</summary>
    public static async Task<(CandleSeries? Series, string Error)> TryFetchBinanceAsync(string symbol = "BTCUSDT",
        string interval = "15m", int bars = 1000, string? proxy = null, int timeoutSec = 6)
    {
        if (!IntervalSec.ContainsKey(interval))
            throw new ArgumentException($"unsupported interval {interval}");

        string? proxyUrl = ResolveProxy(proxy);
        var errors = new List<string>();

        foreach (var host in BinanceHosts)
        {
            try
            {
                var series = await FetchFromHostAsync(host, symbol, interval, bars, proxyUrl, timeoutSec);
                if (series is not null && series.Count > 0)
                {
                    LastFetchError = "";
                    return (series, "");
                }
                errors.Add($"{host}: 返回空数据");
            }
            catch (Exception ex)
            {
                errors.Add($"{host}: {Describe(ex)}");
            }

        }

        string route = proxyUrl is null ? "直连" : $"代理 {proxyUrl}";
        LastFetchError = $"{route} · " + string.Join(" | ", errors.Take(3));
        return (null, LastFetchError);
    }

    private static string Describe(Exception ex)
    {
        if (ex is HttpRequestException { StatusCode: { } code })
            return $"HTTP {(int)code} {code}";
        if (ex is TaskCanceledException)
            return "超时";

        string msg = ex.Message;
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
            msg += $" ← {inner.GetType().Name}: {inner.Message}";

        msg = msg.Replace("\r", " ").Replace("\n", " ");
        return msg.Length > 180 ? msg[..180] : msg;
    }

    private static async Task<CandleSeries?> FetchFromHostAsync(string host, string symbol, string interval,
        int bars, string? proxyUrl, int timeoutSec)
    {
        var rows = new List<JsonElement>();
        long? endTime = null;

        using var handler = new HttpClientHandler { UseProxy = proxyUrl is not null };
        if (proxyUrl is not null) handler.Proxy = new WebProxy(proxyUrl);

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSec) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "IctTrader/1.0");

        while (rows.Count < bars)
        {
            int want = Math.Min(1000, bars - rows.Count);
            string url = $"{host}/api/v3/klines?symbol={symbol.ToUpperInvariant()}&interval={interval}&limit={want}";
            if (endTime is not null) url += $"&endTime={endTime}";

            var body = await http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(body);
            var chunk = doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
            if (chunk.Count == 0) break;

            rows.InsertRange(0, chunk);
            if (chunk.Count < want) break;
            endTime = chunk[0][0].GetInt64() - 1;
        }

        if (rows.Count == 0) return null;

        var s = new CandleSeries
        {
            Symbol = symbol.ToUpperInvariant(),
            Interval = interval,
            Source = $"binance:{host}",
        };

        foreach (var row in rows)
        {
            var t = DateTime.UnixEpoch.AddMilliseconds(row[0].GetInt64());
            double P(int i) => double.Parse(row[i].GetString() ?? "0", CultureInfo.InvariantCulture);
            s.Bars.Add(new Bar(DateTime.SpecifyKind(t, DateTimeKind.Utc),
                P(1), P(2), P(3), P(4), P(5)));
        }

        if (s.Bars.Count > bars) s.Bars = s.Bars.Skip(s.Bars.Count - bars).ToList();
        Clean(s);
        return s;
    }

    public static void SaveCsv(CandleSeries s, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("time,open,high,low,close,volume");
        foreach (var b in s.Bars)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-ddTHH:mm:ssZ},{1:F8},{2:F8},{3:F8},{4:F8},{5:F8}",
                b.Time, b.Open, b.High, b.Low, b.Close, b.Volume));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
