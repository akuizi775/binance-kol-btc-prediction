# Gate.io（芝麻开门）现货三角套利机器人

全自动扫描 + 自动下单，三条腿走完即结算，不留仓。
**所有旧限制已取消**：移动止损、单币冷却、跟单模式、日内亏损熔断、每小时下单次数上限、最大持仓上限，代码里都没有对应分支。

---

## 目录

```
gate_tri_arb/
├── config.py      运行配置（唯一需要改的文件）
├── gate_api.py    Gate API v4 客户端（HMAC-SHA512 签名）
├── market.py      交易对元数据、精度取整、盘口 VWAP
├── scanner.py     三角枚举、ticker 预筛、盘口精算
├── fees.py        手续费缓存（按交易对拉真实 taker 费率）
├── executor.py    逐腿 IOC 下单、成交回填、失败回滚
├── main.py        主循环 / CLI
├── selftest.py    离线自检（不连网）
└── README.md
```

## 快速开始

```bash
cd gate_tri_arb
python selftest.py            # 先跑离线自检，确认精算逻辑正常
python main.py --check        # 看当前有哪些三角、粗估收益率
python main.py --dry-run      # 全自动跑，只模拟不下单
python main.py --live         # 全自动实盘
```

实盘前在 `config.py` 里填 `api_key` / `api_secret`。
API Key 只开 **现货交易** 权限，**不要开提现**，能开 IP 白名单就开。

依赖：`requests`（可选）。没装也能跑——`gate_api.py` 会用标准库 `http.client` 维护按线程的 keep-alive 长连接，不重复做 TLS 握手。

## exe 版本

```
dist/GateTriArb/GateTriArb.exe     ← 双击直接跑
dist/GateTriArb/_internal/         ← 运行库，别删
GateTriArb-win64.zip               ← 整个文件夹的压缩包，拷走解压即用
```

双击 exe 会出菜单：

```
  1) 扫描机会（只计算，不下单）
  2) 模拟运行（全自动，但不真实下单）
  3) 实盘运行（全自动真实下单）
  0) 退出
```

也可以直接带参数跑：

```
GateTriArb.exe --check
GateTriArb.exe --dry-run
GateTriArb.exe --live
```

**配置在 exe 同目录的 `config.json`**，首次运行自动生成，改完不用重新打包。
日志写在同目录的 `tri_arb.log`。

打包方式说明：用的是 **onedir**（一个 exe + `_internal` 文件夹），不是单文件。
单文件版每次启动都要把运行库解压到临时目录，启动慢、还容易被杀毒软件拦；
onedir 启动快、也没有解压这一步。要自己重新打包：

```bash
pyinstaller --onedir --console --name GateTriArb main.py
```

---

## 它怎么保证"算得准"

| 环节 | 做法 |
|---|---|
| 数值 | 全流程 `Decimal`，不用 float，避免 0.1+0.2 那类误差把利润吃掉 |
| 深度 | 不用顶档价拍脑袋，按盘口逐档 VWAP 模拟，吃穿深度直接判定"深度不足"跳过 |
| 手续费 | 每腿单独算，买单费扣 base、卖单费扣 quote，费率为账户真实 taker（`/spot/fee`），拉不到用兜底 |
| 精度 | 数量一律向下取整到 `amount_precision`，价格买向上/卖向下取整，永不超发 |
| 下单 | IOC 限价单，价格放在对手价 ±`slippage_buffer_pct`，吃不到就撤，绝不挂单等成交 |
| 回填 | 每条腿成交后用 `amount - left` 算真实成交量，下一腿按真实持仓下单 |
| 容错 | 中途某腿失败 → 把手里的币按最优价卖回 hub 回滚 |

盈利公式（方向 1 为例）：

```
amt_a  = (start / ask(A/HUB)) * (1 - feeA)
amt_b  = (amt_a * bid(A/B))   * (1 - feeB)
final  = (amt_b * bid(B/HUB)) * (1 - feeC)
profit = final / start - 1
```

只有 `profit >= min_profit_pct` 才真正下单。默认门槛 **0.65%**，已经包含三腿手续费 + 让价。

---

## 旧限制的取消情况

| 限制 | 状态 |
|---|---|
| 移动止损 `trailing_stop_pct` | 已取消（0） |
| 固定止损 `stop_loss_pct` | 已取消（0） |
| 止盈 `take_profit_pct` | 已取消（0） |
| 单币冷却 `cooldown_per_coin_seconds` | 已取消（0） |
| 全局冷却 `cooldown_seconds` | 已取消（0） |
| 日内亏损熔断 `max_loss_per_day` | 已取消（0） |
| 每小时下单上限 `max_trades_per_hour` | 已取消（0） |
| 最大持仓 `max_position_usdt` | 已取消（0） |
| 跟单模式 `follow_mode` | 已取消（False） |

想重新打开某一项，把对应值改成非 0 即可——不过当前代码不读这几个字段，需要自己加分支。

---

## 参数速查

| 参数 | 默认 | 说明 |
|---|---|---|
| `hub` | `USDT` | 三角的起点/终点计价币 |
| `start_quote_amount` | 100 | 每轮投入 hub 数量 |
| `min_profit_pct` | 0.0065 | 净收益率门槛（0.0065 = 0.65%） |
| `slippage_buffer_pct` | 0.0004 | 限价让价，防 IOC 部分成交 |
| `scan_interval` | 0.3 | 扫描间隔秒 |
| `max_candidates` | 12 | 每轮用盘口复核的三角数 |
| `io_workers` | 16 | 并发拉盘口线程数 |
| `default_taker_fee` | 0.002 | 兜底 taker 费率 |

---

## 实测数据（2026-12-10 实盘扫描）

```
载入 2114 个现货对，144 个三角（hub=USDT）
  -0.0169%  USDT→NEO→BTC→USDT
  -0.2284%  USDT→QTUM→BTC→USDT
  -0.3460%  USDT→CFX→ETH→USDT
  ...
```

**最好的机会也是负的。** 这不是 bug，是费率决定的：

- Gate VIP0 现货 taker = **0.2%**，三条腿 → **0.6%** 硬成本
- 所以三角必须错价 **超过 0.6%** 才有一分钱利润
- 实际盘口错价通常在 0.01%–0.05% 量级，差了一个数量级

机器人能做的、也只能做的是：**把成本算全，只在真的为正时扣扳机**，永远不会"看起来赚、实际亏"。

要让它在真实市场里盈利，只有这几条路：

1. **降费率**：VIP 等级、GT 抵扣、做市返佣 —— 费率降到 0.05% 以下，才可能出现正机会
2. **降延迟**：把进程部署到交易所机房同区域，RTT 从 200ms 压到 1ms 级
3. **提频率**：`scan_interval` 降到 0.05，或换 WebSocket 订阅盘口（现在是 REST 轮询，单轮约 850ms）
4. **换赛道**：跨所套利（Gate vs Binance）比同所三角的空间大得多

---

## 注意

- 三角套利资金占用极短，但**不保证每笔都赚**：盘口在你下单的 200ms 里会动，`slippage_buffer_pct` 就是给这个留的余量。
- 每条腿都是 taker，永远拿不到 maker 返佣，别指望挂单省手续费。
- 小币种盘口很薄，`min_quote_amount` / `min_base_amount` 会把单笔压得很小，`start_quote_amount` 设太大会被最小下单量卡住。
- 只支持现货，合约不走这套逻辑。
- 建议先用 `--dry-run` 跑满 24 小时，看日志里出现多少次 `>= 门槛` 的机会，再决定要不要上实盘。

## 常见问题

**Q：为什么不成交？**
A：`净利 < 门槛`。这是设计如此——负期望的交易一律不打。

**Q：`--dry-run` 需要 API Key 吗？**
A：不需要。没填 Key 就按 `start_quote_amount` 模拟。

**Q：能同时跑多个三角吗？**
A：`max_parallel_trades` 目前固定串行 1 个。要并行就自己开多个进程，用不同的 `hub` 或不同的 API Key。

**Q：报 `TOO_MANY_REQUESTS`？**
A：降 `max_candidates` 或加大 `scan_interval`。
