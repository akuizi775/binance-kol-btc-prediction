# -*- coding: utf-8 -*-
"""
Gate.io API v4 最小客户端：HMAC-SHA512 签名 + 现货相关端点。

传输层优先用 requests（自带连接复用，延迟更低）；
环境里没装 requests 时退回标准库 http.client，按线程维护 keep-alive 长连接，
不重复做 TLS 握手，装不上任何第三方依赖也能跑。
"""

import hashlib
import hmac
import http.client
import json
import ssl
import threading
import time
import urllib.parse
from urllib.parse import urlencode

try:                                    # 有 requests 就用，没有也不影响运行
    import requests
    _HAS_REQUESTS = True
except ImportError:                     # pragma: no cover
    requests = None
    _HAS_REQUESTS = False


class GateAPIError(RuntimeError):
    def __init__(self, status, label, message, path=""):
        self.status = status
        self.label = label
        self.message = message
        self.path = path
        super().__init__(f"[{status}] {label}: {message} ({path})")


class RateLimited(GateAPIError):
    pass


class _KeepAliveTransport:
    """
    requests 缺席时的兜底传输层。
    用 http.client 做按线程复用的长连接（keep-alive），
    避免每条盘口请求都重新做一次 TLS 握手。
    """

    def __init__(self, timeout=10.0):
        self.timeout = timeout
        self.headers = {}
        self._local = threading.local()

    def _conn(self, host, port, https):
        key = (host, port, https)
        cached = getattr(self._local, "conn", None)
        if cached is not None and getattr(self._local, "key", None) == key:
            return cached
        if cached is not None:
            try:
                cached.close()
            except Exception:
                pass
        if https:
            conn = http.client.HTTPSConnection(
                host, port, timeout=self.timeout,
                context=ssl.create_default_context())
        else:
            conn = http.client.HTTPConnection(host, port, timeout=self.timeout)
        self._local.conn = conn
        self._local.key = key
        return conn

    def _drop(self):
        conn = getattr(self._local, "conn", None)
        if conn is not None:
            try:
                conn.close()
            except Exception:
                pass
        self._local.conn = None
        self._local.key = None

    def request(self, method, url, data=None, headers=None, timeout=None):
        parts = urllib.parse.urlsplit(url)
        is_https = parts.scheme == "https"
        port = parts.port or (443 if is_https else 80)
        target = parts.path + (("?" + parts.query) if parts.query else "")
        body = data.encode("utf-8") if isinstance(data, str) else data

        merged = dict(self.headers)
        merged.update(headers or {})

        last_exc = None
        for attempt in (1, 2):
            conn = self._conn(parts.hostname, port, is_https)
            try:
                conn.request(method, target, body=body, headers=merged)
                resp = conn.getresponse()
                text = resp.read().decode("utf-8", "replace")
                status = resp.status
                if resp.will_close:
                    self._drop()
                return _SimpleResponse(status, text)
            except (http.client.HTTPException, OSError) as exc:
                last_exc = exc
                self._drop()          # 连接复用到已被服务端关闭的 socket，重建一次
                if attempt == 2:
                    raise GateAPIError(0, "NETWORK", str(exc), url) from exc
        raise GateAPIError(0, "NETWORK", str(last_exc), url)


class _SimpleResponse:
    __slots__ = ("status_code", "text")

    def __init__(self, status_code, text):
        self.status_code = status_code
        self.text = text

    def json(self):
        return json.loads(self.text)


class GateClient:
    """
    API v4 签名规则：
        sign_str = method + "\\n" + path + "\\n" + query + "\\n" + sha512(body) + "\\n" + timestamp
        sign     = hmac_sha512(secret, sign_str)
    其中 path 必须带 /api/v4 前缀，query 的拼接顺序要与真实请求一致。
    """

    def __init__(self, key="", secret="", host="https://api.gateio.ws", timeout=10.0):
        self.key = key or ""
        self.secret = secret or ""
        self.host = host.rstrip("/")
        self.timeout = timeout

        if _HAS_REQUESTS:
            self._s = requests.Session()
            # 扫描阶段会并发拉几十个盘口，默认连接池只有 10，会把并发压回去
            try:
                adapter = requests.adapters.HTTPAdapter(
                    pool_connections=32, pool_maxsize=32, max_retries=0)
                self._s.mount("https://", adapter)
                self._s.mount("http://", adapter)
            except Exception:
                pass
        else:
            self._s = _KeepAliveTransport(timeout=timeout)
        self._s.headers.update({
            "Accept": "application/json",
            "Content-Type": "application/json",
            "User-Agent": "gate-tri-arb/1.0",
        })

    # ---------------- 内部 ----------------

    def _sign(self, method, path, query, body):
        ts = str(int(time.time()))
        body_hash = hashlib.sha512((body or "").encode("utf-8")).hexdigest()
        msg = "\n".join([method.upper(), path, query or "", body_hash, ts])
        sig = hmac.new(self.secret.encode("utf-8"),
                       msg.encode("utf-8"), hashlib.sha512).hexdigest()
        return {"KEY": self.key, "Timestamp": ts, "SIGN": sig}

    def _request(self, method, path, query=None, body=None, auth=False):
        full_path = "/api/v4" + path
        qs = urlencode(query) if query else ""
        payload = json.dumps(body, separators=(",", ":")) if body is not None else ""
        headers = self._sign(method, full_path, qs, payload) if auth else {}
        url = self.host + full_path + (("?" + qs) if qs else "")

        resp = self._s.request(method, url, data=payload or None,
                               headers=headers, timeout=self.timeout)

        if resp.status_code == 429:
            raise RateLimited(429, "TOO_MANY_REQUESTS", "rate limited", full_path)
        if resp.status_code >= 400:
            try:
                err = resp.json()
            except (ValueError, AttributeError):
                err = {"label": "HTTP", "message": resp.text[:200]}
            raise GateAPIError(resp.status_code,
                               err.get("label", "UNKNOWN"),
                               err.get("message", "unknown"),
                               full_path)
        return resp.json() if resp.text else None

    # ---------------- 公共行情 ----------------

    def currency_pairs(self):
        return self._request("GET", "/spot/currency_pairs")

    def tickers(self):
        return self._request("GET", "/spot/tickers")

    def order_book(self, pair, limit=20):
        return self._request("GET", "/spot/order_book",
                             {"currency_pair": pair, "limit": int(limit)})

    def server_time(self):
        return self._request("GET", "/spot/time")

    # ---------------- 私有 ----------------

    def spot_accounts(self):
        return self._request("GET", "/spot/accounts", auth=True)

    def spot_fee(self, pair):
        return self._request("GET", "/spot/fee", {"currency_pair": pair}, auth=True)

    def create_order(self, pair, side, amount, price,
                     tif="ioc", account="spot", text=""):
        body = {
            "currency_pair": pair,
            "type": "limit",
            "side": side,
            "amount": str(amount),
            "price": str(price),
            "time_in_force": tif,
            "account": account,
        }
        if text:
            body["text"] = text
        return self._request("POST", "/spot/orders", body=body, auth=True)

    def get_order(self, pair, order_id):
        return self._request("GET", f"/spot/orders/{order_id}",
                             {"currency_pair": pair}, auth=True)
