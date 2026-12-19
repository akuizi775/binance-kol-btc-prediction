#!/usr/bin/env node
/**
 * 从回测结果生成 watchlist（日常只盯这些人的最新预测）
 *
 * 输入：
 *   --results   PredictionBacktester 导出的预测结果 CSV
 *               （GUI「导出结果」按钮产物，或在 out 目录里找 prediction_results_*.csv）
 *   --raw       采集器产出的原始帖子 JSON（用来补 username / squareUid）
 *
 * 输出：
 *   watchlist.json
 *
 * 用法：
 *   node make-watchlist.js --results results.csv --raw binance_square_raw.json
 *   node make-watchlist.js --results results.csv --min-samples 10 --min-rate 0.6
 */

const fs = require("fs");

function parseArgs(argv) {
  const o = {
    results: null,
    raw: null,
    out: "watchlist.json",
    minSamples: 5,
    minRate: 0.55,
    top: 20,
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const nxt = () => (i + 1 < argv.length ? argv[++i] : undefined);
    if (a === "--results") o.results = nxt();
    else if (a === "--raw") o.raw = nxt();
    else if (a === "--out") o.out = nxt() || o.out;
    else if (a === "--min-samples") o.minSamples = Number(nxt()) || o.minSamples;
    else if (a === "--min-rate") o.minRate = Number(nxt()) || o.minRate;
    else if (a === "--top") o.top = Number(nxt()) || o.top;
    else if (a === "-h" || a === "--help") {
      console.log(`
从回测结果生成 watchlist

  node make-watchlist.js --results <results.csv> [--raw <raw.json>]

选项:
  --results FILE      回测结果 CSV（必须有 author / direction_correct 列）
  --raw FILE          采集器原始帖子 JSON，用于补 username / squareUid
  --out FILE          输出，默认 watchlist.json
  --min-samples N     最少样本数，默认 5
  --min-rate R        最低准确率，默认 0.55
  --top N             最多保留几个，默认 20
`);
      process.exit(0);
    }
  }
  if (!o.results) {
    console.error("[错误] 需要 --results <results.csv>");
    process.exit(1);
  }
  return o;
}

const args = parseArgs(process.argv.slice(2));

// ---------------------------------------------------------------- CSV
function splitCsvLine(line) {
  const cells = [];
  let cur = "";
  let inQ = false;
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (c === '"') {
      if (inQ && line[i + 1] === '"') {
        cur += '"';
        i++;
      } else inQ = !inQ;
    } else if (c === "," && !inQ) {
      cells.push(cur);
      cur = "";
    } else cur += c;
  }
  cells.push(cur);
  return cells;
}

function readResults(file) {
  const lines = fs.readFileSync(file, "utf8").split(/\r?\n/).filter((l) => l.trim());
  if (lines.length < 2) throw new Error("结果文件为空");
  const header = splitCsvLine(lines[0]).map((h) => h.trim().toLowerCase());
  const idx = (...names) => {
    for (const n of names) {
      const i = header.indexOf(n);
      if (i >= 0) return i;
    }
    return -1;
  };
  const ai = idx("author");
  const ci = idx("direction_correct", "correct");
  if (ai < 0 || ci < 0) throw new Error("CSV 缺少 author 或 direction_correct 列");

  const rows = [];
  for (let r = 1; r < lines.length; r++) {
    const c = splitCsvLine(lines[r]);
    if (c.length <= Math.max(ai, ci)) continue;
    const correct = String(c[ci]).trim();
    if (correct !== "0" && correct !== "1") continue; // 未验证的跳过
    rows.push({ author: c[ai].trim(), correct: correct === "1" });
  }
  return rows;
}

// ---------------------------------------------------------------- raw index
function indexRaw(file) {
  const map = new Map();
  if (!file || !fs.existsSync(file)) return map;
  const posts = JSON.parse(fs.readFileSync(file, "utf8"));
  for (const p of posts) {
    const name = p.displayName || p.username || p.authorName;
    if (!name) continue;
    if (!map.has(name)) {
      map.set(name, { username: p.username || "", squareUid: p.squareUid || "" });
    }
  }
  return map;
}

// ---------------------------------------------------------------- main
const rows = readResults(args.results);
const rawIndex = indexRaw(args.raw);

const agg = new Map();
for (const r of rows) {
  const v = agg.get(r.author) || { author: r.author, total: 0, correct: 0 };
  v.total++;
  if (r.correct) v.correct++;
  agg.set(r.author, v);
}

const all = [...agg.values()]
  .map((v) => ({
    author: v.author,
    username: rawIndex.get(v.author)?.username || "",
    squareUid: rawIndex.get(v.author)?.squareUid || "",
    samples: v.total,
    correct: v.correct,
    hitRate: v.total ? +(v.correct / v.total).toFixed(4) : 0,
  }))
  .sort((a, b) => b.hitRate - a.hitRate || b.samples - a.samples);

const picked = all
  .filter((x) => x.samples >= args.minSamples && x.hitRate >= args.minRate)
  .slice(0, args.top);

const doc = {
  generated_at: new Date().toISOString(),
  criteria: { minSamples: args.minSamples, minRate: args.minRate, top: args.top },
  totalAuthors: all.length,
  authors: picked,
};

fs.writeFileSync(args.out, JSON.stringify(doc, null, 1), "utf8");

console.log(`[watchlist] 参与统计的作者 ${all.length} 位`);
console.log(`[watchlist] 满足条件（≥${args.minSamples} 条且准确率 ≥${(args.minRate * 100).toFixed(0)}%）${picked.length} 位`);
console.log("");
if (picked.length) {
  console.log("入选：");
  for (const a of picked) {
    console.log(
      `  ${(a.username || a.author).padEnd(22)} ${a.author.padEnd(16)} ${String(a.correct).padStart(3)}/${String(a.samples).padEnd(3)} ${(a.hitRate * 100).toFixed(1)}%`,
    );
  }
} else {
  console.log("没有作者达标。可放宽参数，例如 --min-samples 3 --min-rate 0.5");
  console.log("也可以直接手写 watchlist.json：");
  console.log('  { "authors": [ { "username": "xxx", "author": "某人" } ] }');
}
console.log("");
console.log(`→ ${args.out}`);
console.log("");
console.log("日常增量：");
console.log(`  node cdp-collect.js --mode latest --watchlist ${args.out}`);
