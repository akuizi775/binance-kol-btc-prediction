using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace FuturesRadar;

/// <summary>
/// 币安现货公开 K 线（KlineWatch 的形态/AI推荐/ICT 现货页使用）。
/// 只读、不需要 API Key；支持代理、多域名回退、超过 1000 根时分页。
/// </summary>
public sealed class BinanceSpot : IDisposable
{
    private readonly HttpClient _http;
    private static readonly string[] Hosts =
    {
        "https://api.binance.com",
        "https://api1.binance.com",
        "https://api2.binance.com",
        "https://api3.binance.com",
        "https://api4.binance.com",
        "https://data-api.binance.vision",
    };

    public BinanceSpot(string? proxy = null)
    {
        var handler = new HttpClientHandler { UseProxy = true };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy.Trim());
            handler.UseProxy = true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
    }

    /// <summary>取 limit 根（含当前未收盘），按时间升序；失败返回 null。</summary>
    public async Task<List<Kline>?> GetKlinesAsync(string symbol, string interval, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(symbol) || limit <= 0) return null;
        foreach (var host in Hosts)
        {
            try
            {
                var list = await FetchAsync(host, symbol, interval, limit, ct);
                if (list is not null && list.Count > 0) return list;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 换下一个域名 */ }
        }
        return null;
    }

    /// <summary>
    /// 只取已收线 K 线：多取 1 根再丢掉最后那根当前 K 线。
    /// 返回数量最多 closedCount；不足时返回实际可用数量。
    /// </summary>
    public async Task<List<Kline>?> GetClosedKlinesAsync(string symbol, string interval, int closedCount, CancellationToken ct)
    {
        if (closedCount <= 0) return null;
        var raw = await GetKlinesAsync(symbol, interval, closedCount + 1, ct);
        if (raw is null || raw.Count == 0) return null;
        if (raw.Count > closedCount) raw.RemoveAt(raw.Count - 1);
        return raw;
    }

    private async Task<List<Kline>?> FetchAsync(string host, string symbol, string interval, int limit, CancellationToken ct)
    {
        var rows = new List<Kline>();
        long? endTime = null;

        while (rows.Count < limit)
        {
            int want = Math.Min(1000, limit - rows.Count);
            string url = $"{host}/api/v3/klines?symbol={Uri.EscapeDataString(symbol.ToUpperInvariant())}" +
                         $"&interval={Uri.EscapeDataString(interval)}&limit={want}";
            if (endTime is not null) url += $"&endTime={endTime}";

            string txt = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(txt);
            var chunk = doc.RootElement.EnumerateArray().ToList();
            if (chunk.Count == 0) break;

            var parsed = new List<Kline>(chunk.Count);
            foreach (var k in chunk)
            {
                if (k.GetArrayLength() < 6) continue;
                long ms = k[0].GetInt64();
                parsed.Add(new Kline
                {
                    Time = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime,
                    Open = ParseD(k[1]),
                    High = ParseD(k[2]),
                    Low = ParseD(k[3]),
                    Close = ParseD(k[4]),
                    Volume = ParseD(k[5]),
                    TakerBuyVolume = k.GetArrayLength() > 9 ? ParseD(k[9]) : 0,
                });
            }
            if (parsed.Count == 0) break;

            rows.InsertRange(0, parsed);
            if (chunk.Count < want) break;
            endTime = chunk[0][0].GetInt64() - 1;
        }

        rows.Sort((a, b) => a.Time.CompareTo(b.Time));
        return rows;
    }

    private static double ParseD(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
        return double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    public void Dispose() => _http.Dispose();
}
