#!/usr/bin/env node
/**
 * 币安广场采集器（Binance Square collector）
 *
 * 原理：
 *   币安广场的 feed 是 POST 接口，且需要浏览器指纹头（bnc-uuid / device-info /
 *   x-trace-id 等），裸 HTTP 会被拒。所以这里用 Playwright 打开真实页面，
 *   让页面自己带指纹发请求，我们只做两件事：
 *     1. 监听页面发出的 JSON 响应，递归捞出"帖子对象"
 *     2. 滚动触发加载更多
 *
 * 输出：
 *   PredictionBacktester 可直接读取的预测 JSON（author/platform/published_at/
 *   symbol/direction/horizon_hours/text/url），以及一份原始对象方便调字段。
 *
 * 用法：
 *   npm install
 *   npx playwright install chromium      # 首次
 *   node collect.js                      # 默认采集 12 屏
 *   node collect.js --scrolls 30         # 多翻一些
 *   node collect.js --headful            # 显示浏览器（排错用）
 *   node collect.js --symbol BTCUSDT --horizon 48
 */

const fs = require("fs");
const path = require("path");

// ---------------------------------------------------------------- args
function parseArgs(argv) {
  const out = {
    scrolls: 12,
    headless: true,
    symbol: "BTCUSDT",
    horizon: 48,
    out: "binance_square_predictions.json",
    raw: "binance_square_raw.json",
    dumpRaw: false,
    lang: "zh-CN",
    minDirection: 1,
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const next = () => (i + 1 < argv.length ? argv[++i] : undefined);
    switch (a) {
      case "--headful": out.headless = false; break;
      case "--scrolls": out.scrolls = Number(next()) || out.scrolls; break;
      case "--symbol": out.symbol = (next() || out.symbol).toUpperCase(); break;
      case "--horizon": out.horizon = Number(next()) || out.horizon; break;
      case "--out": out.out = next() || out.out; break;
      case "--raw": out.raw = next() || out.raw; break;
      case "--dump-raw": out.dumpRaw = true; break;
      case "--lang": out.lang = next() || out.lang; break;
      case "--min-direction": out.minDirection = Number(next()) || 0; break;
      case "-h":
      case "--help":
        printHelp();
        process.exit(0);
      default:
        break;
    }
  }
  return out;
}

function printHelp() {
  console.log(`
币安广场采集器

  node collect.js [选项]

选项:
  --scrolls N        滚动加载次数，默认 12（每屏约 20 条）
  --headful          显示浏览器窗口（默认无头）
  --symbol SYMBOL    默认 BTCUSDT，用于过滤帖子
  --horizon H        验证窗口小时数，写入预测，默认 48
  --out FILE         预测输出路径
  --raw FILE         原始帖子对象输出路径
  --dump-raw         只抓 2 屏并输出原始对象结构（调试字段用）
  --lang zh-CN       页面语言
  --min-direction N  只保留能识别出方向的帖子（默认 1，传 0 保留全部）
  -h, --help         本帮助
`);
}

const args = parseArgs(process.argv.slice(2));

// ---------------------------------------------------------------- deps
let chromium;
try {
  ({ chromium } = require("playwright"));
} catch {
  console.error("[错误] 没有找到 playwright。请先在当前目录执行：");
  console.error("  npm install");
  console.error("  npx playwright install chromium");
  process.exit(1);
}

// ---------------------------------------------------------------- helpers
const log = (...a) => console.log("[collect]", ...a);

/** 把各种时间字段统一成 ISO 字符串。币安 feed 用秒，详情用毫秒。 */
function toIso(v) {
  if (v == null) return null;
  const n = Number(v);
  if (!Number.isFinite(n) || n <= 0) return null;
  const ms = n < 1e12 ? n * 1000 : n; // < 1e12 视为秒
  const d = new Date(ms);
  if (Number.isNaN(d.getTime()) || d.getUTCFullYear() < 2000) return null;
  return d.toISOString().replace(/\.\d{3}Z$/, "Z");
}

function firstText(obj, keys) {
  for (const k of keys) {
    const v = obj?.[k];
    if (typeof v === "string" && v.trim()) return v.trim();
  }
  return "";
}

/** 帖子对象识别：有正文 + 有 id + 有作者。 */
function isPost(o) {
  if (!o || typeof o !== "object" || Array.isArray(o)) return false;
  const hasBody = typeof o.bodyTextOnly === "string" || typeof o.body === "string";
  const hasId = o.id != null || o.contentId != null;
  const hasAuthor =
    typeof o.username === "string" ||
    typeof o.displayName === "string" ||
    typeof o.authorName === "string";
  return hasBody && hasId && hasAuthor;
}

/** 递归遍历 JSON，收集帖子对象。 */
function harvest(node, sink, depth = 0) {
  if (node == null || depth > 14) return;
  if (Array.isArray(node)) {
    for (const n of node) harvest(n, sink, depth + 1);
    return;
  }
  if (typeof node !== "object") return;

  if (isPost(node)) {
    sink(node);
    // 帖子内部的引文不重复收
    return;
  }
  for (const v of Object.values(node)) harvest(v, sink, depth + 1);
}

/** 方向识别：先看显式字段，再回退到中文关键词。 */
function detectDirection(p) {
  const tagFields = ["tradeTag", "tradingSignal", "contentLabel", "coinPairList", "tendency"];
  for (const f of tagFields) {
    const v = p[f];
    if (v == null) continue;
    const s = (Array.isArray(v) ? v.join(" ") : String(v)).toLowerCase();
    if (/long|buy|bull|看涨|做多/.test(s)) return 1;
    if (/short|sell|bear|看跌|做空/.test(s)) return -1;
  }
  // 多空比例
  const b = Number(p.bullishRatio);
  const r = Number(p.bearishRatio);
  if (Number.isFinite(b) && Number.isFinite(r) && b !== r) return b > r ? 1 : -1;

  // 文本关键词
  const t = (p.bodyTextOnly || "").toLowerCase();
  const bullHits = (t.match(/看涨|做多|抄底|反弹|利多|买入|加仓|梭哈|牛市|看多/g) || []).length;
  const bearHits = (t.match(/看跌|做空|暴跌|利空|卖出|清仓|归零|熊市|看空/g) || []).length;
  if (bullHits > bearHits) return 1;
  if (bearHits > bullHits) return -1;
  return 0;
}

/** 从帖子里找主要币种。 */
function extractSymbol(p, fallback) {
  const pairs = [];
  if (Array.isArray(p.coinPairList)) pairs.push(...p.coinPairList);
  if (Array.isArray(p.tradingPairs)) {
    for (const tp of p.tradingPairs) if (tp?.symbol) pairs.push(tp.symbol);
  }
  if (Array.isArray(p.symbols)) {
    for (const s of p.symbols) if (s?.symbol) pairs.push(s.symbol);
  }
  for (const raw of pairs) {
    const s = String(raw).replace(/^\$/, "").toUpperCase();
    if (s.includes("USDT")) return s;
    if (["BTC", "ETH", "SOL", "BNB", "XRP", "DOGE", "ZEC"].includes(s)) return s + "USDT";
  }
  // 正文里的 $BTC
  const m = (p.bodyTextOnly || "").match(/\$([A-Z]{2,10})\b/);
  if (m) {
    const s = m[1];
    return s === "BTC" || s === "ETH" ? s + "USDT" : fallback;
  }
  return fallback;
}

function normalizePost(p, opts) {
  const body = (p.bodyTextOnly || p.body || "").trim();
  if (body.length < 10) return null;

  const published = toIso(
    p.createTime ?? p.firstReleaseTime ?? p.latestReleaseTime ?? p.date ?? p.publishTime ?? p.updateTime,
  );
  if (!published) return null;

  const direction = detectDirection(p);
  if (opts.minDirection > 0 && direction === 0) return null;

  const id = p.id ?? p.contentId;
  const author = firstText(p, ["displayName", "username", "authorName"]) || "unknown";
  const symbol = extractSymbol(p, opts.symbol);

  return {
    author,
    platform: "binance",
    published_at: published,
    symbol,
    direction,
    target_price: 0,
    horizon_hours: opts.horizon,
    text: body.slice(0, 600),
    url: `https://www.binance.com/zh-CN/square/post/${id}`,
    _likes: Number(p.likeCount || 0),
    _views: Number(p.viewCount || 0),
  };
}

// ---------------------------------------------------------------- main
async function main() {
  log(`启动浏览器（${args.headless ? "无头" : "可见"}）…`);

  const browser = await chromium.launch({
    headless: args.headless,
    args: [
      "--disable-blink-features=AutomationControlled",
      "--no-sandbox",
      "--disable-dev-shm-usage",
    ],
  });

  const context = await browser.newContext({
    locale: args.lang,
    timezoneId: "Asia/Shanghai",
    viewport: { width: 1440, height: 900 },
    userAgent:
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
    extraHTTPHeaders: { "accept-language": `${args.lang},zh;q=0.9,en;q=0.8` },
  });

  const page = await context.newPage();

  const rawById = new Map();
  let apiHits = 0;

  page.on("response", async (resp) => {
    const url = resp.url();
    if (!/binance\.com/.test(url)) return;
    if (!/\/(bapi|fapi)\//.test(url)) return;
    const ct = (resp.headers()["content-type"] || "").toLowerCase();
    if (!ct.includes("json")) return;

    try {
      const json = await resp.json();
      apiHits++;
      harvest(json, (post) => {
        const id = String(post.id ?? post.contentId);
        if (!rawById.has(id)) rawById.set(id, post);
      });
    } catch {
      /* 非 JSON 或已失效，忽略 */
    }
  });

  const target = `https://www.binance.com/${args.lang}/square`;
  log(`打开 ${target}`);
  await page.goto(target, { waitUntil: "domcontentloaded", timeout: 90000 });

  // 等首屏 feed 请求
  await page.waitForTimeout(6000);

  const rounds = args.dumpRaw ? Math.min(2, args.scrolls) : args.scrolls;
  for (let i = 0; i < rounds; i++) {
    // 滚到底再回一点，触发懒加载
    await page.evaluate(() => window.scrollBy(0, window.innerHeight * 1.6));
    await page.waitForTimeout(1200 + Math.random() * 900);

    // 有些版本有"查看更多"
    try {
      const more = page.locator('text="查看更多"').first();
      if (await more.isVisible({ timeout: 300 }).catch(() => false)) {
        await more.click({ timeout: 1000 }).catch(() => {});
        await page.waitForTimeout(1500);
      }
    } catch { /* ignore */ }

    if ((i + 1) % 3 === 0) {
      log(`已滚动 ${i + 1}/${rounds} 屏 · API 响应 ${apiHits} 次 · 抓到 ${rawById.size} 条原始帖子`);
    }
  }

  await page.waitForTimeout(2500);

  const rawPosts = [...rawById.values()];
  log(`原始帖子 ${rawPosts.length} 条，开始解析…`);

  const preds = [];
  const seen = new Set();
  let noDirection = 0;
  for (const p of rawPosts) {
    const n = normalizePost(p, args);
    if (!n) {
      if (detectDirection(p) === 0) noDirection++;
      continue;
    }
    const key = `${n.author}|${n.published_at}|${n.text.slice(0, 40)}`;
    if (seen.has(key)) continue;
    seen.add(key);
    preds.push(n);
  }

  preds.sort((a, b) => a.published_at.localeCompare(b.published_at));

  const outDir = path.dirname(path.resolve(args.out));
  fs.mkdirSync(outDir, { recursive: true });

  if (args.dumpRaw) {
    fs.writeFileSync(args.raw, JSON.stringify(rawPosts.slice(0, 3), null, 2), "utf8");
    log(`已输出原始对象样本 → ${args.raw}`);
    await browser.close();
    return;
  }

  fs.writeFileSync(args.raw, JSON.stringify(rawPosts, null, 1), "utf8");

  const clean = preds.map(({ _likes, _views, ...rest }) => rest);
  fs.writeFileSync(args.out, JSON.stringify(clean, null, 1), "utf8");

  log("");
  log("================ 结果 ================");
  log(`原始帖子        ${rawPosts.length}`);
  log(`可验证预测      ${clean.length}（有方向 + 有正文 + 有时间）`);
  log(`方向无法识别    ${noDirection}`);
  log(`涉及作者        ${new Set(clean.map((p) => p.author)).size}`);
  if (clean.length) {
    log(`时间范围        ${clean[0].published_at} → ${clean[clean.length - 1].published_at}`);
    const longs = clean.filter((p) => p.direction === 1).length;
    log(`看涨 / 看跌     ${longs} / ${clean.length - longs}`);
    log("");
    log("样本（前 5 条）：");
    for (const p of clean.slice(0, 5)) {
      const dir = p.direction === 1 ? "看涨" : "看跌";
      log(`  ${p.published_at}  ${p.author.padEnd(18)} ${dir}  ${p.text.slice(0, 42)}`);
    }
  }
  log("");
  log(`预测 JSON  → ${path.resolve(args.out)}`);
  log(`原始 JSON  → ${path.resolve(args.raw)}`);
  log("");
  log("下一步：用回测器验证");
  log(`  PredictionBacktester.exe --cli --predictions "${path.resolve(args.out)}" --min 1`);

  await browser.close();
}

main().catch((e) => {
  console.error("[致命错误]", e);
  process.exit(1);
});
