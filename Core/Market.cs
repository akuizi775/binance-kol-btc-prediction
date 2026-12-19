using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PredictionBacktester;

/// <summary>Loads OHLCV bars from CSV (and locates the bundled demo data).</summary>
public static class Market
{
    public static string DataDir()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "data");
        if (Directory.Exists(beside)) return beside;

        // fallback: walk up to the project folder when running from bin/
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data");
            if (File.Exists(Path.Combine(candidate, "demo_predictions.json")))
                return candidate;
            dir = dir.Parent;
        }
        return beside;
    }

    public static string DefaultCandlesPath() => Path.Combine(DataDir(), "BTCUSDT_1h.csv");
    public static string DefaultPredictionsPath() => Path.Combine(DataDir(), "demo_predictions.json");
    public static string DefaultRealtimePath() => Path.Combine(DataDir(), "stocktwits_predictions.json");
    public static string DefaultBinancePath() => Path.Combine(DataDir(), "binance_square_real.json");

    /// <summary>从文件名猜币种，例如 BTCUSDT_1h.csv → BTCUSDT。</summary>
    public static string SymbolFromPath(string path) => GuessSymbol(path);

    /// <summary>从文件名猜币种，例如 BTCUSDT_1h.csv → BTCUSDT。</summary>
    private static string GuessSymbol(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        foreach (var part in name.Split('_', '-', '.'))
        {
            var p = part.ToUpperInvariant();
            if (p.Length >= 6 && (p.EndsWith("USDT") || p.EndsWith("USDC") || p.EndsWith("BUSD")))
                return p;
        }
        var first = name.Split('_', '-', '.').FirstOrDefault() ?? "";
        return first.ToUpperInvariant() switch
        {
            "BTC" => "BTCUSDT",
            "ETH" => "ETHUSDT",
            "SOL" => "SOLUSDT",
            _ => "CSV",
        };
    }

    public static List<Bar> LoadCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length < 2) throw new ArgumentException("行情文件为空");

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

        int ti = Col("time", "timestamp", "datetime", "date", "open_time", "ts");
        int oi = Col("open", "o");
        int hi = Col("high", "h");
        int li = Col("low", "l");
        int ci = Col("close", "c");
        int vi = Col("volume", "vol", "v");

        if (ti < 0 || oi < 0 || hi < 0 || li < 0 || ci < 0)
            throw new KeyNotFoundException("缺少 time/open/high/low/close 列");

        var bars = new List<Bar>();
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

            bars.Add(new Bar(DateTime.SpecifyKind(t, DateTimeKind.Utc), o, h, l, c, v));
        }

        bars.Sort((a, b) => a.Time.CompareTo(b.Time));
        return bars;
    }

    public static void SaveCsv(IEnumerable<Bar> bars, string path)
    {
        using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        w.WriteLine("time,open,high,low,close,volume");
        foreach (var b in bars)
            w.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-ddTHH:mm:ssZ},{1:F2},{2:F2},{3:F2},{4:F2},{5:F4}",
                b.Time, b.Open, b.High, b.Low, b.Close, b.Volume));
    }
}
