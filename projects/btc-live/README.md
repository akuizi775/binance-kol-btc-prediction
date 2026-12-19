# btc-live · 多交易所动量机器人（Gate / Binance / OKX）

按逐笔成交计算短周期偏离：滚动窗口内价格变动超过 `TriggerBps` 且持续 `PersistSec` 秒时，按方向开多/开空；到达 `ExitBps` 止盈、`TimeStopSec` 超时或 `StopLossPct` 止损时平仓，并带日内交易次数/亏损上限与冷却。

- 支持多交易所、多交易所并行（`venues.json`，见 `venues.example.json`）
- 需要各交易所 API Key（**只开交易权限，不要开提现**，建议 IP 白名单）
- **仓库里 `config.json` 的 Key/Secret 已清空，`Live` 已默认改为 `false`（DryRun）**
- 单文件 C# WinForms，.NET Framework 4.x

## 文件

| 文件 | 说明 |
|---|---|
| `BTCLive.cs` | 全部源码 |
| `config.json` | 已脱敏的单交易所配置 |
| `venues.example.json` | 多交易所配置模板（复制为 `venues.json` 并填写） |
| `set-key.ps1` | 交互式把 Key/Secret 写入 `config.json` |
| `live-ui.png` | 界面截图 |
| `build.ps1` | 编译出 `BTCLive.exe` |

## 快速开始

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 方式一：powershell -ExecutionPolicy Bypass -File .\set-key.ps1
# 方式二：复制 venues.example.json 为 venues.json，填 Key/Secret 后把 Enabled 改为 true
.\BTCLive.exe
```

## config.json 主要参数

| 参数 | 含义 |
|---|---|
| `Exchange` | `gate` / `binance` / `okx` |
| `Key` / `Secret` / `Passphrase` | API 凭证（仓库中为空） |
| `Symbols` | 以逗号分隔的交易对，格式随交易所不同 |
| `Side` | `both` / `long` / `short` |
| `Leverage` | 杠杆 |
| `TriggerBps` | 触发偏离（bps） |
| `PersistSec` | 偏离需要持续的秒数 |
| `ExitBps` | 止盈（bps） |
| `TimeStopSec` | 最长持仓秒数 |
| `StopLossPct` | 止损百分比 |
| `NotionalUsdt` | 单笔名义金额 |
| `MaxTradesPerDay` / `DailyMaxLossUsdt` | 日内交易次数 / 最大亏损上限 |
| `CooldownSec` | 冷却秒数 |
| `Live` | `false` = DryRun 只打日志；`true` = 真实下单 |
| `AutoTrigger` | 是否自动按信号开仓 |
| `EntryMode` | `maker` / `market` |
| `FeeBps` / `SlippageBps` | 回测统计用的手续费/滑点假设 |

> 仓库中的示例配置**不会**真实下单。确认策略、风控和资金规模后再自行开启。合约风险极高，仅供学习研究。
