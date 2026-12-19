'use strict';

/**
 * BTC 急涨急跌雷达 —— 信号检测 + 模拟合约交易引擎（纯逻辑，不依赖网络/文件）。
 *
 * 设计要点
 *  - 价格窗口用滚动窗口内的实际成交（aggTrade）计算，窗口必须有完整的历史覆盖。
 *  - 信号采用“上穿阈值”的边沿触发 + 同向冷却，持续单边行情不会反复刷屏。
 *  - 模拟合约按逐仓处理，计入 taker 手续费与滑点，支持止盈/止损/超时/反向信号/强平。
 *  - 引擎状态（settings / account / position / trades / alerts / equityCurve）可序列化。
 */

const { EventEmitter } = require('node:events');
const crypto = require('node:crypto');

const HISTORY_MS = 10 * 60 * 1000;
const BASELINE_MS = 5 * 60 * 1000;
const PRICE_HISTORY_WINDOW_MS = 5 * 60 * 1000;
const MAX_POINTS = 40000;
const MAX_TRADES = 5000;
const MAX_ALERTS = 500;
const MAX_CURVE = 720;
const EQUITY_SAMPLE_MS = 10 * 1000;
const LOT_STEP = 0.001;
const MAINTENANCE_MARGIN_RATE = 0.005;
const DEFAULT_INITIAL_BALANCE = 10000;
const MIN_INITIAL_BALANCE = 100;
const MAX_INITIAL_BALANCE = 100000000;

const SETTING_RULES = Object.freeze({
  windowSec: Object.freeze({ min: 5, max: 120, step: 1, integer: true, label: '检测窗口', unit: '秒' }),
  thresholdPct: Object.freeze({ min: 0.05, max: 5, step: 0.01, label: '触发幅度', unit: '%' }),
  cooldownSec: Object.freeze({ min: 5, max: 300, step: 1, integer: true, label: '同向冷却', unit: '秒' }),
  autoTrade: Object.freeze({ boolean: true, label: '自动跟单' }),
  marginPerTrade: Object.freeze({ min: 10, max: 1000000, step: 10, label: '每单保证金', unit: 'USDT' }),
  leverage: Object.freeze({ min: 1, max: 125, step: 1, integer: true, label: '杠杆', unit: 'x' }),
  tpPct: Object.freeze({ min: 0, max: 50, step: 0.05, label: '止盈', unit: '%' }),
  slPct: Object.freeze({ min: 0, max: 50, step: 0.05, label: '止损', unit: '%' }),
  maxHoldSec: Object.freeze({ min: 0, max: 7200, step: 1, integer: true, label: '最长持仓', unit: '秒' }),
  feeRatePct: Object.freeze({ min: 0, max: 0.5, step: 0.005, label: '手续费率(单边)', unit: '%' }),
  slippageBps: Object.freeze({ min: 0, max: 50, step: 0.5, label: '滑点', unit: 'bp' }),
});

const DEFAULT_SETTINGS = Object.freeze({
  windowSec: 15,
  thresholdPct: 0.25,
  cooldownSec: 30,
  autoTrade: true,
  marginPerTrade: 1000,
  leverage: 10,
  tpPct: 0.6,
  slPct: 0.35,
  maxHoldSec: 180,
  feeRatePct: 0.05,
  slippageBps: 1,
});

class EngineError extends Error {
  constructor(code, message) {
    super(message || code);
    this.name = 'EngineError';
    this.code = code;
  }
}

function decimalsOf(step) {
  const s = String(step);
  if (s.includes('e-')) return Number(s.split('e-')[1]);
  const i = s.indexOf('.');
  return i === -1 ? 0 : s.length - i - 1;
}

function round(n, digits = 8) {
  if (!Number.isFinite(n)) return 0;
  const f = 10 ** digits;
  return Math.round((n + Number.EPSILON) * f) / f;
}

function floorToStep(n, step = LOT_STEP) {
  if (!Number.isFinite(n) || n <= 0) return 0;
  const digits = decimalsOf(step);
  const f = 10 ** digits;
  return Math.floor((n + 1e-12) * f) / f;
}

function isFiniteNumber(v) {
  return typeof v === 'number' && Number.isFinite(v);
}

/**
 * 校验输入设置；非数字抛错，越界自动夹到合法区间（API 侧安全）。
 * 未传入的字段沿用 base。
 */
function normalizeSettings(input, base = DEFAULT_SETTINGS) {
  if (!input || typeof input !== 'object' || Array.isArray(input)) {
    throw new EngineError('INVALID_SETTINGS', '设置必须是一个对象');
  }
  const out = { ...base };
  const bad = [];
  for (const [key, rule] of Object.entries(SETTING_RULES)) {
    if (!Object.prototype.hasOwnProperty.call(input, key) || input[key] === undefined) continue;
    const raw = input[key];
    if (rule.boolean) {
      if (typeof raw === 'boolean') out[key] = raw;
      else if (raw === 0 || raw === 1) out[key] = Boolean(raw);
      else if (raw === 'true' || raw === 'false') out[key] = raw === 'true';
      else bad.push(key);
      continue;
    }
    const value = typeof raw === 'number' ? raw : Number(String(raw).trim());
    if (!Number.isFinite(value)) {
      bad.push(key);
      continue;
    }
    let v = Math.min(rule.max, Math.max(rule.min, value));
    if (rule.integer) v = Math.round(v);
    v = round(v, decimalsOf(rule.step));
    out[key] = Math.min(rule.max, Math.max(rule.min, v));
  }
  if (bad.length) {
    throw new EngineError('INVALID_SETTINGS', `以下设置不是有效数字: ${bad.join(', ')}`);
  }
  return { ...DEFAULT_SETTINGS, ...out };
}

function createDefaultState(now = Date.now(), settings = DEFAULT_SETTINGS) {
  const normalized = normalizeSettings(settings, DEFAULT_SETTINGS);
  return {
    version: 1,
    settings: normalized,
    account: {
      initialBalance: DEFAULT_INITIAL_BALANCE,
      balance: DEFAULT_INITIAL_BALANCE,
      realizedPnl: 0,
      fees: 0,
      peakEquity: DEFAULT_INITIAL_BALANCE,
      maxDrawdownAbs: 0,
      maxDrawdownPct: 0,
      resetAt: now,
    },
    position: null,
    trades: [],
    alerts: [],
    equityCurve: [{ t: now, v: DEFAULT_INITIAL_BALANCE }],
  };
}

function validPosition(p) {
  return Boolean(
    p &&
      typeof p === 'object' &&
      (p.side === 'LONG' || p.side === 'SHORT') &&
      isFiniteNumber(p.entryPrice) &&
      p.entryPrice > 0 &&
      isFiniteNumber(p.qty) &&
      p.qty > 0 &&
      isFiniteNumber(p.margin) &&
      p.margin > 0 &&
      isFiniteNumber(p.leverage) &&
      p.leverage >= 1 &&
      isFiniteNumber(p.liqPrice) &&
      isFiniteNumber(p.openedAt) &&
      isFiniteNumber(p.entryFee) &&
      typeof p.id === 'string' &&
      typeof p.side === 'string',
  );
}

/**
 * 将磁盘上的旧状态安全合并到当前 schema；结构异常时返回 null。
 */
function hydrateState(raw, now = Date.now()) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return null;
  let settings;
  try {
    settings = normalizeSettings(raw.settings || {}, DEFAULT_SETTINGS);
  } catch {
    settings = { ...DEFAULT_SETTINGS };
  }
  const base = createDefaultState(now, settings);
  const srcAccount = raw.account && typeof raw.account === 'object' ? raw.account : {};
  const initialBalance = isFiniteNumber(srcAccount.initialBalance)
    ? Math.min(MAX_INITIAL_BALANCE, Math.max(MIN_INITIAL_BALANCE, srcAccount.initialBalance))
    : DEFAULT_INITIAL_BALANCE;
  const account = {
    ...base.account,
    initialBalance,
    balance: isFiniteNumber(srcAccount.balance) ? srcAccount.balance : initialBalance,
    realizedPnl: isFiniteNumber(srcAccount.realizedPnl) ? srcAccount.realizedPnl : 0,
    fees: isFiniteNumber(srcAccount.fees) ? srcAccount.fees : 0,
    peakEquity: isFiniteNumber(srcAccount.peakEquity) ? srcAccount.peakEquity : initialBalance,
    maxDrawdownAbs: isFiniteNumber(srcAccount.maxDrawdownAbs) ? srcAccount.maxDrawdownAbs : 0,
    maxDrawdownPct: isFiniteNumber(srcAccount.maxDrawdownPct) ? srcAccount.maxDrawdownPct : 0,
    resetAt: isFiniteNumber(srcAccount.resetAt) ? srcAccount.resetAt : now,
  };
  account.peakEquity = Math.max(account.peakEquity, account.balance);

  const position = validPosition(raw.position)
    ? {
        ...raw.position,
        tpPrice: isFiniteNumber(raw.position.tpPrice) ? raw.position.tpPrice : null,
        slPrice: isFiniteNumber(raw.position.slPrice) ? raw.position.slPrice : null,
        notional: isFiniteNumber(raw.position.notional) ? raw.position.notional : raw.position.qty * raw.position.entryPrice,
        maxHoldSec: isFiniteNumber(raw.position.maxHoldSec) ? raw.position.maxHoldSec : 0,
      }
    : null;

  const trades = Array.isArray(raw.trades)
    ? raw.trades.filter((t) => t && typeof t === 'object' && isFiniteNumber(t.netPnl) && isFiniteNumber(t.closedAt))
    : [];
  const alerts = Array.isArray(raw.alerts)
    ? raw.alerts.filter((a) => a && typeof a === 'object' && isFiniteNumber(a.ts) && typeof a.id === 'string')
    : [];
  const equityCurve = Array.isArray(raw.equityCurve)
    ? raw.equityCurve.filter((p) => p && isFiniteNumber(p.t) && isFiniteNumber(p.v))
    : [];

  return {
    version: 1,
    settings,
    account,
    position,
    trades: trades.slice(-MAX_TRADES),
    alerts: alerts.slice(-MAX_ALERTS),
    equityCurve: equityCurve.length ? equityCurve.slice(-MAX_CURVE) : [{ t: now, v: round(account.balance, 2) }],
  };
}

class PaperEngine extends EventEmitter {
  constructor({ state = null, now = Date.now() } = {}) {
    super();
    this.state = hydrateState(state, now) || createDefaultState(now);
    /** @type {Array<{t:number,p:number,q:number,quote:number,buyQuote:number|null}>} */
    this._points = [];
    this._lastPrice = null;
    this._lastTime = 0;
    this._cond = { up: false, down: false };
    this._lastAlertAt = { UP: 0, DOWN: 0 };
    this._lastEquitySampleAt = now;
    this._initializedAt = now;
  }

  // ---------------------------------------------------------------- 行情输入

  /**
   * 注入历史成交（启动时用 Binance 最近成交补全图表和滚动窗口），不触发信号/交易。
   * @param {Array<{t:number,p:number,q?:number,m?:boolean}>} rows
   */
  seedHistory(rows) {
    if (!Array.isArray(rows) || !rows.length) return 0;
    const clean = [];
    for (const row of rows) {
      if (!row || typeof row !== 'object') continue;
      const t = Number(row.t);
      const p = Number(row.p);
      if (!Number.isFinite(t) || !Number.isFinite(p) || p <= 0) continue;
      clean.push({ t, p, q: Number.isFinite(Number(row.q)) && Number(row.q) > 0 ? Number(row.q) : 0, m: row.m });
    }
    if (!clean.length) return 0;
    clean.sort((a, b) => a.t - b.t);
    for (const row of clean) this._points.push(this._makePoint(row.t, row.p, row.q, row.m));
    this._points.sort((a, b) => a.t - b.t);
    const latest = this._points[this._points.length - 1];
    this._lastPrice = latest.p;
    this._lastTime = latest.t;
    this._trimPoints(latest.t);
    const m = this.computeMetrics(latest.t);
    this._cond.up = m.pctWindow != null && m.pctWindow >= this.state.settings.thresholdPct;
    this._cond.down = m.pctWindow != null && m.pctWindow <= -this.state.settings.thresholdPct;
    this._updateEquityStats(latest.t);
    this._sampleEquity(latest.t, false);
    return clean.length;
  }

  /**
   * 切换行情源时清空历史并重新灌入种子数据，避免两个市场的价格混在同一个滚动窗口里。
   */
  replaceHistory(rows) {
    this._points = [];
    this._lastPrice = null;
    this._lastTime = 0;
    this._cond = { up: false, down: false };
    this._lastAlertAt = { UP: 0, DOWN: 0 };
    const added = this.seedHistory(rows);
    return added;
  }

  /**
   * 注入一笔最新行情。返回 {tick, alert, trades} 便于测试/调用方。
   * t 为毫秒时间戳；q 为数量（币）；m 为 true 表示主动卖出（buyer is maker）。
   */
  ingest(tick) {
    const tRaw = Number(tick && tick.t);
    const price = Number(tick && tick.p);
    if (!Number.isFinite(price) || price <= 0) return null;
    let time = Number.isFinite(tRaw) ? tRaw : (this._lastTime || Date.now());
    if (this._lastTime && time < this._lastTime) return null; // 丢弃乱序旧数据

    const qty = Number.isFinite(Number(tick.q)) && Number(tick.q) >= 0 ? Number(tick.q) : 0;
    this._points.push(this._makePoint(time, price, qty, tick.m));
    this._lastPrice = price;
    this._lastTime = time;
    this._trimPoints(time);

    const tradeEvents = [];
    let changed = false;

    // 1) 先处理已有持仓的止盈/止损/强平/超时
    const riskEvent = this._checkRiskExit(time);
    if (riskEvent) {
      tradeEvents.push(riskEvent);
      changed = true;
    }

    // 2) 计算信号
    const metrics = this.computeMetrics(time);
    const s = this.state.settings;
    const up = metrics.pctWindow != null && metrics.pctWindow >= s.thresholdPct;
    const down = metrics.pctWindow != null && metrics.pctWindow <= -s.thresholdPct;
    let direction = null;
    if (up && !this._cond.up && time - this._lastAlertAt.UP >= s.cooldownSec * 1000) direction = 'UP';
    else if (down && !this._cond.down && time - this._lastAlertAt.DOWN >= s.cooldownSec * 1000) direction = 'DOWN';
    this._cond.up = up;
    this._cond.down = down;

    let alert = null;
    if (direction) {
      const magnitude = Math.abs(metrics.pctWindow);
      const ratio = magnitude / s.thresholdPct;
      const strength = ratio >= 2 ? 'extreme' : ratio >= 1.5 ? 'strong' : 'normal';
      alert = {
        id: crypto.randomUUID(),
        ts: time,
        side: direction,
        pct: round(metrics.pctWindow, 4),
        price: round(price, 2),
        windowSec: s.windowSec,
        thresholdPct: s.thresholdPct,
        ratio: round(ratio, 2),
        strength,
        volumeRatio: metrics.volumeRatio == null ? null : round(metrics.volumeRatio, 2),
        takerBuyRatio: metrics.takerBuyRatio == null ? null : round(metrics.takerBuyRatio, 4),
        autoTrade: s.autoTrade,
        action: 'AUTO_DISABLED',
      };
      this._lastAlertAt[direction] = time;

      if (s.autoTrade) {
        const wanted = direction === 'UP' ? 'LONG' : 'SHORT';
        const existing = this.state.position;
        if (!existing) {
          const opened = this._openPosition(wanted, { now: time, trigger: 'alert', alertId: alert.id });
          if (opened.ok) {
            alert.action = 'OPENED';
            alert.positionId = opened.position.id;
            tradeEvents.push({ type: 'open', position: opened.position });
          } else {
            alert.action = opened.error === 'INSUFFICIENT_BALANCE' ? 'INSUFFICIENT_BALANCE' : 'OPEN_FAILED';
          }
        } else if (existing.side === wanted) {
          alert.action = 'SKIPPED_SAME_DIRECTION';
        } else {
          const closed = this._closePosition('REVERSE_SIGNAL', { now: time });
          if (closed.ok) {
            tradeEvents.push({ type: 'close', trade: closed.trade });
            const opened = this._openPosition(wanted, { now: time, trigger: 'alert', alertId: alert.id });
            if (opened.ok) {
              alert.action = 'REVERSED';
              alert.positionId = opened.position.id;
              tradeEvents.push({ type: 'open', position: opened.position });
            } else {
              alert.action = opened.error === 'INSUFFICIENT_BALANCE' ? 'INSUFFICIENT_BALANCE' : 'OPEN_FAILED';
            }
          } else {
            alert.action = 'OPEN_FAILED';
          }
        }
      }

      this.state.alerts.push(alert);
      if (this.state.alerts.length > MAX_ALERTS) this.state.alerts.splice(0, this.state.alerts.length - MAX_ALERTS);
      changed = true;
    }

    // 3) 账户权益 / 回撤 / 净值曲线
    this._updateEquityStats(time);
    this._sampleEquity(time, changed);

    // 4) 事件（保证先交易、再信号、再 tick、最后 state）
    for (const ev of tradeEvents) this.emit('trade', ev);
    if (alert) this.emit('alert', alert);
    this.emit('tick', metrics);
    if (changed) this.emit('changed');

    return { tick: metrics, alert, trades: tradeEvents };
  }

  // ---------------------------------------------------------------- 信号

  _makePoint(t, p, q, m) {
    const quote = p * q;
    let buyQuote = null;
    if (m === true || m === false) buyQuote = m ? 0 : quote;
    return { t, p, q, quote, buyQuote };
  }

  _trimPoints(now) {
    const cutoff = now - HISTORY_MS;
    let cut = 0;
    while (cut < this._points.length - 2 && this._points[cut].t < cutoff) cut += 1;
    if (this._points.length > MAX_POINTS) cut = Math.max(cut, this._points.length - MAX_POINTS + Math.floor(MAX_POINTS * 0.05));
    if (cut > 0) this._points.splice(0, cut);
  }

  _priceAtOrBefore(ts) {
    let lo = 0;
    let hi = this._points.length - 1;
    let ans = -1;
    while (lo <= hi) {
      const mid = (lo + hi) >> 1;
      if (this._points[mid].t <= ts) {
        ans = mid;
        lo = mid + 1;
      } else {
        hi = mid - 1;
      }
    }
    return ans >= 0 ? this._points[ans].p : null;
  }

  _pctOver(windowMs, now) {
    if (!this._points.length || this._lastPrice == null) return null;
    // 窗口必须有完整覆盖，避免启动后前几秒用短样本冒充长窗口。
    if (this._points[0].t > now - windowMs) return null;
    const ref = this._priceAtOrBefore(now - windowMs);
    if (ref == null || ref <= 0) return null;
    return ((this._lastPrice - ref) / ref) * 100;
  }

  _windowFlow(now, windowMs) {
    const start = now - windowMs;
    let quote = 0;
    let buyQuote = 0;
    let takerKnown = true;
    let count = 0;
    for (let i = this._points.length - 1; i >= 0; i -= 1) {
      const pt = this._points[i];
      if (pt.t <= start) break;
      count += 1;
      quote += pt.quote;
      if (pt.quote > 0) {
        if (pt.buyQuote == null) takerKnown = false;
        else buyQuote += pt.buyQuote;
      }
    }
    return { quote, buyQuote, takerKnown, count };
  }

  _baselineVolume(now, windowMs) {
    const end = now - windowMs;
    const start = end - BASELINE_MS;
    let quote = 0;
    let firstT = null;
    for (const pt of this._points) {
      if (pt.t > end) break;
      if (pt.t >= start) {
        quote += pt.quote;
        if (firstT == null) firstT = pt.t;
      }
    }
    if (firstT == null) return null;
    const span = Math.min(BASELINE_MS, end - firstT);
    if (span < windowMs * 0.5) return null; // 基线样本太短，不给出不可靠的量比
    return quote * (windowMs / span);
  }

  computeMetrics(now = this._lastTime) {
    const s = this.state.settings;
    const windowMs = s.windowSec * 1000;
    const pctWindow = this._pctOver(windowMs, now);
    const pct60 = this._pctOver(60 * 1000, now);
    const flow = this._windowFlow(now, windowMs);
    let volumeRatio = null;
    if (flow.quote > 0) {
      const baseline = this._baselineVolume(now, windowMs);
      if (baseline != null && baseline > 0) volumeRatio = flow.quote / baseline;
    }
    const takerBuyRatio = flow.quote > 0 && flow.takerKnown ? flow.buyQuote / flow.quote : null;

    let state = 'warmup';
    if (pctWindow != null) {
      if (pctWindow >= s.thresholdPct) state = 'alert-up';
      else if (pctWindow <= -s.thresholdPct) state = 'alert-down';
      else if (Math.abs(pctWindow) >= s.thresholdPct * 0.5) state = pctWindow > 0 ? 'watch-up' : 'watch-down';
      else state = 'calm';
    }

    return {
      t: now,
      price: this._lastPrice,
      pctWindow: pctWindow == null ? null : round(pctWindow, 4),
      pct60: pct60 == null ? null : round(pct60, 4),
      windowSec: s.windowSec,
      thresholdPct: s.thresholdPct,
      volumeRatio: volumeRatio == null ? null : round(volumeRatio, 2),
      takerBuyRatio: takerBuyRatio == null ? null : round(takerBuyRatio, 4),
      state,
    };
  }

  // ---------------------------------------------------------------- 持仓 / 账户

  _markPrice() {
    return this._lastPrice;
  }

  _unrealized(position = this.state.position, price = this._lastPrice) {
    if (!position || price == null) return 0;
    const diff = position.side === 'LONG' ? price - position.entryPrice : position.entryPrice - price;
    return diff * position.qty;
  }

  _equity(price = this._lastPrice) {
    const acc = this.state.account;
    const pos = this.state.position;
    return acc.balance + (pos ? pos.margin + this._unrealized(pos, price) : 0);
  }

  _updateEquityStats(now) {
    const acc = this.state.account;
    const equity = this._equity();
    if (equity > acc.peakEquity) acc.peakEquity = equity;
    const dd = acc.peakEquity - equity;
    if (dd > acc.maxDrawdownAbs) {
      acc.maxDrawdownAbs = dd;
      acc.maxDrawdownPct = acc.peakEquity > 0 ? (dd / acc.peakEquity) * 100 : 0;
    }
    acc.peakEquity = round(acc.peakEquity, 8);
    acc.maxDrawdownAbs = round(acc.maxDrawdownAbs, 8);
    acc.maxDrawdownPct = round(acc.maxDrawdownPct, 6);
    void now;
  }

  _sampleEquity(now, force) {
    const last = this.state.equityCurve[this.state.equityCurve.length - 1];
    if (!force && last && now - last.t < EQUITY_SAMPLE_MS) return;
    const point = { t: now, v: round(this._equity(), 4) };
    if (last && last.t === now) last.v = point.v;
    else this.state.equityCurve.push(point);
    if (this.state.equityCurve.length > MAX_CURVE) {
      this.state.equityCurve.splice(0, this.state.equityCurve.length - MAX_CURVE);
    }
  }

  _openPosition(side, { now, trigger = 'manual', alertId = null } = {}) {
    if (this.state.position) return { ok: false, error: 'POSITION_EXISTS' };
    if (this._lastPrice == null || !Number.isFinite(this._lastPrice)) return { ok: false, error: 'NO_PRICE' };
    const s = this.state.settings;
    const price = this._lastPrice;
    const time = Number.isFinite(now) ? now : (this._lastTime || Date.now());
    const slip = s.slippageBps / 10000;
    const entryPrice = side === 'LONG' ? price * (1 + slip) : price * (1 - slip);
    const feeRate = s.feeRatePct / 100;
    const requestedNotional = s.marginPerTrade * s.leverage;
    const qty = floorToStep(requestedNotional / entryPrice, LOT_STEP);
    if (qty <= 0) return { ok: false, error: 'MIN_NOTIONAL' };
    const notional = qty * entryPrice;
    const margin = notional / s.leverage;
    const entryFee = notional * feeRate;
    if (this.state.account.balance < margin + entryFee) return { ok: false, error: 'INSUFFICIENT_BALANCE' };

    const tpPct = s.tpPct;
    const slPct = s.slPct;
    const tpPrice = tpPct > 0 ? (side === 'LONG' ? entryPrice * (1 + tpPct / 100) : entryPrice * (1 - tpPct / 100)) : null;
    const slPrice = slPct > 0 ? (side === 'LONG' ? entryPrice * (1 - slPct / 100) : entryPrice * (1 + slPct / 100)) : null;
    const liqPrice = side === 'LONG'
      ? entryPrice * (1 - 1 / s.leverage + MAINTENANCE_MARGIN_RATE)
      : entryPrice * (1 + 1 / s.leverage - MAINTENANCE_MARGIN_RATE);
    if (!(liqPrice > 0)) return { ok: false, error: 'INVALID_LEVERAGE' };

    this.state.account.balance = round(this.state.account.balance - margin - entryFee, 8);
    this.state.account.realizedPnl = round(this.state.account.realizedPnl - entryFee, 8);
    this.state.account.fees = round(this.state.account.fees + entryFee, 8);

    const position = {
      id: crypto.randomUUID(),
      side,
      entryPrice: round(entryPrice, 4),
      entryMarketPrice: round(price, 4),
      qty,
      margin: round(margin, 8),
      notional: round(notional, 4),
      leverage: s.leverage,
      tpPct,
      slPct,
      tpPrice: tpPrice == null ? null : round(tpPrice, 4),
      slPrice: slPrice == null ? null : round(slPrice, 4),
      liqPrice: round(liqPrice, 4),
      openedAt: time,
      entryFee: round(entryFee, 8),
      maxHoldSec: s.maxHoldSec,
      trigger,
      alertId,
    };
    this.state.position = position;
    this._sampleEquity(time, true);
    return { ok: true, position };
  }

  _closePosition(reason, { now, priceOverride = null, noSlippage = false, timeOverride = null } = {}) {
    const pos = this.state.position;
    if (!pos) return { ok: false, error: 'NO_POSITION' };
    const price = priceOverride != null ? priceOverride : this._lastPrice;
    if (price == null || !Number.isFinite(price)) return { ok: false, error: 'NO_PRICE' };
    const s = this.state.settings;
    const time = Number.isFinite(now) ? now : (this._lastTime || Date.now());
    const slip = noSlippage ? 0 : s.slippageBps / 10000;
    const exitPrice = pos.side === 'LONG' ? price * (1 - slip) : price * (1 + slip);
    const grossPnl = (pos.side === 'LONG' ? exitPrice - pos.entryPrice : pos.entryPrice - exitPrice) * pos.qty;
    const exitFee = exitPrice * pos.qty * (s.feeRatePct / 100);
    const netPnl = grossPnl - pos.entryFee - exitFee;
    const margin = pos.margin;

    this.state.account.balance = round(this.state.account.balance + margin + grossPnl - exitFee, 8);
    this.state.account.realizedPnl = round(this.state.account.realizedPnl + grossPnl - exitFee, 8);
    this.state.account.fees = round(this.state.account.fees + exitFee, 8);
    this.state.position = null;

    const trade = {
      id: pos.id,
      side: pos.side,
      leverage: pos.leverage,
      entryPrice: pos.entryPrice,
      exitPrice: round(exitPrice, 4),
      qty: pos.qty,
      margin: round(margin, 8),
      notional: pos.notional,
      tpPct: pos.tpPct,
      slPct: pos.slPct,
      maxHoldSec: pos.maxHoldSec,
      openedAt: pos.openedAt,
      closedAt: time,
      holdSec: round(Math.max(0, (time - pos.openedAt) / 1000), 2),
      entryFee: round(pos.entryFee, 8),
      exitFee: round(exitFee, 8),
      grossPnl: round(grossPnl, 8),
      netPnl: round(netPnl, 8),
      roiPct: margin > 0 ? round((netPnl / margin) * 100, 3) : 0,
      exitReason: reason,
      trigger: pos.trigger,
      alertId: pos.alertId ?? null,
      balanceAfter: round(this.state.account.balance, 8),
    };
    this.state.trades.push(trade);
    if (this.state.trades.length > MAX_TRADES) this.state.trades.splice(0, this.state.trades.length - MAX_TRADES);
    this._sampleEquity(time, true);
    if (timeOverride != null) trade.closedAt = timeOverride;
    return { ok: true, trade };
  }

  _checkRiskExit(now) {
    const pos = this.state.position;
    if (!pos) return null;
    const price = this._lastPrice;
    if (price == null) return null;

    if (pos.side === 'LONG' ? price <= pos.liqPrice : price >= pos.liqPrice) {
      // 简化强平模型：按强平价成交（不额外滑点），仍计手续费。
      const r = this._closePosition('LIQUIDATION', { now, priceOverride: pos.liqPrice, noSlippage: true });
      return r.ok ? { type: 'close', trade: r.trade } : null;
    }
    if (pos.tpPrice != null && (pos.side === 'LONG' ? price >= pos.tpPrice : price <= pos.tpPrice)) {
      const r = this._closePosition('TAKE_PROFIT', { now });
      return r.ok ? { type: 'close', trade: r.trade } : null;
    }
    if (pos.slPrice != null && (pos.side === 'LONG' ? price <= pos.slPrice : price >= pos.slPrice)) {
      const r = this._closePosition('STOP_LOSS', { now });
      return r.ok ? { type: 'close', trade: r.trade } : null;
    }
    if (pos.maxHoldSec > 0 && now - pos.openedAt >= pos.maxHoldSec * 1000) {
      const r = this._closePosition('TIMEOUT', { now });
      return r.ok ? { type: 'close', trade: r.trade } : null;
    }
    return null;
  }

  // ---------------------------------------------------------------- 公共操作

  updateSettings(patch) {
    const prev = this.state.settings;
    const next = normalizeSettings(patch, prev);
    const detectionChanged = prev.windowSec !== next.windowSec || prev.thresholdPct !== next.thresholdPct;
    this.state.settings = next;
    if (detectionChanged) {
      // 重新对齐当前阈值状态，避免改参数后的下一笔行情立刻误报。
      if (this._lastPrice != null) {
        const m = this.computeMetrics(this._lastTime);
        this._cond.up = m.pctWindow != null && m.pctWindow >= next.thresholdPct;
        this._cond.down = m.pctWindow != null && m.pctWindow <= -next.thresholdPct;
      } else {
        this._cond = { up: false, down: false };
      }
    }
    this.emit('changed');
    return { ...next };
  }

  openPosition(sideInput, { trigger = 'manual' } = {}) {
    const side = sideInput === 'LONG' || sideInput === 'SHORT'
      ? sideInput
      : sideInput === 'BUY' || sideInput === 'UP'
        ? 'LONG'
        : sideInput === 'SELL' || sideInput === 'DOWN'
          ? 'SHORT'
          : null;
    if (!side) return { ok: false, error: 'INVALID_SIDE' };
    const now = this._lastTime || Date.now();
    const result = this._openPosition(side, { now, trigger });
    if (!result.ok) return result;
    this._updateEquityStats(now);
    this.emit('trade', { type: 'open', position: result.position });
    this.emit('changed');
    return result;
  }

  closePosition(reason = 'MANUAL') {
    const now = this._lastTime || Date.now();
    const result = this._closePosition(reason, { now });
    if (!result.ok) return result;
    this._updateEquityStats(now);
    this.emit('trade', { type: 'close', trade: result.trade });
    this.emit('changed');
    return result;
  }

  resetAccount(initialBalanceInput) {
    const now = this._lastTime || Date.now();
    let initial = initialBalanceInput == null ? this.state.account.initialBalance : Number(initialBalanceInput);
    if (!Number.isFinite(initial) || initial < MIN_INITIAL_BALANCE || initial > MAX_INITIAL_BALANCE) {
      return { ok: false, error: 'INVALID_INITIAL_BALANCE' };
    }
    initial = round(initial, 2);
    this.state.account = {
      initialBalance: initial,
      balance: initial,
      realizedPnl: 0,
      fees: 0,
      peakEquity: initial,
      maxDrawdownAbs: 0,
      maxDrawdownPct: 0,
      resetAt: now,
    };
    this.state.position = null;
    this.state.trades = [];
    this.state.equityCurve = [{ t: now, v: initial }];
    this._lastEquitySampleAt = now;
    this._updateEquityStats(now);
    this.emit('changed');
    return { ok: true };
  }

  // ---------------------------------------------------------------- 快照 / 统计

  getPriceHistory({ windowMs = PRICE_HISTORY_WINDOW_MS, maxPoints = 900 } = {}) {
    if (!this._points.length) return [];
    const end = this._lastTime || this._points[this._points.length - 1].t;
    const since = end - windowMs;
    const visible = [];
    for (const pt of this._points) {
      if (pt.t >= since) visible.push({ t: pt.t, p: pt.p });
    }
    if (visible.length <= maxPoints) return visible;
    const out = [];
    const step = (visible.length - 1) / (maxPoints - 1);
    let lastIdx = -1;
    for (let i = 0; i < maxPoints; i += 1) {
      const idx = Math.round(i * step);
      if (idx === lastIdx) continue;
      lastIdx = idx;
      out.push(visible[idx]);
    }
    return out;
  }

  _stats() {
    const trades = this.state.trades;
    let wins = 0;
    let losses = 0;
    let breakEven = 0;
    let grossProfit = 0;
    let grossLoss = 0;
    let best = null;
    let worst = null;
    let holdSum = 0;
    let winPnlSum = 0;
    let lossPnlSum = 0;
    for (const t of trades) {
      const pnl = t.netPnl;
      if (pnl > 0) {
        wins += 1;
        grossProfit += pnl;
        winPnlSum += pnl;
      } else if (pnl < 0) {
        losses += 1;
        grossLoss += Math.abs(pnl);
        lossPnlSum += pnl;
      } else {
        breakEven += 1;
      }
      if (best == null || pnl > best) best = pnl;
      if (worst == null || pnl < worst) worst = pnl;
      holdSum += Number.isFinite(t.holdSec) ? t.holdSec : 0;
    }
    const count = trades.length;
    return {
      tradeCount: count,
      wins,
      losses,
      breakEven,
      winRate: count ? round((wins / count) * 100, 1) : 0,
      profitFactor: grossLoss > 0 ? round(grossProfit / grossLoss, 2) : (grossProfit > 0 ? null : 0),
      grossProfit: round(grossProfit, 4),
      grossLoss: round(grossLoss, 4),
      avgWin: wins ? round(winPnlSum / wins, 4) : null,
      avgLoss: losses ? round(lossPnlSum / losses, 4) : null,
      bestTrade: best == null ? null : round(best, 4),
      worstTrade: worst == null ? null : round(worst, 4),
      avgHoldSec: count ? round(holdSum / count, 1) : 0,
    };
  }

  snapshot({ now = this._lastTime || Date.now(), maxTrades = 150, maxAlerts = 100 } = {}) {
    const s = this.state.settings;
    const acc = this.state.account;
    const pos = this.state.position;
    const equity = this._equity();
    const unrealized = this._unrealized();
    const account = {
      initialBalance: round(acc.initialBalance, 4),
      balance: round(acc.balance, 4),
      equity: round(equity, 4),
      marginUsed: pos ? round(pos.margin, 4) : 0,
      unrealizedPnl: round(unrealized, 4),
      realizedPnl: round(acc.realizedPnl, 4),
      fees: round(acc.fees, 4),
      totalPnl: round(equity - acc.initialBalance, 4),
      totalPnlPct: acc.initialBalance > 0 ? round(((equity - acc.initialBalance) / acc.initialBalance) * 100, 3) : 0,
      peakEquity: round(acc.peakEquity, 4),
      maxDrawdownAbs: round(acc.maxDrawdownAbs, 4),
      maxDrawdownPct: round(acc.maxDrawdownPct, 3),
      resetAt: acc.resetAt,
    };
    let position = null;
    if (pos) {
      const mark = this._markPrice();
      const positionEquity = equity;
      position = {
        ...pos,
        markPrice: mark == null ? null : round(mark, 4),
        unrealizedPnl: round(unrealized, 4),
        roiPct: pos.margin > 0 ? round((unrealized / pos.margin) * 100, 3) : 0,
        elapsedSec: Math.max(0, round((now - pos.openedAt) / 1000, 1)),
        timeLeftSec: pos.maxHoldSec > 0 ? Math.max(0, round(pos.maxHoldSec - (now - pos.openedAt) / 1000, 1)) : null,
        liquidationBufferPct: mark == null ? null : round((pos.side === 'LONG' ? (mark - pos.liqPrice) / mark : (pos.liqPrice - mark) / mark) * 100, 3),
        equity,
      };
    }

    return {
      serverNow: now,
      symbol: 'BTCUSDT',
      version: 1,
      settings: { ...s },
      defaults: { ...DEFAULT_SETTINGS },
      limits: SETTING_RULES,
      initialBalanceLimits: { min: MIN_INITIAL_BALANCE, max: MAX_INITIAL_BALANCE },
      account,
      stats: this._stats(),
      position,
      trades: this.state.trades.slice(-maxTrades).reverse(),
      alerts: this.state.alerts.slice(-maxAlerts).reverse(),
      equityCurve: this.state.equityCurve.map((p) => ({ t: p.t, v: p.v })),
      priceHistory: this.getPriceHistory(),
      lastPrice: this._lastPrice,
      lastTime: this._lastTime,
    };
  }
}

module.exports = {
  PaperEngine,
  EngineError,
  DEFAULT_SETTINGS,
  SETTING_RULES,
  DEFAULT_INITIAL_BALANCE,
  MIN_INITIAL_BALANCE,
  MAX_INITIAL_BALANCE,
  LOT_STEP,
  MAINTENANCE_MARGIN_RATE,
  HISTORY_MS,
  normalizeSettings,
  createDefaultState,
  hydrateState,
  round,
};
