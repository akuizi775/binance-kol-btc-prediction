# -*- coding: utf-8 -*-
"""下单执行：逐腿 IOC 限价，按实际成交回填下一步数量；失败自动回滚。"""

import time
from decimal import Decimal

import market

D = Decimal


class ExecutionError(RuntimeError):
    pass


class Executor:
    def __init__(self, client, cfg, pairs, fee_get, logger):
        self.c = client
        self.cfg = cfg
        self.pairs = pairs
        self.fee = fee_get
        self.log = logger
        self.buffer = D(str(cfg.get("slippage_buffer_pct", 0.0004)))
        self.tif = cfg.get("order_time_in_force", "ioc")
        self.account = cfg.get("trade_account", "spot")
        self.levels = int(cfg.get("max_orderbook_levels", 20))

    # ---------------- 账户 ----------------

    def balances(self):
        out = {}
        for row in self.c.spot_accounts() or []:
            cur = row["currency"]
            out[cur] = out.get(cur, D(0)) + D(str(row.get("available") or "0"))
        return out

    def _quote_available(self, currency):
        for row in self.c.spot_accounts() or []:
            if row["currency"] == currency:
                return D(str(row.get("available") or "0"))
        return D(0)

    # ---------------- 单腿 ----------------

    def _book(self, pair):
        raw = self.c.order_book(pair, self.levels)
        return market.parse_book(raw)

    def _place(self, pair, side, amount, price):
        order = self.c.create_order(pair=pair, side=side, amount=amount,
                                    price=price, tif=self.tif, account=self.account)
        filled_base = D(str(order["amount"])) - D(str(order["left"]))
        filled_quote = D(str(order.get("filled_total") or "0"))
        return order, filled_base, filled_quote

    def buy_with_quote(self, pair, quote_amount):
        """
        用 quote_amount 买 base。返回 (净 base, 消耗 quote, 订单)。
        IOC 限价放在卖一上方一点点，吃不到就撤。
        """
        info = self.pairs[pair]
        bids, asks = self._book(pair)
        if not asks:
            raise ExecutionError(f"{pair} 卖盘为空")

        price = market.ceil_to(asks[0][0] * (1 + self.buffer), info.price_prec)
        if price <= 0:
            raise ExecutionError(f"{pair} 限价非法: {price}")

        amount = market.floor_to(D(quote_amount) / price, info.amount_prec)
        if amount <= 0:
            raise ExecutionError(f"{pair} 买入数量取整后为 0（预算 {quote_amount}）")
        if info.min_base > 0 and amount < info.min_base:
            raise ExecutionError(f"{pair} 数量 {amount} < 最小 {info.min_base}")
        if info.min_quote > 0 and amount * price < info.min_quote:
            raise ExecutionError(f"{pair} 金额 {amount * price} < 最小 {info.min_quote}")

        order, filled_base, filled_quote = self._place(pair, "buy", amount, price)
        if filled_base <= 0:
            raise ExecutionError(f"{pair} 买单未成交（IOC 撤单，盘口已变）")

        fee = filled_base * self.fee(pair)
        net = filled_base - fee
        return net, filled_quote, order

    def sell_for_quote(self, pair, base_amount):
        """卖掉 base_amount 的 base。返回 (净 quote, 成交 base, 订单)。"""
        info = self.pairs[pair]
        bids, asks = self._book(pair)
        if not bids:
            raise ExecutionError(f"{pair} 买盘为空")

        amount = market.floor_to(D(base_amount), info.amount_prec)
        if amount <= 0:
            raise ExecutionError(f"{pair} 卖出数量取整后为 0")
        if info.min_base > 0 and amount < info.min_base:
            raise ExecutionError(f"{pair} 数量 {amount} < 最小 {info.min_base}")

        price = market.floor_to(bids[0][0] * (1 - self.buffer), info.price_prec)
        if price <= 0:
            raise ExecutionError(f"{pair} 限价非法: {price}")

        order, filled_base, filled_quote = self._place(pair, "sell", amount, price)
        if filled_base <= 0:
            raise ExecutionError(f"{pair} 卖单未成交（IOC 撤单，盘口已变）")

        fee = filled_quote * self.fee(pair)
        return filled_quote - fee, filled_base, order

    # ---------------- 回滚 ----------------

    def unwind(self, currency, amount):
        """把手里某个币按最优价卖回 hub，尽力而为。"""
        hub = self.cfg["hub"]
        if currency == hub or amount <= 0:
            return None
        pair = f"{currency}_{hub}"
        if pair not in self.pairs:
            pair = f"{hub}_{currency}"
            if pair not in self.pairs:
                self.log.warning("找不到 %s 回 hub 的交易对，只能留仓", currency)
                return None
            # hub_currency 里 currency 是计价币，先卖 hub 换 currency 行不通，
            # 这种情况直接跳过，避免反向操作把仓位搞复杂。
            self.log.warning("%s 只有反向对，跳过回滚", currency)
            return None
        try:
            quote, filled, order = self.sell_for_quote(pair, amount)
            self.log.warning("回滚 %s: 卖出 %.8f → %.8f %s",
                             pair, filled, quote, hub)
            return quote
        except Exception as exc:
            self.log.error("回滚失败 %s: %s", pair, exc)
            return None

    # ---------------- 完整一轮 ----------------

    def run(self, plan, dry_run=False):
        tri = plan.tri
        hub = tri.hub
        start = D(str(self.cfg["start_quote_amount"]))

        if dry_run:
            # 模拟不需要私钥：有账号就按可用余额算，没有就按配置金额算
            budget = start
            if self.c.key:
                try:
                    budget = min(start, self._quote_available(hub))
                except Exception:
                    budget = start
            return self._dry_run(plan, budget)

        available = self._quote_available(hub)
        budget = min(start, available)
        if budget <= 0:
            raise ExecutionError(f"{hub} 可用余额为 0")
        if budget < start:
            self.log.warning("%s 余额 %.4f 不足，按 %.4f 下单", hub, available, budget)

        held_currency = None
        held_amount = D(0)
        t0 = time.time()

        try:
            if tri.direction == 1:
                net_a, spent, o1 = self.buy_with_quote(tri.p_ah.pair, budget)
                held_currency, held_amount = tri.a, net_a
                self.log.info("腿1 BUY  %s  花 %.6f %s 得 %.8f %s",
                              tri.p_ah.pair, spent, hub, net_a, tri.a)

                net_b, sold_a, o2 = self.sell_for_quote(tri.p_ab.pair, net_a)
                held_currency, held_amount = tri.b, net_b
                self.log.info("腿2 SELL %s  卖 %.8f %s 得 %.8f %s",
                              tri.p_ab.pair, sold_a, tri.a, net_b, tri.b)

                final, sold_b, o3 = self.sell_for_quote(tri.p_bh.pair, net_b)
                held_currency, held_amount = None, D(0)
                self.log.info("腿3 SELL %s  卖 %.8f %s 得 %.6f %s",
                              tri.p_bh.pair, sold_b, tri.b, final, hub)
            else:
                # 方向2：HUB → a → b → HUB（买 a/HUB，买 b/a，卖 b/HUB）
                net_a, spent, o1 = self.buy_with_quote(tri.p_ah.pair, budget)
                held_currency, held_amount = tri.a, net_a
                self.log.info("腿1 BUY  %s  花 %.6f %s 得 %.8f %s",
                              tri.p_ah.pair, spent, hub, net_a, tri.a)

                net_b, spent2, o2 = self.buy_with_quote(tri.p_ab.pair, net_a)
                held_currency, held_amount = tri.b, net_b
                self.log.info("腿2 BUY  %s  花 %.8f %s 得 %.8f %s",
                              tri.p_ab.pair, spent2, tri.a, net_b, tri.b)

                final, sold_b, o3 = self.sell_for_quote(tri.p_bh.pair, net_b)
                held_currency, held_amount = None, D(0)
                self.log.info("腿3 SELL %s  卖 %.8f %s 得 %.6f %s",
                              tri.p_bh.pair, sold_b, tri.b, final, hub)

        except Exception as exc:
            self.log.error("执行中断: %s", exc)
            if held_currency and held_amount > 0:
                self.unwind(held_currency, held_amount)
            raise

        pnl = final - budget
        pct = (final / budget) - 1
        self.log.info("完成 %s  投入 %.6f → 回收 %.6f %s  PnL %+.6f (%+.4f%%)  用时 %.2fs",
                      tri.key, budget, final, hub, pnl, pct * 100, time.time() - t0)
        return {
            "ok": pnl > 0,
            "start": budget,
            "final": final,
            "pnl": pnl,
            "pct": pct,
            "seconds": time.time() - t0,
        }

    def _dry_run(self, plan, budget):
        self.log.info("[DRY-RUN] %s  预算 %.6f %s  预估回收 %.6f  预估 %+.4f%%",
                      plan.tri.path_text(), budget, plan.tri.hub,
                      plan.final, plan.profit_pct * 100)
        return {"ok": plan.profit_pct > 0, "start": budget, "final": plan.final,
                "pnl": plan.final - budget, "pct": plan.profit_pct, "seconds": 0.0}
