'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { BinanceFeed } = require('../src/binance');

const BASE = 1_800_000_000_000;

function jsonResponse(data) {
  return {
    ok: true,
    status: 200,
    headers: { get: () => null },
    json: async () => data,
  };
}

function waitFor(check, timeoutMs = 1500) {
  return new Promise((resolve) => {
    const started = Date.now();
    const tick = () => {
      if (check()) {
        resolve(true);
        return;
      }
      if (Date.now() - started >= timeoutMs) {
        resolve(false);
        return;
      }
      setTimeout(tick, 10);
    };
    tick();
  });
}

test('BinanceFeed 只走币安永续：WebSocket 没有数据时按聚合成交 ID 增量轮询', async () => {
  const originalWebSocket = global.WebSocket;
  const originalFetch = global.fetch;
  const websocketUrls = [];
  const fetchUrls = [];
  let aggCalls = 0;

  class SilentWebSocket {
    constructor(url) {
      this.url = url;
      websocketUrls.push(url);
      this.onopen = null;
      this.onmessage = null;
      this.onerror = null;
      this.onclose = null;
      setTimeout(() => {
        if (typeof this.onopen === 'function') this.onopen({});
      }, 0);
    }
    close() {
      setTimeout(() => {
        if (typeof this.onclose === 'function') this.onclose({ code: 1000 });
      }, 0);
    }
  }

  const ticker = {
    lastPrice: '50005',
    priceChangePercent: '2.5',
    highPrice: '51000',
    lowPrice: '48000',
    quoteVolume: '123456789',
    priceChange: '100',
    openPrice: '49000',
  };

  const tradeRow = (id) => {
    const index = id - 100;
    return {
      a: id,
      p: String(50000 + index),
      q: '0.1',
      T: BASE - 3000 + index * 1000,
      m: id % 2 === 0,
    };
  };

  global.WebSocket = SilentWebSocket;
  global.fetch = async (url) => {
    const text = String(url);
    fetchUrls.push(text);
    if (text.includes('/fapi/v1/ticker/24hr')) return jsonResponse(ticker);
    if (text.includes('/fapi/v1/aggTrades')) {
      aggCalls += 1;
      // 第 1 次是历史种子；随后两轮分别有 1 笔、2 笔新成交。
      if (aggCalls === 1) return jsonResponse([100, 101, 102].map(tradeRow));
      if (aggCalls === 2) return jsonResponse([102, 103].map(tradeRow));
      return jsonResponse([104, 105].map(tradeRow));
    }
    throw new Error(`unexpected URL ${text}`);
  };

  const feed = new BinanceFeed({
    symbol: 'BTCUSDT',
    probeTimeoutMs: 15,
    pollIntervalMs: 25,
    seedPages: 1,
    wsFirstDataTimeoutMs: 400,
    logger: { log() {}, warn() {}, error() {} },
  });
  const histories = [];
  const trades = [];
  const tickers = [];
  feed.on('history', (rows) => histories.push(rows));
  feed.on('trade', (tick) => trades.push(tick));
  feed.on('ticker', (market) => tickers.push(market));

  try {
    await feed.start();
    assert.equal(histories.length, 1);
    assert.equal(histories[0].length, 3);
    assert.deepEqual(histories[0].map((row) => row.p), [50000, 50001, 50002]);

    const enough = await waitFor(() => trades.length >= 3, 1500);
    assert.equal(enough, true, '应通过永续 REST 轮询收到增量成交');
    assert.deepEqual(trades.slice(0, 3).map((tick) => tick.p), [50003, 50004, 50005]);
    assert.deepEqual(trades.slice(0, 3).map((tick) => tick.q), [0.1, 0.1, 0.1]);
    assert.equal(trades[0].t, BASE);
    assert.equal(trades[1].t, BASE + 1000);
    assert.equal(trades[2].t, BASE + 2000);
    assert.ok(trades[0].m === false);

    const status = feed.getStatus();
    assert.equal(status.label, '币安永续');
    assert.equal(status.market, 'futures');
    assert.equal(status.sourceId, 'futures');
    assert.equal(status.state, 'fallback');
    assert.equal(feed.getMarket().lastPrice, 50005);
    assert.ok(tickers.length >= 1);

    assert.ok(fetchUrls.some((url) => url.startsWith('https://fapi.binance.com/fapi/v1/aggTrades')));
    assert.ok(fetchUrls.every((url) => new URL(url).hostname === 'fapi.binance.com'));
    assert.ok(websocketUrls.length >= 1);
    assert.ok(websocketUrls.every((url) => new URL(url).hostname === 'fstream.binance.com'));
  } finally {
    feed.stop();
    global.WebSocket = originalWebSocket;
    global.fetch = originalFetch;
  }
});
