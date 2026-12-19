# btc-scan · OKX 永续全市场扫描 + 自动多空

扫描 **OKX SWAP** 永续合约全市场，用滚动中位数/离散度自动生成异动阈值，发现偏离后按方向开多/开空；支持固定币种与逐币阈值、移动止损、冷却等。

- 需要 OKX API Key（交易权限，建议 IP 白名单）
- **仓库里 `config.json` 的 Key/Secret/Passphrase 已清空，`Live` 已默认改为 `false`（DryRun）**
- 单文件 C# WinForms，.NET Framework 4.x

## 文件

| 文件 | 说明 |
|---|---|
| `ScanLive.cs` | 主程序源码（扫描 + 下单） |
| `Dump.cs` | 行情导出小工具源码 |
| `config.json` | 已脱敏的参数文件 |
| `build.ps1` | 编译出 `ScanLive.exe` |

## 快速开始

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 先在 config.json 填 Key/Secret/Passphrase，保持 Live=false 观察 DryRun 日志
.\ScanLive.exe
```

## config.json 主要参数

| 参数 | 含义 |
|---|---|
| `Key` / `Secret` / `Passphrase` | OKX API 凭证（仓库中为空） |
| `Leverage` / `NotionalUsdt` | 杠杆 / 单笔名义金额 |
| `MaxConcurrent` | 最大同时持仓数 |
| `MinVolUsdt` / `MaxSpreadBps` | 成交额、价差过滤 |
| `FixedSymbols` / `SymbolThresholds` | 固定币种 / 逐币阈值 |
| `ScanMs` / `FastMs` | 常规扫描 / 快速检查间隔 |
| `MarginBps` | 自动阈值的安全边际 |
| `ExitBps` / `TimeStopSec` / `StopLossPct` | 止盈 / 超时 / 止损 |
| `TrailingStartPct` / `TrailingGapPct` / `UseNativeTrailing` | 移动止损 |
| `CooldownSec` / `MinOpenGapSec` / `StopMoveGapSec` | 冷却与移动止损间隔 |
| `Auto` / `Live` | 自动执行 / 真实下单 |
| `FeeBps` / `SlippageBps` | 费用与滑点假设 |

> 合约风险极高，仅供学习研究。请先 DryRun、再小资金验证。
