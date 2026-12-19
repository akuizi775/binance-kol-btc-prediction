using System;
using System.Collections.Generic;
using System.Linq;

namespace KlineWatch;

/// <summary>
/// ICT market structure engine: swings, BOS/MSS, FVGs, order blocks,
/// liquidity pools, sweeps, dealing ranges. Everything is precomputed per bar
/// index so a strategy can treat bar i's state as "known" without look-ahead.
/// </summary>
public sealed class IctContext
{
    public IctConfig Cfg;
    public CandleSeries Data;
    public int N;
    public DateTime[] T;
    public double[] O, H, L, C, V;
    public int[] Hours;
    public double[] Atr;

    public List<Swing> Swings = new();
    public List<Fvg> Fvgs = new();
    public List<OrderBlock> OrderBlocks = new();
    public List<Liquidity> Liquidity = new();
    public List<StructureEvent> Events = new();
    public List<Sweep> Sweeps = new();

    public Dictionary<int, List<StructureEvent>> EventsByBar = new();
    public Dictionary<int, List<Sweep>> SweepsByBar = new();
    public Dictionary<int, List<Fvg>> FvgsByBar = new();

    public IctContext(CandleSeries data, IctConfig? cfg = null)
    {
        Cfg = cfg ?? new IctConfig();
        Data = data;
        N = data.Count;
        if (N < 100)
            throw new ArgumentException("need at least 100 bars of OHLCV data");

        T = data.Bars.ConvertAll(b => b.Time).ToArray();
        O = data.Open; H = data.High; L = data.Low; C = data.Close; V = data.Volume;
        Hours = T.Select(t => t.Hour).ToArray();
        Atr = Indicators.FillForward(Indicators.Atr(H, L, C, 14));

        Build();
    }

    private void Build()
    {
        DetectSwings();
        DetectFvgs();
        DetectStructure();
        DetectLiquidity();
        DetectSweeps();
        foreach (var ev in Events)
            AddTo(EventsByBar, ev.Idx, ev);
        foreach (var sw in Sweeps)
            AddTo(SweepsByBar, sw.Idx, sw);
        foreach (var f in Fvgs)
            AddTo(FvgsByBar, f.Idx, f);
    }

    private static void AddTo<T>(Dictionary<int, List<T>> d, int k, T v)
    {
        if (!d.TryGetValue(k, out var list)) d[k] = list = new List<T>();
        list.Add(v);
    }

    private void DetectSwings()
    {
        int k = Cfg.SwingStrength;
        var outv = new List<Swing>();
        for (int i = k; i < N - k; i++)
        {
            double leftH = double.NegativeInfinity, rightH = double.NegativeInfinity;
            double leftL = double.PositiveInfinity, rightL = double.PositiveInfinity;
            for (int j = i - k; j < i; j++) leftH = Math.Max(leftH, H[j]);
            for (int j = i + 1; j <= i + k && j < N; j++) rightH = Math.Max(rightH, H[j]);
            for (int j = i - k; j < i; j++) leftL = Math.Min(leftL, L[j]);
            for (int j = i + 1; j <= i + k && j < N; j++) rightL = Math.Min(rightL, L[j]);

            double ph = H[i];
            if (ph >= leftH && ph >= rightH && (ph > leftH || ph > rightH))
                outv.Add(new Swing(i, ph, "H", i + k));

            double pl = L[i];
            if (pl <= leftL && pl <= rightL && (pl < leftL || pl < rightL))
                outv.Add(new Swing(i, pl, "L", i + k));
        }
        outv.Sort((a, b) => a.Idx.CompareTo(b.Idx));
        Swings = outv;
    }

    private void DetectFvgs()
    {
        var outv = new List<Fvg>();
        for (int i = 2; i < N; i++)
        {
            double refAtr = Atr[i];
            if (H[i - 2] < L[i])
            {
                double gap = L[i] - H[i - 2];
                if (gap >= Cfg.FvgMinAtr * refAtr)
                    outv.Add(new Fvg(i, i - 2, "bull", L[i], H[i - 2]));
            }
            else if (L[i - 2] > H[i])
            {
                double gap = L[i - 2] - H[i];
                if (gap >= Cfg.FvgMinAtr * refAtr)
                    outv.Add(new Fvg(i, i - 2, "bear", L[i - 2], H[i]));
            }
        }

        // fill tracking (partial + full)
        foreach (var f in outv)
        {
            double height = Math.Max(f.Height, 1e-12);
            int stop = Math.Min(N, f.Idx + Cfg.FvgMaxScan);
            for (int j = f.Idx + 1; j < stop; j++)
            {
                if (f.Kind == "bull")
                {
                    if (f.FirstTouchIdx < 0 && L[j] <= f.Top) f.FirstTouchIdx = j;
                    double reached = Math.Min(L[j], f.Top);
                    f.FillFrac = Math.Max(f.FillFrac, (f.Top - reached) / height);
                    if (L[j] <= f.Bottom)
                    {
                        f.FilledIdx = j; f.FillFrac = 1.0; break;
                    }
                }
                else
                {
                    if (f.FirstTouchIdx < 0 && H[j] >= f.Bottom) f.FirstTouchIdx = j;
                    double reached = Math.Max(H[j], f.Bottom);
                    f.FillFrac = Math.Max(f.FillFrac, (reached - f.Bottom) / height);
                    if (H[j] >= f.Top)
                    {
                        f.FilledIdx = j; f.FillFrac = 1.0; break;
                    }
                }
            }
        }
        Fvgs = outv;
    }

    private void DetectStructure()
    {
        var hi = Swings.Where(s => s.Kind == "H").ToList();
        var lo = Swings.Where(s => s.Kind == "L").ToList();
        var fvgByIdx = new Dictionary<int, Fvg>();
        foreach (var f in Fvgs) fvgByIdx[f.Idx] = f;

        var events = new List<StructureEvent>();
        int bias = 0;
        int hp = -1, lp = -1;

        for (int i = Cfg.Warmup; i < N; i++)
        {
            while (hp + 1 < hi.Count && hi[hp + 1].ConfirmIdx <= i) hp++;
            while (lp + 1 < lo.Count && lo[lp + 1].ConfirmIdx <= i) lp++;

            StructureEvent? ev = null;
            if (hp >= 0)
            {
                var s = hi[hp];
                if (C[i] > s.Price && s.Price >= C[i - 1])
                    ev = MakeEvent(i, "H", s, bias, +1, fvgByIdx);
            }
            if (ev is null && lp >= 0)
            {
                var s = lo[lp];
                if (C[i] < s.Price && s.Price <= C[i - 1])
                    ev = MakeEvent(i, "L", s, bias, -1, fvgByIdx);
            }

            if (ev is not null)
            {
                events.Add(ev);
                bias = ev.Direction;
            }
        }
        Events = events;
        DetectObMitigation();
    }

    private StructureEvent MakeEvent(int i, string swingKind, Swing swing, int bias, int direction,
                                     Dictionary<int, Fvg> fvgByIdx)
    {
        double body = Math.Abs(C[i] - O[i]);
        double disp = Atr[i] > 0 ? body / Atr[i] : 0.0;
        string kind = (bias == 0 || bias == direction) ? "BOS" : "MSS";
        var ev = new StructureEvent
        {
            Idx = i, Kind = kind, Direction = direction,
            Level = swing.Price, SwingIdx = swing.Idx, Displacement = disp,
        };
        if (disp >= Cfg.DisplacementAtr)
        {
            fvgByIdx.TryGetValue(i, out var fvg);
            ev.Fvg = fvg;
            ev.Ob = FindOrderBlock(i, direction);
            if (ev.Ob is not null) OrderBlocks.Add(ev.Ob);
        }
        return ev;
    }

    private OrderBlock? FindOrderBlock(int i, int direction)
    {
        int start = Math.Max(0, i - Cfg.ObLookback);
        for (int j = i - 1; j >= start; j--)
        {
            bool bullish = C[j] > O[j];
            if (direction == 1 && !bullish)
                return new OrderBlock(j, "bull", Cfg.ObUseBody ? Math.Max(O[j], C[j]) : H[j],
                                      Cfg.ObUseBody ? Math.Min(O[j], C[j]) : L[j], i);
            if (direction == -1 && bullish)
                return new OrderBlock(j, "bear", Cfg.ObUseBody ? Math.Max(O[j], C[j]) : H[j],
                                      Cfg.ObUseBody ? Math.Min(O[j], C[j]) : L[j], i);
        }
        return null;
    }

    private void DetectObMitigation()
    {
        foreach (var ob in OrderBlocks)
        {
            for (int j = ob.CreatedIdx + 1; j < N; j++)
            {
                if (ob.Kind == "bull")
                {
                    if (L[j] <= ob.Bottom) { ob.MitigatedIdx = j; break; }
                }
                else
                {
                    if (H[j] >= ob.Top) { ob.MitigatedIdx = j; break; }
                }
            }
        }
    }

    private void DetectLiquidity()
    {
        var outv = new List<Liquidity>();

        foreach (var s in Swings)
            outv.Add(s.Kind == "H"
                ? new Liquidity(s.Price, "high", "swing_high", s.ConfirmIdx)
                : new Liquidity(s.Price, "low", "swing_low", s.ConfirmIdx));

        // equal highs / lows
        var hi = Swings.Where(s => s.Kind == "H").ToList();
        var lo = Swings.Where(s => s.Kind == "L").ToList();
        foreach (var (seq, kind) in new[] { (hi, "high"), (lo, "low") })
        {
            for (int k = 0; k + 1 < seq.Count; k++)
            {
                var a = seq[k]; var b = seq[k + 1];
                if (b.ConfirmIdx - a.ConfirmIdx > Cfg.EqMaxGap) continue;
                double refAtr = Atr[b.ConfirmIdx];
                double tol = Cfg.EqToleranceAtr * refAtr;
                if (Math.Abs(a.Price - b.Price) <= tol)
                {
                    double price = kind == "high" ? Math.Max(a.Price, b.Price) : Math.Min(a.Price, b.Price);
                    outv.Add(new Liquidity(price, kind, kind == "high" ? "eqh" : "eql", b.ConfirmIdx));
                }
            }
        }

        // daily levels: PDH/PDL + Asian range
        var dayBounds = new Dictionary<DateTime, List<int>>();
        for (int i = 0; i < N; i++)
        {
            var d = T[i].Date;
            if (!dayBounds.TryGetValue(d, out var list)) dayBounds[d] = list = new List<int>();
            list.Add(i);
        }

        double prevHi = double.NaN, prevLo = double.NaN;
        foreach (var day in dayBounds.Keys.OrderBy(x => x))
        {
            var idxs = dayBounds[day];
            int first = idxs[0];
            if (!double.IsNaN(prevHi))
            {
                outv.Add(new Liquidity(prevHi, "high", "pdh", first));
                outv.Add(new Liquidity(prevLo, "low", "pdl", first));
            }

            var asia = idxs.Where(i => Hours[i] >= Sessions.Map["asia"].Start
                                       && Hours[i] < Sessions.Map["asia"].End).ToList();
            if (asia.Count > 0)
            {
                double aHi = asia.Max(i => H[i]);
                double aLo = asia.Min(i => L[i]);
                int avail = asia[^1] + 1;
                if (avail < N)
                {
                    outv.Add(new Liquidity(aHi, "high", "asia_high", avail));
                    outv.Add(new Liquidity(aLo, "low", "asia_low", avail));
                }
            }

            prevHi = idxs.Max(i => H[i]);
            prevLo = idxs.Min(i => L[i]);
        }

        outv.Sort((x, y) => x.Idx.CompareTo(y.Idx));
        Liquidity = outv;
    }

    private void DetectSweeps()
    {
        var outv = new List<Sweep>();
        var liqs = Liquidity.OrderBy(x => x.Idx).ToList();
        var active = new List<Liquidity>();
        int ptr = 0;

        for (int i = 0; i < N; i++)
        {
            while (ptr < liqs.Count && liqs[ptr].Idx <= i)
            {
                active.Add(liqs[ptr]);
                ptr++;
            }
            if (active.Count == 0) continue;

            double a = Atr[i];
            foreach (var liq in active)
            {
                if (liq.SweptIdx != -1 || i <= liq.Idx) continue;
                if (liq.Kind == "high")
                {
                    if (H[i] > liq.Price && C[i] < liq.Price)
                    {
                        liq.SweptIdx = i;
                        outv.Add(new Sweep(i, liq, (H[i] - liq.Price) / a));
                    }
                }
                else
                {
                    if (L[i] < liq.Price && C[i] > liq.Price)
                    {
                        liq.SweptIdx = i;
                        outv.Add(new Sweep(i, liq, (liq.Price - L[i]) / a));
                    }
                }
            }
        }
        Sweeps = outv;
    }

    // -- queries -----------------------------------------------------------
    public string? SessionAt(int i) => Sessions.At(Hours[i]);

    public bool InSessions(int i, IEnumerable<string> sessions)
    {
        var name = SessionAt(i);
        return name is not null && sessions.Contains(name);
    }

    public (double Lo, double Hi) DealingRange(int i, int lookback = 60)
    {
        int start = Math.Max(0, i - lookback);
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        for (int j = start; j <= i; j++)
        {
            if (L[j] < lo) lo = L[j];
            if (H[j] > hi) hi = H[j];
        }
        return (lo, hi);
    }

    /// <summary>0 = deep discount, 1 = deep premium.</summary>
    public double PremiumDiscount(int i, int lookback = 60)
    {
        var (lo, hi) = DealingRange(i, lookback);
        if (hi <= lo) return 0.5;
        return (C[i] - lo) / (hi - lo);
    }

    /// <summary>FVGs / order blocks of <paramref name="kind"/> overlapping [lo,hi] and still fresh.</summary>
    public List<object> ArraysInZone(string kind, double lo, double hi, int fromIdx, int toIdx)
    {
        var hits = new List<object>();
        foreach (var f in Fvgs)
        {
            if (f.Idx < fromIdx || f.Idx > toIdx || f.Kind != kind) continue;
            if (f.FilledIdx != -1 && f.FilledIdx <= toIdx) continue;
            if (Math.Min(f.Top, hi) >= Math.Max(f.Bottom, lo)) hits.Add(f);
        }
        foreach (var ob in OrderBlocks)
        {
            if (ob.Kind != kind || ob.Idx < fromIdx || ob.Idx > toIdx) continue;
            if (Math.Min(ob.Top, hi) >= Math.Max(ob.Bottom, lo)) hits.Add(ob);
        }
        return hits;
    }

    /// <summary>Nearest unswept opposing liquidity beyond <paramref name="minPrice"/>.</summary>
    public double? NextTarget(int direction, double entry, int i, double minPrice)
    {
        double? best = null;
        foreach (var liq in Liquidity)
        {
            if (liq.Idx > i) continue;
            if (liq.SweptIdx != -1 && liq.SweptIdx <= i) continue;
            if (direction == 1 && liq.Kind != "high") continue;
            if (direction == -1 && liq.Kind != "low") continue;
            if (direction == 1 && liq.Price <= minPrice) continue;
            if (direction == -1 && liq.Price >= minPrice) continue;
            if (best is null) best = liq.Price;
            else if (direction == 1) best = Math.Min(best.Value, liq.Price);
            else best = Math.Max(best.Value, liq.Price);
        }
        return best;
    }

    public Dictionary<string, int> Stats() => new()
    {
        ["bars"] = N,
        ["swings"] = Swings.Count,
        ["fvgs"] = Fvgs.Count,
        ["order_blocks"] = OrderBlocks.Count,
        ["liquidity"] = Liquidity.Count,
        ["sweeps"] = Sweeps.Count,
        ["events"] = Events.Count,
        ["bos"] = Events.Count(e => e.Kind == "BOS"),
        ["mss"] = Events.Count(e => e.Kind == "MSS"),
    };
}
