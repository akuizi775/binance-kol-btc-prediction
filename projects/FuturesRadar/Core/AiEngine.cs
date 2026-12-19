namespace FuturesRadar;

/// <summary>AI 综合给每个方法学出来的权重与依据（给「AI综合」页签展示）。</summary>
public sealed class AiMethodWeight
{
    public string Method = "";
    public double Weight;          // 归一化到 7 个方法总和为 1
    public bool Active;            // 本轮是否勾选/参与
    public int PriorSamples = 20;
    public double PriorMeanR;
    public int RecentSamples;      // 最近窗口里已记录的模拟平仓笔数
    public double RecentMeanR;     // 最近模拟平仓平均净 R
    public double ShrunkMeanR;     // 先验 + 最近样本收缩后的均值 R
}

/// <summary>
/// 轻量自适应集成（不是大模型）：
/// 1) 每个方法的历史先验来自 2026-12-16 的 1h 大样本回测；
/// 2) 模拟盘每平一笔（SimClose 有 Strategy/RNet）就把它计入该方法的最近样本；
/// 3) 权重 = exp(8 × 收缩平均R)，越近期/越多的样本影响越大；
/// 4) 同一币种同一方向至少 2 个方法同意、且按当前勾选方法归一后的权重和 ≥30%，才出 AI综合信号。
/// 只整合当前勾选的方法；权重学习只使用模拟盘平仓（实盘平仓没有本地策略归属）。
/// </summary>
public static class AiEngine
{
    public const int RecentWindow = 60;
    public const int PriorSamples = 60;     // 先验 60 笔，避免几笔模拟平仓就把权重拉飞
    public const double Exponent = 6.0;
    public const double MaxWeight = 0.35;   // 单方法权重上限（先验/早期样本容易过拟合）
    public const double ConfidenceThreshold = 0.30;
    public const int MinAgreeing = 2;
    public const int MaxSignalsPerRound = 5;

    // 先验均值 R 来自 docs/reliability-1h.md 的 1h、前30名、28天样本。
    private static readonly (string Method, double PriorMeanR)[] Definitions =
    {
        ("趋势突破", +0.02),
        ("均线回踩", -0.02),
        ("RSI反转", 0.00),
        ("资金费率", 0.00),       // 缺历史费率，先验中性
        ("K线形态", -0.01),
        ("快捷选标", -0.04),
        ("量化策略", -0.16),
    };

    public static readonly string[] Methods = Definitions.Select(d => d.Method).ToArray();

    /// <summary>界面/说明里给 K线形态 加上 KlineWatch 来源标记。</summary>
    public static string MethodLabel(string method) => method == "K线形态" ? "KlineWatch" : method;

    public static List<AiMethodWeight> ComputeWeights(IReadOnlyList<SimClose> closed, ISet<string> activeMethods)
    {
        var result = new List<AiMethodWeight>();
        foreach (var (method, prior) in Definitions)
        {
            var recent = closed
                .Where(c => string.Equals(c.Strategy, method, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.ClosedAt)
                .ToList();
            int n = Math.Min(RecentWindow, recent.Count);
            var window = recent.Skip(recent.Count - n).ToList();
            double recentMean = n > 0 ? window.Average(c => (double)c.RNet) : 0;
            double shrunk = (PriorSamples * prior + n * recentMean) / (PriorSamples + n);
            shrunk = Math.Clamp(shrunk, -0.25, 0.25);

            result.Add(new AiMethodWeight
            {
                Method = method,
                Active = activeMethods.Contains(method),
                PriorSamples = PriorSamples,
                PriorMeanR = prior,
                RecentSamples = n,
                RecentMeanR = recentMean,
                ShrunkMeanR = shrunk,
                Weight = Math.Exp(Exponent * shrunk),
            });
        }

        double sum = result.Sum(x => x.Weight);
        if (sum > 0)
            foreach (var x in result) x.Weight /= sum;
        CapNormalize(result, MaxWeight);
        return result;
    }

    /// <summary>单方法权重上限：超出的权重按比例分给其余方法，直到都 ≤ cap。</summary>
    private static void CapNormalize(List<AiMethodWeight> list, double cap)
    {
        for (int iter = 0; iter < 60; iter++)
        {
            double excess = 0;
            bool any = false;
            foreach (var x in list)
            {
                if (x.Weight > cap + 1e-12)
                {
                    excess += x.Weight - cap;
                    x.Weight = cap;
                    any = true;
                }
            }
            if (!any) break;

            double free = list.Where(x => x.Weight < cap - 1e-12).Sum(x => x.Weight);
            if (free <= 1e-15)
            {
                var freeItems = list.Where(x => x.Weight < cap - 1e-12).ToList();
                if (freeItems.Count == 0) break;
                foreach (var x in freeItems) x.Weight += excess / freeItems.Count;
            }
            else
            {
                foreach (var x in list)
                    if (x.Weight < cap - 1e-12) x.Weight += excess * x.Weight / free;
            }
        }

        double sum = list.Sum(x => x.Weight);
        if (sum > 0)
            foreach (var x in list) x.Weight /= sum;
    }

    /// <summary>
    /// 把本轮所有方法信号按学出来的权重做加权投票。返回通过门槛的「AI综合」信号（最多 5 个/轮）。
    /// 几何（入场/止损/目标）取支持该方法中权重最高的那条原始信号。
    /// </summary>
    public static List<ScanSignal> BuildSignals(IReadOnlyList<ScanSignal> rawSignals,
        IReadOnlyList<AiMethodWeight> weights)
    {
        var byMethod = weights.ToDictionary(w => w.Method, StringComparer.OrdinalIgnoreCase);
        double denom = weights.Where(w => w.Active).Sum(w => w.Weight);
        if (denom <= 1e-12) return new List<ScanSignal>();

        var candidates = new List<(ScanSignal Signal, double Confidence)>();

        foreach (var g in rawSignals
                     .Where(s => s.Strategy != "AI综合" && byMethod.ContainsKey(s.Strategy))
                     .GroupBy(s => s.Symbol, StringComparer.OrdinalIgnoreCase))
        {
            var picks = new List<(ScanSignal? Signal, double Confidence)>();
            foreach (int dir in new[] { +1, -1 })
            {
                var supporters = g
                    .Where(s => s.Direction == dir && byMethod[s.Strategy].Active)
                    .GroupBy(s => s.Strategy, StringComparer.OrdinalIgnoreCase)
                    .Select(grp =>
                    {
                        var sig = grp.First();
                        return (Signal: sig, Weight: byMethod[grp.Key].Weight);
                    })
                    .OrderByDescending(x => x.Weight)
                    .ToList();

                double weightSum = supporters.Sum(x => x.Weight);
                double confidence = Math.Min(1.0, weightSum / denom);
                if (supporters.Count >= MinAgreeing && confidence >= ConfidenceThreshold)
                    picks.Add((supporters[0].Signal, confidence));
                else
                    picks.Add((null, 0));   // 占位：该方向不达标
            }

            double bullConf = picks[0].Signal is not null ? picks[0].Confidence : 0;
            double bearConf = picks[1].Signal is not null ? picks[1].Confidence : 0;
            if (bullConf <= 0 && bearConf <= 0) continue;
            if (Math.Abs(bullConf - bearConf) < 1e-12) continue;   // 两个方向打平 → 不选

            int chosenDir = bullConf > bearConf ? +1 : -1;
            double chosenConf = Math.Max(bullConf, bearConf);
            var baseSig = chosenDir > 0 ? picks[0].Signal : picks[1].Signal;
            if (baseSig is null) continue;

            // 依据：支持该方向的方法名（按权重排序）
            var names = g.Where(s => s.Direction == chosenDir && byMethod[s.Strategy].Active)
                .GroupBy(s => s.Strategy, StringComparer.OrdinalIgnoreCase)
                .Select(grp => (Method: grp.Key, Weight: byMethod[grp.Key].Weight))
                .OrderByDescending(x => x.Weight)
                .Select(x => MethodLabel(x.Method))
                .ToList();

            candidates.Add((new ScanSignal
            {
                BarTime = baseSig.BarTime,
                Symbol = baseSig.Symbol,
                Direction = chosenDir,
                Strategy = "AI综合",
                Entry = baseSig.Entry,
                Stop = baseSig.Stop,
                Target = baseSig.Target,
                Rr = baseSig.Rr,
                Reason = $"AI综合：{string.Join("+", names)} · 共识 {chosenConf:P0}（≥{MinAgreeing}个方法且权重≥{ConfidenceThreshold:P0}）· 几何来自 {MethodLabel(baseSig.Strategy)}",
            }, chosenConf));
        }

        return candidates
            .OrderByDescending(c => c.Confidence)
            .Take(MaxSignalsPerRound)
            .Select(c => c.Signal)
            .ToList();
    }
}
