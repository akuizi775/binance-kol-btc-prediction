# 币安社区大V预测BTC行情采集系统

**预测回测器 · 币安广场大V / KOL 的 BTC 涨跌预测采集、盯人提醒与准确率回测（WinForms / .NET 8）**

> **学习交流**：QQ `1515236183` · 微信 `akuizi775` · 飞机（Telegram）`@akuizi775`
>
> **公开学习版说明**：仓库只内置虚构演示数据 `data/demo_predictions.json` 和行情 `data/BTCUSDT_1h.csv`；**不包含**真实用户采集数据、采集浏览器的登录态或 API Key。下文的真实数据统计是作者本地的实测记录，数据未随仓库提供。

采集币安广场（币安社区）大V 发布的 BTC 看涨/看跌预测，也可导入 StockTwits 或自己的 CSV / JSON；
用真实 K 线逐条验证对错，按作者聚合准确率，并支持关注名单、盯人和语音提醒。

**exe 里内置了币安广场采集器**：点「🌐 采集」会启动一个受控的 Edge 实例，
通过 CDP 直接截获页面自己发出的 feed 请求，采完立刻回测，不用外部脚本、不用装 Node。

---

## 下载与构建

- **Windows x64 自包含版**：见 [Releases](https://github.com/akuizi775/binance-kol-btc-prediction/releases/latest)，解压后双击 `PredictionBacktester.exe`，无需安装 .NET。
- **从源码构建**：安装 .NET 8 SDK 后，在项目目录执行 `dotnet publish PredictionBacktester.csproj -c Release -r win-x64 --self-contained true -o dist\PredictionBacktester-app`。

## 0. 在 exe 里完成整个闭环

```
① 点「🌐 采集」
      ↓
② 「① 启动浏览器」 —— exe 启动独立 Edge（不影响你在用的窗口）
      ↓  第一次在这个窗口里登录币安广场
③ 「② 开始采集」 —— 抓推荐流 / 按作者深采 / 只看关注名单
      ↓
④ 「③ 用这些数据回测」 —— 自动回到主界面跑验证
      ↓
⑤ 「⭐ 关注名单」 —— 把准确率达标的人存成 watchlist.json
      ↓
⑥ 以后每天：采集 → 选「只看关注名单最新」→ 2 分钟看完最新预测
```

**技术实现**：不用 WebView2（内嵌需要 NuGet 包，受限环境装不了），而是
`Process.Start` 启动一个带 `--remote-debugging-port` 和独立 `--user-data-dir` 的
Edge，然后用 .NET 自带的 `ClientWebSocket` 连 CDP，监听 `Network.responseReceived`
拿 JSON。全程零第三方依赖。

- `Core/CdpClient.cs` — CDP 客户端（WebSocket + 消息分发，带 15 秒连接超时）
- `Core/SquareCollector.cs` — 启动浏览器 / 等待端口 / 采集 / 解析帖子
- `CollectorForm.cs` — 采集对话框

**数据存在哪**：`browser-profile/` 是采集浏览器的独立用户目录（登录态在这），
`data/watchlist.json` 是关注名单，采集结果直接进内存回测。

---

## 1. 作者的真实数据实测记录（数据未随仓库提供）

> 公开版不包含 `data/stocktwits_predictions.json`。以下 67 条是作者本地采集的 StockTwits 数据，仅作方法与结果记录；需要真实数据请自行采集或导入。

`data/stocktwits_predictions.json` — **67 条真实预测，57 个真实用户**，
时间跨度 2026-11-30 → 2026-12-11，通过 [StockTwits 公开 API](https://api.stocktwits.com/api/2/streams/symbol/BTC.X.json)
按时间游标（`max` 参数）分 6 个时间点抓取：

| 时间点 | ID 游标 | 抓到 |
|---|---|---|
| 11-30 17:00 | 670400000 | 12 条 |
| 12-02 00:55 | 670538000 | 8 条 |
| 12-04 14:27 | 670800000 | 10 条 |
| 12-07 03:41 | 670975000 | 10 条 |
| 12-10 21:13 | 671360000 | 11 条 |
| 12-11 14:45 | 最新 | 16 条 |

每条保留：真实用户名、精确发布时间、发帖时 BTC 价格、原文，以及用户自己打的
Bullish / Bearish 标签（这是"方向"的来源，不是我用 NLP 猜的）。

## 2. 验证结果（用真实行情）

> 以下结果来自作者本地采集的 StockTwits 样本（未随仓库提供），仅用于说明统计口径。

51 条可验证（16 条 12-11 的预测之后没有行情）：

```
整体方向准确率  54.9%（28/51）
  看涨 31 条 → 对 15 条（48%）
  看跌 20 条 → 对 13 条（65%）
```

按日：

| 日期 | 条数 | 方向正确 |
|---|---|---|
| 11-30 | 12 | 67% |
| 12-02 | 8 | 38% |
| 12-04 | 10 | 30% |
| 12-07 | 10 | 70% |
| 12-10 | 11 | 64% |

**结论：公开预测的整体准确率约 55%，接近抛硬币。** 看跌在下跌趋势中更准（65%），
看涨更差（48%）——这也解释了为什么很多人"永远看多"却一直亏。

## 3. 关于"谁最准"

真实数据里大多数用户只发了 1–2 条可验证预测，所以单作者的"100%"或"0%"几乎没有统计意义。
样本稍多的只有：

| 作者 | 样本 | 正确 | 准确率 |
|---|---|---|---|
| NatoshiSakomato | 3 | 3 | 100% |
| HydrogenH2 | 2 | 2 | 100% |
| doctorwho / JDRebel / Ljmoney | 2 | 1 | 50% |

界面的「综合评分」用收缩估计 `(正确 + 0.5×5) / (样本 + 5)`，
让 3/3 排在 1/1 前面，避免单条命中称王。**想认真判断一个人，至少要有 20 条以上样本。**

## 4. 快速开始

1. 解压发布包，或运行自行编译的 `dist\PredictionBacktester-app\PredictionBacktester.exe`
2. 数据源默认「虚构演示（184 条）」，点 **▶ 运行回测**
3. 左侧按准确率排名的作者（演示数据为虚构作者），右侧显示选中作者的最新预测和全部明细

要跑真实数据：点「🌐 采集」采集币安广场，或用「模板 CSV / 预测文件」导入自己的数据；仓库不内置真实用户数据。

> 首次运行若被 SmartScreen 拦截，点「更多信息」→「仍要运行」。

## 5. 数据源对比（为什么不是币安/欧易/芝麻）

| 平台 | 公开读取接口 | 结果 |
|---|---|---|
| 币安广场 | 无，内部 `/bapi/composite/*` 需要浏览器指纹头（x-trace-id 等） | 裸 HTTP 被拒 |
| Gate.io Square | 文档有 `GET /social/message/search` | 生产环境 404 |
| OKX | 只有行情/交易 API | 无社区内容接口 |
| **StockTwits** | `GET /api/2/streams/symbol/BTC.X.json?max=<id>` | **可用，可翻历史** |
| TradingView | `GET /feed/?symbol=BINANCE:BTCUSDT`（RSS） | 可用，但只有当前约 30 条，无法历史验证 |

所以本工具优先支持 StockTwits 公开数据（可自行采集历史）；TradingView 的真实分析师观点（带明确目标价）
可以作为"最新预测"参考，但验证窗口在未来，本工具暂不纳入。

## 6. 导入自己的数据

点「模板 CSV」生成示例，或直接写 JSON：

```csv
author,platform,published_at,symbol,direction,target_price,horizon_hours,text
某个KOL,binance,2026-12-03T08:00:00Z,BTCUSDT,short,52000,48,"日线跌破支撑"
```

| 列 | 必填 | 说明 |
|---|---|---|
| author | 是 | 作者名 |
| platform | 否 | binance / okx / gate / stocktwits |
| published_at | 是 | ISO 时间或毫秒时间戳 |
| symbol | 否 | 默认 BTCUSDT |
| direction | 是 | long/short、看涨/看跌、1/-1 |
| target_price | 否 | 留空只判方向 |
| horizon_hours | 否 | 默认 24 |
| text | 否 | 原文 |

行情：内置 `data/BTCUSDT_1h.csv`（400 根 1h，2026-11-24 → 12-11），
点「行情 CSV」旁 `...` 可换任意 OHLCV。

## 7. 命令行

```powershell
PredictionBacktester.exe --cli
PredictionBacktester.exe --cli --predictions data\demo_predictions.json --min 2
PredictionBacktester.exe --cli --candles eth_1h.csv
```

## 8. 目录结构

```
PredictionBacktester/
├── PredictionBacktester.csproj
├── Program.cs              入口 + --cli
├── MainForm.cs             WinForms 界面
├── Core/
│   ├── Models.cs
│   ├── Market.cs           OHLCV CSV
│   ├── Predictions.cs      演示 / JSON / CSV
│   └── Evaluator.cs        验证与聚合
├── data/
│   ├── BTCUSDT_1h.csv                真实币安 1h K 线
│   ├── demo_predictions.json         虚构演示（184 条，对照用）
│   └── gen_demo.py
```

## 9. 已知限制

- 作者实测的 StockTwits 样本仅 67 条 / 51 条可验证（该数据未随仓库提供），统计意义有限；作者多为一两条
- StockTwits 的方向来自用户**自己**的 Bullish/Bearish 标注，可能随手打
- 抓取依赖公开 API，接口变更会导致失效（解析器已容错 100 KB 截断）
- 只验证方向/目标是否兑现，不评估论据质量
- 不构成投资建议

---

仅供研究与教学使用。


---

## 1. 它能回答的问题

- 某个 KOL 喊的方向，到底对没对？对了几成？
- 谁的预测值得跟？谁一直在反向指标？
- 最准的那个人，**最新一条**说了什么、目标价多少、验证窗口多久？

## 2. 快速开始

1. 双击 `dist\PredictionBacktester-app\PredictionBacktester.exe`
2. 数据源保持「内置演示（184 条 / 20 位作者）」，点 **▶ 运行回测**
3. 左侧出现作者排行榜（按准确率降序），右侧显示第一名的最新预测与全部明细
4. 点任意作者行，右侧切换为该作者的预测记录

> 首次运行若被 Windows SmartScreen 拦截（新编译的未签名 exe 常见），
> 点「更多信息」→「仍要运行」即可。

## 3. 验证规则（怎么算“对”）

对每条预测：

1. **入场价** = 预测发布时间之后第一根 1h K 线的开盘价（不偷看未来）
2. **验证窗口** = 预测声明的 `horizon_hours`（本演示多为 48 / 72 小时）
3. **方向对错** = 窗口结束时收盘价相对入场价的方向是否与预测一致
4. **目标命中** = 窗口内最高/最低价是否触及预测给出的目标价
5. **收益** = `方向 × (窗口收盘价 − 入场价) / 入场价`

结果分四类：

| 结果 | 含义 |
|---|---|
| 命中目标 | 窗口内触及目标价 |
| 方向正确 | 未触及目标，但方向判断对 |
| 方向错误 | 收盘价走反 |
| 数据不足 | 预测晚于行情末尾，或窗口为空 |

准确率 = 方向正确（含命中目标）/ 已验证条数。

## 4. 排行榜与筛选

- **排序**：先按准确率，再按样本数
- **最低样本**（默认 5）：样本少的高准确率作者会被标记，避免「2 场 2 胜」误导
- **综合评分**：内部用收缩估计 `(正确数 + 0.5×先验) / (样本 + 先验)`，
  让 8/10 排在 2/2 前面
- 状态栏显示「最稳作者」，并自动选中展示其最新预测

## 5. 导入真实预测

内置演示只是占位，真实数据请从交易所广场导出成 CSV 后导入。

**列格式**（`模板 CSV` 按钮会生成示例文件）：

```csv
author,platform,published_at,symbol,direction,target_price,horizon_hours,text
币圈老K,binance,2026-12-03T08:00:00Z,BTCUSDT,short,52000,48,"日线跌破支撑，48小时看跌"
分析师Mike,okx,2026-12-06T10:00:00Z,BTCUSDT,long,49500,72,"底部放量反弹"
```

| 列 | 必填 | 说明 |
|---|---|---|
| author | 是 | 作者名 |
| platform | 否 | binance / okx / gate / 自定义 |
| published_at | 是 | ISO 时间或毫秒时间戳 |
| symbol | 否 | 默认 BTCUSDT |
| direction | 是 | long/short、buy/sell、看涨/看跌、1/-1 |
| target_price | 否 | 留空则只判方向 |
| horizon_hours | 否 | 默认 24 |
| text | 否 | 原文 |

也支持 JSON（数组或 `{"predictions":[...]}`）。

**行情**：内置 `data/BTCUSDT_1h.csv`（400 根 1h，2026-11-24 → 12-11）。
点「行情 CSV」旁的 `...` 可换成任意 OHLCV 文件（列名 time/open/high/low/close/volume 自动识别，时间戳支持秒/毫秒）。

## 6. 关于自动抓取

需要如实说明：**币安广场 / OKX / Gate.io 的 KOL 发帖没有稳定公开的读取接口**。
尝试过的入口（Square feed、social/message/search 等）有的需要登录态、有的直接 404 或
被平台风控，代码内置抓取会在接口变更时静默失效，不可作为交付依赖。

所以本工具采用「**内置演示 + 手动导入 + 本地行情验证**」的组合：
验证引擎、统计口径、UI 是完整可用的，数据接入由你按上面的 CSV 格式补齐。
这样即使平台改版，工具也不会失效。

## 7. 命令行

```powershell
PredictionBacktester.exe --cli
PredictionBacktester.exe --cli --min 8
PredictionBacktester.exe --cli --predictions my.csv --candles eth_1h.csv
```

输出排行榜文本 + 最稳作者的最新预测。

## 8. 目录结构

```
PredictionBacktester/
├── PredictionBacktester.csproj
├── Program.cs              入口 + --cli
├── MainForm.cs             WinForms 界面
├── Core/
│   ├── Models.cs           Prediction / PredictionOutcome / AuthorStat
│   ├── Market.cs           OHLCV CSV 加载
│   ├── Predictions.cs      演示/JSON/CSV 预测加载
│   └── Evaluator.cs        验证与聚合
├── data/
│   ├── BTCUSDT_1h.csv      内置行情（真实币安 K 线）
│   ├── demo_predictions.json  演示预测（184 条 / 20 位作者）
│   └── gen_demo.py         演示数据生成脚本
```

## 9. 演示数据的性质

`demo_predictions.json` 里 **20 位作者全部是虚构的**，但预测的时间、方向、目标价
都基于 2026-11-24 → 12-11 的真实 BTC 走势生成：

- 偏空且在大跌段（12-01 ~ 12-05）发帖的作者得分最高（做空大师 88.9%）
- 偏多且在反弹段（12-05 ~ 12-09）发帖的作者同样高（量价齐升 87.5%）
- 全程看多扛过暴跌的作者排在末尾（多头信仰者、定投君）
- 「稳健老张」这种方向飘忽的中性派垫底（12.5%）

所以排行榜的差异是行情结果，不是写死的高分。**作者数量没有上限**——
内置 20 位只是演示，导入你自己的真实预测 CSV 后，有多少作者就排多少。

**验证引擎本身对真实数据同样有效**——把真实导出的预测 CSV 丢进来即可。

## 10. 已知限制

- 只验证「方向/目标是否兑现」，不评估论据质量、不区分预测的认真程度
- 词法无法识别「反讽」「如果…则…」等复杂表述，导入前建议人工过一遍
- 演示行情仅 400 根 1h，验证窗口超过剩余数据时会被截断并标记
- 不构成投资建议

---

## 搜索关键词

币安社区 · 币安广场 · 大V · KOL · BTC 预测 · BTC 行情采集 · 涨跌预测 · 准确率回测 · 作者追踪 · 盯人 · 语音提醒 · WinForms · C# · .NET 8

English: Binance Square, Binance community, BTC prediction, KOL tracker, prediction accuracy, backtesting, data collection, C# WinForms.

---

## 联系与交流

- QQ：`1515236183`
- 微信：`akuizi775`
- 飞机（Telegram）：`@akuizi775`

欢迎交流量化回测、KOL 预测准确率统计与工程实现。仅供学习研究，不构成投资建议。

---

仅供研究与教学使用。
