namespace FuturesRadar;

/// <summary>一次扫描里单个币种的行情快照（已收线 K 线 + 24h 成交额/涨跌 + 资金费率）。</summary>
public sealed class MarketSnapshot
{
    public string Symbol = "";
    public List<Kline> Bars = new();
    public double QuoteVolume24h;
    public double Change24hPct;
    public double FundingRate;
}

/// <summary>快捷选标里规则命中的一个标的（涨跌幅为 24h）。</summary>
public sealed class ScreenerMatch
{
    public string Symbol = "";
    public double ChangePct;
    public string Detail = "";
}

/// <summary>快捷选标的一条规则结果（手机端「交易机会 → 快捷选标」的桌面版）。</summary>
public sealed class ScreenerResult
{
    public string Name = "";
    public int Direction;                 // +1 看涨 / -1 看跌 / 0 震荡
    public string DirectionText => Direction > 0 ? "看涨" : Direction < 0 ? "看跌" : "震荡";
    public string Desc = "";
    public List<ScreenerMatch> Matches = new();
}

/// <summary>量化组合里的一个持仓及权重（0..1，总权重可能 &lt;1，余下为现金）。</summary>
public sealed class QuantHolding
{
    public string Symbol = "";
    public double Weight;
    public double Change24hPct;
}

/// <summary>量化策略的一条组合结果（手机端「交易机会 → 量化策略」的桌面版）。</summary>
public sealed class QuantResult
{
    public string Name = "";
    public string DirectionText = "看涨";
    public string Desc = "";
    public double GrossExposure = 1.0;     // 风险资产总仓位（波动率目标策略会 <1）
    public List<QuantHolding> Holdings = new();
}
