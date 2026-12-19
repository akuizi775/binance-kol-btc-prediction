'use strict';

const fsp = require('node:fs/promises');
const path = require('node:path');
const http = require('node:http');
const { EngineError } = require('./engine');

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
  '.json': 'application/json; charset=utf-8',
  '.txt': 'text/plain; charset=utf-8',
};

const SECURITY_HEADERS = {
  'X-Content-Type-Options': 'nosniff',
  'X-Frame-Options': 'DENY',
  'Referrer-Policy': 'no-referrer',
  'Permissions-Policy': 'camera=(), microphone=(), geolocation=()',
};

const CSP = [
  "default-src 'self'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  "connect-src 'self'",
  "font-src 'self'",
  "object-src 'none'",
  "base-uri 'self'",
  "frame-ancestors 'none'",
].join('; ');

const CLOSE_REASON_LABELS = {
  TAKE_PROFIT: '止盈',
  STOP_LOSS: '止损',
  TIMEOUT: '超时平仓',
  REVERSE_SIGNAL: '反向信号',
  MANUAL: '手动平仓',
  LIQUIDATION: '强制平仓',
  OPEN_FAILED: '开仓失败',
};

const TICK_INTERVAL_MS = 250;
const STATE_INTERVAL_MS = 3000;
const HEARTBEAT_MS = 15000;
const SAVE_INTERVAL_MS = 15000;
const MAX_BODY_BYTES = 64 * 1024;

function formatShanghaiTime(ms) {
  try {
    return new Intl.DateTimeFormat('zh-CN', {
      timeZone: 'Asia/Shanghai',
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
      hour12: false,
    }).format(new Date(ms));
  } catch {
    return new Date(ms).toISOString();
  }
}

function csvCell(value) {
  const s = String(value ?? '');
  if (/[",\r\n]/.test(s)) return `"${s.replace(/"/g, '""')}"`;
  return s;
}

function formatCsv(trades) {
  const header = [
    '序号',
    '开仓时间',
    '平仓时间',
    '方向',
    '杠杆',
    '开仓价',
    '平仓价',
    '数量(BTC)',
    '保证金(USDT)',
    '名义价值(USDT)',
    '毛盈亏(USDT)',
    '手续费(USDT)',
    '净盈亏(USDT)',
    '保证金收益率(%)',
    '持仓秒数',
    '平仓原因',
  ];
  const lines = [header.map(csvCell).join(',')];
  trades.forEach((t, index) => {
    const fees = (Number(t.entryFee) || 0) + (Number(t.exitFee) || 0);
    const row = [
      index + 1,
      formatShanghaiTime(t.openedAt),
      formatShanghaiTime(t.closedAt),
      t.side === 'LONG' ? '做多' : '做空',
      t.leverage,
      Number(t.entryPrice).toFixed(2),
      Number(t.exitPrice).toFixed(2),
      Number(t.qty).toFixed(3),
      Number(t.margin).toFixed(2),
      Number(t.notional).toFixed(2),
      Number(t.grossPnl).toFixed(2),
      fees.toFixed(2),
      Number(t.netPnl).toFixed(2),
      Number(t.roiPct).toFixed(2),
      Number(t.holdSec).toFixed(1),
      CLOSE_REASON_LABELS[t.exitReason] || t.exitReason || '',
    ];
    lines.push(row.map(csvCell).join(','));
  });
  return `\uFEFF${lines.join('\r\n')}\r\n`;
}

function textError(status, message) {
  const err = new Error(message);
  err.status = status;
  return err;
}

function readJsonBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    let done = false;
    req.on('data', (chunk) => {
      if (done) return;
      size += chunk.length;
      if (size > MAX_BODY_BYTES) {
        done = true;
        reject(textError(413, '请求体过大'));
        req.resume();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      if (done) return;
      done = true;
      if (!chunks.length) {
        resolve({});
        return;
      }
      try {
        const parsed = JSON.parse(Buffer.concat(chunks).toString('utf8'));
        if (parsed == null || typeof parsed !== 'object' || Array.isArray(parsed)) {
          reject(textError(400, '请求体必须是 JSON 对象'));
          return;
        }
        resolve(parsed);
      } catch {
        reject(textError(400, '请求体不是合法 JSON'));
      }
    });
    req.on('error', (err) => {
      if (done) return;
      done = true;
      reject(err);
    });
  });
}

/**
 * 创建 HTTP/SSE 服务（不调用 listen，便于测试）。
 * feed 可为空；也可传入一个实现 getMarket()/getStatus() 并发出 ticker 事件的对象。
 */
function createAppServer({ engine, store = null, feed = null, publicDir, logger = console, stateIntervalMs = STATE_INTERVAL_MS } = {}) {
  if (!engine) throw new Error('engine is required');
  const publicRoot = path.resolve(publicDir || path.join(__dirname, '..', 'public'));

  /** @type {Set<import('node:http').ServerResponse>} */
  const sseClients = new Set();
  let lastMarket = null;
  let pendingTick = null;
  let tickTimer = null;
  let lastTickSentAt = 0;
  let lastStateAt = 0;
  const startedAt = Date.now();

  function buildSnapshot() {
    const snapshot = engine.snapshot({ now: Date.now(), maxTrades: 150, maxAlerts: 100 });
    const market = feed && typeof feed.getMarket === 'function' ? feed.getMarket() : lastMarket;
    snapshot.market = market || null;
    snapshot.feed = feed && typeof feed.getStatus === 'function'
      ? feed.getStatus()
      : { state: 'disabled', label: null, sourceId: null, market: null, wsLive: false };
    snapshot.serverTime = Date.now();
    return snapshot;
  }

  function writeSse(res, event, data) {
    if (res.writableEnded || res.destroyed) return;
    try {
      res.write(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
    } catch {
      /* 连接可能刚好断开，由 close 事件清理 */
    }
  }

  function broadcast(event, data) {
    for (const res of sseClients) writeSse(res, event, data);
  }

  function broadcastState() {
    if (!sseClients.size) return;
    lastStateAt = Date.now();
    broadcast('state', buildSnapshot());
  }

  function scheduleTickBroadcast(tick) {
    pendingTick = tick;
    if (tickTimer) return;
    const wait = Math.max(0, TICK_INTERVAL_MS - (Date.now() - lastTickSentAt));
    tickTimer = setTimeout(() => {
      tickTimer = null;
      const t = pendingTick;
      pendingTick = null;
      lastTickSentAt = Date.now();
      if (t) broadcast('tick', t);
    }, wait);
    if (typeof tickTimer.unref === 'function') tickTimer.unref();
  }

  // ------------------------------------------------------------ 引擎事件

  engine.on('tick', scheduleTickBroadcast);
  engine.on('trade', (ev) => broadcast('trade', ev));
  engine.on('alert', (alert) => broadcast('alert', alert));
  engine.on('changed', () => {
    broadcastState();
    if (store) store.scheduleSave(engine.state);
  });

  // ------------------------------------------------------------ 行情事件

  if (feed) {
    feed.on('trade', (tick) => {
      try {
        engine.ingest(tick);
      } catch (err) {
        logger.error?.('[server] 处理行情失败:', err.message);
      }
    });
    feed.on('ticker', (market) => {
      lastMarket = market;
    });
    feed.on('history', (rows) => {
      try {
        engine.replaceHistory(Array.isArray(rows) ? rows : []);
        broadcastState();
        if (store) store.scheduleSave(engine.state);
      } catch (err) {
        logger.error?.('[server] 灌入历史成交失败:', err.message);
      }
    });
    feed.on('status', () => broadcastState());
  }

  // ------------------------------------------------------------ 定时器

  const stateTimer = setInterval(() => {
    if (sseClients.size && Date.now() - lastStateAt >= Math.max(500, stateIntervalMs - 100)) broadcastState();
  }, Math.max(500, stateIntervalMs));
  if (typeof stateTimer.unref === 'function') stateTimer.unref();

  const heartbeatTimer = setInterval(() => {
    for (const res of sseClients) {
      if (res.writableEnded || res.destroyed) {
        sseClients.delete(res);
        continue;
      }
      try {
        res.write(': heartbeat\n\n');
      } catch {
        sseClients.delete(res);
      }
    }
  }, HEARTBEAT_MS);
  if (typeof heartbeatTimer.unref === 'function') heartbeatTimer.unref();

  const saveTimer = setInterval(() => {
    if (!store) return;
    try {
      store.scheduleSave(engine.state);
    } catch (err) {
      logger.error?.('[server] 定时保存状态失败:', err.message);
    }
  }, SAVE_INTERVAL_MS);
  if (typeof saveTimer.unref === 'function') saveTimer.unref();

  // ------------------------------------------------------------ HTTP 工具

  function sendJson(res, status, payload) {
    const body = JSON.stringify(payload);
    res.writeHead(status, {
      ...SECURITY_HEADERS,
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'no-store',
      'Content-Length': Buffer.byteLength(body),
    });
    res.end(body);
  }

  function sendMethodNotAllowed(res, allow) {
    const body = JSON.stringify({ ok: false, error: 'METHOD_NOT_ALLOWED' });
    res.writeHead(405, {
      ...SECURITY_HEADERS,
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'no-store',
      Allow: allow,
      'Content-Length': Buffer.byteLength(body),
    });
    res.end(body);
  }

  async function serveStatic(req, res, pathname) {
    let rel;
    try {
      rel = decodeURIComponent(pathname);
    } catch {
      throw textError(400, '无效的路径');
    }
    if (rel === '/' || rel === '') rel = '/index.html';
    if (rel.includes('\0') || rel.includes('\\')) throw textError(400, '无效的路径');
    const absolute = path.resolve(publicRoot, `.${rel.startsWith('/') ? rel : `/${rel}`}`);
    if (absolute !== publicRoot && !absolute.startsWith(`${publicRoot}${path.sep}`)) {
      throw textError(403, '禁止访问');
    }
    let stat;
    try {
      stat = await fsp.stat(absolute);
    } catch {
      throw textError(404, '资源不存在');
    }
    if (!stat.isFile()) throw textError(404, '资源不存在');
    const ext = path.extname(absolute).toLowerCase();
    const contentType = MIME[ext] || 'application/octet-stream';
    const data = await fsp.readFile(absolute);
    res.writeHead(200, {
      ...SECURITY_HEADERS,
      'Content-Type': contentType,
      'Cache-Control': 'no-store',
      'Content-Security-Policy': CSP,
      'Content-Length': data.length,
    });
    if (req.method === 'HEAD') res.end();
    else res.end(data);
  }

  function handleStream(req, res) {
    res.writeHead(200, {
      ...SECURITY_HEADERS,
      'Content-Type': 'text/event-stream; charset=utf-8',
      'Cache-Control': 'no-cache, no-transform',
      Connection: 'keep-alive',
      'X-Accel-Buffering': 'no',
    });
    if (req.socket && typeof req.socket.setNoDelay === 'function') req.socket.setNoDelay(true);
    res.write('retry: 2000\n\n');
    sseClients.add(res);
    writeSse(res, 'snapshot', buildSnapshot());
    lastStateAt = Date.now();
    const cleanup = () => {
      sseClients.delete(res);
    };
    req.on('close', cleanup);
    res.on('close', cleanup);
    res.on('error', cleanup);
  }

  function handleTradesCsv(req, res) {
    const csv = formatCsv(engine.state.trades);
    res.writeHead(200, {
      ...SECURITY_HEADERS,
      'Content-Type': 'text/csv; charset=utf-8',
      'Content-Disposition': 'attachment; filename="btc-surge-radar-trades.csv"',
      'Cache-Control': 'no-store',
      'Content-Length': Buffer.byteLength(csv),
    });
    res.end(csv);
  }

  function handleHealth(req, res) {
    const snap = engine.snapshot({ now: Date.now(), maxTrades: 0, maxAlerts: 0 });
    sendJson(res, 200, {
      ok: true,
      service: 'btc-surge-radar',
      version: 1,
      time: Date.now(),
      uptimeSec: Math.round((Date.now() - startedAt) / 1000),
      lastPrice: snap.lastPrice,
      lastTime: snap.lastTime,
      feed: feed && typeof feed.getStatus === 'function' ? feed.getStatus() : null,
      sseClients: sseClients.size,
    });
  }

  /** 统一处理会改变引擎状态的 POST 接口。 */
  async function handlePost(req, res, pathname) {
    if (pathname === '/api/settings') {
      const body = await readJsonBody(req);
      const settings = engine.updateSettings(body);
      sendJson(res, 200, { ok: true, settings, state: buildSnapshot() });
      return;
    }
    if (pathname === '/api/trade/open') {
      const body = await readJsonBody(req);
      const result = engine.openPosition(body.side);
      if (!result.ok) {
        sendJson(res, result.error === 'INVALID_SIDE' ? 400 : 409, {
          ok: false,
          error: result.error,
          state: buildSnapshot(),
        });
        return;
      }
      sendJson(res, 200, { ok: true, state: buildSnapshot() });
      return;
    }
    if (pathname === '/api/trade/close') {
      const result = engine.closePosition('MANUAL');
      if (!result.ok) {
        sendJson(res, 409, { ok: false, error: result.error, state: buildSnapshot() });
        return;
      }
      sendJson(res, 200, { ok: true, state: buildSnapshot() });
      return;
    }
    if (pathname === '/api/account/reset') {
      const body = await readJsonBody(req);
      const result = engine.resetAccount(body.initialBalance);
      if (!result.ok) {
        sendJson(res, 400, { ok: false, error: result.error, state: buildSnapshot() });
        return;
      }
      sendJson(res, 200, { ok: true, state: buildSnapshot() });
      return;
    }
    sendJson(res, 404, { ok: false, error: 'NOT_FOUND' });
  }

  // ------------------------------------------------------------ 请求入口

  async function handleRequest(req, res) {
    try {
      const method = (req.method || 'GET').toUpperCase();
      const url = new URL(req.url || '/', 'http://localhost');
      const pathname = url.pathname;

      if (pathname === '/api/stream') {
        if (method !== 'GET') {
          sendMethodNotAllowed(res, 'GET');
          return;
        }
        handleStream(req, res);
        return;
      }
      if (pathname === '/api/state') {
        if (method !== 'GET') {
          sendMethodNotAllowed(res, 'GET');
          return;
        }
        sendJson(res, 200, buildSnapshot());
        return;
      }
      if (pathname === '/api/health') {
        if (method !== 'GET') {
          sendMethodNotAllowed(res, 'GET');
          return;
        }
        handleHealth(req, res);
        return;
      }
      if (pathname === '/api/trades.csv') {
        if (method !== 'GET') {
          sendMethodNotAllowed(res, 'GET');
          return;
        }
        handleTradesCsv(req, res);
        return;
      }
      if (pathname.startsWith('/api/')) {
        const postPaths = new Set(['/api/settings', '/api/trade/open', '/api/trade/close', '/api/account/reset']);
        if (postPaths.has(pathname)) {
          if (method === 'POST') {
            await handlePost(req, res, pathname);
            return;
          }
          sendMethodNotAllowed(res, 'POST');
          return;
        }
        sendJson(res, 404, { ok: false, error: 'NOT_FOUND' });
        return;
      }

      if (method !== 'GET' && method !== 'HEAD') {
        res.writeHead(405, { ...SECURITY_HEADERS, Allow: 'GET, HEAD', 'Content-Type': 'text/plain; charset=utf-8' });
        res.end('Method Not Allowed');
        return;
      }
      await serveStatic(req, res, pathname);
    } catch (err) {
      if (res.headersSent) {
        try {
          res.end();
        } catch {
          /* ignore */
        }
        return;
      }
      let status = 500;
      let code = 'INTERNAL_ERROR';
      let message = '服务器内部错误';
      if (err instanceof EngineError) {
        status = err.code === 'INVALID_SETTINGS' ? 400 : 409;
        code = err.code;
        message = err.message;
      } else if (err && Number.isFinite(err.status)) {
        status = err.status;
        code = err.status === 404 ? 'NOT_FOUND' : err.status === 405 ? 'METHOD_NOT_ALLOWED' : err.status === 413 ? 'PAYLOAD_TOO_LARGE' : 'BAD_REQUEST';
        message = err.message;
      } else if (err) {
        logger.error?.('[server] 请求处理失败:', err.stack || err.message);
      }
      sendJson(res, status, { ok: false, error: code, message });
    }
  }

  const server = http.createServer((req, res) => {
    handleRequest(req, res).catch((err) => {
      logger.error?.('[server] 未捕获的请求错误:', err && err.stack ? err.stack : err);
      if (!res.headersSent) sendJson(res, 500, { ok: false, error: 'INTERNAL_ERROR' });
      else res.end();
    });
  });

  function close() {
    clearInterval(stateTimer);
    clearInterval(heartbeatTimer);
    clearInterval(saveTimer);
    if (tickTimer) {
      clearTimeout(tickTimer);
      tickTimer = null;
    }
    for (const res of sseClients) {
      try {
        res.end();
      } catch {
        /* ignore */
      }
    }
    sseClients.clear();
    if (typeof server.closeAllConnections === 'function') server.closeAllConnections();
    return new Promise((resolve) => {
      server.close(() => resolve());
      // 已经关闭或从未监听时 close 会立即回调；保险起见不额外 await。
    });
  }

  return { server, close, buildSnapshot, broadcast, broadcastState, sseClients };
}

module.exports = {
  createAppServer,
  formatCsv,
  formatShanghaiTime,
  CLOSE_REASON_LABELS,
  SECURITY_HEADERS,
  CSP,
};
