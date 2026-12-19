# btc-xarb · OKX ↔ Gate 跨所价差套利

同时盯 **OKX** 与 **Gate（芝麻）** 的永续合约价格，计算扣费后的净价差（bps），达到门槛时按方向建立两边对冲仓位，价差回归或超时/止损时平仓。

- 需要两边交易所的 API Key（交易权限，建议 IP 白名单）
- **仓库里 `config.json` 的凭证字段为空，`Live` 已默认改为 `false`（DryRun）**
- 密钥文件 `keys.txt`（5 行）不在仓库中，参考 `keys.example.txt`
- 单文件 C# WinForms，.NET Framework 4.x

## 文件

| 文件 | 说明 |
|---|---|
| `CrossArb.cs` | 主程序源码 |
| `CloseAll.cs` | 一键平仓小工具源码 |
| `config.json` | 已脱敏的参数文件 |
| `keys.example.txt` | 密钥文件格式说明 |
| `build.ps1` | 编译出 `CrossArb.exe` / `CloseAll.exe` |

## 快速开始

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 复制 keys.example.txt 为 keys.txt，按顺序写入 5 行有效内容：
#   OKX Key / OKX Secret / OKX Passphrase / Gate Key / Gate Secret
# 或者直接把凭证填进 config.json 的 OkxKey...GateSecret 字段
.\CrossArb.exe
```

## config.json 主要参数

| 参数 | 含义 |
|---|---|
| `OkxKey` / `OkxSecret` / `OkxPass` | OKX 凭证（仓库中为空） |
| `GateKey` / `GateSecret` | Gate 凭证（仓库中为空） |
| `NotionalUsdt` / `Leverage` | 名义金额 / 杠杆 |
| `FeeOkx` / `FeeGate` / `SlippageBps` | 手续费（bps）/ 滑点 |
| `FundingBpsPer8h` | 资金费率假设（bps/8h） |
| `EnterNetBps` / `TargetNetBps` / `ExitResidualBps` | 开仓 / 目标 / 平仓残差门槛 |
| `MinVolUsdt` / `MaxGrossBps` / `MaxSpreadBps` | 流动性、总价差、盘口过滤 |
| `TimeoutSec` / `StopLossPct` | 超时 / 止损 |
| `Auto` / `Live` | 自动执行 / 真实下单 |
| `ScanMs` / `CooldownSec` | 扫描间隔 / 冷却 |

> 跨所套利存在两腿不同步、单腿成交、资金费率与手续费变化等风险。仅供学习研究，请先 DryRun。
