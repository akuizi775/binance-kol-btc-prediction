# btc-basis-live · 现货-永续基差 / 资金费率套利

监听 **币安（Binance）** 现货价与永续价，计算基差与资金费率；当资金费率 ≥ `OpenFundingPct` 且基差不大于 `MaxBasisBps` 时，按「现货 + 永续」做基差套利；资金费率回落到 `CloseFundingPct` 以下时平仓。

- 需要交易所 API Key（仅交易权限，建议绑定 IP 白名单）
- **仓库里 `config.json` 的 Key/Secret 已清空，`Live` 已默认改为 `false`（DryRun 只打日志）**
- 单文件 C# WinForms，.NET Framework 4.x

## 文件

| 文件 | 说明 |
|---|---|
| `BasisLive.cs` | 全部源码 |
| `config.json` | 已脱敏的参数文件 |
| `build.ps1` | 编译出 `BasisLive.exe` |

## 快速开始

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 先在 config.json 里填 Key/Secret，先用 Live=false 观察日志
.\BasisLive.exe
```

## config.json

| 参数 | 含义 |
|---|---|
| `Exchange` | `binance` / `gate` |
| `Key` / `Secret` | API 凭证（仓库中为空） |
| `Pair` | 标的，如 `BTCUSDT` |
| `Leverage` | 永续杠杆 |
| `NotionalUsdt` | 单腿名义金额（USDT） |
| `OpenFundingPct` | 资金费率 ≥ 该值开仓（%） |
| `CloseFundingPct` | 资金费率 < 该值平仓（%） |
| `MaxBasisBps` | 基差超过该值不进场（bps） |
| `Auto` / `Live` | 自动执行 / 真实下单；两者都为 true 才会发单 |
| `PollMs` | 轮询间隔（毫秒） |

> 基差套利仍有执行风险：两腿不同步、资金费率反转、强平与手续费都可能造成亏损。仅供学习研究。
