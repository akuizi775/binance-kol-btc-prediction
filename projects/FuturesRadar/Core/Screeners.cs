namespace FuturesRadar;

/// <summary>
/// 快捷选标：把手机端「交易机会 → 快捷选标」里能用 K 线/量价/资金费率算出来的规则，
/// 在币安 USDT 永续扫描池上逐条跑一遍。只做筛选展示，不产生入场/止损，也不会自动下单。
/// </summary>
public static class ScreenerEngine
{
    private sealed class F
    {
        public MarketSnapshot S = null!;
        public double Close, PrevClose;
        public double Ret1, Ret5Atr;
        public double Ema20, Ema50, Ema100, Ema200, Ema20Prev;
        public double Rsi, RsiPrev;
        public double Atr, AtrPct, AtrRank;
        public double VolRatio, VolTrend;
        public double High20Prev, Low20Prev, Range20Pct, Range8Atr;
        public double MacdHist, MacdHistPrev;
        public double K, D, J, KPrev, DPrev;
        public double Sar;
        public double BbMid, BbMidPrev, BbWidthPct;
        public double TakerBuyRatio;
        public double QuoteVolRank;
        public double Slope20;
        public double Funding;
    }

    public static List<ScreenerResult> Run(IReadOnlyList<MarketSnapshot> universe)
    {
        var fs = new List<F>();
        foreach (var s in universe)
        {
            var f = Build(s);
            if (f is not null) fs.Add(f);
        }
        if (fs.Count == 0) return new List<ScreenerResult>();

        // 横截面排名：小市值 = 24h 成交额低；低波动 = ATR% 低
        int n = fs.Count;
        foreach (var f in fs)
        {
            f.AtrRank = (double)fs.Count(x => x.AtrPct <= f.AtrPct) / n;
            f.QuoteVolRank = (double)fs.Count(x => x.S.QuoteVolume24h <= f.S.QuoteVolume24h) / n;
        }

        var res = new List<ScreenerResult>();
        Add(res, "窄幅盘整后，放量突破", +1,
            "前20根振幅≤6%，收盘突破前高，量比≥1.5",
            fs.Where(f => f.Range20Pct <= 0.06 && f.Close > f.High20Prev && f.VolRatio >= 1.5));

        Add(res, "成交量翻倍，价格强势突破", +1,
            "成交量≥前20根均量2倍，收盘突破前高",
            fs.Where(f => f.VolRatio >= 2.0 && f.Close > f.High20Prev && f.Ret1 > 0));

        Add(res, "趋势启动，量价齐升", +1,
            "EMA20>EMA50、收盘站上EMA20，5根涨幅>1 ATR，量能放大",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Close > f.Ema20 && f.Ret5Atr > 1.0
                          && f.VolTrend > 1.15 && f.Rsi > 50 && f.Rsi < 78));

        Add(res, "均线全面多头，趋势线同步向上", +1,
            "EMA20>EMA50>EMA100>EMA200，EMA20 上行，回归斜率向上",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Ema50 > f.Ema100 && f.Ema100 > f.Ema200
                          && f.Close > f.Ema20 && f.Ema20 > f.Ema20Prev && f.Slope20 > 0
                          && f.Rsi >= 50 && f.Rsi <= 80));

        Add(res, "均线多头，波动保持很低", +1,
            "EMA20>EMA50>EMA100，ATR% 处于扫描池最低 35%",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Ema50 > f.Ema100 && f.Close > f.Ema20
                          && f.AtrRank <= 0.35));

        Add(res, "多头趋势，缩量窄幅蓄势", +1,
            "均线多头，最近8根振幅≤4 ATR，量比<0.8",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Ema50 > f.Ema100 && f.Close > f.Ema20
                          && f.Range8Atr <= 4.0 && f.VolRatio < 0.8));

        Add(res, "量幅双缩，高度压缩蓄势", 0,
            "布林带宽处于最近100根最低 20%，量比<0.8",
            fs.Where(f => f.BbWidthPct <= 0.20 && f.VolRatio < 0.8));

        Add(res, "资金吸筹，量增价稳蓄势", +1,
            "近3根量能高于前10根，5根涨跌在 ±0.6 ATR 内，收盘在区间中上部",
            fs.Where(f => f.VolTrend >= 1.25 && Math.Abs(f.Ret5Atr) <= 0.6 && f.Close > f.Ema20
                          && f.Close > f.Low20Prev + (f.High20Prev - f.Low20Prev) * 0.4));

        Add(res, "深度超卖反弹，量能平淡", +1,
            "RSI≤30 且收涨，量比≤1.0",
            fs.Where(f => f.Rsi <= 30 && f.Ret1 > 0 && f.VolRatio <= 1.0));

        Add(res, "深度超卖后，放量反弹", +1,
            "RSI≤30 且收涨，量比≥1.3",
            fs.Where(f => f.Rsi <= 30 && f.Ret1 > 0 && f.VolRatio >= 1.3));

        Add(res, "趋势转弱，RSI仍处超买", -1,
            "RSI≥70，收盘跌破 EMA20，EMA20 拐头向下",
            fs.Where(f => f.Rsi >= 70 && f.Close < f.Ema20 && f.Ema20 < f.Ema20Prev));

        Add(res, "跌破中轨，趋势线同步转弱", -1,
            "收盘跌破布林中轨（前一根还在中轨上），EMA20 下行",
            fs.Where(f => f.Close < f.BbMid && f.PrevClose >= f.BbMidPrev && f.Ema20 < f.Ema20Prev));

        Add(res, "KDJ金叉，价格温和上行", +1,
            "KDJ 金叉，J<85，5根涨幅 0.2~1.5 ATR",
            fs.Where(f => f.K > f.D && f.KPrev <= f.DPrev && f.J < 85
                          && f.Ret5Atr >= 0.2 && f.Ret5Atr <= 1.5));

        Add(res, "KDJ与MACD转弱，回落压力增加", -1,
            "KDJ 走弱且 MACD 柱为负并继续缩短",
            fs.Where(f => f.K < f.D && f.MacdHist < 0 && f.MacdHist < f.MacdHistPrev
                          && (f.K < f.KPrev || f.D < f.DPrev)));

        Add(res, "MACD金叉，SAR上行、振幅适中", +1,
            "MACD 柱由负转正，收盘在 SAR 上方，ATR% 处于中间 60%",
            fs.Where(f => f.MacdHist > 0 && f.MacdHistPrev <= 0 && f.Close > f.Sar
                          && f.AtrRank >= 0.20 && f.AtrRank <= 0.80));

        Add(res, "缩量上涨，动能减弱", 0,
            "5根涨幅>0.5 ATR 但量比<0.7，MACD 柱缩短",
            fs.Where(f => f.Ret5Atr > 0.5 && f.VolRatio < 0.7 && f.MacdHist < f.MacdHistPrev));

        Add(res, "下行趋势中，量能明显萎缩", -1,
            "EMA20<EMA50<EMA100，收盘低于 EMA20，量比<0.6",
            fs.Where(f => f.Ema20 < f.Ema50 && f.Ema50 < f.Ema100 && f.Close < f.Ema20
                          && f.VolRatio < 0.6));

        Add(res, "负资金费率，空头持续加仓", +1,
            "资金费率≤-0.03%/期，价格在 EMA20 下方且 5 根下跌（反向拥挤，仅参考）",
            fs.Where(f => f.Funding <= -0.0003 && f.Close < f.Ema20 && f.Ret5Atr < 0));

        Add(res, "主动买盘强势，均线维持多头", +1,
            "近5根主动买入量占比≥55%，EMA20>EMA50，收盘站上 EMA20（量价近似）",
            fs.Where(f => f.TakerBuyRatio >= 0.55 && f.Ema20 > f.Ema50 && f.Close > f.Ema20
                          && f.Ret5Atr > 0.4));

        Add(res, "小市值爆发，放量启动走强", +1,
            "24h 成交额处于扫描池最低 35%，收盘突破前高，量比≥2（成交额代理，不是市值）",
            fs.Where(f => f.QuoteVolRank <= 0.35 && f.Close > f.High20Prev && f.VolRatio >= 2.0));

        Add(res, "多重信号显示趋势转弱", -1,
            "收盘<EMA20<EMA50，MACD 柱为负，KDJ 死叉，RSI<50",
            fs.Where(f => f.Close < f.Ema20 && f.Ema20 < f.Ema50 && f.MacdHist < 0
                          && f.K < f.D && f.Rsi < 50));

        Add(res, "量价共振，趋势健康向上", +1,
            "EMA20>EMA50，5根涨幅>0.8 ATR，量能高于前10根，RSI 52~75",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Ret5Atr > 0.8 && f.VolTrend > 1.15
                          && f.Rsi >= 52 && f.Rsi <= 75));

        Add(res, "温和上涨，均线维持多头", +1,
            "EMA20>EMA50>EMA100，5根涨幅 0.2~1.2 ATR，量比 0.6~1.5，RSI 52~75",
            fs.Where(f => f.Ema20 > f.Ema50 && f.Ema50 > f.Ema100
                          && f.Ret5Atr >= 0.2 && f.Ret5Atr <= 1.2
                          && f.VolRatio >= 0.6 && f.VolRatio <= 1.5
                          && f.Rsi >= 52 && f.Rsi <= 75));

        Add(res, "横盘放量，突破动能增强", +1,
            "前20根振幅≤5%，收盘在前高附近，近3根量能高于前10根",
            fs.Where(f => f.Range20Pct <= 0.05 && f.Close >= f.High20Prev * 0.98 && f.VolTrend > 1.2));

        return res;
    }

    private sealed class Vote
    {
        public readonly List<string> Bull = new();
        public readonly List<string> Bear = new();
    }

    /// <summary>
    /// 把命中结果合成「快捷选标」策略信号：
    /// 同一币种多空规则打架时按命中条数取多数；每轮取前 maxSignals 个（命中条数、24h成交额排序）。
    /// 入场=最后一根收盘、止损=1.5×ATR、目标=2R。全量命中仍保留在结果里给页签展示。
    /// </summary>
    public static List<ScanSignal> ToSignals(IReadOnlyList<ScreenerResult> results,
        IReadOnlyList<MarketSnapshot> universe, int maxSignals = 5)
    {
        var votes = new Dictionary<string, Vote>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in results)
        {
            if (r.Direction == 0) continue;
            foreach (var m in r.Matches)
            {
                if (!votes.TryGetValue(m.Symbol, out var v))
                {
                    v = new Vote();
                    votes[m.Symbol] = v;
                }
                if (r.Direction > 0) v.Bull.Add(r.Name);
                else v.Bear.Add(r.Name);
            }
        }

        var bySymbol = new Dictionary<string, MarketSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in universe) bySymbol[s.Symbol] = s;

        var cand = new List<(ScanSignal Sig, int Count, double Vol)>();
        foreach (var kv in votes)
        {
            var v = kv.Value;
            if (v.Bull.Count == v.Bear.Count) continue;   // 多空票数相同 → 不产生方向信号
            int dir = v.Bull.Count > v.Bear.Count ? 1 : -1;
            if (!bySymbol.TryGetValue(kv.Key, out var snap) || snap.Bars.Count < 20) continue;

            double close = snap.Bars[^1].Close;
            double atr = Indicators.Atr(snap.Bars, 14);
            if (close <= 0 || atr <= 0) continue;
            double stop = dir > 0 ? close - 1.5 * atr : close + 1.5 * atr;
            double risk = Math.Abs(close - stop);
            if (risk <= 0) continue;
            double target = dir > 0 ? close + 2 * risk : close - 2 * risk;

            var rules = dir > 0 ? v.Bull : v.Bear;
            int count = Math.Max(v.Bull.Count, v.Bear.Count);
            string ruleText = string.Join("、", rules.Distinct().Take(4));
            if (rules.Count > 4) ruleText += " 等";

            var sig = new ScanSignal
            {
                BarTime = snap.Bars[^1].Time,
                Symbol = snap.Symbol,
                Direction = dir,
                Strategy = "快捷选标",
                Entry = close,
                Stop = stop,
                Target = target,
                Rr = 2.0,
                Reason = $"命中 {count} 条快捷选标：{ruleText} · 止损 1.5×ATR / 2R",
            };
            cand.Add((sig, count, snap.QuoteVolume24h));
        }

        return cand.OrderByDescending(c => c.Count)
            .ThenByDescending(c => c.Vol)
            .Take(Math.Max(1, maxSignals))
            .Select(c => c.Sig)
            .ToList();
    }

    private static void Add(List<ScreenerResult> res, string name, int dir, string desc, IEnumerable<F> hits)
    {
        var matches = hits
            .OrderByDescending(f => f.S.QuoteVolume24h)
            .Select(f => new ScreenerMatch
            {
                Symbol = f.S.Symbol,
                ChangePct = f.S.Change24hPct,
                Detail = $"量比 {f.VolRatio:0.0} · RSI {f.Rsi:0} · ATR {f.AtrPct * 100:0.0}%",
            })
            .ToList();
        if (matches.Count == 0) return;
        res.Add(new ScreenerResult { Name = name, Direction = dir, Desc = desc, Matches = matches });
    }

    private static F? Build(MarketSnapshot s)
    {
        var b = s.Bars;
        int n = b.Count;
        if (n < 120) return null;

        double close = b[n - 1].Close;
        if (close <= 0) return null;

        var c = new double[n];
        for (int i = 0; i < n; i++) c[i] = b[i].Close;

        var ema20 = Indicators.Ema(c, 20);
        var ema50 = Indicators.Ema(c, 50);
        var ema100 = Indicators.Ema(c, 100);
        var ema200 = Indicators.Ema(c, 200);
        var rsi = Indicators.Rsi(c, 14);
        var atrArr = Indicators.AtrArray(b, 14);
        var macd = Indicators.Macd(c);
        var kdj = Indicators.Kdj(b);
        var sar = Indicators.Sar(b);

        double atr = atrArr[n - 1];
        if (atr <= 0) return null;

        double hh = double.MinValue, ll = double.MaxValue;
        double avgVol20 = 0;
        for (int i = n - 21; i <= n - 2; i++)
        {
            hh = Math.Max(hh, b[i].High);
            ll = Math.Min(ll, b[i].Low);
            avgVol20 += b[i].Volume;
        }
        avgVol20 /= 20;

        double vol3 = 0, vol10 = 0;
        for (int i = n - 3; i <= n - 1; i++) vol3 += b[i].Volume;
        for (int i = n - 13; i <= n - 4; i++) vol10 += b[i].Volume;
        vol3 /= 3;
        vol10 /= 10;

        double rh = double.MinValue, rl = double.MaxValue;
        for (int i = n - 8; i <= n - 1; i++)
        {
            rh = Math.Max(rh, b[i].High);
            rl = Math.Min(rl, b[i].Low);
        }

        double taker = 0, totalVol = 0;
        for (int i = n - 5; i <= n - 1; i++)
        {
            taker += b[i].TakerBuyVolume;
            totalVol += b[i].Volume;
        }

        double bbMid = Mean(c, n - 20, 20);
        double bbMidPrev = Mean(c, n - 21, 20);
        double curWidth = Bandwidth(c, n - 1);
        int wider = 0, total = 0;
        for (int i = Math.Max(20, n - 100); i <= n - 1; i++)
        {
            total++;
            if (Bandwidth(c, i) <= curWidth) wider++;
        }

        // 最近20根收盘的线性回归斜率（按收盘价归一化）
        double mx = 9.5, my = Mean(c, n - 20, 20), num = 0, den = 0;
        for (int k = 0; k < 20; k++)
        {
            double x = k - mx;
            num += x * (c[n - 20 + k] - my);
            den += x * x;
        }
        double slope = den > 0 ? num / den : 0;

        return new F
        {
            S = s,
            Close = close,
            PrevClose = c[n - 2],
            Ret1 = c[n - 2] > 0 ? c[n - 1] / c[n - 2] - 1 : 0,
            Ret5Atr = (c[n - 1] - c[n - 6]) / atr,
            Ema20 = ema20[n - 1],
            Ema50 = ema50[n - 1],
            Ema100 = ema100[n - 1],
            Ema200 = ema200[n - 1],
            Ema20Prev = ema20[n - 2],
            Rsi = rsi[n - 1],
            RsiPrev = rsi[n - 2],
            Atr = atr,
            AtrPct = atr / close,
            VolRatio = b[n - 1].Volume / Math.Max(avgVol20, 1e-12),
            VolTrend = vol3 / Math.Max(vol10, 1e-12),
            High20Prev = hh,
            Low20Prev = ll,
            Range20Pct = (hh - ll) / close,
            Range8Atr = (rh - rl) / atr,
            MacdHist = macd.Hist[n - 1],
            MacdHistPrev = macd.Hist[n - 2],
            K = kdj.K[n - 1],
            D = kdj.D[n - 1],
            J = kdj.J[n - 1],
            KPrev = kdj.K[n - 2],
            DPrev = kdj.D[n - 2],
            Sar = sar[n - 1],
            BbMid = bbMid,
            BbMidPrev = bbMidPrev,
            BbWidthPct = total > 0 ? (double)wider / total : 1,
            TakerBuyRatio = totalVol > 0 ? taker / totalVol : -1,
            Slope20 = slope / close,
            Funding = s.FundingRate,
        };
    }

    private static double Mean(double[] c, int from, int count)
    {
        double s = 0;
        for (int i = from; i < from + count; i++) s += c[i];
        return s / count;
    }

    /// <summary>布林带宽：(上轨-下轨)/中轨 = 4×标准差/均值。</summary>
    private static double Bandwidth(double[] c, int idx)
    {
        int from = idx - 19;
        double mean = Mean(c, from, 20);
        if (mean <= 0) return 0;
        double sq = 0;
        for (int i = from; i <= idx; i++)
        {
            double d = c[i] - mean;
            sq += d * d;
        }
        double sd = Math.Sqrt(sq / 20);
        return 4 * sd / mean;
    }
}
