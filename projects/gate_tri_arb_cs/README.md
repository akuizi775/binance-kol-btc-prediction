# 芝麻三角套利 · C# 版（Gate 现货）

一个 exe，双击即用。C# / WinForms，界面沿用之前那套深色风格。

![界面](ui.png)

## 文件

```
GateTriArb.exe    主程序（36 KB，.NET Framework 4.x，Win10/11 自带）
config.json       配置，首次运行自动生成
GateTriArb.cs     全部源码（单文件）
build.ps1         重新编译用的脚本
ui.png            界面截图
```

## 用法

双击 `GateTriArb.exe`，四个按钮：

| 按钮 | 作用 |
|---|---|
| 检查 API | 测公共接口；填了 Key 就顺便查余额 |
| 开始扫描 | 全自动循环：扫 → 算 → 够门槛就下单 |
| 模拟一笔 | 忽略门槛，直接打一条最优的（只看不算钱） |
| 停止 | 停掉扫描线程 |

实盘前改 `config.json`：

```json
{
  "ApiKey": "",
  "ApiSecret": "",
  "Hub": "USDT",
  "Budget": 100,          // 每轮投入
  "MinNetBps": 65,        // 净利门槛 65bps = 0.65%
  "SlippageBps": 4,       // 限价让价
  "ScanMs": 800,
  "MaxCandidates": 12,
  "DefaultTakerBps": 20,  // 拉不到真实费率时的兜底
  "DryRun": true          // 改 false 才真下单
}
```

API Key 只开 **现货交易**，不要开提现。填了就自动按交易对拉真实 taker 费率。

## 成本怎么算的

界面上「毛 bps」和「净 bps」是两条独立算出来的链，**差额就是三腿手续费**：

```
毛：不扣任何费，逐档盘口走一遍
净：每一腿按「收到的币种」扣 taker，再做下一腿
净利 bps < MinNetBps → 一单不打
```

离线自检（`GateTriArb.exe --selftest`，不联网）实测：

```
精度取整
  [OK ] floor_to(1.23456789,2)   got=1.23
  [OK ] ceil_to(1.23000001,2)    got=1.24
盘口 VWAP
  [OK ] 买 45000 得 base   got=14.983389
  [OK ] 最差价             got=3010
三角精算（USDT→ETH→BTC→USDT，费率 20bps）
  [OK ] 毛收益 bps         got=666.67
  [OK ] 净收益 bps         got=602.79
  [OK ] 三腿手续费(USDT)   got=0.6387
  [OK ] 亏钱场景判为负     net=-225.55 bps
离线自检全部通过
```

毛 666.67bps、净 602.79bps，差 63.88bps —— 正好是三腿 20bps 叠加后的成本，和 Python 版逐位一致。

## 旧限制

全取消，代码里没有对应分支：移动止损、单币冷却、跟单模式、日内亏损熔断、每小时下单上限、最大持仓。够门槛就立刻下单，同一个币可以连续打。

## 重新编译

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

用的是系统自带 `csc.exe`，不需要装 Visual Studio 或 .NET SDK。

## 已知情况

- 代码里 `Taker()` 走 `/spot/fee`，没填 Key 就用 `DefaultTakerBps`，不影响模拟。
- 支持 `HTTPS_PROXY` 环境变量：设了就自动走代理（墙内常见需求）。
- GET 失败最多重试 3 次，**每次都新建 HttpWebRequest**（复用失败的请求对象等于没重试）；**POST 从不重试**，避免重复下单。
- 开销控制：`/spot/tickers` 超时 30s 并启用 gzip；盘口并发 6 线程拉取，单个盘口超时 `BookTimeoutMs`（默认 8s）。
- 实盘中途某腿没成交会抛异常并停止，不会拿着半边仓继续跑。
- 单个候选的盘口拉不到只是跳过该候选，不影响其它三角，也不会下错单。

## 更新记录

**2026-12-10（第 2 次）**
- 加：客户端限速器，公共接口按 `RateLimitPerSec`（默认 8 次/秒）排队，不再瞬间打满交易所配额
- 加：收到 429 立即全局暂停 `RateLimitBackoffMs`（默认 3s），**并且不重试**（越重试封得越久）
- 改：`MaxCandidates` 默认 8 → 6，一轮的盘口请求从 24 个降到 18 个
- 加：状态栏显示累计限频次数

**2026-12-10**
- 修：日志里「盘口失败 XXX」打印的是三角第一腿的名字，不是真正出错的那个交易对
- 修：GET 重试复用了已失效的 `HttpWebRequest`，导致 `SendFailure` 重试无效
- 改：`/spot/tickers` 超时 10s → 30s，并开 gzip
- 改：盘口从串行改为 6 线程并发，单盘口超时 8s（`BookTimeoutMs`）
- 改：`MaxCandidates` 默认 12 → 8，避免一轮拖太久
- 改：「已经在跑了」改为显示当前状态并提示先停止

## 限速说明

Gate 现货公共接口（`/spot/order_book`）按 IP 计数，量级是每 10 秒 100 次上下。
程序里 `RateLimitPerSec: 8` 相当于 80 次/10 秒，留了 20% 余量。

想让扫描更快就调大它，但**不要超过 9**，否则会开始吃 429。
反过来，如果网络本来就差、老是被限频，把它降到 5–6 更稳。

被 429 之后状态栏会显示「限频 N 次」，程序会自动停 3 秒再继续，不会死循环撞墙。
