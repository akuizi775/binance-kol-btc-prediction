namespace FuturesRadar;

/// <summary>KlineWatch 原版「AI 推荐」的一条结果（多周期形态 + 历史胜率加权）。</summary>
public sealed class KwAiPick
{
    public string Symbol = "";
    public int Dir;                 // +1 多 / -1 空 / 0 观望
    public int Confidence;          // 0..100
    public double Score;            // 加权分数
    public string Tf15 = "", Tf1h = "", Tf4h = "";
    public string Reason = "";
    public double Price;
}

/// <summary>
/// 复刻 KlineWatch 的 AI 推荐：15m / 1h / 4h 形态分数加权，
/// 权重 0.30 / 0.35 / 0.35，分数绝对值 ≥ 0.08 才给方向。
/// 合并版用 Gate 现货 K 线（与 KlineWatch 独立版一致）。
/// </summary>
public static class KlineWatchAi
{
    public static readonly string[] Timeframes = { "15m", "1h", "4h" };
    public static readonly double[] Weights = { 0.30, 0.35, 0.35 };
    public const double Threshold = 0.08;
    public const string DataSource = "Gate现货";

    public static async Task<List<KwAiPick>> AnalyzeAsync(GateSpot spot, IReadOnlyList<string> symbols, CancellationToken ct)
    {
        var picks = new List<KwAiPick>();
        var output = new System.Collections.Concurrent.ConcurrentBag<KwAiPick>();
        using var sem = new SemaphoreSlim(4);

        await Task.WhenAll(symbols.Select(async sym =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var data = new List<Kline>?[3];
                for (int i = 0; i < 3; i++)
                    data[i] = await spot.GetClosedKlinesAsync(sym, Timeframes[i], 300, ct);
                output.Add(AnalyzeSymbol(sym, data));
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // 单个币失败不影响其它币
            }
            finally { sem.Release(); }
        }));

        picks.AddRange(output.OrderByDescending(p => Math.Abs(p.Score)));
        return picks;
    }

    /// <summary>用预先取好的 15m/1h/4h K 线算一条推荐（也方便本地回放测试）。</summary>
    public static KwAiPick AnalyzeSymbol(string sym, IReadOnlyList<List<Kline>?> tfBars)
    {
        var tfTxt = new string[3];
        var contrib = new double[3];
        double price = 0;

        for (int i = 0; i < 3; i++)
        {
            var bars = i < tfBars.Count ? tfBars[i] : null;
            if (bars is null || bars.Count < 30)
            {
                tfTxt[i] = "无数据";
                continue;
            }
            var r = PatternEngine.Analyze(sym, Timeframes[i], bars);
            if (r.Price > 0) price = r.Price;
            contrib[i] = r.Direction * (r.Confidence / 100.0) * Weights[i];

            string names = string.Join("、", r.Latest.Take(2).Select(h => h.Name));
            string dirTxt = r.Direction > 0 ? "多" : r.Direction < 0 ? "空" : "中";
            tfTxt[i] = names.Length > 0
                ? $"{dirTxt}{r.Confidence}% {names}"
                : $"{dirTxt}{r.Confidence}%";
        }

        double score = contrib.Sum();
        int conf = (int)Math.Round(Math.Min(100, Math.Abs(score) * 100));
        int dir = Math.Abs(score) >= Threshold ? (score > 0 ? 1 : -1) : 0;
        if (dir == 0) conf = Math.Min(conf, 3);

        return new KwAiPick
        {
            Symbol = sym,
            Dir = dir,
            Confidence = conf,
            Score = score,
            Tf15 = tfTxt[0],
            Tf1h = tfTxt[1],
            Tf4h = tfTxt[2],
            Reason = $"15m：{tfTxt[0]}；1h：{tfTxt[1]}；4h：{tfTxt[2]}",
            Price = price,
        };
    }
}
