using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PredictionBacktester;

/// <summary>Loads predictions from the bundled demo set, JSON or CSV.</summary>
public static class Predictions
{
    public static List<Prediction> LoadDemo()
        => LoadFromFile(Market.DefaultPredictionsPath());

    public static List<Prediction> LoadFromFile(string path)
    {
        var text = File.ReadAllText(path);
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("[") || trimmed.StartsWith("{")
            ? ParseJson(text)
            : ParseCsv(path);
    }

    private static List<Prediction> ParseJson(string text)
    {
        var list = new List<Prediction>();
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("predictions", out var arr))
            root = arr;
        if (root.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("预测 JSON 必须是数组，或含 predictions 数组的对象");

        foreach (var e in root.EnumerateArray())
            list.Add(FromJson(e));
        return list;
    }

    private static Prediction FromJson(JsonElement e)
    {
        string S(string name, string fallback = "")
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? fallback : fallback;

        double D(string name, double fallback = 0)
        {
            if (!e.TryGetProperty(name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            if (v.ValueKind == JsonValueKind.String &&
                double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                return d;
            return fallback;
        }

        int I(string name, int fallback = 0)
        {
            if (!e.TryGetProperty(name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
            if (v.ValueKind == JsonValueKind.String &&
                int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                return i;
            return fallback;
        }

        var rawDir = S("direction");
        int dir = I("direction", 0);
        if (dir == 0 && !string.IsNullOrEmpty(rawDir))
        {
            var d = rawDir.ToLowerInvariant();
            dir = d is "long" or "buy" or "up" or "bull" or "看涨" or "多" ? 1
                : d is "short" or "sell" or "down" or "bear" or "看跌" or "空" ? -1 : 0;
        }

        var timeRaw = S("published_at", S("time", S("publishedAt")));
        var dt = ParseTime(timeRaw);

        return new Prediction
        {
            Author = S("author", "未知作者"),
            Platform = NormalizePlatform(S("platform", "unknown")),
            PublishedAt = dt,
            Symbol = S("symbol", "BTCUSDT").ToUpperInvariant(),
            Direction = dir == 0 ? 1 : dir,
            TargetPrice = D("target_price", D("target", 0)),
            HorizonHours = Math.Max(1, I("horizon_hours", I("horizon", 24))),
            Text = S("text", ""),
            Url = S("url", ""),
        };
    }

    private static List<Prediction> ParseCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length < 2) throw new ArgumentException("预测文件为空");
        var header = lines[0].Split(',').Select(x => x.Trim().Trim('"').ToLowerInvariant()).ToArray();
        int Idx(params string[] names)
        {
            foreach (var n in names)
            {
                int i = Array.IndexOf(header, n);
                if (i >= 0) return i;
            }
            return -1;
        }

        int ai = Idx("author", "作者"), pi = Idx("platform", "平台"),
            ti = Idx("published_at", "time", "时间"), si = Idx("symbol", "币种"),
            di = Idx("direction", "方向"), gi = Idx("target_price", "target", "目标"),
            hi = Idx("horizon_hours", "horizon", "周期"), xi = Idx("text", "内容");

        if (ai < 0 || ti < 0 || di < 0)
            throw new KeyNotFoundException("预测 CSV 至少需要 author / published_at / direction 列");

        var list = new List<Prediction>();
        for (int r = 1; r < lines.Length; r++)
        {
            if (string.IsNullOrWhiteSpace(lines[r])) continue;
            var c = SplitCsv(lines[r]);
            string Get(int i) => i >= 0 && i < c.Count ? c[i].Trim().Trim('"') : "";

            var d = Get(di).ToLowerInvariant();
            int dir = d is "long" or "buy" or "up" or "看涨" or "多" or "1" ? 1
                : d is "short" or "sell" or "down" or "看跌" or "空" or "-1" ? -1 : 0;
            if (dir == 0) continue;

            double.TryParse(Get(gi), NumberStyles.Float, CultureInfo.InvariantCulture, out var target);
            int.TryParse(Get(hi), out var horizon);

            list.Add(new Prediction
            {
                Author = Get(ai),
                Platform = NormalizePlatform(Get(pi)),
                PublishedAt = ParseTime(Get(ti)),
                Symbol = string.IsNullOrWhiteSpace(Get(si)) ? "BTCUSDT" : Get(si).ToUpperInvariant(),
                Direction = dir,
                TargetPrice = target,
                HorizonHours = horizon <= 0 ? 24 : horizon,
                Text = Get(xi),
            });
        }
        return list;
    }

    private static List<string> SplitCsv(string line)
    {
        var cells = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (ch == ',' && !inQuotes) { cells.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    private static DateTime ParseTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DateTime.UtcNow;
        if (long.TryParse(raw, out var num))
        {
            double abs = Math.Abs((double)num);
            if (abs > 1e14) return DateTime.UnixEpoch.AddMilliseconds(num / 1000.0);
            if (abs > 1e11) return DateTime.UnixEpoch.AddMilliseconds(num);
            return DateTime.UnixEpoch.AddSeconds(num);
        }
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
            return DateTime.SpecifyKind(t, DateTimeKind.Utc);
        return DateTime.UtcNow;
    }

    public static string NormalizePlatform(string p) => p.Trim().ToLowerInvariant() switch
    {
        "binance" or "币安" or "bnb" => "binance",
        "okx" or "欧易" or "okex" => "okx",
        "gate" or "gate.io" or "芝麻" or "gateio" => "gate",
        "" => "unknown",
        var other => other,
    };

    public static string PlatformLabel(string p) => p switch
    {
        "binance" => "币安",
        "okx" => "欧易",
        "gate" => "芝麻",
        _ => p,
    };

    /// <summary>Write the imported prediction template so users know the CSV shape.</summary>
    public static void WriteTemplate(string path)
    {
        using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(true));
        w.WriteLine("author,platform,published_at,symbol,direction,target_price,horizon_hours,text");
        w.WriteLine("示例KOL,binance,2026-12-01T08:00:00Z,BTCUSDT,short,55000,48,\"日线跌破支撑，48小时看跌\"");
        w.WriteLine("示例KOL2,okx,2026-12-02T08:00:00Z,BTCUSDT,long,62000,24,\"底部反弹，目标62k\"");
    }
}
