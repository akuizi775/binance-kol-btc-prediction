namespace FuturesRadar;

/// <summary>
/// 量化策略：把手机端「交易机会 → 量化策略」里的因子/组合策略做成只读的组合列表。
/// 只输出「标的 + 权重」，不改现有信号/自动下单链路。
/// 因子类用全部扫描池；协方差类（GMV/MDP/ERC/HRP/最大夏普）用成交额前 20 个币，避免小样本奇异矩阵。
/// 全部为多头组合（净敞口 ≤ 1），权重合计 &lt;1 的部分视为 USDT 现金。
/// </summary>
public static class QuantEngine
{
    private sealed class QA
    {
        public MarketSnapshot S = null!;
        public double[] Ret = Array.Empty<double>();   // 最近 90 根简单收益
        public double Ret1, Ret7, Ret30, Ret60;
        public double Mean30;
        public double Vol30, Vol60;                    // 单根波动率（不是年化）
        public double VolAnn;
        public double MaxDd60;
        public double Cvar5;
    }

    private const int CovLookback = 90;
    private const int CovUniverse = 20;
    private const double Shrink = 0.25;

    public static List<QuantResult> Run(IReadOnlyList<MarketSnapshot> universe, string interval)
    {
        double periods = PeriodsPerYear(interval);
        var all = new List<QA>();
        foreach (var s in universe)
        {
            var a = Build(s, periods);
            if (a is not null) all.Add(a);
        }
        if (all.Count == 0) return new List<QuantResult>();
        all = all.OrderByDescending(x => x.S.QuoteVolume24h).ThenBy(x => x.S.Symbol).ToList();

        var covAssets = all.Take(CovUniverse).ToList();
        var res = new List<QuantResult>();

        void AddResult(string name, string desc, List<QA> assets, double[] w, double gross = 1.0)
        {
            var r = Make(name, desc, assets, w, gross);
            if (r.Holdings.Count > 0) res.Add(r);
        }

        // ---------- 因子类（全部扫描池） ----------
        {
            var top = TopN(all, a => a.Ret30, 3);
            AddResult("集中型动量因子：近30根K线涨幅前3等权",
                "扫描池内按 30 根收盘涨幅排序，取前 3 等权（每根 K 线周期内的涨跌幅）", top, Equal(top.Count));
        }
        {
            var top = TopN(all, a => a.Ret60, 20);
            AddResult("动量因子：近60根K线涨幅前20，逆波动率加权",
                "按 60 根收盘涨幅排序，取前 20；权重 ∝ 1/30根波动率", top, InvVol(top));
        }
        {
            var top = TopN(all, a => a.Ret60, 5);
            AddResult("集中型动量因子：近60根K线涨幅前5，逆波动率加权",
                "按 60 根收盘涨幅排序，取前 5；权重 ∝ 1/30根波动率", top, InvVol(top));
        }
        {
            var bottom = all.OrderBy(a => a.Ret7).Take(Math.Min(10, all.Count)).ToList();
            AddResult("反转因子：近7根K线跌幅前10等权",
                "按 7 根收盘跌幅排序，取跌幅最大的前 10 等权", bottom, Equal(bottom.Count));
        }
        {
            var bottom = all.OrderBy(a => a.Ret1).Take(Math.Min(20, all.Count)).ToList();
            AddResult("反转因子：单根K线跌幅前20等权",
                "按最后一根 K 线跌幅排序，取跌幅最大的前 20 等权", bottom, Equal(bottom.Count));
        }
        {
            var low = all.OrderBy(a => a.Vol30).Take(Math.Min(10, all.Count)).ToList();
            AddResult("低波动因子：近30根K线波动最低前10，逆波动率加权",
                "按 30 根收益标准差排序，取波动最低的前 10；权重 ∝ 1/30根波动率", low, InvVol(low));
        }
        {
            var top = TopN(all, a => a.Mean30, 5);
            AddResult("集中型平均收益率排名前5等权篮子",
                "按最近 30 根的单根平均收益率排序，取前 5 等权", top, Equal(top.Count));
        }
        {
            var top = TopN(all, a => a.Mean30, 5);
            AddResult("集中型平均收益率排名前5逆波动率组合",
                "按最近 30 根的单根平均收益率排序，取前 5；权重 ∝ 1/30根波动率（波动越低权重越高）", top, InvVol(top));
        }
        {
            var top = TopN(all, a => a.Mean30, 15);
            AddResult("市场状态调仓：平均收益率排名前15等权篮子",
                "按最近 30 根的单根平均收益率排序，取前 15 等权", top, Equal(top.Count));
        }
        {
            // 低波主导：1.5×低波 + 60 根动量
            var zVol = ZScore(all, a => a.Vol30);
            var zMom = ZScore(all, a => a.Ret60);
            var score = new double[all.Count];
            for (int i = 0; i < all.Count; i++) score[i] = -1.5 * zVol[i] + zMom[i];
            var top = TopByScore(all, score, 5);
            AddResult("低波主导模型：1.5倍低波动 + 60根K线动量",
                "打分 = -1.5×z(30根波动率) + z(60根涨幅)，取前 5，逆波动率加权", top, InvVol(top));
        }
        {
            // 四因子：动量30 + 动量60 - 波动 - 反转7
            var zR30 = ZScore(all, a => a.Ret30);
            var zR60 = ZScore(all, a => a.Ret60);
            var zVol = ZScore(all, a => a.Vol30);
            var zR7 = ZScore(all, a => a.Ret7);
            var score = new double[all.Count];
            for (int i = 0; i < all.Count; i++) score[i] = zR30[i] + zR60[i] - zVol[i] - zR7[i];
            var top = TopByScore(all, score, 10);
            AddResult("四因子模型：动量、低波动与反转打分前10",
                "打分 = z(30根涨幅)+z(60根涨幅)-z(30根波动率)-z(7根涨幅)，取前 10 等权", top, Equal(top.Count));
        }
        {
            var btc = all.FirstOrDefault(a => a.S.Symbol.Equals("BTCUSDT", StringComparison.OrdinalIgnoreCase));
            var eth = all.FirstOrDefault(a => a.S.Symbol.Equals("ETHUSDT", StringComparison.OrdinalIgnoreCase));
            if (btc is not null && eth is not null)
            {
                var list = new List<QA> { btc, eth };
                AddResult("BTC + ETH 锚定篮子：双资产等权", "BTCUSDT / ETHUSDT 各 50%", list, new[] { 0.5, 0.5 });
            }
        }

        // ---------- 协方差/组合优化类（成交额前 20） ----------
        if (covAssets.Count > 0)
        {
            var cov = CovOf(covAssets);
            var iv = InvVol(covAssets);
            var ones = Enumerable.Repeat(1.0, covAssets.Count).ToArray();
            var vols = covAssets.Select(a => Math.Max(a.Vol30, 1e-12)).ToArray();

            var gmv = LongOnlySolve(cov, ones) ?? iv;
            AddResult("最小方差配置：GMV 收缩协方差组合",
                $"成交额前 {covAssets.Count} 个币，收缩协方差（λ={Shrink:0.00}），多仓截断后归一，求最小方差", covAssets, gmv);

            var mdp = LongOnlySolve(cov, vols) ?? iv;
            AddResult("最大分散化配置：MDP 收缩协方差组合",
                $"成交额前 {covAssets.Count} 个币，权重 ∝ Σ⁻¹σ（收缩协方差），多仓截断后归一", covAssets, mdp);

            var mu = covAssets.Select(a => a.Mean30).ToArray();
            var sharpe = LongOnlySolve(cov, mu) ?? iv;
            AddResult("最大夏普配置：近期加权收益与收缩协方差组合",
                $"成交额前 {covAssets.Count} 个币，期望收益=最近30根平均收益，权重 ∝ Σ⁻¹μ，多仓截断后归一", covAssets, sharpe);

            var top15 = covAssets.Take(Math.Min(15, covAssets.Count)).ToList();
            var cov15 = CovOf(top15);
            var iv15 = InvVol(top15);
            var mu15 = top15.Select(a => a.Mean30).ToArray();
            var sharpe15 = LongOnlySolve(cov15, mu15) ?? iv15;
            AddResult("集中型最大夏普配置：前15候选历史均值收益估计组合",
                $"成交额前 {top15.Count} 个币，权重 ∝ Σ⁻¹μ，多仓截断后归一", top15, sharpe15);

            var erc = Erc(cov);
            AddResult("等风险贡献配置：ERC 收缩协方差组合",
                $"成交额前 {covAssets.Count} 个币，迭代使每笔风险贡献相等（收缩协方差）", covAssets, erc);

            var hrpC = Hrp(covAssets, cov, ward: false);
            AddResult("HRP 完全链接风险平价组合",
                $"成交额前 {covAssets.Count} 个币，相关距离完全链接聚类 + 递归二分 + 逆方差分配", covAssets, hrpC);

            var hrpW = Hrp(covAssets, cov, ward: true);
            AddResult("HRP Ward 法风险平价组合",
                $"成交额前 {covAssets.Count} 个币，Ward 链接聚类 + 递归二分 + 逆方差分配", covAssets, hrpW);
        }

        // ---------- 尾损 / 回撤 / 波动目标 ----------
        {
            int take = Math.Min(10, all.Count);
            var tail = all.OrderBy(a => a.Cvar5).Take(take).ToList();
            var w = CapNormalize(tail.Select(a => 1.0 / Math.Max(a.Cvar5, 1e-6)).ToArray(), 0.35);
            AddResult("尾部风险控制：5% 尾部均值-CVaR 组合",
                $"按单资产 5% 尾部平均亏损（CVaR）排序取前 {take}，权重 ∝ 1/CVaR（近似；单币上限35%）", tail, w);
        }
        {
            var dd25 = all.Where(a => a.MaxDd60 <= 0.25).ToList();
            AddResult("回撤过滤等权组合：25% 回撤门槛",
                "最近 60 根收盘的最大回撤 ≤25% 的币种等权", dd25, Equal(dd25.Count));
            var dd15 = all.Where(a => a.MaxDd60 <= 0.15).ToList();
            AddResult("回撤过滤等权组合：15% 回撤门槛",
                "最近 60 根收盘的最大回撤 ≤15% 的币种等权", dd15, Equal(dd15.Count));
        }
        {
            AddVolTarget("波动率目标配置：年化30%目标波动率", all, periods, 0.30, res);
            AddVolTarget("波动率目标配置：年化50%目标波动率", all, periods, 0.50, res);
        }

        return res;
    }

    private sealed class Agg
    {
        public double Weight;
        public int Count;
        public readonly List<string> Names = new();
    }

    /// <summary>
    /// 把全部量化组合汇总成「量化策略」信号：按所有组合里的合计权重取前 maxSignals 个币，
    /// 全部按多头处理；入场=收盘、止损=1.5×ATR、目标=2R。
    /// 全量组合/权重仍保留在页签里，这里只挑共识最高的前几个进信号表。
    /// </summary>
    public static List<ScanSignal> ToSignals(IReadOnlyList<QuantResult> results,
        IReadOnlyList<MarketSnapshot> universe, int maxSignals = 5)
    {
        var agg = new Dictionary<string, Agg>(StringComparer.OrdinalIgnoreCase);
        double totalWeight = 0;
        foreach (var q in results)
        {
            foreach (var h in q.Holdings)
            {
                if (h.Weight <= 0) continue;
                if (!agg.TryGetValue(h.Symbol, out var a))
                {
                    a = new Agg();
                    agg[h.Symbol] = a;
                }
                a.Weight += h.Weight;
                a.Count++;
                a.Names.Add(q.Name);
                totalWeight += h.Weight;
            }
        }

        var bySymbol = new Dictionary<string, MarketSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in universe) bySymbol[s.Symbol] = s;

        var cand = new List<(ScanSignal Sig, double Weight, double Vol)>();
        foreach (var kv in agg)
        {
            if (!bySymbol.TryGetValue(kv.Key, out var snap) || snap.Bars.Count < 20) continue;
            double close = snap.Bars[^1].Close;
            double atr = Indicators.Atr(snap.Bars, 14);
            if (close <= 0 || atr <= 0) continue;

            double stop = close - 1.5 * atr;
            double risk = close - stop;
            if (risk <= 0) continue;
            double target = close + 2 * risk;

            var a = kv.Value;
            double share = totalWeight > 0 ? a.Weight / totalWeight : 0;
            string names = string.Join("、", a.Names.Distinct().Take(2));
            if (a.Names.Distinct().Count() > 2) names += " 等";

            var sig = new ScanSignal
            {
                BarTime = snap.Bars[^1].Time,
                Symbol = snap.Symbol,
                Direction = +1,
                Strategy = "量化策略",
                Entry = close,
                Stop = stop,
                Target = target,
                Rr = 2.0,
                Reason = $"量化共识：出现在 {a.Count} 个组合 · 权重占比 {share:P1} · {names} · 止损 1.5×ATR / 2R",
            };
            cand.Add((sig, a.Weight, snap.QuoteVolume24h));
        }

        return cand.OrderByDescending(c => c.Weight)
            .ThenByDescending(c => c.Vol)
            .Take(Math.Max(1, maxSignals))
            .Select(c => c.Sig)
            .ToList();
    }

    // ------------------------------------------------------------------ build

    private static QA? Build(MarketSnapshot s, double periods)
    {
        var b = s.Bars;
        int n = b.Count;
        if (n < 122) return null;

        var c = new double[n];
        for (int i = 0; i < n; i++) c[i] = b[i].Close;
        if (c[n - 1] <= 0) return null;

        int look = Math.Min(CovLookback, n - 2);
        var ret = new double[look];
        for (int k = 0; k < look; k++)
        {
            int idx = n - look + k;
            ret[k] = c[idx - 1] > 0 ? c[idx] / c[idx - 1] - 1 : 0;
        }

        double mean30 = 0;
        int use = Math.Min(30, look);
        for (int k = look - use; k < look; k++) mean30 += ret[k];
        mean30 /= Math.Max(use, 1);

        double vol30 = Std(ret, look - Math.Min(30, look), Math.Min(30, look));
        double vol60 = Std(ret, look - Math.Min(60, look), Math.Min(60, look));

        int ddFrom = Math.Max(0, n - 61);
        double peak = c[ddFrom], maxDd = 0;
        for (int i = ddFrom; i < n; i++)
        {
            if (c[i] > peak) peak = c[i];
            if (peak > 0) maxDd = Math.Max(maxDd, 1 - c[i] / peak);
        }

        int q = Math.Max(1, look / 20);
        var sorted = ret.OrderBy(x => x).ToArray();
        double tail = 0;
        for (int i = 0; i < q; i++) tail += sorted[i];
        double cvar = Math.Max(-tail / q, 1e-6);

        return new QA
        {
            S = s,
            Ret = ret,
            Ret1 = c[n - 2] > 0 ? c[n - 1] / c[n - 2] - 1 : 0,
            Ret7 = c[n - 8] > 0 ? c[n - 1] / c[n - 8] - 1 : 0,
            Ret30 = c[n - 31] > 0 ? c[n - 1] / c[n - 31] - 1 : 0,
            Ret60 = c[n - 61] > 0 ? c[n - 1] / c[n - 61] - 1 : 0,
            Mean30 = mean30,
            Vol30 = vol30,
            Vol60 = vol60,
            VolAnn = vol30 * Math.Sqrt(periods),
            MaxDd60 = maxDd,
            Cvar5 = cvar,
        };
    }

    private static List<QA> TopN(List<QA> all, Func<QA, double> key, int n)
        => all.OrderByDescending(key).ThenByDescending(a => a.S.QuoteVolume24h).Take(Math.Min(n, all.Count)).ToList();

    private static List<QA> TopByScore(List<QA> all, double[] score, int n)
    {
        return Enumerable.Range(0, all.Count)
            .OrderByDescending(i => score[i])
            .Take(Math.Min(n, all.Count))
            .Select(i => all[i])
            .ToList();
    }

    private static double[] ZScore(List<QA> all, Func<QA, double> key)
    {
        int n = all.Count;
        var v = all.Select(key).ToArray();
        double mean = v.Average();
        double sd = Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / Math.Max(n, 1));
        if (sd <= 1e-12) return new double[n];
        return v.Select(x => (x - mean) / sd).ToArray();
    }

    private static double[] Equal(int n) => Enumerable.Repeat(1.0 / Math.Max(n, 1), n).ToArray();

    private static double[] InvVol(List<QA> assets)
    {
        var w = assets.Select(a => 1.0 / Math.Max(a.Vol30, 1e-9)).ToArray();
        return CapNormalize(w, 0.35);
    }

    /// <summary>归一化并把单币权重上限压到 cap（超出的按比例分给其余币，反复直到都达标）。</summary>
    private static double[] CapNormalize(double[] raw, double cap)
    {
        int n = raw.Length;
        var w = raw.Select(x => Math.Max(x, 0)).ToArray();
        double s = w.Sum();
        if (s <= 0) return Equal(n);
        for (int i = 0; i < n; i++) w[i] /= s;

        for (int iter = 0; iter < 60; iter++)
        {
            double excess = 0;
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                if (w[i] > cap + 1e-12)
                {
                    excess += w[i] - cap;
                    w[i] = cap;
                    any = true;
                }
            }
            if (!any) break;

            double free = 0;
            for (int i = 0; i < n; i++) if (w[i] < cap - 1e-12) free += w[i];
            if (free <= 1e-15)
            {
                var freeIds = Enumerable.Range(0, n).Where(i => w[i] < cap - 1e-12).ToList();
                if (freeIds.Count == 0) break;
                foreach (int i in freeIds) w[i] += excess / freeIds.Count;
                continue;
            }
            for (int i = 0; i < n; i++)
                if (w[i] < cap - 1e-12) w[i] += excess * w[i] / free;
        }

        s = w.Sum();
        if (s <= 0) return Equal(n);
        for (int i = 0; i < n; i++) w[i] /= s;
        return w;
    }

    // ------------------------------------------------------------ covariance

    private static double[,] CovOf(List<QA> assets)
    {
        int n = assets.Count;
        var cov = new double[n, n];
        if (n == 0) return cov;
        int m = assets[0].Ret.Length;

        var mean = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int k = 0; k < m; k++) s += assets[i].Ret[k];
            mean[i] = s / m;
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = i; j < n; j++)
            {
                double s = 0;
                for (int k = 0; k < m; k++)
                    s += (assets[i].Ret[k] - mean[i]) * (assets[j].Ret[k] - mean[j]);
                double v = s / Math.Max(m - 1, 1);
                if (i != j) v *= 1 - Shrink;
                cov[i, j] = cov[j, i] = v;
            }
            cov[i, i] += 1e-12;
        }
        return cov;
    }

    // -------------------------------------------------------- linear algebra

    /// <summary>解 A x = b（高斯消元 + 部分主元）。奇异时返回 null。</summary>
    private static double[]? Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        if (n == 0) return null;
        var m = new double[n, n + 1];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) m[i, j] = a[i, j];
            m[i, n] = b[i];
        }

        for (int col = 0; col < n; col++)
        {
            int piv = col;
            for (int i = col + 1; i < n; i++)
                if (Math.Abs(m[i, col]) > Math.Abs(m[piv, col])) piv = i;
            if (Math.Abs(m[piv, col]) < 1e-14) return null;
            if (piv != col)
                for (int j = col; j <= n; j++)
                {
                    (m[col, j], m[piv, j]) = (m[piv, j], m[col, j]);
                }

            double d = m[col, col];
            for (int j = col; j <= n; j++) m[col, j] /= d;
            for (int i = 0; i < n; i++)
            {
                if (i == col) continue;
                double f = m[i, col];
                if (Math.Abs(f) < 1e-18) continue;
                for (int j = col; j <= n; j++) m[i, j] -= f * m[col, j];
            }
        }

        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = m[i, n];
        return x;
    }

    private static double[]? Sub(double[] v, List<int> ids)
    {
        var r = new double[ids.Count];
        for (int i = 0; i < ids.Count; i++) r[i] = v[ids[i]];
        return r;
    }

    /// <summary>多仓约束（长仓、总和归一）：w ∝ A⁻¹b，负权重逐个剔除后重解；失败返回 null。</summary>
    private static double[]? LongOnlySolve(double[,] a, double[] b)
    {
        int n = b.Length;
        var active = Enumerable.Range(0, n).ToList();
        if (active.Count == 0) return null;

        while (active.Count > 0)
        {
            int k = active.Count;
            var sub = new double[k, k];
            var subB = new double[k];
            for (int i = 0; i < k; i++)
            {
                subB[i] = b[active[i]];
                for (int j = 0; j < k; j++) sub[i, j] = a[active[i], active[j]];
            }

            var x = Solve(sub, subB);
            if (x is null) return null;

            int neg = -1;
            double min = 0;
            for (int i = 0; i < k; i++)
                if (x[i] < -1e-12 && x[i] < min) { min = x[i]; neg = i; }
            if (neg >= 0)
            {
                active.RemoveAt(neg);
                continue;
            }

            double sum = x.Sum();
            if (sum <= 1e-18) return null;
            var w = new double[n];
            for (int i = 0; i < k; i++) w[active[i]] = Math.Max(0, x[i]) / sum;
            return w;
        }
        return null;
    }

    private static double Quad(double[] w, double[,] a)
    {
        int n = w.Length;
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            double t = 0;
            for (int j = 0; j < n; j++) t += a[i, j] * w[j];
            s += w[i] * t;
        }
        return s;
    }

    // ------------------------------------------------------------ optimizers

    /// <summary>等风险贡献（ERC）：用乘性迭代把每笔风险贡献拉平。</summary>
    private static double[] Erc(double[,] cov)
    {
        int n = cov.GetLength(0);
        if (n == 0) return Array.Empty<double>();
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = 1.0 / Math.Max(cov[i, i], 1e-18);
        double s0 = w.Sum();
        for (int i = 0; i < n; i++) w[i] /= s0;

        for (int it = 0; it < 300; it++)
        {
            var m = new double[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) m[i] += cov[i, j] * w[j];
            double var = 0;
            for (int i = 0; i < n; i++) var += w[i] * m[i];
            if (var <= 1e-18) break;

            for (int i = 0; i < n; i++)
            {
                double rc = w[i] * m[i] / var;
                if (rc <= 1e-12) continue;
                w[i] *= Math.Pow(1.0 / (rc * n), 0.25);
                w[i] = Math.Clamp(w[i], 1e-8, 0.5);
            }
            double s = w.Sum();
            for (int i = 0; i < n; i++) w[i] /= s;
        }
        return w;
    }

    private static double ClusterVar(int[] ids, double[,] cov)
    {
        int k = ids.Length;
        if (k == 0) return 0;
        var w = new double[k];
        double inv = 0;
        for (int i = 0; i < k; i++) { w[i] = 1.0 / Math.Max(cov[ids[i], ids[i]], 1e-18); inv += w[i]; }
        for (int i = 0; i < k; i++) w[i] /= inv;

        double var = 0;
        for (int i = 0; i < k; i++)
            for (int j = 0; j < k; j++)
                var += w[i] * w[j] * cov[ids[i], ids[j]];
        return Math.Max(var, 0);
    }

    /// <summary>HRP：相关距离聚类（完全链接或 Ward）→ 叶序 → 递归二分 → 簇内逆方差。</summary>
    private static double[] Hrp(List<QA> assets, double[,] cov, bool ward)
    {
        int n = assets.Count;
        if (n == 0) return Array.Empty<double>();
        if (n == 1) return new[] { 1.0 };

        var dist = new double[n, n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                if (i == j) continue;
                double corr = cov[i, j] / Math.Sqrt(Math.Max(cov[i, i] * cov[j, j], 1e-30));
                corr = Math.Clamp(corr, -1, 1);
                dist[i, j] = Math.Sqrt(Math.Max(0, 0.5 * (1 - corr)));
            }
        }

        int maxNodes = 2 * n;
        var D = new double[maxNodes, maxNodes];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) D[i, j] = dist[i, j];

        var left = Enumerable.Repeat(-1, maxNodes).ToArray();
        var right = Enumerable.Repeat(-1, maxNodes).ToArray();
        var members = new List<int[]>();
        for (int i = 0; i < n; i++) members.Add(new[] { i });
        var active = new List<int>(Enumerable.Range(0, n));
        int next = n;

        while (active.Count > 1)
        {
            int bi = -1, bj = -1;
            double best = double.MaxValue;
            for (int p = 0; p < active.Count; p++)
                for (int q = p + 1; q < active.Count; q++)
                {
                    double d = D[active[p], active[q]];
                    if (d < best) { best = d; bi = active[p]; bj = active[q]; }
                }
            if (bi < 0) break;

            foreach (int c in active)
            {
                if (c == bi || c == bj) continue;
                double d;
                if (ward)
                {
                    double na = members[bi].Length, nb = members[bj].Length, nc = members[c].Length;
                    double v = ((na + nc) * D[bi, c] * D[bi, c]
                                + (nb + nc) * D[bj, c] * D[bj, c]
                                - nc * D[bi, bj] * D[bi, bj]) / (na + nb + nc);
                    d = Math.Sqrt(Math.Max(0, v));
                }
                else
                {
                    d = Math.Max(D[bi, c], D[bj, c]);
                }
                D[next, c] = D[c, next] = d;
            }

            members.Add(members[bi].Concat(members[bj]).ToArray());
            left[next] = bi;
            right[next] = bj;
            active.Remove(bi);
            active.Remove(bj);
            active.Add(next);
            next++;
        }

        int root = active.Count > 0 ? active[0] : 0;
        var order = new List<int>();
        void Dfs(int node)
        {
            if (left[node] < 0 || right[node] < 0) { order.Add(node); return; }
            Dfs(left[node]);
            Dfs(right[node]);
        }
        Dfs(root);

        var w = Enumerable.Repeat(1.0, n).ToArray();
        void Bisect(int start, int len)
        {
            if (len <= 1) return;
            int split = len / 2;
            var l = order.GetRange(start, split).ToArray();
            var r = order.GetRange(start + split, len - split).ToArray();
            double vl = ClusterVar(l, cov);
            double vr = ClusterVar(r, cov);
            double alpha = vl + vr > 1e-18 ? 1 - vl / (vl + vr) : 0.5;
            alpha = Math.Clamp(alpha, 0.01, 0.99);
            foreach (int id in l) w[id] *= alpha;
            foreach (int id in r) w[id] *= 1 - alpha;
            Bisect(start, split);
            Bisect(start + split, len - split);
        }
        Bisect(0, order.Count);

        double sum = w.Sum();
        if (sum <= 0) return Equal(n);
        for (int i = 0; i < n; i++) w[i] /= sum;
        return w;
    }

    private static void AddVolTarget(string name, List<QA> all, double periods, double target, List<QuantResult> res)
    {
        var basket = TopN(all, a => a.Ret60, 5);
        if (basket.Count == 0) return;

        var wBase = InvVol(basket);
        var cov = CovOf(basket);
        double vol = Math.Sqrt(Math.Max(0, Quad(wBase, cov)) * periods);
        double gross = vol > 1e-12 ? Math.Min(1.0, target / vol) : 1.0;

        var r = Make(name,
            $"60根动量前5、逆波动率加权 · 组合年化波动约 {vol:P0} · 总仓 {gross:P0}，其余 USDT 现金",
            basket, wBase, gross);
        if (r.Holdings.Count > 0) res.Add(r);
    }

    private static QuantResult Make(string name, string desc, List<QA> assets, double[] w, double gross)
    {
        var res = new QuantResult
        {
            Name = name,
            Desc = desc,
            DirectionText = "看涨",
            GrossExposure = Math.Clamp(gross, 0, 1),
        };
        double sum = 0;
        for (int i = 0; i < assets.Count && i < w.Length; i++) if (w[i] > 0) sum += w[i];
        if (sum <= 0) return res;

        for (int i = 0; i < assets.Count && i < w.Length; i++)
        {
            if (w[i] <= 0) continue;
            res.Holdings.Add(new QuantHolding
            {
                Symbol = assets[i].S.Symbol,
                Weight = w[i] / sum * res.GrossExposure,
                Change24hPct = assets[i].S.Change24hPct,
            });
        }
        res.Holdings.Sort((x, y) => y.Weight.CompareTo(x.Weight));
        return res;
    }

    private static double Std(double[] v, int from, int count)
    {
        if (count <= 1) return 0;
        double mean = 0;
        for (int i = from; i < from + count; i++) mean += v[i];
        mean /= count;
        double sq = 0;
        for (int i = from; i < from + count; i++)
        {
            double d = v[i] - mean;
            sq += d * d;
        }
        return Math.Sqrt(sq / (count - 1));
    }

    private static double PeriodsPerYear(string interval) => interval switch
    {
        "5m" => 365 * 24 * 12,
        "15m" => 365 * 24 * 4,
        "30m" => 365 * 24 * 2,
        "1h" => 365 * 24,
        "2h" => 365 * 12,
        "4h" => 365 * 6,
        "6h" => 365 * 4,
        "12h" => 365 * 2,
        "1d" => 365,
        _ => 365 * 24 * 4,
    };
}
