using System.Globalization;
using System.Text.Json;

namespace KlineWatch;

internal sealed class KBar
{
    public long Time;
    public double Open, High, Low, Close, Volume;
}

internal sealed class PatternHit
{
    public string Name = "";
    public int Dir;              // +1 看涨 / -1 看跌
    public string Kind = "";     // K线 / 形态
    public string Desc = "";
    public double WinRate;       // 0..1 历史胜率
    public double AvgReturn;     // % 平均收益（按方向）
    public int Count;            // 历史出现次数
}

internal sealed class PatternResult
{
    public string Symbol = "";
    public string Interval = "";
    public double Price;
    public double ChangePct;            // 最近一根涨跌 %
    public int Direction;               // +1 看涨 / -1 看跌 / 0 中性
    public int Confidence;              // 0..100（有命中时 50..100）
    public string Reason = "";
    public List<PatternHit> Latest = new();
    public List<PatternHit> Stats = new();
    public List<KBar> Bars = new();
}

/// <summary>
/// K 线形态识别 + 历史胜率统计（近似规则）。
/// 数据：Gate 现货 K 线；只使用已收线的 K 线。
/// 形态检测是启发式，历史胜率只是该币/该周期的样本统计，不代表未来。
/// </summary>
internal static class PatternEngine
{
    public const int Horizon = 5;          // 以信号出现后第 5 根 K 线收盘计算胜负
    private const int CandleLookback = 70; // 形态检测窗口

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<List<KBar>?> GetKlinesAsync(string symbol, string interval, int limit, CancellationToken ct)
    {
        try
        {
            string pair = symbol.Replace("USDT", "_USDT");
            string url = "https://api.gateio.ws/api/v4/spot/candlesticks?currency_pair=" + pair +
                         "&interval=" + interval + "&limit=" + limit;
            string s = await Http.GetStringAsync(url, ct);
            using var d = JsonDocument.Parse(s);
            var bars = new List<KBar>();
            foreach (var a in d.RootElement.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() < 8) continue;
                // Gate 格式: [time, quoteVol, close, high, low, open, baseVol, closed]
                if (a[7].ValueKind == JsonValueKind.String &&
                    !string.Equals(a[7].GetString(), "true", StringComparison.OrdinalIgnoreCase))
                    continue; // 只保留已收线
                if (a[7].ValueKind == JsonValueKind.False) continue;

                if (!double.TryParse(a[2].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var close)) continue;
                if (!double.TryParse(a[3].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var high)) continue;
                if (!double.TryParse(a[4].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var low)) continue;
                if (!double.TryParse(a[5].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var open)) continue;
                double.TryParse(a[6].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var vol);
                long.TryParse(a[0].GetString(), out var time);

                bars.Add(new KBar { Time = time, Open = open, High = high, Low = low, Close = close, Volume = vol });
            }
            bars.Sort((x, y) => x.Time.CompareTo(y.Time));
            return bars.Count > 30 ? bars : null;
        }
        catch { return null; }
    }

    /// <summary>对已收线的 K 线做形态识别 + 历史统计 + 预测。</summary>
    public static PatternResult Analyze(string symbol, string interval, List<KBar> bars)
    {
        var res = new PatternResult
        {
            Symbol = symbol,
            Interval = interval,
            Price = bars[^1].Close,
            Bars = bars,
        };
        if (bars.Count >= 2 && bars[^2].Close > 0)
            res.ChangePct = (bars[^1].Close / bars[^2].Close - 1) * 100;

        var stat = new Dictionary<string, Stat>(StringComparer.Ordinal);
        int n = bars.Count;

        // 历史扫描（留出 Horizon 根用于计算未来收益）
        for (int i = 5; i + Horizon < n; i++)
        {
            foreach (var h in CandleHits(bars, i)) Count(stat, h, bars, i);
            foreach (var h in ChartHits(bars, i)) Count(stat, h, bars, i);
        }

        // 最新一根上的命中
        int last = n - 1;
        var latest = new List<PatternHit>();
        if (last >= 5)
        {
            latest.AddRange(CandleHits(bars, last));
            latest.AddRange(ChartHits(bars, last));
        }

        foreach (var h in latest)
        {
            if (stat.TryGetValue(h.Name, out var s) && s.Count > 0)
            {
                h.Count = s.Count;
                h.WinRate = (double)s.Wins / s.Count;
                h.AvgReturn = s.Sum / s.Count;
            }
            res.Latest.Add(h);
        }

        foreach (var kv in stat.OrderByDescending(k => k.Value.Count))
        {
            res.Stats.Add(new PatternHit
            {
                Name = kv.Key,
                Dir = kv.Value.Dir,
                Kind = kv.Value.Kind,
                Count = kv.Value.Count,
                WinRate = kv.Value.Count > 0 ? (double)kv.Value.Wins / kv.Value.Count : 0,
                AvgReturn = kv.Value.Count > 0 ? kv.Value.Sum / kv.Value.Count : 0,
            });
        }

        // 预测：每个近期命中按“历史胜率 + 样本数 + 形态权重”加权
        double bull = 0, bear = 0;
        double bullWin = 0, bearWin = 0;
        var bullNames = new List<string>();
        var bearNames = new List<string>();
        foreach (var h in latest)
        {
            double wr = h.Count > 0 ? h.WinRate : 0.5;              // 没有历史样本 → 按 50%
            double w = 0.6 + wr * 0.8;                              // 0.6..1.4
            if (h.Count >= 5) w *= 1.15;
            else if (h.Count < 2) w *= 0.6;
            if (h.Kind == "形态") w *= 1.25;
            if (h.Dir > 0) { bull += w; bullWin += w * wr; bullNames.Add(h.Name); }
            else { bear += w; bearWin += w * wr; bearNames.Add(h.Name); }
        }
        if (bull + bear > 0)
        {
            res.Direction = bull > bear ? 1 : bear > bull ? -1 : 0;
            double ownW = res.Direction > 0 ? bull : res.Direction < 0 ? bear : 0;
            double ownWin = res.Direction > 0 ? bullWin : res.Direction < 0 ? bearWin : 0;
            double otherW = res.Direction > 0 ? bear : res.Direction < 0 ? bull : 0;

            // 置信度 = 支持方向那组形态的加权历史胜率；有反向形态时扣分；上限 95
            double conf = res.Direction != 0 && ownW > 0 ? ownWin / ownW * 100 : 45;
            if (otherW > 0) conf -= 15 * (otherW / (ownW + otherW));
            res.Confidence = (int)Math.Round(Math.Clamp(conf, 30, 95));

            res.Reason = (bullNames.Count > 0 ? "看涨: " + string.Join("、", bullNames) : "") +
                         (bearNames.Count > 0 ? "  看跌: " + string.Join("、", bearNames) : "");
        }
        else
        {
            res.Direction = 0;
            res.Confidence = 0;
            res.Reason = "最新 K 线上没有识别到形态";
        }
        return res;
    }

    private sealed class Stat
    {
        public int Count, Wins;
        public double Sum;
        public int Dir;
        public string Kind = "";
    }

    private static void Count(Dictionary<string, Stat> stat, PatternHit h, List<KBar> bars, int i)
    {
        if (!stat.TryGetValue(h.Name, out var s))
        {
            s = new Stat { Dir = h.Dir, Kind = h.Kind };
            stat[h.Name] = s;
        }
        s.Count++;
        double ret = (bars[i + Horizon].Close / bars[i].Close - 1) * 100;
        if (ret * h.Dir > 0) s.Wins++;
        s.Sum += ret * h.Dir;
    }

    // ============================ 单根 / 组合 K 线 ============================

    private static bool Bull(KBar b) => b.Close > b.Open;
    private static double Body(KBar b) => Math.Abs(b.Close - b.Open);
    private static double Range(KBar b) => Math.Max(0, b.High - b.Low);
    private static double Upper(KBar b) => b.High - Math.Max(b.Open, b.Close);
    private static double Lower(KBar b) => Math.Min(b.Open, b.Close) - b.Low;

    private static List<PatternHit> CandleHits(List<KBar> b, int i)
    {
        var list = new List<PatternHit>();
        if (i < 4) return list;

        KBar p0 = b[i - 2], p1 = b[i - 1], c = b[i];
        double price = c.Close;
        if (price <= 0) return list;

        // 锤子线 / 上吊线
        double r = Range(c), body = Body(c), lw = Lower(c), uw = Upper(c);
        if (r > 0 && body <= r * 0.35 && lw >= Math.Max(body * 2, r * 0.5) && uw <= r * 0.2)
        {
            bool down = b[i - 1].Close < b[i - 4].Close;
            bool up = b[i - 1].Close > b[i - 4].Close;
            if (down) Add(list, "锤子线", 1, "K线", "下影线长、实体小，出现在下跌后 → 探底反弹");
            else if (up) Add(list, "上吊线", -1, "K线", "长下影小实体，出现在上涨后 → 顶部承压");
        }

        // 早晨之星 / 黄昏之星
        if (!Bull(p0) && Bull(c) && Body(p1) <= Math.Max(1e-9, Body(p0) * 0.6) &&
            c.Close >= (p0.Open + p0.Close) / 2 && p1.Low < p0.Close)
            Add(list, "早晨之星", 1, "K线", "长阴 + 小星 + 长阳 → 底部反转");
        if (Bull(p0) && !Bull(c) && Body(p1) <= Math.Max(1e-9, Body(p0) * 0.6) &&
            c.Close <= (p0.Open + p0.Close) / 2 && p1.High > p0.Close)
            Add(list, "黄昏之星", -1, "K线", "长阳 + 小星 + 长阴 → 顶部反转");

        // 乌云盖顶 / 刺透线（完成于当前 K 线 i）
        if (Bull(p1) && !Bull(c) && c.Open >= p1.Close * 0.998 && c.Close < (p1.Open + p1.Close) / 2 &&
            c.Close > p1.Open)
            Add(list, "乌云盖顶", -1, "K线", "高开低走，收盘跌破前阳实体一半 → 看跌");
        if (!Bull(p1) && Bull(c) && c.Open <= p1.Close * 1.002 && c.Close > (p1.Open + p1.Close) / 2 &&
            c.Close < p1.Open)
            Add(list, "刺透线", 1, "K线", "低开走高，收盘收复前阴实体一半 → 看涨");

        // 阳包阴 / 阴包阳（完成于当前 K 线 i）
        if (!Bull(p1) && Bull(c) && c.Close >= p1.Open && c.Open <= p1.Close && Body(c) > Body(p1) * 1.05)
            Add(list, "阳包阴", 1, "K线", "阳线实体包住前一根阴线 → 看涨");
        if (Bull(p1) && !Bull(c) && c.Close <= p1.Open && c.Open >= p1.Close && Body(c) > Body(p1) * 1.05)
            Add(list, "阴包阳", -1, "K线", "阴线实体包住前一根阳线 → 看跌");

        // 三外升 / 三外降（ engulfing + 第三根确认，完成于 i ）
        KBar q1 = b[i - 2], q2 = b[i - 1], q3 = b[i];
        if (!Bull(q1) && Bull(q2) && q2.Close > q1.Open && q2.Open < q1.Close && Bull(q3) && q3.Close > q2.Close)
            Add(list, "三外升", 1, "K线", "阳包阴后第三根再收高 → 看涨");
        if (Bull(q1) && !Bull(q2) && q2.Close < q1.Open && q2.Open > q1.Close && !Bull(q3) && q3.Close < q2.Close)
            Add(list, "三外降", -1, "K线", "阴包阳后第三根再收低 → 看跌");

        // 三个白兵 / 三只乌鸦（最近三根，完成于 i ）
        if (Bull(q1) && Bull(q2) && Bull(q3) && q2.Close > q1.Close && q3.Close > q2.Close &&
            Upper(q1) <= Range(q1) * 0.3 && Upper(q2) <= Range(q2) * 0.3 && Upper(q3) <= Range(q3) * 0.3 &&
            Body(q1) > price * 0.002 && Body(q2) > price * 0.002 && Body(q3) > price * 0.002)
            Add(list, "三个白兵", 1, "K线", "连续三根阳线、收盘逐步抬高 → 看涨");
        if (!Bull(q1) && !Bull(q2) && !Bull(q3) && q2.Close < q1.Close && q3.Close < q2.Close &&
            Lower(q1) <= Range(q1) * 0.3 && Lower(q2) <= Range(q2) * 0.3 && Lower(q3) <= Range(q3) * 0.3 &&
            Body(q1) > price * 0.002 && Body(q2) > price * 0.002 && Body(q3) > price * 0.002)
            Add(list, "三只乌鸦", -1, "K线", "连续三根阴线、收盘逐步走低 → 看跌");

        // 上升三法 / 下降三法
        KBar a0 = b[i - 4], a1 = b[i - 3], a2 = b[i - 2], a3 = b[i - 1], a4 = b[i];
        if (i >= 4 && Bull(a0) && Bull(a4) && Body(a0) > price * 0.002 && a4.Close > a0.High &&
            Body(a1) < Body(a0) && Body(a2) < Body(a0) && Body(a3) < Body(a0) &&
            Math.Min(a1.Low, Math.Min(a2.Low, a3.Low)) >= a0.Low * 0.995 &&
            Math.Max(a1.High, Math.Max(a2.High, a3.High)) <= a0.High * 1.005)
            Add(list, "上升三法", 1, "K线", "大阳 + 三根小回调 + 再创新高 → 看涨");
        if (i >= 4 && !Bull(a0) && !Bull(a4) && Body(a0) > price * 0.002 && a4.Close < a0.Low &&
            Body(a1) < Body(a0) && Body(a2) < Body(a0) && Body(a3) < Body(a0) &&
            Math.Min(a1.Low, Math.Min(a2.Low, a3.Low)) >= a0.Low * 0.995 &&
            Math.Max(a1.High, Math.Max(a2.High, a3.High)) <= a0.High * 1.005)
            Add(list, "下降三法", -1, "K线", "大阴 + 三根小反弹 + 再创新低 → 看跌");

        return list;
    }

    // ============================ 形态（摆动点近似） ============================

    private static List<PatternHit> ChartHits(List<KBar> b, int i, int lookback = CandleLookback)
    {
        var list = new List<PatternHit>();
        int from = Math.Max(0, i - lookback + 1);
        if (i - from < 20) return list;

        double close = b[i].Close;
        double price = close;
        if (price <= 0) return list;

        var highs = Pivots(b, from, i, true);
        var lows = Pivots(b, from, i, false);

        // ---- 双底 / 双顶 ----
        if (lows.Count >= 2)
        {
            int a = lows[^2], c = lows[^1];
            if (c >= i - 30)
            {
                double la = b[a].Low, lc = b[c].Low;
                if (Math.Abs(la - lc) <= Math.Min(la, lc) * 0.025)
                {
                    double neck = 0;
                    for (int j = a + 1; j < c; j++) neck = Math.Max(neck, b[j].High);
                    if (neck >= Math.Min(la, lc) * 1.015 && close >= neck * 0.98)
                        Add(list, "W底", 1, "形态", "两次探底不破 + 接近/突破颈线");
                }
            }
        }
        if (highs.Count >= 2)
        {
            int a = highs[^2], c = highs[^1];
            if (c >= i - 30)
            {
                double ha = b[a].High, hc = b[c].High;
                if (Math.Abs(ha - hc) <= Math.Min(ha, hc) * 0.025)
                {
                    double neck = double.MaxValue;
                    for (int j = a + 1; j < c; j++) neck = Math.Min(neck, b[j].Low);
                    if (neck <= Math.Max(ha, hc) * 0.985 && close <= neck * 1.02)
                        Add(list, "M顶", -1, "形态", "两次冲顶不过 + 跌破颈线");
                }
            }
        }

        // ---- 三重底 / 三重顶 ----
        if (lows.Count >= 3)
        {
            int a = lows[^3], c = lows[^2], d = lows[^1];
            if (d >= i - 30)
            {
                double la = b[a].Low, lc = b[c].Low, ld = b[d].Low;
                double mn = Math.Min(la, Math.Min(lc, ld));
                double mx = Math.Max(la, Math.Max(lc, ld));
                if ((mx - mn) / mn <= 0.03)
                {
                    double neck = 0;
                    for (int j = a + 1; j < d; j++) neck = Math.Max(neck, b[j].High);
                    if (close >= neck * 0.98)
                        Add(list, "三重底", 1, "形态", "三次探底同一支撑 + 突破颈线");
                }
            }
        }
        if (highs.Count >= 3)
        {
            int a = highs[^3], c = highs[^2], d = highs[^1];
            if (d >= i - 30)
            {
                double ha = b[a].High, hc = b[c].High, hd = b[d].High;
                double mn = Math.Min(ha, Math.Min(hc, hd));
                double mx = Math.Max(ha, Math.Max(hc, hd));
                if ((mx - mn) / mn <= 0.03)
                {
                    double neck = double.MaxValue;
                    for (int j = a + 1; j < d; j++) neck = Math.Min(neck, b[j].Low);
                    if (close <= neck * 1.02)
                        Add(list, "三重顶", -1, "形态", "三次冲顶同一阻力 + 跌破颈线");
                }
            }
        }

        // ---- 头肩底 / 头肩顶 ----
        if (lows.Count >= 3)
        {
            int a = lows[^3], c = lows[^2], d = lows[^1];
            double la = b[a].Low, lc = b[c].Low, ld = b[d].Low;
            if (lc < Math.Min(la, ld) * 0.985 && Math.Abs(la - ld) <= Math.Min(la, ld) * 0.03 && d >= i - 30)
            {
                double h1 = 0, h2 = 0;
                for (int j = a + 1; j < c; j++) h1 = Math.Max(h1, b[j].High);
                for (int j = c + 1; j < d; j++) h2 = Math.Max(h2, b[j].High);
                double neck = Math.Min(h1, h2);
                if (neck > 0 && h1 > 0 && h2 > 0 && Math.Abs(h1 - h2) / neck <= 0.03 && close >= neck * 0.98)
                    Add(list, "头肩底", 1, "形态", "左肩-头-右肩，突破颈线");
            }
        }
        if (highs.Count >= 3)
        {
            int a = highs[^3], c = highs[^2], d = highs[^1];
            double ha = b[a].High, hc = b[c].High, hd = b[d].High;
            if (hc > Math.Max(ha, hd) * 1.015 && Math.Abs(ha - hd) <= Math.Min(ha, hd) * 0.03 && d >= i - 30)
            {
                double l1 = double.MaxValue, l2 = double.MaxValue;
                for (int j = a + 1; j < c; j++) l1 = Math.Min(l1, b[j].Low);
                for (int j = c + 1; j < d; j++) l2 = Math.Min(l2, b[j].Low);
                double neck = Math.Max(l1, l2);
                if (l1 < double.MaxValue && l2 < double.MaxValue && Math.Abs(l1 - l2) / neck <= 0.03 && close <= neck * 1.02)
                    Add(list, "头肩顶", -1, "形态", "左肩-头-右肩，跌破颈线");
            }
        }

        // ---- 三角 / 楔形 ----
        if (highs.Count >= 3 && lows.Count >= 3)
        {
            int ha = highs[^3], hb = highs[^2], hc = highs[^1];
            int la = lows[^3], lb = lows[^2], lc2 = lows[^1];
            double h1 = b[ha].High, h2 = b[hb].High, h3 = b[hc].High;
            double l1 = b[la].Low, l2 = b[lb].Low, l3 = b[lc2].Low;

            bool highsFlat = (Math.Max(h1, Math.Max(h2, h3)) - Math.Min(h1, Math.Min(h2, h3))) / h2 <= 0.02;
            bool lowsFlat = (Math.Max(l1, Math.Max(l2, l3)) - Math.Min(l1, Math.Min(l2, l3))) / l2 <= 0.02;
            bool lowsRising = l3 > l1 * 1.005 && l2 >= l1 * 0.999;
            bool highsFalling = h3 < h1 * 0.995 && h2 <= h1 * 1.001;
            bool highsRising = h3 > h1 * 1.005 && h2 >= h1 * 0.999;
            bool lowsFalling = l3 < l1 * 0.995 && l2 <= l1 * 1.001;

            if (highsFlat && lowsRising && close >= h3 * 0.985)
                Add(list, "上升三角", 1, "形态", "高点持平、低点抬高 → 向上突破");
            if (lowsFlat && highsFalling && close <= l3 * 1.015)
                Add(list, "下降三角", -1, "形态", "低点持平、高点降低 → 向下突破");
            if (highsRising && lowsRising && (h3 - l3) < (h1 - l1) * 0.8)
                Add(list, "上升楔形", -1, "形态", "高低点都抬高但收窄 → 上涨衰竭");
            if (highsFalling && lowsFalling && (h3 - l3) < (h1 - l1) * 0.8)
                Add(list, "下降楔形", 1, "形态", "高低点都降低但收窄 → 下跌衰竭");
        }

        // ---- 旗形 ----
        int flagLen = 8;
        if (i >= 40)
        {
            int f0 = Math.Max(0, i - 40);
            double mx = 0, mn = double.MaxValue;
            for (int j = f0; j <= i - flagLen; j++) { mx = Math.Max(mx, b[j].High); mn = Math.Min(mn, b[j].Low); }
            double flagHigh = 0, flagLow = double.MaxValue;
            for (int j = i - flagLen + 1; j <= i; j++) { flagHigh = Math.Max(flagHigh, b[j].High); flagLow = Math.Min(flagLow, b[j].Low); }
            double range = flagHigh - flagLow;
            if (mn > 0 && mx / mn - 1 >= 0.06 && range <= price * 0.055)
            {
                // 前面是上涨，后面窄幅整理（低点略降）→ 上升旗形；反之下降旗形
                if (b[i - flagLen].Close >= b[f0].Close * 1.03)
                    Add(list, "上升旗形", 1, "形态", "急涨后窄幅整理 → 顺势看涨");
                else if (b[i - flagLen].Close <= b[f0].Close * 0.97)
                    Add(list, "下降旗形", -1, "形态", "急跌后窄幅整理 → 顺势看跌");
            }
        }

        return list;
    }

    private static List<int> Pivots(List<KBar> b, int from, int to, bool high, int k = 2)
    {
        var r = new List<int>();
        for (int j = from + k; j <= to - k; j++)
        {
            bool ok = true;
            for (int m = 1; m <= k && ok; m++)
            {
                if (high)
                {
                    if (b[j].High <= b[j - m].High || b[j].High <= b[j + m].High) ok = false;
                }
                else
                {
                    if (b[j].Low >= b[j - m].Low || b[j].Low >= b[j + m].Low) ok = false;
                }
            }
            if (ok) r.Add(j);
        }
        return r;
    }

    private static void Add(List<PatternHit> list, string name, int dir, string kind, string desc)
    {
        list.Add(new PatternHit { Name = name, Dir = dir, Kind = kind, Desc = desc });
    }
}
