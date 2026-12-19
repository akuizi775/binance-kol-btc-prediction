using System;
using System.Collections.Generic;
using System.Linq;

namespace PredictionBacktester;

/// <summary>Grades predictions against bars and aggregates author accuracy.</summary>
public static class Evaluator
{
    /// <summary>First bar index whose time is at or after <paramref name="t"/>.</summary>
    private static int LowerBound(List<Bar> bars, DateTime t)
    {
        int lo = 0, hi = bars.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (bars[mid].Time < t) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public static List<PredictionOutcome> Evaluate(List<Prediction> preds, List<Bar> bars,
                                                   out List<string> warnings,
                                                   string? onlySymbol = null)
    {
        // 单币种入口：包装成字典走多币种逻辑
        var map = new Dictionary<string, List<Bar>>(StringComparer.OrdinalIgnoreCase);
        if (bars.Count > 0)
            map[onlySymbol ?? "BTCUSDT"] = bars;
        return Evaluate(preds, map, out warnings, onlySymbol);
    }

    /// <summary>
    /// 多币种版：每条预测按自己的 Symbol 找对应行情。
    /// 找不到行情才记 no_symbol，不再一棍子把非主币全跳过。
    /// </summary>
    public static List<PredictionOutcome> Evaluate(List<Prediction> preds,
                                                   Dictionary<string, List<Bar>> barsBySymbol,
                                                   out List<string> warnings,
                                                   string? fallbackSymbol = null)
    {
        warnings = new List<string>();
        var outcomes = new List<PredictionOutcome>();

        if (barsBySymbol.Count == 0 || barsBySymbol.All(kv => kv.Value.Count < 2))
        {
            warnings.Add("行情数据不足，无法验证");
            return outcomes;
        }

        int skippedSymbol = 0, noBars = 0;
        foreach (var p in preds)
        {
            var o = new PredictionOutcome { P = p };

            // 按预测自己的币种找行情；找不到就用主币（兼容老数据）
            List<Bar>? bars = null;
            var sym = (p.Symbol ?? "").Trim().ToUpperInvariant();
            if (sym.Length > 0 && barsBySymbol.TryGetValue(sym, out var hit) && hit.Count >= 2)
                bars = hit;
            else if (!string.IsNullOrEmpty(fallbackSymbol)
                     && barsBySymbol.TryGetValue(fallbackSymbol, out var fb)
                     && fb.Count >= 2
                     && (sym.Length == 0 || sym == "BTCUSDT"))
                bars = fb;   // 只对没写币种或写 BTC 的兜底，别拿 BTC 硬验 ETH

            if (bars is null)
            {
                noBars++;
                o.Verdict = "no_symbol";
                o.Note = $"没有 {p.Symbol} 的行情";
                outcomes.Add(o);
                continue;
            }

            int n = bars.Count;
            int i = LowerBound(bars, p.PublishedAt);
            if (i >= n)
            {
                o.Verdict = "no_data";
                o.Note = "预测发布晚于行情末尾";
                outcomes.Add(o);
                continue;
            }
            if (i < 0) i = 0;

            int available = n - i;
            int horizon = Math.Min(p.HorizonHours, available);
            if (horizon < 1)
            {
                o.Verdict = "no_data";
                o.Note = "没有可用的验证窗口";
                outcomes.Add(o);
                continue;
            }

            double entry = bars[i].Open;
            if (entry <= 0)
            {
                o.Verdict = "no_data";
                o.Note = "入场价无效";
                outcomes.Add(o);
                continue;
            }

            double hi = double.NegativeInfinity, lo = double.PositiveInfinity;
            for (int k = i; k < i + horizon; k++)
            {
                hi = Math.Max(hi, bars[k].High);
                lo = Math.Min(lo, bars[k].Low);
            }
            double exit = bars[i + horizon - 1].Close;

            o.Evaluated = true;
            o.EntryPrice = entry;
            o.ExitPrice = exit;
            o.HorizonUsed = horizon;
            o.MaxFavorablePct = p.Direction > 0
                ? (hi - entry) / entry * 100
                : (entry - lo) / entry * 100;
            o.MaxAdversePct = p.Direction > 0
                ? (lo - entry) / entry * 100
                : (entry - hi) / entry * 100;

            double chg = (entry > 0) ? (exit - entry) / entry : 0;
            o.ReturnPct = chg * 100 * (p.Direction > 0 ? 1 : -1);
            o.DirectionCorrect = p.Direction > 0 ? chg > 0 : chg < 0;
            o.Verdict = o.DirectionCorrect ? "correct" : "wrong";

            outcomes.Add(o);
        }

        if (noBars > 0) warnings.Add($"{noBars} 条预测的币种没有行情，已跳过");
        if (skippedSymbol > 0) warnings.Add($"{skippedSymbol} 条预测的币种与主行情不匹配");

        return outcomes;
    }

    private static List<PredictionOutcome> EvaluateOld(List<Prediction> preds, List<Bar> bars,
                                                       out List<string> warnings,
                                                       string? onlySymbol = null)
    {
        warnings = new List<string>();
        var outcomes = new List<PredictionOutcome>();
        if (bars.Count < 2)
        {
            warnings.Add("行情数据不足，无法验证");
            return outcomes;
        }

        int skippedSymbol = 0;
        foreach (var p in preds)
        {
            var o = new PredictionOutcome { P = p };

            // 行情只有一个币种：不同币种的预测没有对应行情，不能拿别的价格硬验
            if (!string.IsNullOrEmpty(onlySymbol)
                && !string.Equals(p.Symbol, onlySymbol, StringComparison.OrdinalIgnoreCase))
            {
                skippedSymbol++;
                o.Verdict = "no_symbol";
                o.Note = $"没有 {p.Symbol} 的行情（当前只有 {onlySymbol}）";
                outcomes.Add(o);
                continue;
            }

            int i = LowerBound(bars, p.PublishedAt);
            if (i >= bars.Count)
            {
                o.Verdict = "no_data";
                o.Note = "预测发布晚于行情末尾";
                outcomes.Add(o);
                continue;
            }
            if (i < 0) i = 0;

            int available = bars.Count - i;
            int horizon = Math.Min(p.HorizonHours, available);
            if (horizon < 1)
            {
                o.Verdict = "no_data";
                o.Note = "没有可用的验证窗口";
                outcomes.Add(o);
                continue;
            }

            double entry = bars[i].Open;
            if (entry <= 0)
            {
                o.Verdict = "no_data";
                o.Note = "入场价无效";
                outcomes.Add(o);
                continue;
            }

            double hi = double.NegativeInfinity, lo = double.PositiveInfinity;
            for (int k = i; k < i + horizon; k++)
            {
                hi = Math.Max(hi, bars[k].High);
                lo = Math.Min(lo, bars[k].Low);
            }
            double exit = bars[i + horizon - 1].Close;

            o.Evaluated = true;
            o.EntryPrice = entry;
            o.ExitPrice = exit;
            o.ReturnPct = p.Direction * (exit - entry) / entry * 100.0;
            o.DirectionCorrect = p.Direction > 0 ? exit > entry : exit < entry;
            o.MaxFavorablePct = p.Direction > 0
                ? (hi - entry) / entry * 100.0
                : (entry - lo) / entry * 100.0;
            o.MaxAdversePct = p.Direction > 0
                ? (entry - lo) / entry * 100.0
                : (hi - entry) / entry * 100.0;

            if (p.TargetPrice > 0)
                o.TargetHit = p.Direction > 0 ? hi >= p.TargetPrice : lo <= p.TargetPrice;

            if (horizon < p.HorizonHours)
                o.Note = $"窗口截断（{horizon}/{p.HorizonHours}h）";

            o.Verdict = o.TargetHit ? "target_hit" : (o.DirectionCorrect ? "correct" : "wrong");
            outcomes.Add(o);
        }

        if (skippedSymbol > 0)
            warnings.Add($"{skippedSymbol} 条预测的币种没有行情，已跳过（本次只验证 {onlySymbol}）");

        return outcomes;
    }

    public static List<AuthorStat> Aggregate(List<PredictionOutcome> outcomes)
    {
        var map = new Dictionary<(string, string), AuthorStat>();

        foreach (var o in outcomes)
        {
            var key = (o.P.Author, o.P.Platform);
            if (!map.TryGetValue(key, out var stat))
            {
                stat = new AuthorStat
                {
                    Author = o.P.Author,
                    Platform = o.P.Platform,
                    FirstPublished = o.P.PublishedAt,
                    LastPublished = o.P.PublishedAt,
                };
                map[key] = stat;
            }

            stat.Outcomes.Add(o);
            if (o.P.PublishedAt < stat.FirstPublished) stat.FirstPublished = o.P.PublishedAt;
            if (o.P.PublishedAt > stat.LastPublished)
            {
                stat.LastPublished = o.P.PublishedAt;
                stat.Latest = o.P;
            }
        }

        foreach (var stat in map.Values)
        {
            var evaluated = stat.Outcomes.Where(x => x.Evaluated).ToList();
            stat.Total = evaluated.Count;
            stat.Correct = evaluated.Count(x => x.DirectionCorrect);
            stat.TargetHits = evaluated.Count(x => x.TargetHit);
            stat.HitRate = stat.Total > 0 ? (double)stat.Correct / stat.Total : 0.0;
            stat.AvgReturn = evaluated.Count > 0 ? evaluated.Average(x => x.ReturnPct) : 0.0;
            stat.BestReturn = evaluated.Count > 0 ? evaluated.Max(x => x.ReturnPct) : 0.0;
            stat.WorstReturn = evaluated.Count > 0 ? evaluated.Min(x => x.ReturnPct) : 0.0;
            if (stat.Latest is null && stat.Outcomes.Count > 0)
                stat.Latest = stat.Outcomes.OrderByDescending(x => x.P.PublishedAt).First().P;
        }

        return map.Values
            .OrderByDescending(s => s.HitRate)
            .ThenByDescending(s => s.Total)
            .ThenBy(s => s.Author)
            .ToList();
    }

    /// <summary>Simple ranking score: accuracy shrunk toward 0.5 by sample size.</summary>
    public static double Score(AuthorStat s, int priorSamples = 5)
    {
        // Wilson-ish shrinkage so 2/2 does not outrank 8/10
        return (s.Correct + 0.5 * priorSamples) / (s.Total + priorSamples);
    }
}
