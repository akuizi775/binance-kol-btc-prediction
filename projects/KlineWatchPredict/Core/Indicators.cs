using System;

namespace KlineWatch;

/// <summary>Technical indicator helpers (no external dependencies).</summary>
public static class Indicators
{
    public static double[] TrueRange(double[] high, double[] low, double[] close)
    {
        int n = high.Length;
        var tr = new double[n];
        for (int i = 0; i < n; i++)
        {
            double prev = i == 0 ? close[0] : close[i - 1];
            tr[i] = Math.Max(high[i] - low[i],
                     Math.Max(Math.Abs(high[i] - prev), Math.Abs(low[i] - prev)));
        }
        tr[0] = high[0] - low[0];
        return tr;
    }

    /// <summary>Wilder ATR. Leading values are NaN.</summary>
    public static double[] Atr(double[] high, double[] low, double[] close, int period = 14)
    {
        var tr = TrueRange(high, low, close);
        int n = tr.Length;
        var outv = new double[n];
        for (int i = 0; i < n; i++) outv[i] = double.NaN;
        if (n < period) return outv;

        double sum = 0;
        for (int i = 0; i < period; i++) sum += tr[i];
        outv[period - 1] = sum / period;

        double k = 1.0 / period;
        for (int i = period; i < n; i++)
            outv[i] = outv[i - 1] + k * (tr[i] - outv[i - 1]);
        return outv;
    }

    /// <summary>Forward (then backward) fill NaNs — keeps ATR usable during warmup.</summary>
    public static double[] FillForward(double[] values)
    {
        int n = values.Length;
        var outv = (double[])values.Clone();
        double last = double.NaN;
        for (int i = 0; i < n; i++)
        {
            if (double.IsNaN(outv[i])) outv[i] = last;
            else last = outv[i];
        }
        if (double.IsNaN(outv[0]))
        {
            int firstValid = -1;
            for (int i = 0; i < n; i++)
                if (!double.IsNaN(outv[i])) { firstValid = i; break; }
            if (firstValid < 0)
            {
                for (int i = 0; i < n; i++) outv[i] = 1.0;
            }
            else
            {
                double v = outv[firstValid];
                for (int i = 0; i < firstValid; i++) outv[i] = v;
            }
        }
        return outv;
    }

    public static double[] Ema(double[] values, int period)
    {
        int n = values.Length;
        var outv = new double[n];
        if (n == 0) return outv;
        double alpha = 2.0 / (period + 1.0);
        outv[0] = values[0];
        for (int i = 1; i < n; i++)
            outv[i] = alpha * values[i] + (1 - alpha) * outv[i - 1];
        return outv;
    }

    public static double[] Rsi(double[] close, int period = 14)
    {
        int n = close.Length;
        var delta = new double[n];
        delta[0] = 0;
        for (int i = 1; i < n; i++) delta[i] = close[i] - close[i - 1];
        var gain = new double[n];
        var loss = new double[n];
        for (int i = 0; i < n; i++)
        {
            gain[i] = Math.Max(delta[i], 0);
            loss[i] = Math.Max(-delta[i], 0);
        }
        var avgGain = Ema(gain, period);
        var avgLoss = Ema(loss, period);
        var outv = new double[n];
        for (int i = 0; i < n; i++)
        {
            double rs = avgGain[i] / (Math.Abs(avgLoss[i]) < 1e-12 ? 1e-12 : avgLoss[i]);
            outv[i] = 100.0 - 100.0 / (1.0 + rs);
        }
        return outv;
    }

    public static double[] RollingMax(double[] values, int window)
    {
        int n = values.Length;
        var outv = new double[n];
        for (int i = 0; i < n; i++)
        {
            int start = Math.Max(0, i - window + 1);
            double m = double.NegativeInfinity;
            for (int j = start; j <= i; j++) if (values[j] > m) m = values[j];
            outv[i] = m;
        }
        return outv;
    }

    public static double[] RollingMin(double[] values, int window)
    {
        int n = values.Length;
        var outv = new double[n];
        for (int i = 0; i < n; i++)
        {
            int start = Math.Max(0, i - window + 1);
            double m = double.PositiveInfinity;
            for (int j = start; j <= i; j++) if (values[j] < m) m = values[j];
            outv[i] = m;
        }
        return outv;
    }
}
