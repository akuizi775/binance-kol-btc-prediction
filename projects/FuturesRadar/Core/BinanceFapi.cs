using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FuturesRadar;

/// <summary>交易对的最小下单规则（来自 exchangeInfo 的过滤器）。</summary>
public sealed class SymbolFilter
{
    public decimal Step = 0.001m;        // 下单数量步长
    public decimal MinQty = 0m;          // 最小数量
    public decimal MinNotional = 5m;     // 最小名义价值（USDT）
    public decimal Tick = 0m;            // 触发价格步长（PRICE_FILTER.tickSize）
}

/// <summary>账户概要（/fapi/v2/account）。</summary>
public sealed class AccountSummary
{
    public decimal TotalWalletBalance;
    public decimal AvailableBalance;
    public bool CanTrade;
    public int OpenPositions;
}

/// <summary>24h 行情摘要（/fapi/v1/ticker/24hr）。</summary>
public sealed class Ticker24h
{
    public string Symbol = "";
    public double QuoteVolume;
    public double ChangePct;
    public double LastPrice;
}

/// <summary>一条持仓明细（/fapi/v2/positionRisk）。</summary>
public sealed class PositionInfo
{
    public string Symbol = "";
    public string PositionSide = "BOTH";
    public decimal PositionAmt, EntryPrice, MarkPrice, UnrealizedProfit, Notional, LiquidationPrice;
    public int Leverage;

    public bool IsLong => PositionSide == "LONG" || (PositionSide != "SHORT" && PositionAmt > 0);
}

/// <summary>
/// 币安 USDⓈ-M 永续合约接口。
/// 公开接口不需要 Key；带 Key 的方法会做 HMAC-SHA256 签名。
/// </summary>
public sealed class BinanceFapi : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _apiKey;
    private readonly string _apiSecret;

    private bool _timeSynced;
    private long _timeOffsetMs;

    public BinanceFapi(string? proxy = null, string baseUrl = "https://fapi.binance.com")
        : this(proxy, "", "", baseUrl) { }

    public BinanceFapi(string? proxy, string apiKey, string apiSecret, string baseUrl = "https://fapi.binance.com")
    {
        var handler = new HttpClientHandler { UseProxy = true };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy.Trim());
            handler.UseProxy = true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
        _base = baseUrl;
        _apiKey = apiKey ?? "";
        _apiSecret = apiSecret ?? "";
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        var txt = await _http.GetStringAsync(url, ct);
        return JsonDocument.Parse(txt);
    }

    private static double ParseD(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
        return double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    private static decimal ParseM(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return e.GetDecimal();
        return decimal.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0m;
    }

    private static decimal Dm(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object) return 0m;
        return parent.TryGetProperty(name, out var v) ? ParseM(v) : 0m;
    }

    // ------------------------------------------------------------ public API

    /// <summary>所有正在交易的 USDT 永续合约。</summary>
    public async Task<HashSet<string>> GetPerpetualSymbolsAsync(CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/exchangeInfo", ct);
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
        {
            if (s.TryGetProperty("contractType", out var c) && c.GetString() != "PERPETUAL") continue;
            if (s.TryGetProperty("quoteAsset", out var q) && q.GetString() != "USDT") continue;
            if (s.TryGetProperty("status", out var st) && st.GetString() != "TRADING") continue;
            if (!s.TryGetProperty("symbol", out var sy)) continue;
            var sym = sy.GetString();
            if (!string.IsNullOrEmpty(sym)) set.Add(sym!);
        }
        return set;
    }

    /// <summary>每个交易对的最小数量/步长/最小名义价值。</summary>
    public async Task<Dictionary<string, SymbolFilter>> GetSymbolFiltersAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, SymbolFilter>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/exchangeInfo", ct);
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
        {
            if (!s.TryGetProperty("symbol", out var sy)) continue;
            var sym = sy.GetString() ?? "";
            if (sym.Length == 0) continue;

            decimal lotStep = 0m, lotMin = 0m, mktStep = 0m, mktMin = 0m, minNotional = 5m, tick = 0m;
            if (s.TryGetProperty("filters", out var filters))
            {
                foreach (var f in filters.EnumerateArray())
                {
                    var ft = f.TryGetProperty("filterType", out var t) ? t.GetString() ?? "" : "";
                    if (ft == "LOT_SIZE")
                    {
                        lotStep = Dm(f, "stepSize");
                        lotMin = Dm(f, "minQty");
                    }
                    else if (ft == "MARKET_LOT_SIZE")
                    {
                        mktStep = Dm(f, "stepSize");
                        mktMin = Dm(f, "minQty");
                    }
                    else if (ft == "MIN_NOTIONAL")
                    {
                        var n = Dm(f, "notional");
                        if (n <= 0) n = Dm(f, "minNotional");
                        if (n > 0) minNotional = n;
                    }
                    else if (ft == "PRICE_FILTER")
                    {
                        tick = Dm(f, "tickSize");
                    }
                }
            }

            var sf = new SymbolFilter
            {
                Step = mktStep > 0 ? mktStep : (lotStep > 0 ? lotStep : 0.001m),
                MinQty = Math.Max(lotMin, mktMin),
                MinNotional = minNotional,
                Tick = tick,
            };
            map[sym] = sf;
        }
        return map;
    }

    /// <summary>24h 成交额（USDT），用于筛选「热门」合约。</summary>
    public async Task<Dictionary<string, double>> Get24hQuoteVolumeAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/ticker/24hr", ct);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("symbol", out var s)) continue;
            if (!e.TryGetProperty("quoteVolume", out var v)) continue;
            map[s.GetString() ?? ""] = ParseD(v);
        }
        return map;
    }

    /// <summary>24h 成交额 + 涨跌幅 + 最新价（一次请求，给快捷选标/量化策略用）。</summary>
    public async Task<Dictionary<string, Ticker24h>> Get24hStatsAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, Ticker24h>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/ticker/24hr", ct);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("symbol", out var s)) continue;
            var t = new Ticker24h { Symbol = s.GetString() ?? "" };
            if (e.TryGetProperty("quoteVolume", out var qv)) t.QuoteVolume = ParseD(qv);
            if (e.TryGetProperty("priceChangePercent", out var pc)) t.ChangePct = ParseD(pc);
            if (e.TryGetProperty("lastPrice", out var lp)) t.LastPrice = ParseD(lp);
            map[t.Symbol] = t;
        }
        return map;
    }

    /// <summary>每个合约当前资金费率（lastFundingRate）。</summary>
    public async Task<Dictionary<string, double>> GetFundingAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/premiumIndex", ct);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("symbol", out var s)) continue;
            if (!e.TryGetProperty("lastFundingRate", out var f)) continue;
            map[s.GetString() ?? ""] = ParseD(f);
        }
        return map;
    }

    /// <summary>K 线（最后一根是未收盘的当前 bar，调用方需要自己剔除）。</summary>
    public async Task<List<Kline>> GetKlinesAsync(string symbol, string interval, int limit, CancellationToken ct)
    {
        var list = new List<Kline>();
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/klines?symbol={symbol}&interval={interval}&limit={limit}", ct);
        foreach (var k in doc.RootElement.EnumerateArray())
        {
            if (k.GetArrayLength() < 6) continue;
            var ms = k[0].GetInt64();
            list.Add(new Kline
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
        return list;
    }

    /// <summary>某个合约的最新价（市价单计算数量用）。</summary>
    public async Task<decimal> GetTickerPriceAsync(string symbol, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/ticker/price?symbol={symbol}", ct);
        return Dm(doc.RootElement, "price");
    }

    /// <summary>所有合约的最新价（公开接口，一次请求）。</summary>
    public async Task<Dictionary<string, decimal>> GetAllPricesAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        using var doc = await GetJsonAsync($"{_base}/fapi/v1/ticker/price", ct);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var sym = e.TryGetProperty("symbol", out var sp) ? sp.GetString() ?? "" : "";
            if (sym.Length == 0) continue;
            if (e.TryGetProperty("price", out var pp) &&
                decimal.TryParse(pp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                map[sym] = v;
        }
        return map;
    }

    // ------------------------------------------------------------ signed API

    private string Sign(string query)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(_apiSecret));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(query))).ToLowerInvariant();
    }

    private async Task<long> NowMsAsync(CancellationToken ct)
    {
        if (!_timeSynced)
        {
            try
            {
                using var doc = await GetJsonAsync($"{_base}/fapi/v1/time", ct);
                var server = doc.RootElement.GetProperty("serverTime").GetInt64();
                _timeOffsetMs = server - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            catch { _timeOffsetMs = 0; }
            _timeSynced = true;
        }
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _timeOffsetMs;
    }

    private async Task<(bool Ok, string Body, string Error)> SignedAsync(
        HttpMethod method, string path, string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_apiKey) || string.IsNullOrWhiteSpace(_apiSecret))
            return (false, "", "未填 API Key / Secret");

        var ts = await NowMsAsync(ct);
        var q = string.IsNullOrEmpty(query)
            ? $"timestamp={ts}&recvWindow=5000"
            : $"{query}&timestamp={ts}&recvWindow=5000";
        var sig = Sign(q);
        var url = $"{_base}{path}?{q}&signature={sig}";

        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-MBX-APIKEY", _apiKey);
        if (method == HttpMethod.Post)
            req.Content = new StringContent("", Encoding.UTF8, "application/x-www-form-urlencoded");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode) return (true, body, "");

        var err = body.Length > 400 ? body[..400] : body;
        try
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.TryGetProperty("msg", out var m))
                err = $"{m.GetString()}（code {d.RootElement.GetProperty("code").GetInt32()}）";
        }
        catch { }
        return (false, body, err);
    }

    /// <summary>账户概要（签名）。</summary>
    public async Task<(AccountSummary? Info, string Error)> GetAccountAsync(CancellationToken ct)
    {
        var r = await SignedAsync(HttpMethod.Get, "/fapi/v2/account", "", ct);
        if (!r.Ok) return (null, r.Error);

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var e = doc.RootElement;
            var info = new AccountSummary
            {
                TotalWalletBalance = Dm(e, "totalWalletBalance"),
                AvailableBalance = Dm(e, "availableBalance"),
                CanTrade = e.TryGetProperty("canTrade", out var c) && c.ValueKind == JsonValueKind.True,
            };

            if (e.TryGetProperty("positions", out var ps))
                foreach (var p in ps.EnumerateArray())
                    if (Math.Abs(Dm(p, "positionAmt")) > 0m) info.OpenPositions++;

            return (info, "");
        }
        catch (Exception ex)
        {
            return (null, "解析账户失败: " + ex.Message);
        }
    }

    /// <summary>所有持仓数量：symbol → positionAmt（多头正 / 空头负）。</summary>
    public async Task<(Dictionary<string, decimal>? Map, string Error)> GetPositionAmountsAsync(CancellationToken ct)
    {
        var r = await SignedAsync(HttpMethod.Get, "/fapi/v2/positionRisk", "", ct);
        if (!r.Ok) return (null, r.Error);

        try
        {
            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(r.Body);
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                var sym = p.TryGetProperty("symbol", out var s) ? s.GetString() ?? "" : "";
                if (sym.Length == 0) continue;
                // 双向持仓模式下同一 symbol 会有 LONG/SHORT 两条，取绝对值累加判断有无持仓
                map[sym] = map.GetValueOrDefault(sym) + Math.Abs(Dm(p, "positionAmt"));
            }
            return (map, "");
        }
        catch (Exception ex)
        {
            return (null, "解析持仓失败: " + ex.Message);
        }
    }

    /// <summary>所有非零持仓明细（含未实现盈亏 / 开仓价 / 标记价）。</summary>
    public async Task<(List<PositionInfo>? List, string Error)> GetPositionsAsync(CancellationToken ct)
    {
        var r = await SignedAsync(HttpMethod.Get, "/fapi/v2/positionRisk", "", ct);
        if (!r.Ok) return (null, r.Error);

        try
        {
            var list = new List<PositionInfo>();
            using var doc = JsonDocument.Parse(r.Body);
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                var sym = p.TryGetProperty("symbol", out var s) ? s.GetString() ?? "" : "";
                if (sym.Length == 0) continue;

                var amt = Dm(p, "positionAmt");
                if (amt == 0m) continue;

                var mark = Dm(p, "markPrice");
                var notional = Math.Abs(Dm(p, "notional"));
                if (notional == 0m) notional = Math.Abs(amt) * mark;

                list.Add(new PositionInfo
                {
                    Symbol = sym,
                    PositionSide = p.TryGetProperty("positionSide", out var ps) ? ps.GetString() ?? "BOTH" : "BOTH",
                    PositionAmt = amt,
                    EntryPrice = Dm(p, "entryPrice"),
                    MarkPrice = mark,
                    UnrealizedProfit = Dm(p, "unRealizedProfit"),
                    Notional = notional,
                    LiquidationPrice = Dm(p, "liquidationPrice"),
                    Leverage = (int)Dm(p, "leverage"),
                });
            }
            return (list, "");
        }
        catch (Exception ex)
        {
            return (null, "解析持仓失败: " + ex.Message);
        }
    }

    /// <summary>设置杠杆。</summary>
    public async Task<(bool Ok, string Error)> SetLeverageAsync(string symbol, int leverage, CancellationToken ct)
    {
        var r = await SignedAsync(HttpMethod.Post, "/fapi/v1/leverage",
            $"symbol={Uri.EscapeDataString(symbol)}&leverage={leverage}", ct);
        return (r.Ok, r.Error);
    }

    /// <summary>是否双向持仓模式（Hedge Mode）。</summary>
    public async Task<bool> IsHedgeModeAsync(CancellationToken ct)
    {
        var h = await SignedAsync(HttpMethod.Get, "/fapi/v1/positionSide/dual", "", ct);
        if (!h.Ok) return false;
        try
        {
            using var d = JsonDocument.Parse(h.Body);
            return d.RootElement.TryGetProperty("dualSidePosition", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    /// <summary>下市价单（自动处理双向持仓模式）。</summary>
    public async Task<(bool Ok, string Body, string Error)> PlaceMarketOrderAsync(
        string symbol, string side, decimal quantity, CancellationToken ct)
    {
        var hedge = await IsHedgeModeAsync(ct);
        return await PlaceMarketOrderAsync(symbol, side, quantity, hedge, ct);
    }

    /// <summary>下市价单；hedge = 是否双向持仓模式。</summary>
    public async Task<(bool Ok, string Body, string Error)> PlaceMarketOrderAsync(
        string symbol, string side, decimal quantity, bool hedge, CancellationToken ct)
    {
        var q = $"symbol={Uri.EscapeDataString(symbol)}&side={side}&type=MARKET" +
                $"&quantity={FmtQty(quantity)}" +
                $"&newOrderRespType=RESULT";
        if (hedge) q += $"&positionSide={(side == "BUY" ? "LONG" : "SHORT")}";

        return await SignedAsync(HttpMethod.Post, "/fapi/v1/order", q, ct);
    }

    /// <summary>
    /// 交易所侧止损/止盈单（Algo 条件单接口）：STOP_MARKET 或 TAKE_PROFIT_MARKET，
    /// closePosition=true（整仓平），触发价按标记价格（MARK_PRICE）。
    /// 2025-12 起币安把条件单从 /fapi/v1/order 迁到了 /fapi/v1/algoOrder，参数 stopPrice 改名 triggerPrice。
    /// side = 平仓方向（多仓用 SELL，空仓用 BUY）。
    /// </summary>
    public async Task<(bool Ok, string Body, string Error)> PlaceCloseOrderAsync(
        string symbol, string side, string orderType, decimal stopPrice, bool hedge, CancellationToken ct)
    {
        var q = $"algoType=CONDITIONAL&symbol={Uri.EscapeDataString(symbol)}&side={side}&type={orderType}" +
                $"&triggerPrice={FmtQty(stopPrice)}&closePosition=true&workingType=MARK_PRICE";
        q += hedge
            ? $"&positionSide={(side == "SELL" ? "LONG" : "SHORT")}"
            : "&positionSide=BOTH";

        return await SignedAsync(HttpMethod.Post, "/fapi/v1/algoOrder", q, ct);
    }

    /// <summary>市价平掉一笔持仓（用于成交后价格已经越过止损/目标的兜底）。</summary>
    public async Task<(bool Ok, string Body, string Error)> ClosePositionMarketAsync(
        string symbol, string side, decimal quantity, bool hedge, CancellationToken ct)
    {
        var q = $"symbol={Uri.EscapeDataString(symbol)}&side={side}&type=MARKET" +
                $"&quantity={FmtQty(quantity)}&newOrderRespType=RESULT";
        if (hedge) q += $"&positionSide={(side == "SELL" ? "LONG" : "SHORT")}";
        else q += "&reduceOnly=true";

        return await SignedAsync(HttpMethod.Post, "/fapi/v1/order", q, ct);
    }

    /// <summary>数量去掉多余的小数尾零（decimal.Parse 会保留 stepSize 的 scale）。</summary>
    private static string FmtQty(decimal q)
    {
        var s = q.ToString(CultureInfo.InvariantCulture);
        if (s.Contains('.')) s = s.TrimEnd('0').TrimEnd('.');
        return s.Length == 0 ? "0" : s;
    }

    /// <summary>起止时间内的合约账户收支（已实现盈亏、手续费、资金费等，不含划转）。</summary>
    public async Task<(decimal Income, string Error)> GetIncomeSinceAsync(long startMs, CancellationToken ct)
    {
        var r = await SignedAsync(HttpMethod.Get, "/fapi/v1/income", $"startTime={startMs}&limit=1000", ct);
        if (!r.Ok) return (0m, r.Error);

        try
        {
            decimal sum = 0m;
            using var doc = JsonDocument.Parse(r.Body);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var type = e.TryGetProperty("incomeType", out var t) ? t.GetString() ?? "" : "";
                if (type is "TRANSFER" or "INTERNAL_TRANSFER" or "CROSS_COLLATERAL_TRANSFER"
                    or "COIN_SWAP_DEPOSIT" or "COIN_SWAP_WITHDRAW")
                    continue;
                sum += Dm(e, "income");
            }
            return (sum, "");
        }
        catch (Exception ex)
        {
            return (0m, "解析 income 失败: " + ex.Message);
        }
    }

    public void Dispose() => _http.Dispose();
}
