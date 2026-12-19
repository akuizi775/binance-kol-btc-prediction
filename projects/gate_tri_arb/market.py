# -*- coding: utf-8 -*-
"""交易对元数据、精度取整、盘口 VWAP 模拟。全部用 Decimal，避免浮点误差吃掉利润。"""

from decimal import Decimal, ROUND_DOWN, ROUND_UP, getcontext

getcontext().prec = 28

D = Decimal


class PairInfo:
    __slots__ = ("pair", "base", "quote", "price_prec", "amount_prec",
                 "min_base", "min_quote")

    def __init__(self, raw):
        self.pair = raw["id"]
        self.base = raw["base"]
        self.quote = raw["quote"]
        self.price_prec = int(raw.get("precision") or 0)
        self.amount_prec = int(raw.get("amount_precision") or 0)
        self.min_base = D(str(raw.get("min_base_amount") or "0"))
        self.min_quote = D(str(raw.get("min_quote_amount") or "0"))

    def __repr__(self):
        return f"<Pair {self.pair} p{self.price_prec}/a{self.amount_prec}>"


def load_pairs(client):
    """只保留可交易现货对。"""
    out = {}
    for raw in client.currency_pairs():
        if raw.get("trade_status") != "tradable":
            continue
        info = PairInfo(raw)
        out[info.pair] = info
    return out


# ---------------- 精度 ----------------

def floor_to(value, prec):
    step = D(1).scaleb(-int(prec))
    return D(value).quantize(step, rounding=ROUND_DOWN)


def ceil_to(value, prec):
    step = D(1).scaleb(-int(prec))
    return D(value).quantize(step, rounding=ROUND_UP)


# ---------------- 盘口 ----------------

def parse_book(raw):
    bids = [(D(str(p)), D(str(a))) for p, a, *rest in raw.get("bids", []) if D(str(a)) > 0]
    asks = [(D(str(p)), D(str(a))) for p, a, *rest in raw.get("asks", []) if D(str(a)) > 0]
    return bids, asks


def simulate_buy(asks, quote_budget):
    """
    花 quote_budget 吃卖盘，返回 (得到的 base, 实际花费 quote, 最差价, 深度是否耗尽)
    """
    left = D(quote_budget)
    base = D(0)
    worst = D(0)
    for price, amt in asks:
        cost = price * amt
        if cost <= left:
            base += amt
            left -= cost
            worst = price
        else:
            base += left / price
            worst = price
            left = D(0)
            break
    return base, D(quote_budget) - left, worst, left > 0


def simulate_sell(bids, base_amount):
    """
    卖出 base_amount 吃买盘，返回 (得到的 quote, 实际卖出 base, 最差价, 深度是否耗尽)
    """
    left = D(base_amount)
    quote = D(0)
    worst = D(0)
    for price, amt in bids:
        take = amt if amt < left else left
        quote += take * price
        left -= take
        worst = price
        if left <= 0:
            break
    return quote, D(base_amount) - left, worst, left > 0
