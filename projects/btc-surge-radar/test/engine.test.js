'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { PaperEngine, EngineError } = require('../src/engine');

const BASE = 1_800_000_000_000;
const EPS = 1e-6;

function approx(actual, expected, eps = 1e-4, message = '') {
  assert.ok(Number.isFinite(actual), `${message} actual is not finite: ${actual}`);
  assert.ok(
    Math.abs(actual - expected) <= eps,
    `${message} expected ${expected}, got ${actual} (diff ${Math.abs(actual - expected)})`,
  );
}

function feed(engine, seconds, price) {
  let last = null;
  for (const sec of seconds) last = engine.ingest({ t: BASE + sec * 1000, p: price });
  return last;
}

function flat(engine, lastSec, price) {
  const seconds = [];
  for (let s = 0; s <= lastSec; s += 1) seconds.push(s);
  return feed(engine, seconds, price);
}

function tick(engine, sec, price, extra = {}) {
  return engine.ingest({ t: BASE + sec * 1000, p: price, ...extra });
}

function engineWith(settings = {}) {
  const engine = new PaperEngine({ now: BASE });
  if (Object.keys(settings).length) engine.updateSettings(settings);
  return engine;
}

test('急涨信号：阈值边沿触发、持续行情不重复、冷却期内不重复', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 10,
    autoTrade: false,
  });
  flat(engine, 5, 100);
  assert.equal(engine.state.alerts.length, 0);

  const first = tick(engine, 6, 100.3);
  assert.equal(first.alert.side, 'UP');
  assert.equal(first.alert.action, 'AUTO_DISABLED');
  assert.equal(first.alert.windowSec, 5);
  assert.ok(first.alert.pct > 0.2);
  assert.equal(engine.state.alerts.length, 1);

  // 持续在高位：条件一直为真，不重复触发
  assert.equal(tick(engine, 7, 100.4).alert, null);
  // 回到阈值下方，重新武装
  assert.equal(tick(engine, 8, 100.1).alert, null);
  // 冷却期内再次上穿阈值：不触发
  assert.equal(tick(engine, 9, 100.3).alert, null);
  assert.equal(engine.state.alerts.length, 1);
});

test('冷却期结束后，重新上穿阈值可以再次触发', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: false,
  });
  flat(engine, 5, 100);
  assert.equal(tick(engine, 6, 100.3).alert.side, 'UP');
  tick(engine, 7, 100.1);
  for (const s of [8, 9, 10, 11]) tick(engine, s, 100.1);
  const second = tick(engine, 12, 100.4);
  assert.equal(second.alert && second.alert.side, 'UP');
  assert.equal(engine.state.alerts.length, 2);
});

test('急跌信号自动开空，止盈平仓后盈亏、手续费与账户统计一致', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: true,
    marginPerTrade: 1000,
    leverage: 10,
    tpPct: 0.5,
    slPct: 0.5,
    maxHoldSec: 300,
    feeRatePct: 0.05,
    slippageBps: 1,
  });
  flat(engine, 5, 50000);
  const result = tick(engine, 6, 49850);
  assert.equal(result.alert.side, 'DOWN');
  assert.equal(result.alert.action, 'OPENED');
  assert.equal(result.trades.length, 1);
  assert.equal(result.trades[0].type, 'open');
  const pos = engine.state.position;
  assert.equal(pos.side, 'SHORT');
  assert.equal(pos.leverage, 10);
  approx(pos.entryPrice, 49850 * (1 - 0.0001), 1e-6, '空单入场价应含滑点');
  approx(pos.qty, 0.2, 1e-9, '数量');
  assert.ok(pos.tpPrice < pos.entryPrice);
  assert.ok(pos.slPrice > pos.entryPrice);
  assert.ok(pos.liqPrice > pos.entryPrice);

  const entryFee = pos.entryFee;
  const margin = pos.margin;
  approx(engine.state.account.balance, 10000 - margin - entryFee, 1e-6, '开仓后余额');

  // 价格继续下跌，触发空单止盈
  const second = tick(engine, 7, 49500);
  assert.equal(second.trades.length, 1);
  assert.equal(second.trades[0].type, 'close');
  const trade = engine.state.trades[0];
  assert.equal(trade.exitReason, 'TAKE_PROFIT');
  const expectedExit = 49500 * (1 + 0.0001);
  const expectedGross = (pos.entryPrice - expectedExit) * pos.qty;
  const expectedExitFee = expectedExit * pos.qty * 0.0005;
  const expectedNet = expectedGross - entryFee - expectedExitFee;
  approx(trade.exitPrice, expectedExit, 1e-4, '止盈成交价');
  approx(trade.netPnl, expectedNet, 1e-4, '净盈亏');
  approx(engine.state.account.realizedPnl, expectedNet, 1e-4, '已实现盈亏');
  approx(engine.state.account.fees, entryFee + expectedExitFee, 1e-4, '累计手续费');
  approx(engine.state.account.balance, 10000 + expectedNet, 1e-4, '平仓后余额');
  assert.equal(engine.state.position, null);
  assert.equal(engine.snapshot().stats.tradeCount, 1);
  assert.equal(engine.snapshot().stats.wins, 1);
  assert.equal(engine.snapshot().stats.winRate, 100);
  assert.equal(engine.snapshot().stats.profitFactor, null);
  assert.ok(trade.netPnl > 0);
});

test('反向信号先平仓再反手，且不受同向冷却限制', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 30,
    autoTrade: true,
    marginPerTrade: 1000,
    leverage: 10,
    tpPct: 0,
    slPct: 0,
    maxHoldSec: 0,
  });
  flat(engine, 5, 100);
  const up = tick(engine, 6, 100.3);
  assert.equal(up.alert.side, 'UP');
  assert.equal(up.alert.action, 'OPENED');
  assert.equal(engine.state.position.side, 'LONG');

  const down = tick(engine, 7, 99.7);
  assert.equal(down.alert.side, 'DOWN');
  assert.equal(down.alert.action, 'REVERSED');
  const types = down.trades.map((e) => `${e.type}:${e.type === 'close' ? e.trade.exitReason : e.position.side}`);
  assert.deepEqual(types, ['close:REVERSE_SIGNAL', 'open:SHORT']);
  assert.equal(engine.state.trades.length, 1);
  assert.equal(engine.state.trades[0].exitReason, 'REVERSE_SIGNAL');
  assert.equal(engine.state.position.side, 'SHORT');
  assert.equal(engine.state.alerts.length, 2);

  // 同向持续行情不会重复加仓
  assert.equal(tick(engine, 8, 99.55).alert, null);
  assert.equal(engine.state.position.side, 'SHORT');
});

test('最长持仓到期自动平仓（TIMEOUT）', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 5,
    autoTrade: false,
    maxHoldSec: 10,
    tpPct: 0,
    slPct: 0,
    feeRatePct: 0,
    slippageBps: 0,
  });
  flat(engine, 5, 100);
  const opened = engine.openPosition('LONG');
  assert.equal(opened.ok, true);
  assert.equal(tick(engine, 12, 100).trades.length, 0);
  const timedOut = tick(engine, 15, 100);
  assert.equal(timedOut.trades.length, 1);
  const trade = engine.state.trades[0];
  assert.equal(trade.exitReason, 'TIMEOUT');
  assert.equal(trade.netPnl, 0);
  assert.equal(engine.state.position, null);
  assert.equal(engine.state.account.balance, 10000);
});

test('强平价触发时按简化强平模型成交', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 5,
    autoTrade: false,
    leverage: 10,
    marginPerTrade: 1000,
    tpPct: 0,
    slPct: 0,
    maxHoldSec: 0,
    feeRatePct: 0,
    slippageBps: 0,
  });
  flat(engine, 5, 50000);
  assert.equal(engine.openPosition('LONG').ok, true);
  const liq = engine.state.position.liqPrice;
  approx(liq, 50000 * (1 - 1 / 10 + 0.005), 1e-6, '强平价');
  const result = tick(engine, 6, 45000);
  assert.equal(result.trades.length, 1);
  const trade = engine.state.trades[0];
  assert.equal(trade.exitReason, 'LIQUIDATION');
  approx(trade.exitPrice, liq, 1e-6, '强平成交价');
  approx(trade.netPnl, -950, 1e-4, '强平净盈亏');
  assert.equal(engine.state.position, null);
  approx(engine.state.account.balance, 9050, 1e-6, '强平后余额');
  approx(engine.snapshot().account.equity, 9050, 1e-6, '强平后权益');
});

test('保证金不足、非法方向与设置校验', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 5,
    autoTrade: false,
    marginPerTrade: 50000,
    leverage: 10,
  });
  flat(engine, 5, 100);
  assert.deepEqual(engine.openPosition('LONG'), { ok: false, error: 'INSUFFICIENT_BALANCE' });
  assert.deepEqual(engine.openPosition('SIDEWAYS'), { ok: false, error: 'INVALID_SIDE' });

  const updated = engine.updateSettings({ windowSec: 2, thresholdPct: 99, leverage: 0, autoTrade: 'false' });
  assert.equal(updated.windowSec, 5);
  assert.equal(updated.thresholdPct, 5);
  assert.equal(updated.leverage, 1);
  assert.equal(updated.autoTrade, false);
  assert.throws(() => engine.updateSettings({ thresholdPct: 'abc' }), (err) => err instanceof EngineError && err.code === 'INVALID_SETTINGS');
  assert.throws(() => engine.updateSettings(null), (err) => err instanceof EngineError);
});

test('重置模拟账户：平掉持仓、清空交易与权益曲线，保留信号与参数', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: false,
    tpPct: 0,
    slPct: 0,
    maxHoldSec: 0,
  });
  flat(engine, 5, 100);
  assert.equal(tick(engine, 6, 100.3).alert.side, 'UP');
  assert.equal(engine.openPosition('LONG').ok, true);
  assert.equal(engine.state.alerts.length, 1);
  assert.ok(engine.state.position);

  const result = engine.resetAccount(20000);
  assert.equal(result.ok, true);
  assert.equal(engine.state.position, null);
  assert.equal(engine.state.trades.length, 0);
  assert.equal(engine.state.alerts.length, 1);
  assert.equal(engine.state.account.initialBalance, 20000);
  assert.equal(engine.state.account.balance, 20000);
  assert.equal(engine.state.account.realizedPnl, 0);
  assert.equal(engine.state.account.fees, 0);
  assert.equal(engine.state.equityCurve.length, 1);
  assert.equal(engine.state.settings.thresholdPct, 0.2);
  assert.equal(engine.state.settings.autoTrade, false);
  assert.equal(engine.openPosition('LONG').ok, true);

  assert.equal(engine.resetAccount(1).ok, false);
  assert.equal(engine.resetAccount(1).error, 'INVALID_INITIAL_BALANCE');
});

test('状态序列化后可以恢复持仓、余额与设置', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    autoTrade: true,
    tpPct: 5,
    slPct: 5,
    maxHoldSec: 600,
  });
  flat(engine, 5, 50000);
  const result = tick(engine, 6, 50150);
  assert.equal(result.alert.action, 'OPENED');
  const before = engine.snapshot();
  const restored = new PaperEngine({ state: JSON.parse(JSON.stringify(engine.state)) });
  const after = restored.snapshot();
  assert.ok(after.position);
  assert.equal(after.position.id, before.position.id);
  assert.equal(after.position.side, before.position.side);
  assert.equal(after.position.qty, before.position.qty);
  assert.equal(after.account.balance, before.account.balance);
  assert.equal(after.account.realizedPnl, before.account.realizedPnl);
  assert.equal(after.alerts.length, 1);
  assert.equal(after.settings.autoTrade, true);

  // 恢复后第一笔行情继续按原持仓计算未实现盈亏
  const beforePnl = after.position.unrealizedPnl;
  const tickResult = restored.ingest({ t: BASE + 7000, p: 50200 });
  assert.equal(tickResult.tick.price, 50200);
  assert.ok(restored.state.position);
  assert.notEqual(after.position.id, undefined);
  assert.ok(Number.isFinite(beforePnl));
  assert.equal(restored.snapshot().position.id, after.position.id);
});

test('启动种子历史不补发旧信号', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: false,
  });
  const rows = [];
  for (let s = 0; s <= 5; s += 1) rows.push({ t: BASE + s * 1000, p: 100, q: 1, m: false });
  rows.push({ t: BASE + 6000, p: 100.3, q: 1, m: false });
  assert.equal(engine.seedHistory(rows), 7);
  assert.equal(engine.state.alerts.length, 0);
  // 种子结束时已经高于阈值，下一个 tick 不应把启动前发生的行情当作新异动
  const next = tick(engine, 7, 100.35);
  assert.equal(next.alert, null);
  assert.equal(engine.state.alerts.length, 0);
});

test('阈值改大后，不因旧条件残留而立刻触发警报', () => {
  const engine = engineWith({
    windowSec: 5,
    thresholdPct: 0.2,
    cooldownSec: 5,
    autoTrade: false,
  });
  flat(engine, 5, 100);
  // 先扩大到 0.5%，同时把当前条件重新对齐（当前波动为 0）
  engine.updateSettings({ thresholdPct: 0.5 });
  assert.equal(tick(engine, 6, 100.3).alert, null);
  // 超过新阈值才触发
  const result = tick(engine, 7, 100.6);
  assert.ok(result.alert);
  assert.equal(result.alert.side, 'UP');
});
