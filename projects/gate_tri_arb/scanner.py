# -*- coding: utf-8 -*-
"""三角枚举、行情预筛、盘口精算。"""

import time
from decimal import Decimal

import market

D = Decimal


class Triangle:
    """
    direction == 1 :  HUB --(买 A/HUB)--> A --(卖 A/B)--> B --(卖 B/HUB)--> HUB
    direction == 2 :  HUB --(买 B/HUB)--> B --(买 A/B)--> A --(卖 A/HUB)--> HUB
    """

    __slots__ = ("hub", "a", "b", "p_ah", "p_ab", "p_bh", "direction")

    def __init__(self, hub, a, b, p_ah, p_ab, p_bh, direction):
        self.hub = hub
        self.a = a
        self.b = b
        self.p_ah = p_ah
        self.p_ab = p_ab
        self.p_bh = p_bh
        self.direction = direction

    @property
    def key(self):
        return f"{self.a}->{self.b}#{self.direction}"

    def path_text(self):
        if self.direction == 1:
            # HUB → a → b → HUB：买 a/HUB，卖 a/b，卖 b/HUB
            return f"{self.hub}→{self.a}→{self.b}→{self.hub}  " \
                   f"[{self.p_ah.pair} BUY | {self.p_ab.pair} SELL | {self.p_bh.pair} SELL]"
        # HUB → a → b → HUB：买 a/HUB，买 b/a，卖 b/HUB
        return f"{self.hub}→{self.a}→{self.b}→{self.hub}  " \
               f"[{self.p_ah.pair} BUY | {self.p_ab.pair} BUY | {self.p_bh.pair} SELL]"


def build_triangles(pairs, hub, exclude_bases=None):
    """pairs: {pair_id: PairInfo}；返回所有以 hub 为起终点的三角。"""
    exclude = set(exclude_bases or [])
    hub_map = {}
    for p in pairs.values():
        if p.quote == hub and p.base not in exclude:
            hub_map[p.base] = p

    tris = []
    for p in pairs.values():
        # 中间腿：非 hub 计价的交叉盘
        if p.quote == hub or p.base == hub:
            continue
        if p.base in exclude or p.quote in exclude:
            continue
        a_hub = hub_map.get(p.base)
        b_hub = hub_map.get(p.quote)
        if not a_hub or not b_hub:
            continue
        tris.append(Triangle(hub, p.base, p.quote, a_hub, p, b_hub, 1))
        tris.append(Triangle(hub, p.quote, p.base, b_hub, p, a_hub, 2))
    return tris


# ---------------- 快筛（ticker 顶档价） ----------------

def ticker_estimate(tri, ticks, fee_get, start):
    """
    只用 ticker 的 highest_bid / lowest_ask 估一个净收益率，用于排出候选。
    返回 Decimal 收益率（0.01 = 1%），数据缺失返回 None。
    """
    def top(pair, field):
        t = ticks.get(pair)
        if not t:
            return None
        v = t.get(field)
        return D(str(v)) if v else None

    f1 = fee_get(tri.p_ah.pair)
    f2 = fee_get(tri.p_ab.pair)
    f3 = fee_get(tri.p_bh.pair)
    s = D(start)

    try:
        if tri.direction == 1:
            # HUB → a → b → HUB：买 a/HUB，卖 a/b，卖 b/HUB
            ask_ah = top(tri.p_ah.pair, "lowest_ask")
            bid_ab = top(tri.p_ab.pair, "highest_bid")
            bid_bh = top(tri.p_bh.pair, "highest_bid")
            if not (ask_ah and bid_ab and bid_bh):
                return None
            if ask_ah <= 0 or bid_bh <= 0:
                return None
            amt_a = (s / ask_ah) * (1 - f1)
            amt_b = (amt_a * bid_ab) * (1 - f2)
            final = (amt_b * bid_bh) * (1 - f3)
        else:
            # HUB → a → b → HUB：买 a/HUB，买 b/a，卖 b/HUB
            ask_ah = top(tri.p_ah.pair, "lowest_ask")
            ask_ab = top(tri.p_ab.pair, "lowest_ask")
            bid_bh = top(tri.p_bh.pair, "highest_bid")
            if not (ask_ah and ask_ab and bid_bh):
                return None
            if ask_ah <= 0 or ask_ab <= 0:
                return None
            amt_a = (s / ask_ah) * (1 - f1)
            amt_b = (amt_a / ask_ab) * (1 - f2)
            final = (amt_b * bid_bh) * (1 - f3)
    except Exception:
        return None

    return (final / s) - 1


# ---------------- 盘口精算 ----------------

class Plan:
    __slots__ = ("tri", "start", "final", "profit_pct", "legs", "ts")

    def __init__(self, tri, start, final, legs):
        self.tri = tri
        self.start = D(start)
        self.final = D(final)
        self.profit_pct = (self.final / self.start) - 1
        self.legs = legs
        self.ts = time.time()

    def __str__(self):
        return (f"{self.profit_pct * 100:.4f}%  "
                f"{self.start:.4f} → {self.final:.4f}  {self.tri.path_text()}")


def evaluate(tri, books, start, fee_get):
    """
    books: {pair: (bids, asks)}，用真实盘口深度 + 手续费逐腿模拟。
    任一条腿深度不足则返回 None。
    """
    start = D(start)
    if tri.p_ah.pair not in books or tri.p_ab.pair not in books or tri.p_bh.pair not in books:
        return None

    bids_ah, asks_ah = books[tri.p_ah.pair]
    bids_ab, asks_ab = books[tri.p_ab.pair]
    bids_bh, asks_bh = books[tri.p_bh.pair]
    legs = []

    try:
        if tri.direction == 1:
            # 1) 买 a
            amt_a, spent1, worst1, dry1 = market.simulate_buy(asks_ah, start)
            if dry1 or amt_a <= 0:
                return None
            fee1 = amt_a * fee_get(tri.p_ah.pair)
            amt_a -= fee1
            legs.append(("BUY", tri.p_ah.pair, amt_a, worst1, fee1))

            # 2) 卖 a 换 b
            amt_b, filled2, worst2, dry2 = market.simulate_sell(bids_ab, amt_a)
            if dry2 or filled2 <= 0:
                return None
            fee2 = amt_b * fee_get(tri.p_ab.pair)
            amt_b -= fee2
            legs.append(("SELL", tri.p_ab.pair, filled2, worst2, fee2))

            # 3) 卖 b 换 HUB
            final, filled3, worst3, dry3 = market.simulate_sell(bids_bh, amt_b)
            if dry3 or filled3 <= 0:
                return None
            fee3 = final * fee_get(tri.p_bh.pair)
            final -= fee3
            legs.append(("SELL", tri.p_bh.pair, filled3, worst3, fee3))
        else:
            # 1) 买 a（走 a/HUB）
            amt_a, spent1, worst1, dry1 = market.simulate_buy(asks_ah, start)
            if dry1 or amt_a <= 0:
                return None
            fee1 = amt_a * fee_get(tri.p_ah.pair)
            amt_a -= fee1
            legs.append(("BUY", tri.p_ah.pair, amt_a, worst1, fee1))

            # 2) 用 a 买 b（走 b/a 的卖盘）
            amt_b, spent2, worst2, dry2 = market.simulate_buy(asks_ab, amt_a)
            if dry2 or amt_b <= 0:
                return None
            fee2 = amt_b * fee_get(tri.p_ab.pair)
            amt_b -= fee2
            legs.append(("BUY", tri.p_ab.pair, amt_b, worst2, fee2))

            # 3) 卖 b 换 HUB
            final, filled3, worst3, dry3 = market.simulate_sell(bids_bh, amt_b)
            if dry3 or filled3 <= 0:
                return None
            fee3 = final * fee_get(tri.p_bh.pair)
            final -= fee3
            legs.append(("SELL", tri.p_bh.pair, filled3, worst3, fee3))
    except (ZeroDivisionError, ArithmeticError):
        return None

    if final <= 0:
        return None
    return Plan(tri, start, final, legs)


def rank(plans):
    return sorted(plans, key=lambda p: p.profit_pct, reverse=True)
