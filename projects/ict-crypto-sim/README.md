# ICT 交易系统 · 模拟炒币

用 **ICT（Inner Circle Trader）** 的价格行为模型，在合成或真实加密行情上做
"扫单 → 结构转换 → OTE 回撤" 的完整模拟炒币：自动识别流动性池、公允价值缺口、
订单块，生成限价单，逐根 K 线撮合，输出带 K 线标注的 HTML 回测报告。

```
python run.py demo        # 生成 180 天合成行情 → 回测 → out/report.html
```

![报告预览](docs/preview.png)

---

## 1. 为什么是这套模型

ICT 的核心假设是：**价格先扫掉对手的止损（流动性），再反向派发**。一条完整的
交易链路是：

```
区间盘整(Accumulation) → 扫单(Manipulation) → 派发(Displacement)
      ↑ 流动性池堆积            ↑ 假突破收回              ↑ MSS + FVG/OB
                                              ↓
                              回撤到 OTE(62%~79%) 挂限价 → 止损在扫单极值外
```

本项目把这条链路拆成可检测的几何结构，全部在 `ictsim/ict.py` 里实现：

| 概念 | 实现 |
| --- | --- |
| 摆动点 Swing | 分形枢轴（左右各 N 根），确认即注册 |
| 市场结构 BOS / MSS | 收盘价穿越最近确认枢轴；方向与上一突破相同 = BOS，相反 = MSS |
| 公允价值缺口 FVG | 三根 K 线的失衡区间（`low[i] > high[i-2]` / 反之），跟踪部分与完全回补 |
| 订单块 Order Block | 突破前的最后一根反向 K 线，标记被缓解（mitigated）的时点 |
| 流动性池 Liquidity | 等高/等低、前日高低（PDH/PDL）、亚洲区间高低、每个摆动极值 |
| 扫单 Sweep | 影线越过流动性价位、收盘又回到内侧，记录深度（ATR 倍数） |
| 溢价/折价 | 近 N 根的处理区间（dealing range）与 equilibrium |
| OTE | 位移腿的 62%~79% 回撤带 |
| Killzone | 伦敦 / 纽约早盘 / 纽约午后（UTC 时段） |
| HTF 偏向 | 4 小时收盘价 vs EMA20，只做与大周期同向的 setup |

所有事件都带**确认 K 线索引**，策略只能看到"当时已知"的状态，不会偷看未来。

## 2. 策略规则

做多（做空完全镜像）：

1. **扫单**：某根 K 线的低点跌破一个流动性池、收盘收回池子上方。
2. **位移 + MSS**：此后 `arm_window` 根内出现看涨结构突破，实体 ≥ `1.0 × ATR`，
   且留下 FVG 或订单块。
3. **OTE 挂单**：以扫单低点 → 突破高点为腿，在 62% 回撤位挂限价买单（`entry_valid_bars` 内有效）。
4. **共振过滤**（默认开启）：OTE 带内必须存在未回补的 FVG 或新鲜订单块。
5. **大周期偏向**（默认开启）：4 小时收盘价在 EMA20 上方才做多、下方才做空。
6. **止损**：扫单极值外 `1.3 × ATR`，仓位按 `risk_pct` 反推。
7. **目标**：上方最近的未扫流动性池；不足 `min_rr` 则退化为固定 R 倍数。
8. **离场**：2R 平一半 + 保本，余仓打到目标/时间止损（64 根）。

一根 K 线同时触发止损和止盈时，**按止损优先**处理（保守撮合）；限价单按
`min(限价, 开盘价)` 成交，并计入滑点。

## 3. 命令行

```bash
# 合成行情（离线、可复现）
python run.py demo --bars 17280 --seed 1 --interval 15m --symbol BTCUSDT

# 本地 CSV（列名 time/open/high/low/close/volume 自动识别）
python run.py run --csv out/BTCUSDT_15m.csv

# 直接拉币安公开 K 线（无 Key；失败自动回退合成数据）
python run.py fetch --symbol ETHUSDT --interval 15m --bars 1000 --out out/eth.csv
python run.py run --symbol ETHUSDT --bars 2000

# 多随机种子稳健性扫描
python run.py scan --seeds 6

# 用自带的真实 BTC 样本（15 天 15m，来自币安公开接口）
python run.py run --csv data/BTCUSDT_15m_sample.csv

# 调参
python run.py demo --risk 0.005 --ote 0.62,0.79 --sessions london,ny_am --min-rr 1.5
```

输出：

```
out/report.html   # 单文件报告（权益曲线 + K 线标注 + 交易明细 + 月度收益）
out/trades.csv    # 逐笔成交（含 R 倍数、MAE/MFE、离场原因、共振标签）
out/equity.csv    # 逐根 K 线的权益与收盘价
```

## 4. 报告里能看到什么

- **八张指标卡**：总收益 / 年化 / 最大回撤 / 夏普 / 胜率 / 盈亏比 / 交易数 / 期望 R
- **权益曲线**：红色阴影为回撤，绿/红点标记每笔平仓
- **K 线图**：FVG 区间、订单块、流动性价位线、入场箭头、出场方块、止损/目标虚线
  - 滚轮缩放、拖拽平移、悬停显示 OHLCV 与当根 K 线的扫单/MSS 事件
  - "跳转到交易"下拉框可直接定位到任意一笔
- **信号漏斗**：扫单 → 结构突破 → FVG → OB → 挂单 → 成交，以及每一步的过滤原因计数
- **交易明细**：方向、入场/止损/目标/出场、R、盈亏、持仓时长、共振标签

## 5. 目录结构

```
ict-crypto-sim/
├── run.py                 # 入口
├── ictsim/
│   ├── config.py          # ICTConfig / StrategyConfig / CostConfig / RunConfig
│   ├── data.py            # 合成行情、CSV、币安公开接口
│   ├── indicators.py      # ATR / EMA / RSI
│   ├── ict.py             # 结构识别引擎（本项目核心）
│   ├── strategy.py        # 扫单→MSS→OTE 状态机
│   ├── backtest.py        # 逐根撮合、手续费、滑点、部分止盈
│   ├── metrics.py         # 绩效指标与月度收益
│   ├── report.py          # 单文件 HTML 报告（内嵌 canvas 图表）
│   └── cli.py             # 命令行
├── tools/tune.py          # 参数探索脚本
├── data/                  # 真实 BTC 样本 CSV（可选）
├── docs/preview.png       # 报告截图
└── out/                   # 运行产物
```

## 6. 关键参数（`ictsim/config.py`）

| 参数 | 默认 | 含义 |
| --- | --- | --- |
| `swing_strength` | 3 | 分形枢轴左右根数 |
| `displacement_atr` | 0.9 | 认定"位移"的实体 / ATR 下限 |
| `fvg_min_atr` | 0.06 | FVG 最小高度（ATR 倍数） |
| `sessions` | london, ny_am, ny_pm | Killzone 过滤（UTC） |
| `ote_low / ote_high` | 0.62 / 0.79 | OTE 回撤带 |
| `arm_window` | 16 | 扫单到 MSS 的最大间隔 |
| `entry_valid_bars` | 20 | 限价单存活 K 线数 |
| `stop_buffer_atr` | 1.3 | 止损放在扫单极值外多远 |
| `min_rr` | 2.0 | 最小盈亏比（目标选取下限） |
| `tp1_r / tp1_frac` | 2.0 / 0.5 | 第一目标 R 与平仓比例 |
| `time_stop_bars` | 64 | 时间止损 |
| `htf_bias / htf_timeframe` | 开 / 4h | 大周期方向过滤 |
| `risk_pct` | 0.01 | 每笔风险占权益 |
| `fee_bps / slippage_bps` | 4 / 1.5 | 手续费与滑点（单边，基点） |

## 7. 一次示例运行（seed=6，180 天）

```
期末权益 11,141.67 USDT   总收益 +11.42%    年化 +24.51%
最大回撤 -9.21%           夏普 1.66         盈亏比 1.37
交易数 53                 胜率 47.2%        期望 +0.21R
```

合成行情的随机种子会显著影响结果，默认 seed 只是其中一例。8 个种子的分布：
**5/8 为正，中位数 +6.1%，均值 +8.2%**，最差 −7.6%，最好 +29.5%。用
`python run.py scan --seeds 8` 可以自己复现这条分布——它比单次结果更能说明问题。

## 8. 行情数据

`demo` 使用内置生成器（`ictsim/data.py`），它不是随机游走，而是按 ICT 的
**Power of 3** 构造：

- 波动率聚集（AR(1) 对数波动）+ 日内时段波动曲线 + 三状态趋势/震荡切换；
- 每 30~80 根 K 线在活跃时段安排一次**流动性扫单**：影线越过前 24 根极值后收回；
- 62% 的扫单会跟出"位移 3 根 → 回撤 55%~85% → 扩张 16 根"的派发腿，
  其余 38% 是"扫单失败、顺着原方向走"，让策略无法靠固定套路白拿收益。

> 同一 seed + 同一天运行时结果完全一致（数据锚定在当日 00:00 UTC）。

真实行情：`run`/`fetch` 走币安公开 REST（`/api/v3/klines`），无需 API Key；
网络不可达时自动回退到合成数据并打印提示。也可以用 `--csv` 喂任意 OHLCV。

## 9. 指标口径

- **R 倍数** = 该笔净盈亏 / 建仓时的风险额（`权益 × risk_pct`）。
- 手续费按成交名义价值的 `fee_bps` 双边收取；滑点按不利方向 `slippage_bps`。
- 仓位受 `leverage_cap`（名义价值 / 权益）约束。
- 夏普 / 索提诺按 K 线频率年化（`sqrt(每年 K 线数)`），无风险利率取 0。
- 最大回撤基于逐根收盘的 mark-to-market 权益曲线。

## 10. 已知假设

- 单仓位、单向持仓，同一时间只允许一张挂单。
- 同一根 K 线内无法区分止损与止盈的先后，一律按止损先成交。
- 限价单在触及价位的当根按 `min(限价, 开盘)` 成交，不模拟排队深度。
- 合成行情只用于演示机制，**不构成对真实市场收益的预测**。

## 11. 依赖

Python ≥ 3.10，`numpy`、`pandas`（无需 matplotlib / talib / ccxt）。
图表全部由内嵌 canvas 手绘，报告是单文件，可直接发给别人打开。

```bash
python tests/test_smoke.py     # 4 个冒烟测试：数据/结构/撮合/报告
```

---

仅供研究与教学使用。加密资产价格波动剧烈，任何策略在真实市场都可能亏损。
