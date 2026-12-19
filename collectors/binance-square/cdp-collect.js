#!/usr/bin/env node
/**
 * 币安广场采集器 · 零依赖版（CDP）· 支持两段式工作流
 *
 * 三种模式：
 *   feed     抓推荐流，用于"发现"有哪些作者在发预测
 *   history  按作者列表逐个打开主页深翻，采集历史帖子（用于回测算准确率）
 *   latest   按 watchlist 只抓这些作者的最新帖子（日常增量）
 *
 * 用法：
 *   # 0) 浏览器带调试端口启动（已登录更好，未登录也能拿推荐流）
 *   msedge.exe --remote-debugging-port=9222
 *
 *   # 1) 发现作者
 *   node cdp-collect.js --mode feed --scrolls 12
 *
 *   # 2) 深采集历史（authors.txt 每行一个 username）
 *   node cdp-collect.js --mode history --authors authors.txt --scrolls 15
 *
 *   # 3) 回测后生成 watchlist，再日常增量
 *   node make-watchlist.js --results results.csv --raw raw.json
 *   node cdp-collect.js --mode latest --watchlist watchlist.json
 */

const fs = require("fs");
const path = require("path");

// ---------------------------------------------------------------- args
let hasHelp = false;
function parseArgs(argv) {
  const o = {
    mode: "feed",
    port: 9222,
    scrolls: 12,
    symbol: "BTCUSDT",
    horizon: 48,
    lang: "zh-CN",
    out: null,
    raw: "binance_square_raw.json",
    minDirection: 1,
    authors: null,
    watchlist: null,
    authorPause: 4000,
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const nxt = () => (i + 1 < argv.length ? argv[++i] : undefined);
    if (a === "--mode") o.mode = nxt() || o.mode;
    else if (a === "--port") o.port = Number(nxt()) || o.port;
    else if (a === "--scrolls") o.scrolls = Number(nxt()) || o.scrolls;
    else if (a === "--symbol") o.symbol = (nxt() || o.symbol).toUpperCase();
    else if (a === "--horizon") o.horizon = Number(nxt()) || o.horizon;
    else if (a === "--lang") o.lang = nxt() || o.lang;
    else if (a === "--out") o.out = nxt() || o.out;
    else if (a === "--raw") o.raw = nxt() || o.raw;
    else if (a === "--min-direction") o.minDirection = Number(nxt()) || 0;
    else if (a === "--authors") o.authors = nxt() || o.authors;
    else if (a === "--watchlist") o.watchlist = nxt() || o.watchlist;
    else if (a === "--author-pause") o.authorPause = Number(nxt()) || o.authorPause;
    else if (a === "-h" || a === "--help") hasHelp = true;
  }
  if (!o.out) {
    o.out =
      o.mode === "latest"
        ? "binance_square_latest.json"
        : o.mode === "history"
          ? "binance_square_history.json"
          : "binance_square_predictions.json";
  }
  return o;
}
const args = parseArgs(process.argv.slice(2));

if (hasHelp) {
  console.log(`
币安广场采集器（CDP 零依赖版）

  node cdp-collect.js --mode <feed|history|latest> [选项]

模式:
  feed      抓推荐流，发现作者
  history   按 authors 列表逐个打开作者主页深翻，采集历史
  latest    按 watchlist 只抓这些作者的最新帖子

选项:
  --port 9222        浏览器调试端口
  --scrolls N        每个页面的滚动次数（默认 12；history 建议 15-30）
  --authors FILE     作者列表文件，每行一个 username
  --watchlist FILE   watchlist JSON（make-watchlist.js 生成，也可手写）
  --min-direction N  只保留能识别方向的帖子（0 保留全部，默认 1）
  --horizon H        验证窗口小时数，默认 48
  --symbol SYMBOL    兜底币种，默认 BTCUSDT
  --out FILE         输出路径（按模式自动命名）
  --raw FILE         原始帖子对象输出
  --author-pause MS  每个作者之间停顿，默认 4000
`);
  process.exit(0);
}

const log = (...a) => console.log("[cdp]", ...a);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------------------------------------------------------------- CDP client
class Cdp {
  constructor(ws) {
    this.ws = ws;
    this.id = 0;
    this.pending = new Map();
    this.listeners = new Map();
    ws.addEventListener("message", (ev) => {
      let msg;
      try {
        msg = JSON.parse(ev.data);
      } catch {
        return;
      }
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(JSON.stringify(msg.error)));
        else resolve(msg.result);
      } else if (msg.method) {
        const ls = this.listeners.get(msg.method);
        if (ls) for (const fn of ls) fn(msg.params);
      }
    });
  }
  send(method, params = {}) {
    const id = ++this.id;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
  on(method, fn) {
    if (!this.listeners.has(method)) this.listeners.set(method, []);
    this.listeners.get(method).push(fn);
  }
}

// ---------------------------------------------------------------- parsing
function toIso(v) {
  if (v == null) return null;
  const n = Number(v);
  if (!Number.isFinite(n) || n <= 0) return null;
  const d = new Date(n < 1e12 ? n * 1000 : n);
  if (Number.isNaN(d.getTime()) || d.getUTCFullYear() < 2000) return null;
  return d.toISOString().replace(/\.\d{3}Z$/, "Z");
}

function isPost(o) {
  if (!o || typeof o !== "object" || Array.isArray(o)) return false;
  const body = typeof o.bodyTextOnly === "string" || typeof o.body === "string";
  const id = o.id != null || o.contentId != null;
  const author =
    typeof o.username === "string" ||
    typeof o.displayName === "string" ||
    typeof o.authorName === "string";
  return body && id && author;
}

function harvest(node, sink, depth = 0) {
  if (node == null || depth > 14) return;
  if (Array.isArray(node)) {
    for (const n of node) harvest(n, sink, depth + 1);
    return;
  }
  if (typeof node !== "object") return;
  if (isPost(node)) {
    sink(node);
    return;
  }
  for (const v of Object.values(node)) harvest(v, sink, depth + 1);
}

function detectDirection(p) {
  for (const f of ["tradeTag", "tradingSignal", "contentLabel", "coinPairList", "tendency"]) {
    const v = p[f];
    if (v == null) continue;
    const s = (Array.isArray(v) ? v.join(" ") : String(v)).toLowerCase();
    if (/long|buy|bull|看涨|做多/.test(s)) return 1;
    if (/short|sell|bear|看跌|做空/.test(s)) return -1;
  }
  const b = Number(p.bullishRatio);
  const r = Number(p.bearishRatio);
  if (Number.isFinite(b) && Number.isFinite(r) && b !== r) return b > r ? 1 : -1;

  const t = (p.bodyTextOnly || "").toLowerCase();
  const bull = (t.match(/看涨|做多|抄底|反弹|利多|买入|加仓|梭哈|牛市|看多/g) || []).length;
  const bear = (t.match(/看跌|做空|暴跌|利空|卖出|清仓|归零|熊市|看空/g) || []).length;
  return bull > bear ? 1 : bear > bull ? -1 : 0;
}

function extractSymbol(p, fallback) {
  const pairs = [];
  if (Array.isArray(p.coinPairList)) pairs.push(...p.coinPairList);
  if (Array.isArray(p.tradingPairs)) for (const t of p.tradingPairs) if (t?.symbol) pairs.push(t.symbol);
  if (Array.isArray(p.symbols)) for (const s of p.symbols) if (s?.symbol) pairs.push(s.symbol);
  for (const raw of pairs) {
    const s = String(raw).replace(/^\$/, "").toUpperCase();
    if (s.includes("USDT")) return s;
    if (["BTC", "ETH", "SOL", "BNB", "XRP", "DOGE", "ZEC"].includes(s)) return s + "USDT";
  }
  const m = (p.bodyTextOnly || "").match(/\$([A-Z]{2,10})\b/);
  if (m && ["BTC", "ETH"].includes(m[1])) return m[1] + "USDT";
  return fallback;
}

function normalize(p, opts) {
  const body = (p.bodyTextOnly || p.body || "").trim();
  if (body.length < 10) return null;
  const published = toIso(
    p.createTime ?? p.firstReleaseTime ?? p.latestReleaseTime ?? p.date ?? p.publishTime ?? p.updateTime,
  );
  if (!published) return null;
  const d = detectDirection(p);
  if (opts.minDirection > 0 && d === 0) return null;
  const id = p.id ?? p.contentId;
  return {
    author: p.displayName || p.username || p.authorName || "unknown",
    _username: p.username || "",
    _squareUid: p.squareUid || "",
    platform: "binance",
    published_at: published,
    symbol: extractSymbol(p, opts.symbol),
    direction: d,
    target_price: 0,
    horizon_hours: opts.horizon,
    text: body.slice(0, 600),
    url: `https://www.binance.com/zh-CN/square/post/${id}`,
  };
}

// ---------------------------------------------------------------- collectors
async function connect() {
  let targets;
  try {
    const res = await fetch(`http://127.0.0.1:${args.port}/json/list`, {
      signal: AbortSignal.timeout(5000),
    });
    targets = await res.json();
  } catch (e) {
    console.error(`[错误] 连不上 http://127.0.0.1:${args.port}/json/list`);
    console.error("请先完全退出浏览器，再用调试端口启动：");
    console.error("  msedge.exe --remote-debugging-port=9222");
    console.error(`  （${e.message}）`);
    process.exit(1);
  }
  let page = targets.find((t) => t.type === "page");
  if (!page) {
    console.error("[错误] 没有可用的页面 target");
    process.exit(1);
  }
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener("open", resolve, { once: true });
    ws.addEventListener("error", reject, { once: true });
  });
  const cdp = new Cdp(ws);
  await cdp.send("Network.enable", { maxTotalBufferSize: 80 * 1024 * 1024 });
  await cdp.send("Page.enable");
  return { cdp, ws };
}

function attachHarvester(cdp, rawById) {
  const pending = new Set();
  cdp.on("Network.responseReceived", (p) => {
    const { requestId, response } = p;
    if (!response?.url) return;
    if (!/binance\.com/.test(response.url)) return;
    if (!/\/(bapi|fapi)\//.test(response.url)) return;
    const mime = (response.mimeType || "").toLowerCase();
    if (!mime.includes("json")) return;
    if (pending.has(requestId)) return;
    pending.add(requestId);
    cdp
      .send("Network.getResponseBody", { requestId })
      .then((r) => {
        const txt = r.base64Encoded ? Buffer.from(r.body, "base64").toString("utf8") : r.body;
        harvest(JSON.parse(txt), (post) => {
          const id = String(post.id ?? post.contentId);
          if (!rawById.has(id)) rawById.set(id, post);
        });
      })
      .catch(() => {})
      .finally(() => pending.delete(requestId));
  });
}

async function scrollPage(cdp, rounds, label) {
  for (let i = 0; i < rounds; i++) {
    await cdp
      .send("Runtime.evaluate", {
        expression: `window.scrollBy(0, window.innerHeight * 1.6); "ok"`,
        returnByValue: true,
      })
      .catch(() => {});
    await sleep(1300 + Math.random() * 900);
    if ((i + 1) % 5 === 0) log(`  ${label} 滚动 ${i + 1}/${rounds}`);
  }
}

async function collectFeed(cdp) {
  const url = `https://www.binance.com/${args.lang}/square`;
  log(`导航到推荐流 ${url}`);
  await cdp.send("Page.navigate", { url });
  await sleep(7000);
  await scrollPage(cdp, args.scrolls, "feed");
  await sleep(2000);
}

async function collectAuthor(cdp, author) {
  const url = `https://www.binance.com/${args.lang}/square/profile/${encodeURIComponent(author)}`;
  log(`导航到作者主页 ${author}`);
  await cdp.send("Page.navigate", { url });
  await sleep(6000);
  await scrollPage(cdp, args.scrolls, author);
  await sleep(1500);
}

function loadAuthors(file) {
  const raw = fs.readFileSync(file, "utf8");
  return raw
    .split(/\r?\n/)
    .map((s) => s.trim())
    .filter((s) => s && !s.startsWith("#"));
}

function loadWatchlist(file) {
  const doc = JSON.parse(fs.readFileSync(file, "utf8"));
  const list = Array.isArray(doc) ? doc : doc.authors || [];
  return list.map((x) => (typeof x === "string" ? x : x.username || x.author)).filter(Boolean);
}

// ---------------------------------------------------------------- main
async function main() {
  log(`模式: ${args.mode} · 端口: ${args.port} · 滚动: ${args.scrolls}`);

  let targets = [];
  if (args.mode === "history") {
    if (!args.authors) {
      console.error("[错误] history 模式需要 --authors <文件>");
      process.exit(1);
    }
    targets = loadAuthors(args.authors);
    if (!targets.length) {
      console.error("[错误] 作者列表为空");
      process.exit(1);
    }
    log(`将采集 ${targets.length} 位作者：${targets.join(", ")}`);
  } else if (args.mode === "latest") {
    if (!args.watchlist) {
      console.error("[错误] latest 模式需要 --watchlist <文件>（可先用 make-watchlist.js 生成）");
      process.exit(1);
    }
    targets = loadWatchlist(args.watchlist);
    if (!targets.length) {
      console.error("[错误] watchlist 为空");
      process.exit(1);
    }
    log(`将采集 ${targets.length} 位关注作者的最新帖子`);
  }

  const { cdp, ws } = await connect();
  const rawById = new Map();
  attachHarvester(cdp, rawById);

  if (args.mode === "feed") {
    await collectFeed(cdp);
  } else {
    for (let i = 0; i < targets.length; i++) {
      log(`[${i + 1}/${targets.length}] ${targets[i]}`);
      await collectAuthor(cdp, targets[i]);
      if (i + 1 < targets.length) await sleep(args.authorPause);
    }
  }

  // 解析
  const rawPosts = [...rawById.values()];
  log(`原始帖子 ${rawPosts.length} 条，解析中…`);

  const preds = [];
  const seen = new Set();
  let noDir = 0;
  for (const p of rawPosts) {
    const n = normalize(p, args);
    if (!n) {
      if (detectDirection(p) === 0) noDir++;
      continue;
    }
    const key = `${n.author}|${n.published_at}|${n.text.slice(0, 40)}`;
    if (seen.has(key)) continue;
    seen.add(key);
    preds.push(n);
  }
  preds.sort((a, b) => a.published_at.localeCompare(b.published_at));

  fs.writeFileSync(args.raw, JSON.stringify(rawPosts, null, 1), "utf8");
  fs.writeFileSync(args.out, JSON.stringify(preds, null, 1), "utf8");

  // 汇总
  const byAuthor = new Map();
  for (const p of preds) {
    const k = p._username || p.author;
    const v = byAuthor.get(k) || { author: p.author, username: p._username, squareUid: p._squareUid, n: 0 };
    v.n++;
    byAuthor.set(k, v);
  }

  log("");
  log("================ 结果 ================");
  log(`原始帖子        ${rawPosts.length}`);
  log(`可验证预测      ${preds.length}`);
  log(`方向无法识别    ${noDir}`);
  log(`涉及作者        ${byAuthor.size}`);
  if (preds.length) {
    log(`时间范围        ${preds[0].published_at} → ${preds[preds.length - 1].published_at}`);
    const longs = preds.filter((p) => p.direction === 1).length;
    log(`看涨 / 看跌     ${longs} / ${preds.length - longs}`);
    log("");
    log("按作者统计（条数倒序）：");
    const rows = [...byAuthor.values()].sort((a, b) => b.n - a.n).slice(0, 20);
    for (const r of rows) {
      log(`  ${String(r.n).padStart(3)} 条  ${(r.username || r.author).padEnd(22)} ${r.author}`);
    }
    if (byAuthor.size) {
      fs.writeFileSync(
        `${path.dirname(path.resolve(args.out))}/binance_square_authors.json`,
        JSON.stringify(
          [...byAuthor.values()].sort((a, b) => b.n - a.n),
          null,
          1,
        ),
        "utf8",
      );
      log("");
      log(`作者清单 → ${path.resolve(path.dirname(args.out), "binance_square_authors.json")}`);
    }
  }
  log("");
  log(`预测 JSON → ${path.resolve(args.out)}`);
  log(`原始 JSON → ${path.resolve(args.raw)}`);
  log("");
  if (args.mode === "feed") {
    log("下一步：把作者写进 authors.txt，用 history 模式深采集");
    log(`  列几个：${[...byAuthor.values()].slice(0, 5).map((x) => x.username || x.author).join("\n            ")}`);
  } else if (args.mode === "history") {
    log("下一步：回测算准确率，再据此生成 watchlist");
    log(`  PredictionBacktester.exe --cli --predictions "${path.resolve(args.out)}" --min 1`);
    log(`  node make-watchlist.js --results <导出的 results.csv> --raw "${path.resolve(args.raw)}"`);
  } else {
    log("这是最新预测快照，直接看即可");
  }

  ws.close();
}

main().catch((e) => {
  console.error("[致命错误]", e);
  process.exit(1);
});
