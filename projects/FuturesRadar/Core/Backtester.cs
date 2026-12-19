namespace FuturesRadar;

/// <summary>一笔回测交易（信号 K 线收盘产生 → 下一根开盘成交）。</summary>
public sealed class TradeResult
{
    public string Symbol = "";
    public string Strategy = "";
    public int Direction;                  // +1 做多 / -1 做空
    public DateTime EntryTime = DateTime.MinValue;
    public DateTime ExitTime = DateTime.MinValue;
    public double Entry, Exit, Stop, Target;
    public double R, Rgross;               // 净 R / 毛 R
    public string ExitReason = "";         // 止损 / 止盈 / 时间
    public int HoldBars;
}

/// <summary>单个币的回测汇总。</summary>
public sealed class SymbolBacktest
{
    public string Symbol = "";
    public int Trades, Wins, Longs, Shorts;
    public double TotalR, MaxDdR;
    public double GrossProfit, GrossLoss;

    public double WinRate => Trades > 0 ? Wins * 100.0 / Trades : 0;
    public double AvgR => Trades > 0 ? TotalR / Trades : 0;
    public double AvgWin => Wins > 0 ? GrossProfit / Wins : 0;
    public double AvgLoss => (Trades - Wins) > 0 ? -GrossLoss / (Trades - Wins) : 0;
    public double ProfitFactor => GrossLoss > 0 ? GrossProfit / GrossLoss : (GrossProfit > 0 ? double.PositiveInfinity : 0);
}

/// <summary>
/// 用与实盘完全相同的策略规则做历史回测：
/// · 用已收盘 K 线（下标 i）判断信号
/// · 下一根 K 线开盘价成交
/// · 触及止损/目标按止损/止盈；到持有上限按收盘价离场
/// · 同一时间只持一个仓（同币种）
/// · 扣 taker 手续费（默认 0.05% / 单边）
/// </summary>
public static class Backtester
{
    public static List<TradeResult> Run(List<Kline> bars, string symbol, StrategyOptions opts,
        int holdBars, double feeRate = 0.0005, List<Kline>? htfBars = null, bool useHtf = false)
    {
        var res = new List<TradeResult>();
        int n = bars.Count;
        if (n < 122 || holdBars < 0) return res;

        var ctx = StrategyContext.Build(bars, opts.Pattern);
        var htf = useHtf && htfBars is not null && htfBars.Count >= 55 ? BuildHtfBias(htfBars) : null;
        var barStep = n >= 2 ? bars[1].Time - bars[0].Time : TimeSpan.FromMinutes(15);

        int i = 119;
        while (i <= n - 2)
        {
            var sigs = Strategies.EvaluateAt(symbol, ctx, i, opts, fundingRate: 0);
            var sig = sigs
                .OrderBy(s => StrategyRank(s.Strategy))
                .FirstOrDefault();
            if (sig is null) { i++; continue; }

            // 4h 趋势过滤：信号方向必须和 4h（收盘 vs EMA50）一致
            if (htf is not null && htf.Count > 0)
            {
                int bias = BiasAt(htf, bars[i].Time + barStep);
                if (bias != 0 && bias != sig.Direction) { i++; continue; }
            }

            int entryIdx = i + 1;
            double entry = bars[entryIdx].Open;
            double stop = sig.Stop, target = sig.Target;
            int dir = sig.Direction;

            bool valid = dir > 0 ? (stop < entry && target > entry) : (stop > entry && target < entry);
            double risk = Math.Abs(entry - stop);
            if (!valid || risk <= 0) { i++; continue; }

            // holdBars = 0 → 一直持有到止损/止盈（与实盘持仓一致）；>0 → 最多持有这么多根后按收盘离场
            int lastIdx = holdBars <= 0 ? n - 1 : Math.Min(entryIdx + holdBars - 1, n - 1);
            int exitIdx = lastIdx;
            double exit = bars[lastIdx].Close;
            string reason = holdBars <= 0 ? "数据尾" : "时间";

            for (int j = entryIdx; j <= lastIdx; j++)
            {
                var b = bars[j];
                if (dir > 0)
                {
                    if (b.Low <= stop) { exit = stop; reason = "止损"; exitIdx = j; break; }
                    if (b.High >= target) { exit = target; reason = "止盈"; exitIdx = j; break; }
                }
                else
                {
                    if (b.High >= stop) { exit = stop; reason = "止损"; exitIdx = j; break; }
                    if (b.Low <= target) { exit = target; reason = "止盈"; exitIdx = j; break; }
                }
                exitIdx = j;
                exit = b.Close;
            }

            double grossR = (dir > 0 ? exit - entry : entry - exit) / risk;
            double feeR = entry * feeRate * 2 / risk;

            res.Add(new TradeResult
            {
                Symbol = symbol,
                Strategy = sig.Strategy,
                Direction = dir,
                EntryTime = bars[entryIdx].Time,
                ExitTime = bars[exitIdx].Time,
                Entry = entry,
                Exit = exit,
                Stop = stop,
                Target = target,
                R = grossR - feeR,
                Rgross = grossR,
                ExitReason = reason,
                HoldBars = exitIdx - entryIdx + 1,
            });

            i = exitIdx + 1;   // 持仓期间忽略其它信号，平仓后才找下一个
        }

        return res;
    }

    public static SymbolBacktest Summarize(string symbol, List<TradeResult> trades)
    {
        var s = new SymbolBacktest { Symbol = symbol, Trades = trades.Count };
        double cum = 0, peak = 0, maxDd = 0;

        foreach (var t in trades.OrderBy(t => t.EntryTime))
        {
            if (t.R > 0) { s.Wins++; s.GrossProfit += t.R; }
            else { s.GrossLoss += -t.R; }
            if (t.Direction > 0) s.Longs++; else s.Shorts++;
            s.TotalR += t.R;
            cum += t.R;
            if (cum > peak) peak = cum;
            double dd = peak - cum;
            if (dd > maxDd) maxDd = dd;
        }

        s.MaxDdR = maxDd;
        return s;
    }

    public static int StrategyRank(string s) => s switch
    {
        "趋势突破" => 0,
        "均线回踩" => 1,
        "RSI反转" => 2,
        "资金费率" => 3,
        "K线形态" => 4,
        "快捷选标" => 5,
        "量化策略" => 6,
        _ => 9,
    };

    /// <summary>4h 收盘 vs EMA50 的偏向（1 多 / -1 空），按 4h 收盘时间排好。</summary>
    public static List<(DateTime CloseTime, int Bias)> BuildHtfBias(List<Kline> htf)
    {
        var list = new List<(DateTime, int)>();
        if (htf.Count < 55) return list;

        var closes = new double[htf.Count];
        for (int i = 0; i < htf.Count; i++) closes[i] = htf[i].Close;
        var ema = Indicators.Ema(closes, 50);

        for (int i = 49; i < htf.Count; i++)
            list.Add((htf[i].Time.AddHours(4), closes[i] >= ema[i] ? 1 : -1));

        return list;
    }

    /// <summary>找 t 时刻已经收盘的最后一根 4h 的偏向；没有则返回 0（不过滤）。</summary>
    public static int BiasAt(List<(DateTime CloseTime, int Bias)> h, DateTime t)
    {
        int lo = 0, hi = h.Count - 1, ans = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (h[mid].CloseTime <= t) { ans = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return ans >= 0 ? h[ans].Bias : 0;
    }
}
