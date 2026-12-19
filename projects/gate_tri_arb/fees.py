# -*- coding: utf-8 -*-
"""手续费缓存：按需拉 /spot/fee，缓存一小时，拉不到就用兜底费率。"""

from decimal import Decimal

D = Decimal


class FeeCache:
    def __init__(self, client, cfg, logger):
        self.c = client
        self.cfg = cfg
        self.log = logger
        self._cache = {}
        self.default = D(str(cfg.get("default_taker_fee", 0.002)))
        self.ttl = float(cfg.get("fee_cache_seconds", 3600))
        self.auto = bool(cfg.get("auto_fee", True))

    def __call__(self, pair):
        now = __import__("time").time()
        hit = self._cache.get(pair)
        if hit and now - hit[0] < self.ttl:
            return hit[1]

        fee = self.default
        if self.auto and self.c.key:
            try:
                data = self.c.spot_fee(pair)
                raw = data.get("taker_fee") or data.get("fee")
                if raw is not None:
                    fee = D(str(raw))
            except Exception as exc:            # 网络/权限问题都不该中断扫描
                self.log.debug("取 %s 费率失败，用兜底 %s: %s", pair, self.default, exc)

        self._cache[pair] = (now, fee)
        return fee

    def prime(self, pairs):
        """预热一批交易对的费率，避免下单瞬间才发现费用不对。"""
        for p in pairs:
            self(p)
