# 币安广场采集器

把币安广场（Binance Square）上公开的行情帖子采集下来，转成 `PredictionBacktester`
能直接读取的预测 JSON，再用真实 K 线验证对错。

采集的是**真实内容**：作者、发布时间、正文，以及币安广场自带的「看涨 / 看跌」方向标签。

---

## 0. 两段式工作流（推荐）

你要的是「先重采集算准确率，之后只看最新预测」，所以拆成两个阶段：

```
┌─ 阶段一：建仓（一次性，重） ─────────────────────────────┐
│  ① feed 模式发现作者                                    │
│  ② history 模式按作者深翻历史                           │
│  ③ 回测 → 得出每个人的准确率                            │
│  ④ make-watchlist.js → 选出值得跟的人                   │
└─────────────────────────────────────────────────────────┘
┌─ 阶段二：日常（每天，轻） ───────────────────────────────┐
│  ⑤ latest 模式只抓 watchlist 里那些人的最新帖子          │
│  ⑥ 看最新预测                                           │
└─────────────────────────────────────────────────────────┘
```

### ① 发现作者

```bash
node cdp-collect.js --mode feed --scrolls 12
```

输出 `binance_square_predictions.json` + `binance_square_authors.json`（按发帖数排序的作者清单）。

### ② 深采集历史

从作者清单里挑你要回测的人，写进 `authors.txt`（每行一个 username）：

```
heyi
gzsq1234
New5jCFqC0D5Opz178dklQ
```

> username 在 `binance_square_authors.json` 的 `username` 字段里；
> 如果为空，就用 `author`（displayName）替代，采集器两种都试。

```bash
node cdp-collect.js --mode history --authors authors.txt --scrolls 20
```

每个作者会打开他的主页、滚动加载、截获他的历史帖子。10 个作者大约 5–8 分钟。

### ③ 回测

```powershell
PredictionBacktester.exe --cli --predictions "binance_square_history.json" --min 1
```

或在 GUI 里：数据源选「自定义预测文件」→ 运行回测 → 点「导出结果」拿到 `prediction_results_*.csv`。

### ④ 生成 watchlist

```bash
node make-watchlist.js --results prediction_results_20261211_1530.csv --raw binance_square_raw.json
# 太严可以放宽： --min-samples 3 --min-rate 0.5
```

输出 `watchlist.json`，里面是按准确率筛过的人：

```json
{
  "criteria": { "minSamples": 5, "minRate": 0.55, "top": 20 },
  "authors": [
    { "username": "gzsq1234", "author": "靠币来自由", "samples": 18, "correct": 13, "hitRate": 0.7222 }
  ]
}
```

### ⑤ 日常增量

```bash
node cdp-collect.js --mode latest --watchlist watchlist.json --scrolls 2
```

只跑这几位作者的主页、只滚 2 屏，1–2 分钟拿完最新预测，输出 `binance_square_latest.json`。

---

## 1. 为什么这样做

币安广场的 feed 是 **POST** 接口，而且前端 axios 拦截器会给每个请求加上浏览器指纹头
（`bnc-uuid`、`csrftoken`、`device-info`、`x-trace-id` 等）。裸 HTTP 请求会被拒（`data: null`）。

但**单条帖子详情是公开的 GET 接口**，不需要任何指纹：

```
GET https://www.binance.com/bapi/composite/v3/friendly/pgc/special/content/detail/{postId}
```

实测返回：

```json
{
  "id": 303702474979186,
  "username": "gzsq1234",
  "displayName": "靠币来自由",
  "createTime": 1774037312000,
  "bodyTextOnly": "我不理解，如果不看好$币安人生 ，要么不买，要么做空...",
  "likeCount": 14, "viewCount": 18648,
  "webLink": "https://www.binance.com/en/square/post/303702474979186"
}
```

所以本采集器的策略是：**用真实浏览器打开页面，让页面自己带指纹发 feed 请求，
我们只截获它的 JSON 响应**，然后递归捞出帖子对象。

作者主页地址是 `binance.com/<lang>/square/profile/<username>`，进去后同样会发
user-posts 请求，所以 `history` 模式只是「换 URL + 多滚几屏」。

---

## 2. 两个版本，选一个

| 版本 | 依赖 | 模式 | 适合 |
|---|---|---|---|
| `cdp-collect.js` | **零依赖**，只需浏览器带调试端口 | feed / history / latest | 推荐，全部功能都在这里 |
| `collect.js` | Playwright + Chromium（约 150 MB） | 仅 feed | 完全自动化、无人值守 |

两个脚本的采集内核相同（拦截 JSON → 递归取帖子 → 解析方向 → 输出），输出格式一致。
`collect.js` 目前只实现了 feed 模式；需要 history/latest 请用 `cdp-collect.js`。

### 2A. CDP 零依赖版（推荐）

**第一步：用调试端口启动浏览器**（先完全退出 Edge，否则单实例机制会吞掉参数）

```powershell
& "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --remote-debugging-port=9222
```

验证端口：浏览器打开 `http://127.0.0.1:9222/json/version` 能看到 JSON 就对了。
**要采集作者的深层历史，先在这个浏览器里登录币安广场。**

**第二步：跑脚本**

```bash
node cdp-collect.js --mode feed --scrolls 12
node cdp-collect.js --mode history --authors authors.txt --scrolls 20
node cdp-collect.js --mode latest --watchlist watchlist.json --scrolls 2
```

### 2B. Playwright 版（仅 feed）

```bash
cd collectors/binance-square
npm install
npx playwright install chromium     # 首次，下载 Chromium

node collect.js                     # 采集 12 屏
node collect.js --scrolls 30        # 多翻一些
node collect.js --headful           # 显示浏览器，排错用
```

---

## 3. 参数

| 参数 | 默认 | 说明 |
|---|---|---|
| `--mode` | feed | `feed` 推荐流 / `history` 按作者深采 / `latest` 日常增量 |
| `--authors FILE` | — | history 模式必填，每行一个 username |
| `--watchlist FILE` | — | latest 模式必填，make-watchlist.js 生成 |
| `--scrolls N` | 12 | 每个页面滚动次数；history 建议 15–30，latest 2–3 |
| `--author-pause MS` | 4000 | 作者之间停顿，避免触发风控 |
| `--symbol` | BTCUSDT | 兜底币种（优先从帖子里的交易对提取） |
| `--horizon H` | 48 | 验证窗口小时数，写进预测 |
| `--out FILE` | 按模式自动命名 | 预测输出 |
| `--raw FILE` | binance_square_raw.json | 原始帖子对象（调字段、补 username 用） |
| `--min-direction N` | 1 | 只保留能识别方向的帖子；传 0 保留全部 |
| `--lang` | zh-CN | 页面语言 |
| `--dump-raw` | — | Playwright 版：只抓 2 屏输出原始结构 |

### make-watchlist.js 参数

| 参数 | 默认 | 说明 |
|---|---|---|
| `--results FILE` | 必填 | 回测结果 CSV（需含 `author` / `direction_correct`） |
| `--raw FILE` | — | 采集器原始 JSON，用于把 username / squareUid 补进 watchlist |
| `--min-samples N` | 5 | 最少样本数 |
| `--min-rate R` | 0.55 | 最低准确率 |
| `--top N` | 20 | 最多保留几位 |
| `--out FILE` | watchlist.json | 输出 |

---

## 4. 输出格式

`binance_square_predictions.json`：

```json
[
  {
    "author": "币圈太上皇",
    "platform": "binance",
    "published_at": "2026-12-11T07:12:00Z",
    "symbol": "BTCUSDT",
    "direction": -1,
    "target_price": 0,
    "horizon_hours": 48,
    "text": "$BTW 这都不敢空，那就当一辈子韭菜吧！...",
    "url": "https://www.binance.com/zh-CN/square/post/312345678901234"
  }
]
```

- `direction`：`1` 看涨 / `-1` 看跌 / `0` 无法识别（`--min-direction 1` 时会被过滤）
- `target_price`：`0` 表示帖子里没给明确目标价，回测器只判方向
- `published_at`：统一转成 UTC ISO 时间（币安 feed 用秒、详情用毫秒，脚本已归一）

---

## 5. 方向怎么判定

按优先级：

1. **显式字段**：`tradeTag` / `tradingSignal` / `contentLabel` / `coinPairList` / `tendency`
   命中 `long|buy|bull|看涨|做多` 或 `short|sell|bear|看跌|做空`
2. **多空比例**：`bullishRatio` vs `bearishRatio`
3. **正文关键词**：看涨/做多/抄底/反弹/利多/买入/梭哈/牛市 vs
   看跌/做空/暴跌/利空/卖出/清仓/归零/熊市

第 3 条只是兜底。**币安广场的帖子多数自带「看涨/看跌」标签**（页面渲染可见），
脚本会优先用字段。

---

## 6. 采集完直接验证

```powershell
# 用回测器验证（同一目录下）
PredictionBacktester.exe --cli --predictions "binance_square_predictions.json" --min 1
```

或在 GUI 里：数据源选「自定义预测文件」→ 选这个 JSON → 运行回测。

注意喂给它的行情要覆盖预测时间之后至少 48 小时，否则会被标记「窗口截断」。

---

## 7. 已知限制

- **未登录只能拿到推荐流**：翻到一定深度就没了，`--scrolls` 开太大也是重复。想深翻需要登录态（浏览器里已登录即可）。
- **反爬**：Playwright 版带了 `--disable-blink-features=AutomationControlled`，但仍可能被识别。被拦时用 `--headful` 看页面实际状态。
- **字段可能变**：币安前端改版会换字段名。脚本用「有正文 + 有 id + 有作者」的宽松识别，比较抗变；真变了用 `--dump-raw` 看原始结构再调 `isPost` / `detectDirection`。
- **时间只有相对显示**（"8小时前"）但 API 里是绝对时间戳，所以不用担心相对时间误差。
- **只采公开内容**，不登录、不点赞、不发帖、不碰账户。

---

## 8. 其它平台

| 平台 | 入口 | 状态 |
|---|---|---|
| 币安广场 | `binance.com/zh-CN/square` | ✅ 本采集器 |
| OKX 星球 | `okx.com/zh-hans/orbit` | 页面 200，内容 JS 渲染，需同样思路另写选择器 |
| Gate | `gate.io` → 重定向 `gate.com` | 入口路径已变，`gate.com/zh/square` 为 404，需重新定位 |

OKX 星球可以用同样的 CDP 思路：把 `Page.navigate` 的 URL 换掉，监听 `okx.com` 的 bapi 响应，
再按 OKX 的字段名改 `isPost` / `detectDirection` 即可。
