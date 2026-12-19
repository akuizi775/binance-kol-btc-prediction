# btc-cross · 跨所价差扫描（币安 / OKX / Gate）

扫描三家交易所**现货**同一币种的价差，按各所 taker 手续费与滑点折算成净收益，列出排名靠前的机会。

- **只读公开行情**，不需要 API Key，不会下单
- 单文件 C# WinForms，.NET Framework 4.x（Windows 10/11 自带运行时）
- 按钮：`开始扫描` / `停止`

## 文件

| 文件 | 说明 |
|---|---|
| `CrossScan.cs` | 全部源码 |
| `config.json` | 参数 |
| `build.ps1` | 用系统自带 `csc.exe` 编译出 `CrossScan.exe` |

## 快速开始

```powershell
# 1) 编译（生成 CrossScan.exe）
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 2) 双击 CrossScan.exe
```

## config.json

| 参数 | 含义 |
|---|---|
| `FeeBinance` / `FeeOkx` / `FeeGate` | 各所 taker 手续费，单位 bps（5 = 0.05%） |
| `SlippageBps` | 滑点假设，bps |
| `MinVolUsdt` | 最小成交额过滤 |
| `MaxSpreadBps` | 最大买卖价差过滤 |
| `MinNetBps` | 净收益门槛（低于它不显示） |
| `ScanMs` | 扫描间隔（毫秒） |
| `ShowTop` | 输出前 N 条 |

> 仅用于学习行情结构与跨所价差，不构成投资建议。真实成交还要考虑充提、资金划转、延迟与限额。
