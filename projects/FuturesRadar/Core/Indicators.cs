namespace FuturesRadar;

/// <summary>指标计算（数组版，索引与 K 线一一对应）。</summary>
public static class Indicators
{
    public static double[] Ema(double[] v, int n)
    {
        var r = new double[v.Length];
        if (v.Length == 0) return r;
        double k = 2.0 / (n + 1);
        double e = v[0];
        r[0] = e;
        for (int i = 1; i < v.Length; i++)
        {
            e = v[i] * k + e * (1 - k);
            r[i] = e;
        }
        return r;
    }

    /// <summary>Wilder RSI。前 n 根为 0。</summary>
    public static double[] Rsi(double[] c, int n = 14)
    {
        var r = new double[c.Length];
        if (c.Length <= n) return r;
        double up = 0, dn = 0;
        for (int i = 1; i < c.Length; i++)
        {
            double d = c[i] - c[i - 1];
            double g = Math.Max(d, 0);
            double l = Math.Max(-d, 0);
            if (i <= n)
            {
                up += g;
                dn += l;
                if (i == n)
                {
                    up /= n;
                    dn /= n;
                    r[i] = dn == 0 ? 100 : 100 - 100 / (1 + up / dn);
                }
            }
            else
            {
                up = (up * (n - 1) + g) / n;
                dn = (dn * (n - 1) + l) / n;
                r[i] = dn == 0 ? 100 : 100 - 100 / (1 + up / dn);
            }
        }
        return r;
    }

    /// <summary>最近 n 根的真实波幅均值（ATR）。</summary>
    public static double Atr(List<Kline> b, int n = 14)
    {
        if (b.Count <= n) return 0;
        double sum = 0;
        for (int i = b.Count - n; i < b.Count; i++)
        {
            double tr = Math.Max(b[i].High - b[i].Low,
                Math.Max(Math.Abs(b[i].High - b[i - 1].Close), Math.Abs(b[i].Low - b[i - 1].Close)));
            sum += tr;
        }
        return sum / n;
    }

    /// <summary>逐根的 ATR 数组（前 n-1 根为 0），供回测/策略共用。</summary>
    public static double[] AtrArray(List<Kline> b, int n = 14)
    {
        var r = new double[b.Count];
        if (b.Count == 0) return r;
        var tr = new double[b.Count];
        double sum = 0;
        for (int i = 0; i < b.Count; i++)
        {
            tr[i] = i == 0
                ? b[i].High - b[i].Low
                : Math.Max(b[i].High - b[i].Low,
                    Math.Max(Math.Abs(b[i].High - b[i - 1].Close), Math.Abs(b[i].Low - b[i - 1].Close)));
            sum += tr[i];
            if (i >= n) sum -= tr[i - n];
            if (i >= n - 1) r[i] = sum / n;
        }
        return r;
    }

    /// <summary>MACD：返回 DIF / DEA / 柱状图（hist = DIF - DEA）。</summary>
    public static (double[] Macd, double[] Signal, double[] Hist) Macd(double[] c, int fast = 12, int slow = 26, int signal = 9)
    {
        var ef = Ema(c, fast);
        var es = Ema(c, slow);
        var macd = new double[c.Length];
        for (int i = 0; i < c.Length; i++) macd[i] = ef[i] - es[i];
        var sig = Ema(macd, signal);
        var hist = new double[c.Length];
        for (int i = 0; i < c.Length; i++) hist[i] = macd[i] - sig[i];
        return (macd, sig, hist);
    }

    /// <summary>KDJ（n=9, K/D 平滑 3）。返回 K / D / J，K、D 初值 50。</summary>
    public static (double[] K, double[] D, double[] J) Kdj(List<Kline> b, int n = 9, int kSmooth = 3, int dSmooth = 3)
    {
        int len = b.Count;
        var k = new double[len];
        var d = new double[len];
        var j = new double[len];
        double kPrev = 50, dPrev = 50;

        for (int i = 0; i < len; i++)
        {
            int from = Math.Max(0, i - n + 1);
            double hh = double.MinValue, ll = double.MaxValue;
            for (int x = from; x <= i; x++)
            {
                hh = Math.Max(hh, b[x].High);
                ll = Math.Min(ll, b[x].Low);
            }

            double rsv = hh > ll ? (b[i].Close - ll) / (hh - ll) * 100 : 50;
            double kk = ((kSmooth - 1) * kPrev + rsv) / kSmooth;
            double dd = ((dSmooth - 1) * dPrev + kk) / dSmooth;
            k[i] = kk;
            d[i] = dd;
            j[i] = 3 * kk - 2 * dd;
            kPrev = kk;
            dPrev = dd;
        }
        return (k, d, j);
    }

    /// <summary>抛物线 SAR（step=0.02, 最大 0.2）。</summary>
    public static double[] Sar(List<Kline> b, double step = 0.02, double maxStep = 0.2)
    {
        int n = b.Count;
        var r = new double[n];
        if (n == 0) return r;

        bool up = n < 2 || b[1].Close >= b[0].Close;
        double af = step;
        double ep = up ? b[0].High : b[0].Low;
        r[0] = up ? b[0].Low : b[0].High;

        for (int i = 1; i < n; i++)
        {
            double sar = r[i - 1] + af * (ep - r[i - 1]);

            if (up)
            {
                sar = Math.Min(sar, b[i - 1].Low);
                if (i >= 2) sar = Math.Min(sar, b[i - 2].Low);

                if (b[i].Low < sar)
                {
                    up = false;
                    sar = ep;
                    ep = b[i].Low;
                    af = step;
                }
                else if (b[i].High > ep)
                {
                    ep = b[i].High;
                    af = Math.Min(maxStep, af + step);
                }
            }
            else
            {
                sar = Math.Max(sar, b[i - 1].High);
                if (i >= 2) sar = Math.Max(sar, b[i - 2].High);

                if (b[i].High > sar)
                {
                    up = true;
                    sar = ep;
                    ep = b[i].High;
                    af = step;
                }
                else if (b[i].Low < ep)
                {
                    ep = b[i].Low;
                    af = Math.Min(maxStep, af + step);
                }
            }

            r[i] = sar;
        }
        return r;
    }
}
