namespace FuturesRadar;

/// <summary>一根 K 线（UTC 时间）。</summary>
public sealed class Kline
{
    public DateTime Time;
    public double Open, High, Low, Close, Volume;
    public double TakerBuyVolume;     // 主动买入量（币安 K 线第 10 列；CSV 没有则 0）
}

/// <summary>扫描出来的一条机会提示。</summary>
public sealed class ScanSignal
{
    public DateTime BarTime;
    public string Symbol = "";
    public int Direction;              // +1 做多, -1 做空
    public string Strategy = "";
    public double Entry, Stop, Target, Rr;
    public string Reason = "";
    public DateTime DetectedAt = DateTime.Now;

    public string DirectionText => Direction > 0 ? "做多" : "做空";
}

/// <summary>开仓后需要挂到交易所的止损/止盈记录（持久化到 protection.json）。</summary>
public sealed class ProtectionRecord
{
    public string Symbol { get; set; } = "";
    public int Direction { get; set; }        // +1 多 / -1 空
    public double Stop { get; set; }
    public double Target { get; set; }
    public string Time { get; set; } = "";
    public bool Protected { get; set; }       // SL/TP 是否都已挂上
    public bool StopPlaced { get; set; }      // 止损已挂
    public bool TargetPlaced { get; set; }    // 止盈已挂
    public int Attempts { get; set; }
}

/// <summary>模拟盘的一笔持仓（未实盘下单，只在本软件里记账）。</summary>
public sealed class SimPosition
{
    public string Symbol { get; set; } = "";
    public int Direction { get; set; }           // +1 多 / -1 空
    public decimal Entry { get; set; }
    public decimal Stop { get; set; }
    public decimal Target { get; set; }
    public decimal Qty { get; set; }
    public decimal Notional { get; set; }
    public string Strategy { get; set; } = "";
    public DateTime OpenedAt { get; set; } = DateTime.Now;
}

/// <summary>模拟盘的一笔已平仓结果。</summary>
public sealed class SimClose
{
    public string Symbol { get; set; } = "";
    public int Direction { get; set; }
    public decimal Entry { get; set; }
    public decimal Exit { get; set; }
    public decimal Qty { get; set; }
    public decimal Pnl { get; set; }
    public DateTime ClosedAt { get; set; } = DateTime.Now;

    // 方法成绩单用：策略名 + 按 1R=入场到止损距离 估算的 R
    public string Strategy { get; set; } = "";
    public decimal RGross { get; set; }      // 毛 R（没扣费）
    public decimal RNet { get; set; }        // 估算净 R（按 0.05%/边手续费扣）
}

/// <summary>模拟盘状态（持久化到 sim_positions.json）。</summary>
public sealed class SimState
{
    public List<SimPosition> Open { get; set; } = new();
    public List<SimClose> Closed { get; set; } = new();
}

/// <summary>策略的开关与阈值。</summary>
public sealed class StrategyOptions
{
    public bool Trend = true;          // 趋势突破
    public bool Pullback = true;       // 均线回踩
    public bool Rsi = true;            // RSI 反转
    public bool Funding = true;        // 资金费率拥挤
    public bool Pattern = false;       // K线形态（来自 KlineWatch，默认关）

    /// <summary>资金费率绝对值阈值（0.0005 = 0.05% / 期）。</summary>
    public double FundingThreshold = 0.0005;

    /// <summary>K线形态的最低置信度（30..95）。</summary>
    public double PatternMinConfidence = 55;

    /// <summary>最小盈亏比。</summary>
    public double MinRr = 2.0;
}
