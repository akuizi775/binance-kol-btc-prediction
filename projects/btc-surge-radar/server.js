#!/usr/bin/env node
'use strict';

/**
 * 急涨急跌雷达 —— 启动入口。
 * 用法:
 *   node server.js                仅启动服务
 *   node server.js --open         启动并打开默认浏览器
 *   PORT=9000 node server.js      自定义端口
 *
 * 行情固定使用币安 USDⓈ-M 永续合约（BTCUSDT），不再接入现货市场。
 */

const path = require('node:path');
const { spawn } = require('node:child_process');
const { PaperEngine } = require('./src/engine');
const { JsonStore } = require('./src/store');
const { BinanceFeed } = require('./src/binance');
const { createAppServer } = require('./src/server');

function argValue(name) {
  const prefix = `${name}=`;
  const hit = process.argv.slice(2).find((a) => a.startsWith(prefix));
  return hit ? hit.slice(prefix.length) : null;
}

const openBrowserFlag = process.argv.includes('--open');
const port = Number(argValue('--port') || process.env.PORT || 8787);
const host = argValue('--host') || process.env.HOST || '127.0.0.1';
if (!Number.isInteger(port) || port < 1 || port > 65535) {
  console.error(`无效端口: ${port}`);
  process.exit(1);
}

// 只允许本机访问时展示 127.0.0.1，监听 0.0.0.0 时也可以本机打开。
const displayHost = host === '0.0.0.0' || host === '::' ? '127.0.0.1' : host.includes(':') ? `[${host}]` : host;
const url = `http://${displayHost}:${port}`;

function openBrowser(target) {
  const platform = process.platform;
  let command;
  let args;
  if (platform === 'win32') {
    command = 'cmd';
    args = ['/c', 'start', '', target];
  } else if (platform === 'darwin') {
    command = 'open';
    args = [target];
  } else {
    command = 'xdg-open';
    args = [target];
  }
  try {
    const child = spawn(command, args, { detached: true, stdio: 'ignore', windowsHide: true });
    child.on('error', () => {});
    child.unref();
  } catch {
    /* 打开浏览器失败不影响服务 */
  }
}

async function main() {
  const dataFile = argValue('--data') || process.env.DATA_FILE || path.join(__dirname, 'data', 'state.json');
  const store = new JsonStore(dataFile);
  const saved = store.load();
  if (store.lastLoadError) {
    console.warn(`[store] 读取历史状态失败，将使用新账户: ${store.lastLoadError.message}`);
  }
  const engine = new PaperEngine({ state: saved });
  const feed = new BinanceFeed({ symbol: 'BTCUSDT' });
  const app = createAppServer({ engine, store, feed });

  let closing = false;
  async function shutdown(signal) {
    if (closing) return;
    closing = true;
    console.log(`\n[app] 收到 ${signal}，正在保存状态并退出…`);
    try {
      feed.stop();
    } catch {
      /* ignore */
    }
    try {
      store.flush();
    } catch (err) {
      console.error('[app] 保存状态失败:', err.message);
    }
    try {
      await app.close();
    } catch {
      /* ignore */
    }
    process.exit(0);
  }
  process.on('SIGINT', () => shutdown('SIGINT'));
  process.on('SIGTERM', () => shutdown('SIGTERM'));

  app.server.on('error', async (err) => {
    if (err && err.code === 'EADDRINUSE') {
      let existing = false;
      try {
        const res = await fetch(`${url}/api/health`, { signal: AbortSignal.timeout(1500) });
        const body = await res.json();
        existing = res.ok && body && body.service === 'btc-surge-radar';
      } catch {
        existing = false;
      }
      if (existing) {
        console.log(`[app] 服务已在运行: ${url}`);
        if (openBrowserFlag) openBrowser(url);
        process.exit(0);
      }
      console.error(`[app] 端口 ${port} 已被其他程序占用。请换一个端口，例如: PORT=8788`);
      process.exit(1);
    }
    console.error('[app] 服务启动失败:', err && err.stack ? err.stack : err);
    process.exit(1);
  });

  app.server.listen(port, host, () => {
    console.log('');
    console.log('  ┌──────────────────────────────────────────────┐');
    console.log('  │        急涨急跌雷达 · BTCUSDT 模拟合约        │');
    console.log('  └──────────────────────────────────────────────┘');
    console.log(`  本机地址   ${url}`);
    console.log(`  行情来源   币安 USDⓈ-M 永续合约 BTCUSDT（WebSocket / REST 逐笔）`);
    console.log(`  状态文件   ${store.file}`);
    console.log('  说明       首次启动会用币安最近成交补全图表，语音需在页面内点击开启。');
    console.log('  按 Ctrl+C 停止服务');
    console.log('');
    if (openBrowserFlag) openBrowser(url);
    feed.start().catch((err) => {
      console.error('[feed] 启动失败:', err && err.stack ? err.stack : err);
    });
  });
}

main().catch((err) => {
  console.error('[app] 启动异常:', err && err.stack ? err.stack : err);
  process.exit(1);
});
