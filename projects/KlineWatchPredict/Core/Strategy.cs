using System;
using System.Collections.Generic;
using System.Linq;

namespace KlineWatch;

/// <summary>
/// Signal generation: liquidity sweep -> displacement MSS -> OTE pullback entry.
/// </summary>
public sealed class IctStrategy
{
    public IctContext Ctx;
    public StrategyConfig Cfg;
    public long LastEntryBar = long.MinValue / 2;
    public bool OrderPending;
    public DateTime? DayKey;
    public int DayCount;
    public int Setups;
    public Dictionary<string, int> Rejected = new();
    public int[] Bias;

    private readonly record struct Arm(int Idx, int Direction, double Extreme, double LiqPrice,
                                       string Source, double Depth);

    public IctStrategy(IctContext ctx, StrategyConfig? cfg = null)
    {
        Ctx = ctx;
        Cfg = cfg ?? new StrategyConfig();
        Bias = ComputeHtfBias();
    }

    // -- higher timeframe bias --------------------------------------------
    private int[] ComputeHtfBias()
    {
        var n = Ctx.N;
        if (!Cfg.HtfBias)
        {
            var ones = new int[n];
            Array.Fill(ones, 1);
            return ones;
        }

        int htfHours = Cfg.HtfTimeframe switch
        {
            "1h" => 1, "2h" => 2, "4h" => 4, "6h" => 6, "12h" => 12, "1d" => 24,
            _ => 4,
        };

        // bucket close = last bar close inside each fixed-window bucket
        var labels = new List<DateTime>();
        var closes = new List<double>();
        DateTime? curBucket = null;
        double lastClose = 0;
        for (int i = 0; i < n; i++)
        {
            var t = Ctx.T[i];
            var bucketStart = new DateTime(t.Year, t.Month, t.Day, (t.Hour / htfHours) * htfHours, 0, 0, t.Kind);
            if (curBucket is null || bucketStart != curBucket)
            {
                if (curBucket is not null)
                {
                    labels.Add(curBucket.Value.AddHours(htfHours));
                    closes.Add(lastClose);
                }
                curBucket = bucketStart;
            }
            lastClose = Ctx.C[i];
        }
        if (curBucket is not null)
        {
            labels.Add(curBucket.Value.AddHours(htfHours));
            closes.Add(lastClose);
        }

        var ema = Indicators.Ema(closes.ToArray(), Cfg.HtfEma);

        var outv = new int[n];
        int ptr = -1;
        // labels are ascending; for bar i use the last label <= t i
        for (int i = 0; i < n; i++)
        {
            while (ptr + 1 < labels.Count && labels[ptr + 1] <= Ctx.T[i]) ptr++;
            if (ptr < 0)
                outv[i] = 1;
            else
                outv[i] = closes[ptr] >= ema[ptr] ? 1 : -1;
        }
        return outv;
    }

    // -- lifecycle hooks ---------------------------------------------------
    public void NotifyEntry(int bar)
    {
        LastEntryBar = bar;
        OrderPending = false;
        var day = Ctx.T[bar].Date;
        if (DayKey != day)
        {
            DayKey = day;
            DayCount = 0;
        }
        DayCount++;
    }

    public void NotifyCancel(int bar) => OrderPending = false;

    public void NotifyExit(int bar) => LastEntryBar = Math.Max(LastEntryBar, bar);

    private void Reject(string why)
    {
        Rejected[why] = Rejected.TryGetValue(why, out var v) ? v + 1 : 1;
    }

    // -- main entry point --------------------------------------------------
    public EntryOrder? MaybeOrder(int i)
    {
        if (i < Ctx.Cfg.Warmup || OrderPending) return null;

        var day = Ctx.T[i].Date;
        if (DayKey != day)
        {
            DayKey = day;
            DayCount = 0;
        }
        if (DayCount >= Cfg.MaxTradesPerDay) return null;
        if (i - LastEntryBar < Cfg.CooldownBars) return null;

        if (!Ctx.EventsByBar.TryGetValue(i, out var events) || events.Count == 0)
            return null;

        foreach (var ev in events)
        {
            if (ev.Displacement < Ctx.Cfg.DisplacementAtr) continue;
            if (ev.Ob is null && ev.Fvg is null) continue;
            if (Bias[i] != ev.Direction)
            {
                Reject("htf_bias");
                continue;
            }

            var arm = FindArm(i, ev.Direction);
            if (arm is null) continue;

            bool mssOk = Ctx.InSessions(i, Cfg.Sessions);
            bool sweepOk = Ctx.InSessions(arm.Value.Idx, Cfg.Sessions);
            if (Cfg.KillzoneRole == "mss" && !mssOk) continue;
            if (Cfg.KillzoneRole == "sweep" && !sweepOk) continue;
            if (Cfg.KillzoneRole == "either" && !(mssOk || sweepOk)) continue;

            Setups++;
            var order = BuildOrder(i, arm.Value, ev);
            if (order is not null) return order;
        }
        return null;
    }

    // -- step 1: locate the raid that started the reversal -----------------
    private Arm? FindArm(int i, int direction)
    {
        string want = direction == 1 ? "low" : "high";
        int start = Math.Max(0, i - Cfg.ArmWindow);

        for (int j = i; j >= start; j--)
        {
            Arm? best = null;
            if (!Ctx.SweepsByBar.TryGetValue(j, out var sweeps)) continue;

            foreach (var sw in sweeps)
            {
                if (sw.Liq.Kind != want) continue;
                if (sw.Depth < Cfg.MinSweepAtr) continue;
                if (j - sw.Liq.Idx < Cfg.MinLiqAge) continue;

                if (Cfg.RequireRangeExtreme)
                {
                    int lo = Math.Max(0, j - Cfg.RangeLookback);
                    if (direction == 1)
                    {
                        double mn = double.PositiveInfinity;
                        for (int k = lo; k < j; k++) mn = Math.Min(mn, Ctx.L[k]);
                        if (sw.Liq.Price > mn + 1e-12) continue;
                    }
                    else
                    {
                        double mx = double.NegativeInfinity;
                        for (int k = lo; k < j; k++) mx = Math.Max(mx, Ctx.H[k]);
                        if (sw.Liq.Price < mx - 1e-12) continue;
                    }
                }

                double extreme = direction == 1 ? Ctx.L[j] : Ctx.H[j];
                var cand = new Arm(j, direction, extreme, sw.Liq.Price, sw.Liq.Source, sw.Depth);
                if (best is null || cand.Depth > best.Value.Depth) best = cand;
            }

            if (best is not null) return best;   // most recent qualifying raid wins
        }
        return null;
    }

    // -- step 2-4: leg, OTE band, order ------------------------------------
    private EntryOrder? BuildOrder(int i, Arm arm, StructureEvent ev)
    {
        if (ev.Idx < arm.Idx) return null;
        double a = Ctx.Atr[i];

        double legLow = double.PositiveInfinity, legHigh = double.NegativeInfinity;
        for (int k = arm.Idx; k <= i; k++)
        {
            legLow = Math.Min(legLow, Ctx.L[k]);
            legHigh = Math.Max(legHigh, Ctx.H[k]);
        }
        double rng = legHigh - legLow;
        if (rng < Cfg.MinLegAtr * a)
        {
            Reject("leg_too_small");
            return null;
        }

        double zoneHi, zoneLo, limit, stop;
        if (arm.Direction == 1)
        {
            zoneHi = legHigh - Cfg.OteLow * rng;
            zoneLo = legHigh - Cfg.OteHigh * rng;
            limit = zoneHi;
            stop = Math.Min(arm.Extreme, legLow) - Cfg.StopBufferAtr * a;
        }
        else
        {
            zoneLo = legLow + Cfg.OteLow * rng;
            zoneHi = legLow + Cfg.OteHigh * rng;
            limit = zoneLo;
            stop = Math.Max(arm.Extreme, legHigh) + Cfg.StopBufferAtr * a;
        }

        double risk = Math.Abs(limit - stop);
        if (risk < Cfg.MinRiskAtr * a || risk <= 0)
        {
            Reject("risk_too_tight");
            return null;
        }
        if (risk / limit > 0.05)
        {
            Reject("risk_too_wide");
            return null;
        }

        // entry must still be a *pullback* (limit in front of price)
        if (arm.Direction == 1 && limit >= Ctx.C[i])
        {
            Reject("no_pullback");
            return null;
        }
        if (arm.Direction == -1 && limit <= Ctx.C[i])
        {
            Reject("no_pullback");
            return null;
        }

        string kind = arm.Direction == 1 ? "bull" : "bear";
        var arrays = Ctx.ArraysInZone(kind, zoneLo, zoneHi, arm.Idx - Cfg.PdLookback, i);
        if (Cfg.RequirePdArray && arrays.Count == 0)
        {
            Reject("no_pd_array");
            return null;
        }

        var conf = new List<string>();
        if (ev.Fvg is not null) conf.Add("FVG");
        if (arrays.Any(x => x is Fvg)) conf.Add("FVG-zone");
        if (ev.Ob is not null) conf.Add("OB");
        if (arrays.Any(x => x is OrderBlock)) conf.Add("OB-zone");
        conf.Add($"sweep:{arm.Source}");
        conf.Add($"struct:{ev.Kind}");
        conf.Add($"disp:{ev.Displacement:F1}A");

        double minTarget = arm.Direction == 1 ? limit + Cfg.MinRr * risk : limit - Cfg.MinRr * risk;
        double? liqTarget = Ctx.NextTarget(arm.Direction, limit, i, minTarget);
        double target;
        if (liqTarget is not null)
            target = liqTarget.Value - arm.Direction * Ctx.Cfg.TargetBufferAtr * a;
        else
            target = arm.Direction == 1 ? limit + Cfg.RrFallback * risk : limit - Cfg.RrFallback * risk;

        if (arm.Direction == 1)
        {
            target = Math.Max(target, limit + Cfg.MinRr * risk);
            target = Math.Min(target, limit + Cfg.MaxRr * risk);
            if (target <= legHigh) target = legHigh + 0.5 * a;
        }
        else
        {
            target = Math.Min(target, limit - Cfg.MinRr * risk);
            target = Math.Max(target, limit - Cfg.MaxRr * risk);
            if (target >= legLow) target = legLow - 0.5 * a;
        }

        string reason =
            $"{(arm.Direction == 1 ? "buy" : "sell")} {arm.Source} raid → " +
            $"{ev.Kind} {ev.Displacement:F1}×ATR → OTE {Cfg.OteLow:P0}-{Cfg.OteHigh:P0}";

        OrderPending = true;
        return new EntryOrder
        {
            CreatedIdx = i,
            Direction = arm.Direction,
            Limit = limit,
            Stop = stop,
            Target = target,
            ExpiresIdx = i + Cfg.EntryValidBars,
            Reason = reason,
            Confluences = conf.Distinct().ToArray(),
            SweepIdx = arm.Idx,
            MssIdx = i,
            LegLow = legLow,
            LegHigh = legHigh,
            OteLo = zoneLo,
            OteHi = zoneHi,
            LiquiditySource = arm.Source,
            RiskUnit = risk,
            SweepPrice = arm.Extreme,
            SweepDepth = arm.Depth,
            LiqPrice = arm.LiqPrice,
            MssDisplacement = ev.Displacement,
        };
    }
}
