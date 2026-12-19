namespace FuturesRadar;

/// <summary>按交易所规则计算「最小名义价值」对应的下单数量。</summary>
public static class OrderSizing
{
    public static decimal MinQty(SymbolFilter f, decimal price, decimal bufferFactor = 1.02m)
    {
        if (price <= 0 || f.Step <= 0) return 0m;

        // 2% 缓冲：下单瞬间价格抖动时也不至于低于最小名义价值被拒
        decimal need = f.MinNotional * bufferFactor;
        decimal qty = need / price;
        if (qty < f.MinQty) qty = f.MinQty;
        qty = Math.Ceiling(qty / f.Step) * f.Step;

        int guard = 0;
        while (qty * price < f.MinNotional && guard++ < 100) qty += f.Step;
        return qty;
    }

    /// <summary>把价格对齐到交易对的 tickSize（止损/止盈触发价用）。</summary>
    public static decimal RoundToTick(decimal price, decimal tick)
    {
        if (tick <= 0) return price;
        return Math.Round(price / tick, MidpointRounding.AwayFromZero) * tick;
    }
}
