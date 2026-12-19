using System;
using System.Collections.Generic;

namespace KlineWatch;

/// <summary>Bar-by-bar execution engine with fees, slippage and conservative fills.</summary>
public sealed class BacktestEngine
{
    public IctContext Ctx;
    public IctStrategy Strategy;
    public CostConfig Costs;
    public RunConfig RunCfg;
    public double Fee;
    public double Slip;

    private sealed class Position
    {
        public int Direction;
        public double Entry, Stop, InitialStop, Target;
        public double Size, Remaining;
        public int EntryIdx;
        public double RiskUnit, RiskCash;
        public bool Tp1Done;
        public double Realized;
        public double Fees;
        public double MaeR, MfeR;

        // ICT logic trace, copied from the limit order
        public int OrderIdx, SweepIdx, MssIdx;
        public double LegLow, LegHigh, OteLo, OteHi;
        public double SweepPrice, SweepDepth, MssDisplacement;
        public string LiquiditySource = "";
        public double Tp1Price;
        public double LiqPrice;
    }

    public BacktestEngine(IctContext ctx, IctStrategy strategy, CostConfig? costs = null, RunConfig? run = null)
    {
        Ctx = ctx;
        Strategy = strategy;
        Costs = costs ?? new CostConfig();
        RunCfg = run ?? new RunConfig();
        Fee = Costs.FeeBps / 10_000.0;
        Slip = Costs.SlippageBps / 10_000.0;
    }

    private double SlipPrice(double price, int direction) => price * (1 - direction * Slip);

    private double? EntryFill(EntryOrder order, int i)
    {
        var c = Ctx;
        if (order.Direction == 1)
        {
            if (c.L[i] > order.Limit) return null;
            double raw = Math.Min(order.Limit, c.O[i]);
            return raw * (1 + Slip);
        }
        if (c.H[i] < order.Limit) return null;
        double rawShort = Math.Max(order.Limit, c.O[i]);
        return rawShort * (1 - Slip);
    }

    private bool OrderDead(EntryOrder order, int i)
    {
        var c = Ctx;
        if (i > order.ExpiresIdx) return true;
        if (order.Direction == 1 && c.L[i] <= order.Stop) return true;
        if (order.Direction == -1 && c.H[i] >= order.Stop) return true;
        return false;
    }

    public BacktestResult Run()
    {
        var c = Ctx;
        int n = c.N;
        double eq = RunCfg.InitialEquity;
        var curve = new double[n];
        Position? pos = null;
        EntryOrder? order = null;
        var trades = new List<Trade>();
        int ordersCreated = 0, ordersExpired = 0;
        string[] lastConf = Array.Empty<string>();
        string lastReason = "";

        for (int i = 0; i < n; i++)
        {
            // --- 1. manage an open position ---------------------------------
            if (pos is not null)
            {
                double hi = c.H[i], lo = c.L[i], cl = c.C[i];
                if (pos.Direction == 1)
                {
                    pos.MfeR = Math.Max(pos.MfeR, (hi - pos.Entry) / pos.RiskUnit);
                    pos.MaeR = Math.Min(pos.MaeR, (lo - pos.Entry) / pos.RiskUnit);
                }
                else
                {
                    pos.MfeR = Math.Max(pos.MfeR, (pos.Entry - lo) / pos.RiskUnit);
                    pos.MaeR = Math.Min(pos.MaeR, (pos.Entry - hi) / pos.RiskUnit);
                }

                bool stopHit = pos.Direction == 1 ? lo <= pos.Stop : hi >= pos.Stop;
                bool tpHit = pos.Direction == 1 ? hi >= pos.Target : lo <= pos.Target;
                bool tp1Hit = pos.Direction == 1
                    ? hi >= pos.Entry + Strategy.Cfg.Tp1R * pos.RiskUnit
                    : lo <= pos.Entry - Strategy.Cfg.Tp1R * pos.RiskUnit;

                double? exitPrice = null;
                string exitReason = "";

                if (stopHit)
                {
                    exitPrice = pos.Stop;
                    exitReason = "stop";
                }
                else if (!pos.Tp1Done && Strategy.Cfg.Tp1Frac > 0 && tp1Hit)
                {
                    double frac = Math.Min(Strategy.Cfg.Tp1Frac, 1.0);
                    double px = pos.Entry + pos.Direction * Strategy.Cfg.Tp1R * pos.RiskUnit;
                    px = SlipPrice(px, pos.Direction);
                    double qty = pos.Size * frac;
                    double gross = (px - pos.Entry) * qty * pos.Direction;
                    double fee = px * qty * Fee;
                    pos.Realized += gross - fee;
                    pos.Fees += fee;
                    pos.Remaining -= frac;
                    pos.Tp1Done = true;
                    if (Strategy.Cfg.BeAtR <= Strategy.Cfg.Tp1R) pos.Stop = pos.Entry;
                    if (pos.Remaining <= 1e-9)
                    {
                        exitPrice = px;
                        exitReason = "tp1";
                    }
                }
                else if (tpHit)
                {
                    exitPrice = pos.Target;
                    exitReason = "target";
                }
                else if (i - pos.EntryIdx >= Strategy.Cfg.TimeStopBars)
                {
                    exitPrice = cl;
                    exitReason = "time";
                }

                if (exitPrice is not null)
                {
                    double px = exitReason == "tp1" ? exitPrice.Value : SlipPrice(exitPrice.Value, pos.Direction);
                    double qty = pos.Size * pos.Remaining;
                    double gross = (px - pos.Entry) * qty * pos.Direction;
                    double fee = px * qty * Fee;
                    pos.Realized += gross - fee;
                    pos.Fees += fee;
                    pos.Remaining = 0.0;
                    eq += pos.Realized;

                    trades.Add(new Trade
                    {
                        Tid = trades.Count + 1,
                        Direction = pos.Direction,
                        EntryIdx = pos.EntryIdx,
                        ExitIdx = i,
                        EntryTime = c.T[pos.EntryIdx].ToString("yyyy-MM-dd HH:mm:ss"),
                        ExitTime = c.T[i].ToString("yyyy-MM-dd HH:mm:ss"),
                        Entry = pos.Entry,
                        Exit = px,
                        Stop = pos.InitialStop,
                        Target = pos.Target,
                        Size = pos.Size,
                        Notional = pos.Entry * pos.Size,
                        Pnl = pos.Realized,
                        Fees = pos.Fees,
                        R = pos.RiskCash != 0 ? pos.Realized / pos.RiskCash : 0.0,
                        MaeR = pos.MaeR,
                        MfeR = pos.MfeR,
                        Bars = i - pos.EntryIdx,
                        ExitReason = exitReason,
                        Confluences = lastConf,
                        Reason = lastReason,
                        EquityAfter = eq,

                        OrderIdx = pos.OrderIdx,
                        SweepIdx = pos.SweepIdx,
                        MssIdx = pos.MssIdx,
                        LegLow = pos.LegLow,
                        LegHigh = pos.LegHigh,
                        OteLo = pos.OteLo,
                        OteHi = pos.OteHi,
                        SweepPrice = pos.SweepPrice,
                        SweepDepth = pos.SweepDepth,
                        MssDisplacement = pos.MssDisplacement,
                        LiquiditySource = pos.LiquiditySource,
                        Tp1Price = pos.Tp1Price,
                        RiskUnit = pos.RiskUnit,
                        LiqPrice = pos.LiqPrice,
                        HoldMinutes = (c.T[i] - c.T[pos.EntryIdx]).TotalMinutes,
                    });

                    pos = null;
                    Strategy.NotifyExit(i);
                }
            }

            // --- 2. work a resting limit order ------------------------------
            if (pos is null && order is not null)
            {
                if (OrderDead(order, i))
                {
                    order = null;
                    ordersExpired++;
                    Strategy.NotifyCancel(i);
                }
                else
                {
                    double? fill = EntryFill(order, i);
                    if (fill is not null)
                    {
                        pos = Open(order, i, eq, fill.Value);
                        if (pos is not null)
                        {
                            order = null;
                            Strategy.NotifyEntry(i);
                        }
                    }
                }
            }

            // --- 3. look for a new setup ------------------------------------
            if (pos is null && order is null)
            {
                var newOrder = Strategy.MaybeOrder(i);
                if (newOrder is not null)
                {
                    order = newOrder;
                    ordersCreated++;
                    lastConf = newOrder.Confluences;
                    lastReason = newOrder.Reason;
                }
            }

            // --- 4. mark to market -------------------------------------------
            double unreal = 0.0;
            if (pos is not null)
            {
                unreal = (c.C[i] - pos.Entry) * pos.Size * pos.Remaining * pos.Direction;
                unreal += pos.Realized;
            }
            curve[i] = eq + unreal;
        }

        var state = new LiveState { Bar = n - 1 };
        if (pos is not null)
        {
            state.Direction = pos.Direction;
            state.EntryIdx = pos.EntryIdx;
            state.Entry = pos.Entry;
            state.Stop = pos.Stop;
            state.Target = pos.Target;
            state.Rr = pos.RiskUnit > 0 ? Math.Abs(pos.Target - pos.Entry) / pos.RiskUnit : 0;
            state.UnrealizedR = pos.RiskUnit > 0
                ? (c.C[n - 1] - pos.Entry) * pos.Direction / pos.RiskUnit
                : 0;
        }
        else if (order is not null)
        {
            state.Direction = order.Direction;
            state.Entry = order.Limit;
            state.Stop = order.Stop;
            state.Target = order.Target;
            state.Rr = order.RiskUnit > 0 ? order.Rr : 0;
            state.Pending = order;
            state.ExpiresInBars = Math.Max(0, order.ExpiresIdx - (n - 1));
        }

        return new BacktestResult
        {
            Trades = trades,
            Equity = curve,
            Times = c.T,
            InitialEquity = RunCfg.InitialEquity,
            Rejected = new Dictionary<string, int>(Strategy.Rejected),
            OrdersCreated = ordersCreated,
            OrdersExpired = ordersExpired,
            Live = state,
        };
    }

    private Position? Open(EntryOrder order, int i, double eq, double fill)
    {
        var cfg = Strategy.Cfg;
        double riskUnit = Math.Abs(fill - order.Stop);
        if (riskUnit <= 0) return null;
        double riskCash = eq * cfg.RiskPct;
        double size = riskCash / riskUnit;
        double maxSize = eq * cfg.LeverageCap / fill;
        size = Math.Min(size, maxSize);
        if (size <= 0) return null;
        double fee = fill * size * Fee;
        return new Position
        {
            Direction = order.Direction,
            Entry = fill,
            Stop = order.Stop,
            InitialStop = order.Stop,
            Target = order.Target,
            Size = size,
            Remaining = 1.0,
            EntryIdx = i,
            RiskUnit = riskUnit,
            RiskCash = riskCash,
            Fees = fee,
            Realized = -fee,

            OrderIdx = order.CreatedIdx,
            SweepIdx = order.SweepIdx,
            MssIdx = order.MssIdx,
            LegLow = order.LegLow,
            LegHigh = order.LegHigh,
            OteLo = order.OteLo,
            OteHi = order.OteHi,
            SweepPrice = order.SweepPrice,
            SweepDepth = order.SweepDepth,
            MssDisplacement = order.MssDisplacement,
            LiquiditySource = order.LiquiditySource,
            Tp1Price = cfg.Tp1Frac > 0 ? fill + order.Direction * cfg.Tp1R * riskUnit : 0.0,
            LiqPrice = order.LiqPrice,
        };
    }
}
