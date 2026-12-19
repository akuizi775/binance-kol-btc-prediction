namespace FuturesRadar;

/// <summary>对一组 K 线预计算好的指标（实盘看最后一根 / 回测逐根都用它）。</summary>
public sealed class StrategyContext
{
    public List<Kline> Bars = new();
    public double[] Ema20 = Array.Empty<double>();
    public double[] Ema50 = Array.Empty<double>();
    public double[] Ema100 = Array.Empty<double>();
    public double[] Rsi = Array.Empty<double>();
    public double[] Atr = Array.Empty<double>();
    public PatternSeries? Patterns;     // 仅当开启 K线形态 策略时构建

    public static StrategyContext Build(List<Kline> bars, bool withPatterns = false)
    {
        int n = bars.Count;
        var closes = new double[n];
        for (int i = 0; i < n; i++) closes[i] = bars[i].Close;

        return new StrategyContext
        {
            Bars = bars,
            Ema20 = Indicators.Ema(closes, 20),
            Ema50 = Indicators.Ema(closes, 50),
            Ema100 = Indicators.Ema(closes, 100),
            Rsi = Indicators.Rsi(closes, 14),
            Atr = Indicators.AtrArray(bars, 14),
            Patterns = withPatterns ? PatternEngine.BuildSeries(bars) : null,
        };
    }
}

/// <summary>
/// 四个规则透明、可解释的合约机会策略。
/// Evaluate(...) 看最后一根已收完的 K 线；
/// EvaluateAt(...) 看指定下标的 K 线——回测用它逐根回放，规则与实盘完全一致。
/// </summary>
public static class Strategies
{
    public static List<ScanSignal> Evaluate(string symbol, List<Kline> b, StrategyOptions o, double fundingRate)
    {
        var res = new List<ScanSignal>();
        if (b.Count < 120) return res;
        var ctx = StrategyContext.Build(b, o.Pattern);
        return EvaluateAt(symbol, ctx, b.Count - 1, o, fundingRate);
    }

    public static List<ScanSignal> EvaluateAt(string symbol, StrategyContext ctx, int i, StrategyOptions o, double fundingRate)
    {
        var res = new List<ScanSignal>();
        var b = ctx.Bars;
        if (i < 119 || i >= b.Count) return res;

        double atr = ctx.Atr[i];
        if (atr <= 0) return res;

        var last = b[i];
        double close = last.Close;
        double e20v = ctx.Ema20[i], e50v = ctx.Ema50[i], e100v = ctx.Ema100[i];
        double e20prev = ctx.Ema20[i - 1];

        double avgVol = 0;
        for (int k = i - 20; k <= i - 1; k++) avgVol += b[k].Volume;
        avgVol /= 20;

        // ---- 1) 趋势突破：20 根新高 + 均线多头 + 放量 ----
        if (o.Trend)
        {
            double hh = double.MinValue, ll = double.MaxValue;
            for (int k = i - 20; k <= i - 1; k++)
            {
                hh = Math.Max(hh, b[k].High);
                ll = Math.Min(ll, b[k].Low);
            }

            if (close > hh && e20v > e50v && close > e50v && last.Volume >= avgVol * 1.2)
            {
                double risk = 1.5 * atr;
                Add(res, symbol, last, +1, "趋势突破",
                    stop: close - risk, target: close + 2 * risk, entry: close, minRr: o.MinRr,
                    reason: $"突破20根高点 {hh:0.#####} · 量比 {last.Volume / Math.Max(avgVol, 1e-9):0.0} · EMA20>EMA50");
            }
            else if (close < ll && e20v < e50v && close < e50v && last.Volume >= avgVol * 1.2)
            {
                double risk = 1.5 * atr;
                Add(res, symbol, last, -1, "趋势突破",
                    stop: close + risk, target: close - 2 * risk, entry: close, minRr: o.MinRr,
                    reason: $"跌破20根低点 {ll:0.#####} · 量比 {last.Volume / Math.Max(avgVol, 1e-9):0.0} · EMA20<EMA50");
            }
        }

        // ---- 2) 均线回踩：顺势回踩 EMA20 后收回 ----
        if (o.Pullback)
        {
            double lo5 = double.MaxValue, hi5 = double.MinValue;
            for (int k = i - 4; k <= i; k++)
            {
                lo5 = Math.Min(lo5, b[k].Low);
                hi5 = Math.Max(hi5, b[k].High);
            }

            if (e20v > e50v && e50v > e100v
                && last.Low <= e20v + 0.25 * atr && close > e20v && close > last.Open)
            {
                double stop = lo5 - 0.3 * atr;
                if (stop < close)
                    Add(res, symbol, last, +1, "均线回踩", stop, close + 2 * (close - stop), close, o.MinRr,
                        $"回踩EMA20 {e20v:0.#####} 收回 · 多头排列 EMA20>EMA50>EMA100 · EMA20 {(e20v >= e20prev ? "↗" : "↘")}");
            }
            else if (e20v < e50v && e50v < e100v
                && last.High >= e20v - 0.25 * atr && close < e20v && close < last.Open)
            {
                double stop = hi5 + 0.3 * atr;
                if (stop > close)
                    Add(res, symbol, last, -1, "均线回踩", stop, close - 2 * (stop - close), close, o.MinRr,
                        $"反抽EMA20 {e20v:0.#####} 被打回 · 空头排列 EMA20<EMA50<EMA100 · EMA20 {(e20v >= e20prev ? "↗" : "↘")}");
            }
        }

        // ---- 3) RSI 反转：超买/超卖 + 反转 K 线 ----
        if (o.Rsi)
        {
            double lo5 = double.MaxValue, hi5 = double.MinValue;
            for (int k = i - 4; k <= i; k++)
            {
                lo5 = Math.Min(lo5, b[k].Low);
                hi5 = Math.Max(hi5, b[k].High);
            }

            double r = ctx.Rsi[i];
            if (r < 30 && close > last.Open)
            {
                double stop = lo5 - 0.5 * atr;
                if (stop < close)
                    Add(res, symbol, last, +1, "RSI反转", stop, close + 2 * (close - stop), close, o.MinRr,
                        $"RSI {r:0.0} 超卖 + 阳线反转");
            }
            else if (r > 70 && close < last.Open)
            {
                double stop = hi5 + 0.5 * atr;
                if (stop > close)
                    Add(res, symbol, last, -1, "RSI反转", stop, close - 2 * (stop - close), close, o.MinRr,
                        $"RSI {r:0.0} 超买 + 阴线反转");
            }
        }

        // ---- 4) 资金费率拥挤：费率极端 + 区间两端 ----
        if (o.Funding && Math.Abs(fundingRate) >= o.FundingThreshold)
        {
            double hi40 = double.MinValue, lo40 = double.MaxValue;
            for (int k = i - 39; k <= i; k++)
            {
                hi40 = Math.Max(hi40, b[k].High);
                lo40 = Math.Min(lo40, b[k].Low);
            }
            double pos = hi40 > lo40 ? (close - lo40) / (hi40 - lo40) : 0.5;
            string f = $"{fundingRate * 100:+0.###;-0.###;0}%/期";

            if (fundingRate > 0 && pos > 0.75)
            {
                double risk = 2 * atr;
                Add(res, symbol, last, -1, "资金费率", close + risk, close - 2 * risk, close, o.MinRr,
                    $"费率 {f} 多头拥挤 · 区间上位 {pos:P0}");
            }
            else if (fundingRate < 0 && pos < 0.25)
            {
                double risk = 2 * atr;
                Add(res, symbol, last, +1, "资金费率", close - risk, close + 2 * risk, close, o.MinRr,
                    $"费率 {f} 空头拥挤 · 区间下位 {pos:P0}");
            }
        }

        // ---- 5) K线形态：KlineWatch 的 26 种形态（规则近似 + 历史胜率/置信度） ----
        if (o.Pattern && ctx.Patterns is not null)
        {
            var pr = ctx.Patterns.At(i);
            if (pr.Direction != 0 && pr.Confidence >= (int)Math.Round(o.PatternMinConfidence))
            {
                int dir = pr.Direction;
                double lo5 = double.MaxValue, hi5 = double.MinValue;
                for (int k = i - 4; k <= i; k++)
                {
                    lo5 = Math.Min(lo5, b[k].Low);
                    hi5 = Math.Max(hi5, b[k].High);
                }

                // 结构止损：做多 = 近 5 根低点 - 0.3 ATR；做空 = 近 5 根高点 + 0.3 ATR
                double stop = dir > 0 ? lo5 - 0.3 * atr : hi5 + 0.3 * atr;
                double risk = Math.Abs(close - stop);
                if (risk > 0)
                {
                    var support = pr.Latest.Where(h => h.Dir == dir).ToList();
                    string names = string.Join("、", support.Select(h => h.Name).Distinct());

                    double wrSum = 0;
                    int samples = 0;
                    foreach (var h in support)
                    {
                        if (h.Count <= 0) continue;
                        wrSum += h.WinRate * h.Count;
                        samples += h.Count;
                    }
                    string wrText = samples > 0
                        ? $"加权历史胜率 {wrSum / samples:P0}（{samples} 个样本）"
                        : "无历史样本";

                    double target = dir > 0 ? close + 2 * risk : close - 2 * risk;
                    Add(res, symbol, last, dir, "K线形态", stop, target, close, o.MinRr,
                        $"形态 {names} · 置信度 {pr.Confidence}% · {wrText} · 止损近5根{(dir > 0 ? "低" : "高")}点±0.3ATR");
                }
            }
        }

        return res;
    }

    private static void Add(List<ScanSignal> res, string symbol, Kline bar, int dir, string strategy,
        double stop, double target, double entry, double minRr, string reason)
    {
        if (dir > 0 && !(stop < entry && target > entry)) return;
        if (dir < 0 && !(stop > entry && target < entry)) return;

        double risk = Math.Abs(entry - stop);
        if (risk <= 0) return;
        double rr = Math.Abs(target - entry) / risk;
        if (rr < minRr - 1e-9) return;

        res.Add(new ScanSignal
        {
            BarTime = bar.Time,
            Symbol = symbol,
            Direction = dir,
            Strategy = strategy,
            Entry = entry,
            Stop = stop,
            Target = target,
            Rr = rr,
            Reason = reason,
        });
    }
}
