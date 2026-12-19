'use strict';

/**
 * 币安 USDⓈ-M 永续合约 BTCUSDT 行情（只接永续，不使用现货）。
 *
 * 两条通道都走同一个永续市场：
 *   1. 永续 WebSocket：wss://fstream.binance.com（优先，逐笔实时推送）
 *   2. 永续 REST 轮询：https://fapi.binance.com/fapi/v1/aggTrades
 *      某些网络下永续 WebSocket 能握手但迟迟没有数据，这时每约 1 秒拉取一次永续
 *      聚合成交，按聚合成交 ID 增量推送，同样提供逐笔价格、成交量与主动买卖方向。
 * 两种情况的价格、24h 统计与模拟合约全部来自币安 USDⓈ-M 永续市场。
 *
 * 事件：
 *   'history' (rows)   种子历史成交（服务端用它替换引擎的滚动历史）
 *   'trade'   (tick)   实时成交 {t,p,q,m}
 *   'ticker'  (market) 24h 统计
 *   'status'  (status) 连接状态变化
 */

const { EventEmitter } = require('node:events');

const HISTORY_MS = 10 * 60 * 1000;

const FUTURES_CANDIDATE = Object.freeze({
  id: 'futures',
  label: '币安永续',
  market: 'futures',
  wsBase: 'wss://fstream.binance.com',
  restBase: 'https://fapi.binance.com',
  restPath: '/fapi/v1',
});

// 兼容旧导出名；现在只包含永续市场。
const ALL_CANDIDATES = [FUTURES_CANDIDATE];

function num(v) {
  const n = Number(v);
  return Number.isFinite(n) ? n : null;
}

class BinanceFeed extends EventEmitter {
  constructor(options = {}) {
    super();
    this.symbol = String(options.symbol || 'BTCUSDT').toUpperCase();
    // 固定使用币安 USDⓈ-M 永续市场。
    this.candidates = [FUTURES_CANDIDATE];
    this.probeTimeoutMs = options.probeTimeoutMs ?? 3000;
    this.pollIntervalMs = options.pollIntervalMs ?? 1000;
    this.wsFirstDataTimeoutMs = options.wsFirstDataTimeoutMs ?? 8000;
    this.watchdogMs = options.watchdogMs ?? 25000;
    this.seedPages = options.seedPages ?? 6;
    this.reconnectBaseMs = options.reconnectBaseMs ?? 1000;
    this.reconnectMaxMs = options.reconnectMaxMs ?? 15000;
    this.logger = options.logger || console;

    this.candidate = null;
    this.ws = null;
    this.market = null;

    this._started = false;
    this._stopped = false;
    this._wsLive = false;
    this._status = 'idle';
    this._statusSince = Date.now();
    this._lastMessageAt = 0;
    this._lastDataAt = 0;
    this._lastError = null;
    this._seedLoaded = false;
    this._reconnectAttempt = 0;
    this._pollFails = 0;
    this._polling = false;
    this._lastAggId = null;
    this._lastTickerFetchAt = 0;
    this._pollCooldownUntil = 0;
    this._usedWeight = null;

    this._firstDataTimer = null;
    this._reconnectTimer = null;
    this._pollTimer = null;
    this._watchdogTimer = null;
  }

  // ---------------------------------------------------------------- 生命周期

  async start() {
    if (this._started) return;
    this._started = true;
    this._stopped = false;

    if (!this.candidates.length) {
      this._lastError = '没有可用的永续行情通道';
      this._setStatus('offline');
      this._log(this._lastError);
      return;
    }

    this._setStatus('probing');
    let chosen = null;
    try {
      chosen = await this._probeCandidates();
    } catch (err) {
      this._lastError = err.message;
    }
    if (this._stopped) return;
    if (!chosen) {
      chosen = this.candidates[0];
      this._warn('币安永续 WebSocket 未探测到实时数据，改用币安永续 REST 逐笔轮询并继续重连');
    }
    this.candidate = chosen;
    this._setStatus('connecting');
    this._log(`行情通道: ${chosen.label}（${chosen.id}），交易对 ${this.symbol}，市场 USDⓈ-M 永续`);

    await this._loadHistoryAndTicker();
    if (this._stopped) return;

    this._startPolling();
    this._pollOnce().catch(() => {});
    this._startWatchdog();
    this._openLiveWs();
  }

  stop() {
    this._stopped = true;
    this._clearTimer('_firstDataTimer');
    this._clearTimer('_reconnectTimer');
    if (this._pollTimer) {
      clearInterval(this._pollTimer);
      this._pollTimer = null;
    }
    if (this._watchdogTimer) {
      clearInterval(this._watchdogTimer);
      this._watchdogTimer = null;
    }
    const ws = this.ws;
    this.ws = null;
    this._wsLive = false;
    if (ws) {
      try {
        ws.close();
      } catch {
        /* ignore */
      }
    }
    if (this._status !== 'stopped') {
      this._status = 'stopped';
      this._statusSince = Date.now();
    }
  }

  // ---------------------------------------------------------------- 对外信息

  getStatus() {
    return {
      state: this._status,
      label: this.candidate ? this.candidate.label : null,
      sourceId: this.candidate ? this.candidate.id : null,
      market: this.candidate ? this.candidate.market : null,
      symbol: this.symbol,
      wsLive: this._wsLive,
      reconnectAttempt: this._reconnectAttempt,
      lastDataAt: this._lastDataAt || null,
      lastMessageAt: this._lastMessageAt || null,
      seedLoaded: this._seedLoaded,
      error: this._lastError,
      since: this._statusSince,
    };
  }

  getMarket() {
    return this.market;
  }

  // ---------------------------------------------------------------- 通道探测

  _probeCandidates() {
    const list = this.candidates.slice();
    const run = async (index) => {
      if (index >= list.length || this._stopped) return null;
      const candidate = list[index];
      const result = await this._probeCandidate(candidate);
      if (this._stopped) return null;
      if (result.ok) return candidate;
      this._log(`通道 ${candidate.id} 未收到实时数据（${result.reason}），尝试下一个`);
      return run(index + 1);
    };
    return run(0);
  }

  _probeCandidate(candidate) {
    return new Promise((resolve) => {
      let settled = false;
      let ws = null;
      let timer = null;
      const finish = (ok, reason) => {
        if (settled) return;
        settled = true;
        if (timer) clearTimeout(timer);
        timer = null;
        try {
          if (ws) ws.close();
        } catch {
          /* ignore */
        }
        resolve({ ok, reason });
      };
      timer = setTimeout(() => finish(false, `${this.probeTimeoutMs}ms 内没有首包`), this.probeTimeoutMs);
      try {
        ws = new WebSocket(`${candidate.wsBase}/stream?streams=${this.symbol.toLowerCase()}@aggTrade`);
        ws.onopen = () => {};
        ws.onmessage = () => finish(true, 'ok');
        ws.onerror = (ev) => finish(false, (ev && ev.message) || 'WebSocket error');
        ws.onclose = (ev) => finish(false, `closed ${ev && ev.code != null ? ev.code : ''}`);
      } catch (err) {
        finish(false, err.message);
      }
    });
  }

  // ---------------------------------------------------------------- REST 种子 / 统计

  async _fetchJson(candidate, path, timeoutMs = 8000) {
    const url = `${candidate.restBase}${candidate.restPath}${path}`;
    const res = await fetch(url, {
      signal: AbortSignal.timeout(timeoutMs),
      headers: { 'User-Agent': 'btc-surge-radar/1.0', Accept: 'application/json' },
    });
    const weight = Number(res.headers.get('x-mbx-used-weight-1m'));
    if (Number.isFinite(weight)) this._usedWeight = weight;
    if (!res.ok) throw new Error(`HTTP ${res.status} ${path}`);
    return res.json();
  }

  async _loadHistoryAndTicker() {
    const candidate = this.candidate;
    const tasks = await Promise.allSettled([
      this._fetchTicker(candidate),
      this._fetchSeed(candidate),
    ]);
    const [tickerRes, seedRes] = tasks;

    if (tickerRes.status === 'fulfilled') {
      this._applyMarket(tickerRes.value);
      this._lastTickerFetchAt = Date.now();
      this.emit('ticker', this.market);
    } else {
      this._lastError = `24h 行情获取失败: ${tickerRes.reason && tickerRes.reason.message}`;
      this._warn(this._lastError);
    }

    let rows = [];
    if (seedRes.status === 'fulfilled') {
      rows = seedRes.value;
      this._seedLoaded = true;
      const maxId = rows.reduce((max, row) => (Number.isFinite(row.id) && row.id > max ? row.id : max), 0);
      if (maxId > 0) this._lastAggId = maxId;
      this._log(`永续历史成交种子: ${rows.length} 笔`);
    } else {
      this._lastError = `历史成交获取失败: ${seedRes.reason && seedRes.reason.message}`;
      this._warn(this._lastError);
    }
    this.emit('history', rows);
  }

  async _fetchTicker(candidate) {
    const raw = await this._fetchJson(candidate, `/ticker/24hr?symbol=${this.symbol}`);
    return raw;
  }

  async _fetchSeed(candidate) {
    const pages = Math.max(1, this.seedPages);
    let all = [];
    let endTime = null;
    let latest = null;
    for (let page = 0; page < pages; page += 1) {
      const query = `?symbol=${this.symbol}&limit=1000${endTime != null ? `&endTime=${endTime}` : ''}`;
      const rows = await this._fetchJson(candidate, `/aggTrades${query}`);
      if (!Array.isArray(rows) || !rows.length) break;
      const mapped = [];
      for (const row of rows) {
        const t = Number(row.T);
        const p = Number(row.p);
        if (!Number.isFinite(t) || !Number.isFinite(p) || p <= 0) continue;
        mapped.push({
          id: Number(row.a),
          t,
          p,
          q: Number(row.q) || 0,
          m: Boolean(row.m),
        });
      }
      if (!mapped.length) break;
      mapped.sort((a, b) => a.t - b.t);
      all.push(...mapped);
      let earliest = mapped[0].t;
      let newest = mapped[mapped.length - 1].t;
      for (const row of mapped) {
        if (row.t < earliest) earliest = row.t;
        if (row.t > newest) newest = row.t;
      }
      if (latest == null) latest = newest;
      if (latest - earliest >= HISTORY_MS) break;
      if (mapped.length < 1000) break;
      endTime = earliest - 1;
    }
    if (!all.length) return [];
    all.sort((a, b) => a.t - b.t);
    if (latest == null) latest = all[all.length - 1].t;
    const cutoff = latest - HISTORY_MS;
    all = all.filter((row) => row.t >= cutoff);
    // 跨页按聚合成交 ID 去重（同一毫秒内可以有多笔不同 ID 的成交）。
    const seen = new Set();
    const out = [];
    for (const row of all) {
      const key = Number.isFinite(row.id) ? `id:${row.id}` : `${row.t}|${row.p}|${row.q}`;
      if (seen.has(key)) continue;
      seen.add(key);
      out.push(row);
    }
    return out;
  }

  _applyMarket(raw) {
    const lastPrice = num(raw.lastPrice ?? raw.c ?? raw.price);
    const market = {
      lastPrice,
      pct24: num(raw.priceChangePercent ?? raw.P),
      high24: num(raw.highPrice ?? raw.h),
      low24: num(raw.lowPrice ?? raw.l),
      quoteVolume24: num(raw.quoteVolume ?? raw.q),
      priceChange24: num(raw.priceChange ?? raw.p),
      open24: num(raw.openPrice ?? raw.o),
      time: Date.now(),
    };
    if (market.lastPrice == null) return;
    this.market = market;
    this._lastDataAt = Date.now();
  }

  // ---------------------------------------------------------------- 实时流

  _streamUrl() {
    const symbol = this.symbol.toLowerCase();
    return `${this.candidate.wsBase}/stream?streams=${symbol}@aggTrade/${symbol}@ticker`;
  }

  _openLiveWs() {
    if (this._stopped || !this.candidate) return;
    this._clearTimer('_firstDataTimer');
    let ws;
    try {
      ws = new WebSocket(this._streamUrl());
    } catch (err) {
      this._lastError = err.message;
      this._wsLive = false;
      this._scheduleReconnect();
      return;
    }
    this.ws = ws;
    this._wsLive = false;
    this._lastMessageAt = Date.now();

    ws.onopen = () => {
      if (this.ws !== ws) return;
      this._lastMessageAt = Date.now();
      this._firstDataTimer = setTimeout(() => {
        if (this.ws !== ws || this._wsLive) return;
        this._warn('实时流已连接但长时间没有数据，重建连接');
        this._firstDataTimer = null;
        this.ws = null;
        try {
          ws.close();
        } catch {
          /* ignore */
        }
        this._scheduleReconnect();
      }, this.wsFirstDataTimeoutMs);
    };

    ws.onmessage = (ev) => {
      if (this.ws !== ws) return;
      this._handleMessage(ev);
    };

    ws.onerror = () => {
      /* 具体错误由 onclose 处理，避免重复重连 */
    };

    ws.onclose = () => {
      if (this.ws !== ws) return;
      this.ws = null;
      this._wsLive = false;
      this._clearTimer('_firstDataTimer');
      if (this._stopped) return;
      this._scheduleReconnect();
    };
  }

  _handleMessage(ev) {
    let msg;
    try {
      msg = JSON.parse(typeof ev.data === 'string' ? ev.data : String(ev.data));
    } catch {
      return;
    }
    const data = msg && msg.data ? msg.data : msg;
    if (!data || typeof data !== 'object') return;
    this._lastMessageAt = Date.now();

    if (data.e === 'aggTrade') {
      const p = Number(data.p);
      if (!Number.isFinite(p) || p <= 0) return;
      const aggId = Number(data.a);
      if (Number.isFinite(aggId)) {
        // 记住已经通过 WebSocket 处理到的聚合成交 ID；切回 REST 轮询时从这里继续，避免重复。
        this._lastAggId = this._lastAggId == null ? aggId : Math.max(this._lastAggId, aggId);
      }
      this._markLive();
      this._lastDataAt = Date.now();
      this.emit('trade', {
        t: this._lastDataAt,
        p,
        q: Number(data.q) || 0,
        m: Boolean(data.m),
      });
      return;
    }

    if (data.e === '24hrTicker') {
      this._markLive();
      this._applyMarket(data);
      this.emit('ticker', this.market);
    }
  }

  _markLive() {
    this._clearTimer('_firstDataTimer');
    if (this._wsLive) return;
    this._wsLive = true;
    this._reconnectAttempt = 0;
    this._pollFails = 0;
    this._lastError = null;
    this._setStatus('live');
  }

  _scheduleReconnect() {
    if (this._stopped) return;
    if (this._reconnectTimer) return;
    this._reconnectAttempt += 1;
    this._setStatus('reconnecting');
    const exp = Math.min(
      this.reconnectMaxMs,
      this.reconnectBaseMs * 2 ** Math.min(this._reconnectAttempt - 1, 5),
    );
    const delay = exp + Math.floor(Math.random() * 300);
    this._reconnectTimer = setTimeout(() => {
      this._reconnectTimer = null;
      this._openLiveWs();
    }, delay);
  }

  // ---------------------------------------------------------------- 永续 REST 逐笔轮询

  _startPolling() {
    if (this._pollTimer) return;
    this._pollTimer = setInterval(() => {
      this._pollOnce().catch(() => {});
    }, this.pollIntervalMs);
  }

  async _pollOnce() {
    if (this._stopped || !this.candidate || this._polling || this._wsLive) return;
    if (Date.now() < this._pollCooldownUntil) return;
    this._polling = true;
    try {
      const candidate = this.candidate;
      const needTicker = !this.market || Date.now() - this._lastTickerFetchAt >= 4000;
      // 永续聚合成交是主行情：带价格、数量、主动买卖方向与成交 ID。
      const [aggRows, ticker] = await Promise.all([
        this._fetchJson(candidate, `/aggTrades?symbol=${this.symbol}&limit=1000`),
        needTicker ? this._fetchTicker(candidate) : Promise.resolve(null),
      ]);
      if (this._stopped || this._wsLive) return;

      if (needTicker && ticker) {
        this._applyMarket(ticker);
        this._lastTickerFetchAt = Date.now();
        this.emit('ticker', this.market);
      }

      if (!Array.isArray(aggRows)) throw new Error('aggTrades 返回格式异常');
      const parsed = [];
      for (const row of aggRows) {
        const id = Number(row.a);
        const t = Number(row.T);
        const p = Number(row.p);
        if (!Number.isFinite(id) || !Number.isFinite(t) || !Number.isFinite(p) || p <= 0) continue;
        parsed.push({ id, t, p, q: Number(row.q) || 0, m: Boolean(row.m) });
      }
      if (!parsed.length) throw new Error('aggTrades 没有有效成交');
      parsed.sort((a, b) => a.id - b.id);
      const maxId = parsed[parsed.length - 1].id;
      const latest = parsed[parsed.length - 1];

      // 种子历史拉取失败时，用首轮永续成交先补全历史，不补发旧信号。
      if (this._lastAggId == null) {
        if (!this._seedLoaded) {
          const cutoff = latest.t - HISTORY_MS;
          const rows = parsed
            .filter((row) => row.t >= cutoff)
            .map((row) => ({ t: row.t, p: row.p, q: row.q, m: row.m }));
          this._seedLoaded = true;
          this._lastAggId = maxId;
          this._applyMarketFromTrade(latest);
          this.emit('history', rows);
        } else {
          this._lastAggId = maxId;
        }
        this._pollFails = 0;
        this._lastError = null;
        this._lastDataAt = Date.now();
        if (this._status !== 'live' && this._status !== 'fallback') this._setStatus('fallback');
        return;
      }

      const fresh = parsed.filter((row) => row.id > this._lastAggId);
      let lastTrade = null;
      for (const row of fresh) {
        lastTrade = row;
        this.emit('trade', { t: row.t, p: row.p, q: row.q, m: row.m });
      }
      if (maxId > this._lastAggId) this._lastAggId = maxId;
      if (lastTrade) {
        this._lastDataAt = Date.now();
        this._applyMarketFromTrade(lastTrade);
      } else if (!this._lastDataAt) {
        this._lastDataAt = Date.now();
      }
      this._pollFails = 0;
      this._lastError = null;
      this._setStatus('fallback');
      // 正常情况下 1 秒轮询约消耗 1200 权重/分钟（上限 2400）；接近上限时短暂降速。
      if (this._usedWeight != null && this._usedWeight >= 2200) {
        this._pollCooldownUntil = Date.now() + 20000;
      }
    } catch (err) {
      this._pollFails += 1;
      this._lastError = err.message;
      if (/HTTP (418|429)/.test(err.message || '')) {
        this._pollCooldownUntil = Date.now() + 30000;
      }
      if (this._pollFails >= 3 && this._status !== 'live' && this._status !== 'stopped') {
        this._setStatus('offline');
      }
    } finally {
      this._polling = false;
    }
  }

  /** 轮询到新成交后同步 24h 快照里的最新价，下一轮 ticker 会再校正 24h 统计。 */
  _applyMarketFromTrade(trade) {
    if (!trade) return;
    if (!this.market) {
      this.market = {
        lastPrice: trade.p,
        pct24: null,
        high24: null,
        low24: null,
        quoteVolume24: null,
        priceChange24: null,
        open24: null,
        time: Date.now(),
      };
      return;
    }
    this.market = { ...this.market, lastPrice: trade.p, time: Date.now() };
  }

  // ---------------------------------------------------------------- 看门狗 / 状态

  _startWatchdog() {
    if (this._watchdogTimer) return;
    this._watchdogTimer = setInterval(() => {
      if (this._stopped || !this.ws || !this._wsLive) return;
      if (Date.now() - this._lastMessageAt <= this.watchdogMs) return;
      this._warn('实时流超过看门狗时限没有新数据，重建连接');
      const ws = this.ws;
      this.ws = null;
      this._wsLive = false;
      this._clearTimer('_firstDataTimer');
      try {
        ws.close();
      } catch {
        /* ignore */
      }
      this._scheduleReconnect();
    }, 5000);
  }

  _clearTimer(name) {
    const timer = this[name];
    if (timer) {
      clearTimeout(timer);
      this[name] = null;
    }
  }

  _setStatus(state) {
    if (this._status === state) return;
    this._status = state;
    this._statusSince = Date.now();
    this.emit('status', this.getStatus());
  }

  _log(message) {
    this.logger.log?.(`[feed] ${message}`);
  }

  _warn(message) {
    this.logger.warn?.(`[feed] ${message}`);
  }
}

module.exports = { BinanceFeed, FUTURES_CANDIDATE, ALL_CANDIDATES };
