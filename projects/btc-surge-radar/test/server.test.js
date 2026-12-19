'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const path = require('node:path');
const { PaperEngine } = require('../src/engine');
const { createAppServer } = require('../src/server');

const PUBLIC_DIR = path.join(__dirname, '..', 'public');

function makeEngine(overrides = {}) {
  const engine = new PaperEngine();
  engine.updateSettings({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: false,
    marginPerTrade: 1000,
    leverage: 10,
    tpPct: 0,
    slPct: 0,
    maxHoldSec: 0,
    feeRatePct: 0.05,
    slippageBps: 1,
    ...overrides,
  });
  const now = Date.now();
  for (let i = 10; i >= 1; i -= 1) engine.ingest({ t: now - i * 1000, p: 50000, q: 1, m: false });
  engine.ingest({ t: now, p: 50000, q: 1, m: false });
  return engine;
}

async function startServer(engine, options = {}) {
  const app = createAppServer({
    engine,
    publicDir: PUBLIC_DIR,
    stateIntervalMs: 500,
    logger: { error() {}, warn() {}, log() {} },
    ...options,
  });
  await new Promise((resolve, reject) => {
    app.server.once('error', reject);
    app.server.listen(0, '127.0.0.1', resolve);
  });
  const port = app.server.address().port;
  return { app, base: `http://127.0.0.1:${port}`, port };
}

async function postJson(base, pathname, body) {
  const res = await fetch(`${base}${pathname}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body ?? {}),
  });
  let json = null;
  try {
    json = await res.json();
  } catch {
    json = null;
  }
  return { res, json };
}

async function getJson(base, pathname) {
  const res = await fetch(`${base}${pathname}`);
  return { res, json: await res.json() };
}

class SseClient {
  constructor(res) {
    this.reader = res.body.getReader();
    this.decoder = new TextDecoder();
    this.buffer = '';
    this.closed = false;
  }

  async nextEvent(timeoutMs = 4000) {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const idx = this.buffer.indexOf('\n\n');
      if (idx >= 0) {
        const raw = this.buffer.slice(0, idx);
        this.buffer = this.buffer.slice(idx + 2);
        const parsed = parseSse(raw);
        if (parsed) return parsed;
        continue;
      }
      const remaining = deadline - Date.now();
      if (remaining <= 0) throw new Error('SSE 读取超时');
      let timer = null;
      const timeout = new Promise((_, reject) => {
        timer = setTimeout(() => reject(new Error('SSE 读取超时')), remaining);
      });
      let chunk;
      try {
        chunk = await Promise.race([this.reader.read(), timeout]);
      } finally {
        if (timer) clearTimeout(timer);
      }
      if (chunk.done) throw new Error('SSE 连接已关闭');
      this.buffer += this.decoder.decode(chunk.value, { stream: true });
    }
  }

  async close() {
    if (this.closed) return;
    this.closed = true;
    try {
      await this.reader.cancel();
    } catch {
      /* ignore */
    }
  }
}

function parseSse(raw) {
  let event = 'message';
  const dataLines = [];
  for (const line of raw.split('\n')) {
    if (line.startsWith('event:')) event = line.slice(6).trim();
    else if (line.startsWith('data:')) dataLines.push(line.slice(5).trim());
  }
  if (!dataLines.length) return null;
  return { event, data: JSON.parse(dataLines.join('\n')) };
}

test('静态页面、状态接口、设置接口与安全响应头', async () => {
  const engine = makeEngine();
  const { app, base } = await startServer(engine);
  try {
    const page = await fetch(`${base}/`);
    assert.equal(page.status, 200);
    assert.match(page.headers.get('content-type'), /text\/html/);
    assert.match(page.headers.get('content-security-policy'), /default-src 'self'/);
    assert.equal(page.headers.get('x-content-type-options'), 'nosniff');
    const html = await page.text();
    assert.match(html, /急涨急跌雷达/);
    assert.match(html, /alertBurst/);

    const js = await fetch(`${base}/app.js`);
    assert.equal(js.status, 200);
    assert.match(js.headers.get('content-type'), /javascript/);

    const css = await fetch(`${base}/styles.css`);
    assert.equal(css.status, 200);
    assert.match(css.headers.get('content-type'), /text\/css/);

    const { res, json } = await getJson(base, '/api/state');
    assert.equal(res.status, 200);
    assert.equal(res.headers.get('cache-control'), 'no-store');
    assert.equal(json.symbol, 'BTCUSDT');
    assert.equal(json.settings.thresholdPct, 0.2);
    assert.ok(json.defaults && json.limits);
    assert.equal(json.account.initialBalance, 10000);
    assert.ok(Array.isArray(json.priceHistory));
    assert.ok(json.priceHistory.length > 0);
    assert.equal(json.feed.state, 'disabled');
    assert.equal(json.lastPrice, 50000);

    const health = await getJson(base, '/api/health');
    assert.equal(health.json.ok, true);
    assert.equal(health.json.service, 'btc-surge-radar');

    const saved = await postJson(base, '/api/settings', {
      thresholdPct: 0.3,
      windowSec: 10,
      cooldownSec: 45,
      autoTrade: false,
    });
    assert.equal(saved.res.status, 200);
    assert.equal(saved.json.ok, true);
    assert.equal(saved.json.settings.thresholdPct, 0.3);
    assert.equal(saved.json.settings.windowSec, 10);
    assert.equal(saved.json.state.settings.cooldownSec, 45);
    assert.equal(engine.state.settings.cooldownSec, 45);

    const invalid = await postJson(base, '/api/settings', { thresholdPct: 'abc' });
    assert.equal(invalid.res.status, 400);
    assert.equal(invalid.json.ok, false);
    assert.equal(invalid.json.error, 'INVALID_SETTINGS');
    assert.equal(engine.state.settings.thresholdPct, 0.3);

    const traversal = await fetch(`${base}/%2e%2e%2fpackage.json`);
    assert.ok([403, 404, 400].includes(traversal.status));
    assert.ok(!(await traversal.text()).includes('btc-surge-radar'));

    const unknown = await getJson(base, '/api/nope');
    assert.equal(unknown.res.status, 404);
    assert.equal(unknown.json.error, 'NOT_FOUND');
  } finally {
    await app.close();
  }
});

test('手动开平仓、盈亏写入状态与 CSV 导出', async () => {
  const engine = makeEngine();
  const { app, base } = await startServer(engine);
  try {
    const opened = await postJson(base, '/api/trade/open', { side: 'LONG' });
    assert.equal(opened.res.status, 200);
    assert.equal(opened.json.ok, true);
    assert.equal(opened.json.state.position.side, 'LONG');
    assert.equal(opened.json.state.position.markPrice, 50000);
    assert.ok(opened.json.state.position.qty > 0);

    const duplicate = await postJson(base, '/api/trade/open', { side: 'SHORT' });
    assert.equal(duplicate.res.status, 409);
    assert.equal(duplicate.json.error, 'POSITION_EXISTS');

    const invalid = await postJson(base, '/api/trade/open', { side: 'SIDEWAYS' });
    assert.equal(invalid.res.status, 400);
    assert.equal(invalid.json.error, 'INVALID_SIDE');

    // 价格上行，持仓产生浮盈；随后按市价平仓
    const now = Date.now() + 50;
    engine.ingest({ t: now, p: 50100, q: 1, m: false });
    const stateWithPnl = (await getJson(base, '/api/state')).json;
    assert.equal(stateWithPnl.position.markPrice, 50100);
    assert.ok(stateWithPnl.position.unrealizedPnl > 0);

    const closed = await postJson(base, '/api/trade/close', {});
    assert.equal(closed.res.status, 200);
    assert.equal(closed.json.ok, true);
    assert.equal(closed.json.state.position, null);
    assert.equal(closed.json.state.stats.tradeCount, 1);
    assert.equal(closed.json.state.stats.wins, 1);
    assert.ok(closed.json.state.trades[0].netPnl > 0);
    assert.equal(closed.json.state.trades[0].exitReason, 'MANUAL');

    const none = await postJson(base, '/api/trade/close', {});
    assert.equal(none.res.status, 409);
    assert.equal(none.json.error, 'NO_POSITION');

    const csvRes = await fetch(`${base}/api/trades.csv`);
    assert.equal(csvRes.status, 200);
    assert.match(csvRes.headers.get('content-type'), /text\/csv/);
    assert.match(csvRes.headers.get('content-disposition'), /attachment/);
    const csv = await csvRes.text();
    // fetch 的 text() 会按规范吞掉 BOM，这里单独校验字节；Node 的 Buffer 解码则保留 BOM。
    const csvBytes = new Uint8Array(await (await fetch(`${base}/api/trades.csv`)).arrayBuffer());
    assert.deepEqual([...csvBytes.slice(0, 3)], [0xef, 0xbb, 0xbf]);
    assert.match(csv, /序号,开仓时间,平仓时间,方向/);
    assert.match(csv, /做多/);
    assert.match(csv, /手动平仓/);
    assert.match(csv, /50005\.00,50094\.99/);
  } finally {
    await app.close();
  }
});

test('重置账户接口校验初始资金并清空交易', async () => {
  const engine = makeEngine();
  const { app, base } = await startServer(engine);
  try {
    const opened = await postJson(base, '/api/trade/open', { side: 'SHORT' });
    assert.equal(opened.json.ok, true);

    const tooSmall = await postJson(base, '/api/account/reset', { initialBalance: 1 });
    assert.equal(tooSmall.res.status, 400);
    assert.equal(tooSmall.json.error, 'INVALID_INITIAL_BALANCE');
    assert.ok(engine.state.position);

    const reset = await postJson(base, '/api/account/reset', { initialBalance: 25000 });
    assert.equal(reset.res.status, 200);
    assert.equal(reset.json.ok, true);
    assert.equal(reset.json.state.position, null);
    assert.equal(reset.json.state.account.initialBalance, 25000);
    assert.equal(reset.json.state.account.equity, 25000);
    assert.equal(reset.json.state.stats.tradeCount, 0);
    assert.deepEqual(reset.json.state.trades, []);
  } finally {
    await app.close();
  }
});

test('SSE：连接即收到 snapshot，并在设置变化和交易后推送 state', async () => {
  const engine = makeEngine();
  const { app, base } = await startServer(engine);
  const controller = new AbortController();
  let client = null;
  try {
    const res = await fetch(`${base}/api/stream`, { signal: controller.signal });
    assert.equal(res.status, 200);
    assert.match(res.headers.get('content-type'), /text\/event-stream/);
    assert.equal(res.headers.get('cache-control'), 'no-cache, no-transform');
    client = new SseClient(res);

    const snapshot = await client.nextEvent();
    assert.equal(snapshot.event, 'snapshot');
    assert.equal(snapshot.data.symbol, 'BTCUSDT');
    assert.equal(snapshot.data.lastPrice, 50000);

    const saved = await postJson(base, '/api/settings', { cooldownSec: 33 });
    assert.equal(saved.json.ok, true);
    let stateEvent = null;
    for (let i = 0; i < 5; i += 1) {
      const ev = await client.nextEvent();
      if (ev.event === 'state' && ev.data.settings.cooldownSec === 33) {
        stateEvent = ev;
        break;
      }
    }
    assert.ok(stateEvent, '应通过 SSE 收到更新后的 state');

    const opened = await postJson(base, '/api/trade/open', { side: 'LONG' });
    assert.equal(opened.json.ok, true);
    let tradeEvent = null;
    let positionState = null;
    for (let i = 0; i < 8; i += 1) {
      const ev = await client.nextEvent();
      if (ev.event === 'trade' && ev.data.type === 'open') tradeEvent = ev;
      if (ev.event === 'state' && ev.data.position && ev.data.position.side === 'LONG') {
        positionState = ev;
        break;
      }
    }
    assert.ok(tradeEvent, '应通过 SSE 收到开仓 trade 事件');
    assert.equal(tradeEvent.data.position.side, 'LONG');
    assert.ok(positionState, '应通过 SSE 收到带持仓的 state 事件');
    assert.equal(positionState.data.position.qty, tradeEvent.data.position.qty);
  } finally {
    if (client) await client.close();
    controller.abort();
    await app.close();
  }
});

test('行情 feed 事件接入：history、trade、ticker 驱动状态更新', async () => {
  class FakeFeed extends EventEmitter {
    constructor() {
      super();
      this.market = null;
      this.status = { state: 'live', label: '测试行情', sourceId: 'fake', market: 'futures', wsLive: true };
    }
    getMarket() {
      return this.market;
    }
    getStatus() {
      return this.status;
    }
  }

  const engine = makeEngine({ autoTrade: true, thresholdPct: 0.2, tpPct: 5, slPct: 5, maxHoldSec: 600 });
  const feed = new FakeFeed();
  const { app, base } = await startServer(engine, { feed });
  try {
    const now = Date.now();
    const rows = [];
    for (let i = 0; i <= 6; i += 1) rows.push({ t: now - (6 - i) * 1000, p: 100, q: 1, m: false });
    feed.status = { ...feed.status, state: 'fallback' };
    feed.emit('status', feed.getStatus());
    feed.emit('history', rows);
    let state = (await getJson(base, '/api/state')).json;
    assert.equal(state.lastPrice, 100);
    assert.equal(state.priceHistory.length, 7);
    assert.equal(state.feed.label, '测试行情');

    feed.market = { lastPrice: 100.2, pct24: 2.5, high24: 101, low24: 95, quoteVolume24: 123456789 };
    feed.status = { ...feed.status, state: 'live' };
    feed.emit('ticker', feed.market);
    state = (await getJson(base, '/api/state')).json;
    assert.equal(state.market.pct24, 2.5);
    assert.equal(state.market.high24, 101);

    // 0.3% 上冲：自动开多
    feed.emit('trade', { t: now + 500, p: 100.3, q: 1, m: false });
    state = (await getJson(base, '/api/state')).json;
    assert.equal(state.lastPrice, 100.3);
    assert.equal(state.alerts.length, 1);
    assert.equal(state.alerts[0].side, 'UP');
    assert.equal(state.alerts[0].action, 'OPENED');
    assert.equal(state.position.side, 'LONG');
    assert.equal(state.feed.state, 'live');
    assert.equal(engine.state.alerts[0].autoTrade, true);
  } finally {
    feed.removeAllListeners();
    await app.close();
  }
});

test('请求体过大与非法 JSON 返回 4xx', async () => {
  const engine = makeEngine();
  const { app, base } = await startServer(engine);
  try {
    const badJson = await fetch(`${base}/api/settings`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{"thresholdPct": ',
    });
    assert.equal(badJson.status, 400);
    assert.equal((await badJson.json()).ok, false);

    const big = await fetch(`${base}/api/settings`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ thresholdPct: 0.2, padding: 'x'.repeat(70000) }),
    });
    assert.equal(big.status, 413);
    assert.equal((await big.json()).error, 'PAYLOAD_TOO_LARGE');
    assert.equal(engine.state.settings.thresholdPct, 0.2);
  } finally {
    await app.close();
  }
});
