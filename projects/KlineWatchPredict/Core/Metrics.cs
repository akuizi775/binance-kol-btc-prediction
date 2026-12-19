using System;
using System.Collections.Generic;
using System.Linq;

namespace KlineWatch;

/// <summary>Performance statistics for equity curves and trade lists.</summary>
public sealed class Metrics
{
    public double Initial;
    public double Final;
    public double TotalReturn;
    public double Cagr;
    public double MaxDd;
    public int DdBars;
    public double Sharpe;
    public double Sortino;
    public double Calmar;
    public int Trades;
    public int Wins;
    public int Losses;
    public double WinRate;
    public double ProfitFactor;
    public double AvgR;
    public double Expectancy;
    public double BestR;
    public double WorstR;
    public int AvgBars;
    public double Exposure;
    public double Fees;
    public int Bars;
    public double BarsPerYear;

    public Dictionary<string, double> AsDict() => new()
    {
        ["initial"] = Initial, ["final"] = Final, ["total_return"] = TotalReturn,
        ["cagr"] = Cagr, ["max_dd"] = MaxDd, ["dd_bars"] = DdBars,
        ["sharpe"] = Sharpe, ["sortino"] = Sortino, ["calmar"] = Calmar,
        ["trades"] = Trades, ["wins"] = Wins, ["losses"] = Losses,
        ["win_rate"] = WinRate, ["profit_factor"] = ProfitFactor,
        ["avg_r"] = AvgR, ["expectancy"] = Expectancy,
        ["best_r"] = BestR, ["worst_r"] = WorstR, ["avg_bars"] = AvgBars,
        ["exposure"] = Exposure, ["fees"] = Fees, ["bars"] = Bars,
        ["bars_per_year"] = BarsPerYear,
    };
}

public static class MetricsCalculator
{
    public static double BarsPerYear(DateTime[] index)
    {
        if (index.Length < 3) return 365.0;
        var diffs = new List<double>();
        for (int i = 1; i < index.Length; i++)
            diffs.Add((index[i] - index[i - 1]).TotalSeconds);
        diffs.Sort();
        double delta = diffs[diffs.Count / 2];
        if (delta <= 0) return 365.0;
        return 365.0 * 24 * 3600 / delta;
    }

    public static double[] DrawdownSeries(double[] equity)
    {
        int n = equity.Length;
        var dd = new double[n];
        double peak = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            if (equity[i] > peak) peak = equity[i];
            dd[i] = peak > 0 ? equity[i] / peak - 1.0 : 0.0;
        }
        return dd;
    }

    public static Metrics Compute(double[] equity, List<Trade> trades, DateTime[] index, double initial)
    {
        var m = new Metrics();
        double bpy = BarsPerYear(index);
        m.BarsPerYear = bpy;
        int n = equity.Length;
        m.Bars = n;

        double final = n > 0 ? equity[n - 1] : initial;
        m.Initial = initial;
        m.Final = final;
        m.TotalReturn = final / initial - 1.0;

        double years = bpy > 0 ? n / bpy : 0.0;
        m.Cagr = years > 0 && final > 0 && initial > 0
            ? Math.Pow(final / initial, 1.0 / years) - 1.0
            : 0.0;

        var dd = DrawdownSeries(equity);
        m.MaxDd = dd.Length > 0 ? dd.Min() : 0.0;

        int ddBars = 0, cur = 0;
        foreach (var v in dd)
        {
            if (v < -1e-9) { cur++; ddBars = Math.Max(ddBars, cur); }
            else cur = 0;
        }
        m.DdBars = ddBars;

        var rets = new double[Math.Max(0, n - 1)];
        for (int i = 1; i < n; i++)
            rets[i - 1] = (equity[i] - equity[i - 1]) / Math.Max(equity[i - 1], 1e-9);

        if (rets.Length > 2)
        {
            double mean = rets.Average();
            double std = StdDev(rets);
            m.Sharpe = std > 0 ? mean / std * Math.Sqrt(bpy) : 0.0;

            var downside = rets.Where(x => x < 0).ToArray();
            if (downside.Length > 2)
            {
                double dstd = StdDev(downside);
                m.Sortino = dstd > 0 ? mean / dstd * Math.Sqrt(bpy) : 0.0;
            }
        }
        m.Calmar = m.MaxDd < 0 ? m.Cagr / Math.Abs(m.MaxDd) : 0.0;

        var rMultiples = trades.Select(t => t.R).ToArray();
        m.Trades = trades.Count;
        m.Wins = rMultiples.Count(x => x > 0);
        m.Losses = rMultiples.Count(x => x <= 0);
        m.WinRate = trades.Count > 0 ? (double)m.Wins / trades.Count : 0.0;

        double grossWin = rMultiples.Where(x => x > 0).Sum();
        double grossLoss = -rMultiples.Where(x => x <= 0).Sum();
        m.ProfitFactor = grossLoss > 0
            ? grossWin / grossLoss
            : (grossWin > 0 ? double.PositiveInfinity : 0.0);

        m.AvgR = rMultiples.Length > 0 ? rMultiples.Average() : 0.0;
        m.Expectancy = trades.Count > 0 ? trades.Average(t => t.Pnl) : 0.0;
        m.BestR = rMultiples.Length > 0 ? rMultiples.Max() : 0.0;
        m.WorstR = rMultiples.Length > 0 ? rMultiples.Min() : 0.0;
        m.AvgBars = trades.Count > 0 ? (int)trades.Average(t => t.Bars) : 0;
        m.Exposure = n > 0 ? (double)trades.Sum(t => t.Bars) / n : 0.0;
        m.Fees = trades.Sum(t => t.Fees);
        return m;
    }

    private static double StdDev(double[] v)
    {
        if (v.Length < 2) return 0.0;
        double mean = v.Average();
        double sum = v.Sum(x => (x - mean) * (x - mean));
        return Math.Sqrt(sum / (v.Length - 1));
    }

    public static List<MonthlyRow> MonthlyReturns(double[] equity, DateTime[] index)
    {
        var rows = new List<MonthlyRow>();
        if (index.Length == 0) return rows;

        double prev = equity[0];
        int i = 0;
        while (i < index.Length)
        {
            int y = index[i].Year, mo = index[i].Month;
            int j = i;
            while (j < index.Length && index[j].Year == y && index[j].Month == mo) j++;
            double val = equity[j - 1];
            double ret = prev != 0 ? val / prev - 1.0 : 0.0;
            rows.Add(new MonthlyRow
            {
                Month = $"{y:0000}-{mo:00}",
                Return = ret,
                Equity = val,
                Trades = 0,
            });
            prev = val;
            i = j;
        }
        return rows;
    }
}

public sealed class MonthlyRow
{
    public string Month = "";
    public double Return;
    public double Equity;
    public int Trades;
}
