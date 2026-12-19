using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace FuturesRadar;

/// <summary>
/// Gate 现货公开 K 线。KlineWatch 独立版的形态预测和 AI推荐原本就用 Gate 现货；
/// 合并版给这两页保留同一数据源，方便和 KlineWatch 窗口对照。
/// </summary>
public sealed class GateSpot : IDisposable
{
    private readonly HttpClient _http;

    public GateSpot(string? proxy = null)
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

    /// <summary>取已收线 K 线，按时间升序。Gate 返回的最后一根未收线会被过滤掉。</summary>
    public async Task<List<Kline>?> GetClosedKlinesAsync(string symbol, string interval, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(symbol) || limit <= 0) return null;
        try
        {
            string pair = symbol.ToUpperInvariant().Replace("USDT", "_USDT");
            string url = "https://api.gateio.ws/api/v4/spot/candlesticks" +
                         $"?currency_pair={Uri.EscapeDataString(pair)}&interval={Uri.EscapeDataString(interval)}&limit={limit}";
            string txt = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(txt);
            var bars = new List<Kline>();
            foreach (var a in doc.RootElement.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() < 8) continue;
                // Gate: [time, quoteVol, close, high, low, open, baseVol, closed]
                if (!IsClosed(a[7])) continue;
                if (!double.TryParse(Str(a[2]), NumberStyles.Float, CultureInfo.InvariantCulture, out var close)) continue;
                if (!double.TryParse(Str(a[3]), NumberStyles.Float, CultureInfo.InvariantCulture, out var high)) continue;
                if (!double.TryParse(Str(a[4]), NumberStyles.Float, CultureInfo.InvariantCulture, out var low)) continue;
                if (!double.TryParse(Str(a[5]), NumberStyles.Float, CultureInfo.InvariantCulture, out var open)) continue;
                double.TryParse(Str(a[6]), NumberStyles.Float, CultureInfo.InvariantCulture, out var vol);
                if (!long.TryParse(Str(a[0]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var time)) continue;

                bars.Add(new Kline
                {
                    Time = DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime,
                    Open = open,
                    High = high,
                    Low = low,
                    Close = close,
                    Volume = vol,
                });
            }
            bars.Sort((x, y) => x.Time.CompareTo(y.Time));
            return bars.Count > 30 ? bars : null;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return null;
        }
    }

    private static string Str(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number ? e.GetRawText() : e.GetString() ?? "";

    private static bool IsClosed(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.True) return true;
        if (e.ValueKind == JsonValueKind.False) return false;
        if (e.ValueKind == JsonValueKind.String)
            return string.Equals(e.GetString(), "true", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public void Dispose() => _http.Dispose();
}
