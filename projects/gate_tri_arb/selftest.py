# -*- coding: utf-8 -*-
"""离线自检：不连网，用构造盘口验证三角精算与精度取整是否正确。

运行：python selftest.py
"""

from decimal import Decimal

import market
import scanner

D = Decimal
FEE = D("0.002")


def P(pair, base, quote, pp=2, ap=6, minb="0.0001", minq="1"):
    return market.PairInfo({
        "id": pair, "base": base, "quote": quote,
        "precision": pp, "amount_precision": ap,
        "min_base_amount": minb, "min_quote_amount": minq,
    })


def check(name, got, want, tol=D("0.000001")):
    ok = abs(D(got) - D(want)) <= tol
    print(f"  [{'OK ' if ok else 'FAIL'}] {name}: got={got} want={want}")
    return ok


def main():
    fails = 0

    # ---------- 精度 ----------
    print("精度取整")
    fails += not check("floor_to(1.23456789, 2)", market.floor_to(D("1.23456789"), 2), "1.23")
    fails += not check("ceil_to(1.23000001, 2)", market.ceil_to(D("1.23000001"), 2), "1.24")
    fails += not check("floor_to(0.00000199, 6)", market.floor_to(D("0.00000199"), 6), "0.000001")

    # ---------- VWAP ----------
    print("盘口 VWAP")
    asks = [(D("3000"), D("10")), (D("3010"), D("10"))]
    base, spent, worst, dry = market.simulate_buy(asks, D("45000"))
    # 3000*10=30000，剩 15000 在 3010 买 4.983388... 个
    fails += not check("buy base", base, D("14.98338870"), D("0.00000002"))
    fails += not check("buy spent", spent, D("45000"), D("0.00000001"))
    fails += not check("buy worst", worst, D("3010"), D("0"))
    if dry:
        print("  [FAIL] 深度不应耗尽"); fails += 1

    bids = [(D("2990"), D("5")), (D("2980"), D("50"))]
    quote, filled, worst, dry = market.simulate_sell(bids, D("6"))
    fails += not check("sell quote", quote, D("2990") * 5 + D("2980"), D("0.00000001"))
    fails += not check("sell filled", filled, D("6"), D("0"))
    if dry:
        print("  [FAIL] 深度不应耗尽"); fails += 1

    _, _, _, dry = market.simulate_sell([(D("2990"), D("1"))], D("6"))
    if not dry:
        print("  [FAIL] 深度不足应被标记"); fails += 1
    else:
        print("  [OK ] 深度不足标记正确")

    # ---------- 三角评价 ----------
    print("三角精算（方向 1：USDT→ETH→BTC→USDT）")
    pairs = {
        "ETH_USDT": P("ETH_USDT", "ETH", "USDT"),
        "BTC_USDT": P("BTC_USDT", "BTC", "USDT"),
        "ETH_BTC": P("ETH_BTC", "ETH", "BTC", 6, 6),
    }
    tri = scanner.Triangle(
        "USDT", "ETH", "BTC",
        pairs["ETH_USDT"], pairs["ETH_BTC"], pairs["BTC_USDT"], 1,
    )
    books = {
        "ETH_USDT": ([(D("3000"), D("100"))], [(D("3000"), D("100"))]),
        "ETH_BTC": ([(D("0.05"), D("100"))], [(D("0.0501"), D("100"))]),
        "BTC_USDT": ([(D("64000"), D("100"))], [(D("64010"), D("100"))]),
    }
    plan = scanner.evaluate(tri, books, D("100"), lambda p: FEE)
    gross = (D(1) / D(3000)) * D("0.05") * D("64000")
    net = ((D(1) / D(3000)) * (1 - FEE) * D("0.05") * (1 - FEE) * D("64000")) * (1 - FEE)
    print(f"  毛收益率 {(gross - 1) * 100:.4f}%  理论净 {(net - 1) * 100:.4f}%  "
          f"引擎 {(plan.profit_pct * 100):.4f}%")
    fails += not check("净收益率", plan.profit_pct, net - 1, D("0.000001"))

    # 无利可图时应为负
    bad_books = dict(books)
    bad_books["BTC_USDT"] = ([(D("59000"), D("100"))], [(D("59010"), D("100"))])
    bad = scanner.evaluate(tri, bad_books, D("100"), lambda p: FEE)
    if bad is None or bad.profit_pct >= 0:
        print("  [FAIL] 亏钱场景应判为负"); fails += 1
    else:
        print(f"  [OK ] 亏钱场景判为 {bad.profit_pct * 100:+.4f}%")

    # ---------- 方向 2 ----------
    print("三角精算（方向 2：USDT→BTC→ETH→USDT）")
    tri2 = scanner.Triangle(
        "USDT", "BTC", "ETH",
        pairs["BTC_USDT"], pairs["ETH_BTC"], pairs["ETH_USDT"], 2,
    )
    plan2 = scanner.evaluate(tri2, books, D("100"), lambda p: FEE)
    print(f"  方向2 收益率 {plan2.profit_pct * 100:+.4f}%（应低于方向1，因为买入价更高）")
    if plan2 and plan2.profit_pct >= plan.profit_pct:
        print("  [FAIL] 方向2 不应高于方向1"); fails += 1
    else:
        print("  [OK ] 方向区分正确")

    # ---------- 腿顺序 ----------
    print("腿顺序与路径文本一致")
    for tag, t, pl in (("方向1", tri, plan), ("方向2", tri2, plan2)):
        if pl is None:
            print(f"  [FAIL] {tag} 没有生成计划"); fails += 1; continue
        expect = [t.p_ah.pair, t.p_ab.pair, t.p_bh.pair]
        actual = [leg[1] for leg in pl.legs]
        ok = expect == actual
        print(f"  [{'OK ' if ok else 'FAIL'}] {tag}: 路径 {t.path_text()}")
        if not ok:
            print(f"       腿实际顺序 {actual} != 期望 {expect}")
            fails += 1

    # ---------- 三角枚举 ----------
    print("三角枚举")
    tris = scanner.build_triangles(pairs, "USDT")
    ok = len(tris) == 2
    print(f"  [{'OK ' if ok else 'FAIL'}] 枚举出 {len(tris)} 个方向（应为 2）")
    fails += not ok

    print()
    if fails:
        print(f"有 {fails} 项未通过")
        return 1
    print("全部通过")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
