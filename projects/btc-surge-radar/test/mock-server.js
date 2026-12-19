#!/usr/bin/env node
'use strict';

/**
 * 演示模式：不接币安，按固定剧本每隔约 30 秒制造一次急涨急跌，用来快速查看
 * 语音警报、自动跟单、止盈止损和账户统计的界面联动。
 *
 * 运行：node test/mock-server.js
 * 然后打开 http://127.0.0.1:8788
 * 页面与状态都只保存在内存中，不影响正式服务与 data/state.json。
 */

const { EventEmitter } = require('node:events');
const path = require('node:path');
const { PaperEngine } = require('../src/engine');
const { createAppServer } = require('../src/server');

const PORT = Number(process.env.MOCK_PORT || 8788);
const CYCLE_MS = 30000;
const TICK_MS = 150;

class DemoFeed extends EventEmitter {
  constructor() {
    super();
    this.market = {
      lastPrice: 50000,
      pct24: 1.8,
      high24: 51000,
      low24: 48000,
      quoteVolume24: 15_000_000_000,
      priceChange24: 900,
      open24: 49100,
      time: Date.now(),
    };
    this.status = {
      state: 'live',
      label: '演示行情',
      sourceId: 'mock',
      market: 'demo',
      symbol: 'BTCUSDT',
      wsLive: true,
      reconnectAttempt: 0,
      lastDataAt: null,
      lastMessageAt: null,
      seedLoaded: true,
      error: null,
      since: Date.now(),
    };
    this._timer = null;
    this._startedAt = 0;
    this._tickNo = 0;
  }

  getMarket() {
    return this.market;
  }

  getStatus() {
    return this.status;
  }

  start() {
    const now = Date.now();
    // 60 秒平坦历史，保证窗口与量能基线在首屏就可用
    const rows = [];
    for (let i = 60; i >= 1; i -= 1) {
      const q = 0.1 + (i % 5) * 0.03;
      rows.push({ t: now - i * 1000, p: 50000, q, m: i % 2 === 0 });
    }
    this.emit('history', rows);
    this._startedAt = Date.now();
    this._timer = setInterval(() => this._step(), TICK_MS);
    this._step();
  }

  stop() {
    if (this._timer) {
      clearInterval(this._timer);
      this._timer = null;
    }
  }

  _step() {
    const now = Date.now();
    const elapsed = (now - this._startedAt) % CYCLE_MS;
    const p = demoPrice(elapsed);
    this._tickNo += 1;
    const q = 0.15 + Math.abs(Math.sin(this._tickNo / 7)) * 0.35;
    this.status = { ...this.status, lastDataAt: now, lastMessageAt: now };
    this.market = {
      ...this.market,
      lastPrice: p,
      time: now,
      high24: Math.max(this.market.high24 || p, p),
      low24: Math.min(this.market.low24 || p, p),
    };
    this.emit('ticker', this.market);
    this.emit('trade', { t: now, p, q, m: this._tickNo % 2 === 0 });
  }
}

/** 剧本：横盘 → 急拉 0.64% → 高位停留 → 急砸 1.2% → 继续下探 → 缓慢回升。 */
function demoPrice(ms) {
  const noise = Math.sin(ms / 900) * 4 + Math.sin(ms / 2300) * 2;
  if (ms < 8000) return round2(50000 + noise);
  if (ms < 8800) {
    const k = (ms - 8000) / 800;
    return round2(50000 + 320 * k + noise * 0.2);
  }
  if (ms < 10500) return round2(50320 + Math.sin((ms - 8800) / 170) * 7 + noise * 0.2);
  if (ms < 11300) {
    const k = (ms - 10500) / 800;
    return round2(50320 - 600 * k + noise * 0.15);
  }
  if (ms < 13000) {
    const k = (ms - 11300) / 1700;
    return round2(49720 - 360 * k + noise * 0.1);
  }
  if (ms < 26000) {
    const k = (ms - 13000) / 13000;
    return round2(49360 + 640 * k + noise * 0.15);
  }
  return round2(50000 + noise);
}

function round2(n) {
  return Math.round(n * 100) / 100;
}

async function main() {
  const engine = new PaperEngine();
  const feed = new DemoFeed();
  const app = createAppServer({
    engine,
    feed,
    publicDir: path.join(__dirname, '..', 'public'),
  });

  let closing = false;
  const shutdown = async () => {
    if (closing) return;
    closing = true;
    feed.stop();
    await app.close();
    process.exit(0);
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);

  await new Promise((resolve, reject) => {
    app.server.once('error', reject);
    app.server.listen(PORT, '127.0.0.1', resolve);
  });
  feed.start();

  console.log('');
  console.log('  急涨急跌雷达 · 演示模式（不连接币安，数据为剧本模拟）');
  console.log(`  打开 http://127.0.0.1:${PORT}`);
  console.log('  每 30 秒循环：横盘 → 急拉 → 急砸 → 下探 → 回升；按 Ctrl+C 停止');
  console.log('');
}

main().catch((err) => {
  if (err && err.code === 'EADDRINUSE') {
    console.error(`[demo] 端口 ${PORT} 被占用，可用 MOCK_PORT=8789 npm run demo 换端口`);
  } else {
    console.error('[demo] 启动失败:', err && err.stack ? err.stack : err);
  }
  process.exit(1);
});
