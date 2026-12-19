# btc-watcher · 多交易所「领先榜」

同时抓取 17 家交易所的 BTC 报价，每秒计算一次各所的 1 秒收益率，并用**滞后互相关**衡量每个交易所对「下一秒全市场涨跌」的领先性：

```
r_i(t) = (price_i(t) - price_i(t-1)) / price_i(t-1)
r_m(t) = 各所该秒收益率的中位数
领先分 = corr( r_i(t), r_m(t+1) )
```

- **只读公开行情**，不需要 API Key，不会下单
- 单文件 C# WinForms，.NET Framework 4.x
- 附 `leaderboard.md` 说明；`screenshot.png` / `paper-bot.png` 为界面截图

## 文件

| 文件 | 说明 |
|---|---|
| `BTCWatcher.cs` | 全部源码 |
| `leaderboard.md` | 领先榜算法说明 |
| `build.ps1` | 编译出 `BTCWatcher.exe` |

## 快速开始

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\BTCWatcher.exe
```

> 领先性随网络延迟、交易所 API 与市场状态变化，只用于观察市场微观结构，不构成投资建议。
