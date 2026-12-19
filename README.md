# 加密合约交易工具集 · 学习交流版

> 一组最近写的加密合约 / 永续 / 套利小工具。全部本地运行、源码公开，方便学习行情采集、技术指标、策略回测、模拟交易与风控实现。
>
> **交流 / 反馈**：QQ `1515236183` · 微信 `akuizi775` · 飞机（Telegram）`@akuizi775` · GitHub [@akuizi775](https://github.com/akuizi775)

![FuturesRadar 界面](projects/FuturesRadar/docs/gui.png)

## ⚠️ 风险提示

- 本项目仅供编程学习与量化研究交流，**不构成投资建议**，也不承诺任何收益。
- 合约 / 杠杆交易风险极高，可能损失全部本金。请先使用模拟盘 / DryRun / 测试网。
- 仓库中的实盘类工具默认已关闭真实下单（`Live=false`、`DryRun=true`），且**不包含任何 API Key**。开启实盘前请自行验证代码、限制仓位并做好风控。
- 行情接口、交易所规则和手续费可能随时变化，代码里的假设可能失效。

## 项目一览

### 模拟盘 / 回测 / 只读（推荐先看）

| 项目 | 运行环境 | 说明 |
|---|---|---|
| [btc-surge-radar](projects/btc-surge-radar/) | Node.js 22+ | 币安 BTCUSDT 永续急涨急跌语音雷达 + 自动模拟合约、盈亏统计与图表 |
| [FuturesRadar](projects/FuturesRadar/) | .NET 8 WinForms（Windows） | 币安 USDT 永续机会雷达：多策略 + KlineWatch 形态 / ICT / AI 综合、回测、模拟与可选实盘 |
| [KlineWatch](projects/KlineWatch/) | .NET 8 WinForms | 26 种 K 线形态识别 + 模拟交易 |
| [KlineWatchPredict](projects/KlineWatchPredict/) | .NET 8 WinForms | 独立的形态 / AI / ICT 预测与回测 |
| [IctTrader](projects/IctTrader/) | .NET 8 WinForms | ICT（扫单 → MSS → OTE）回测 + 实时模拟盘 |
| [ict-crypto-sim](projects/ict-crypto-sim/) | Python 3.10+ | ICT 模型的 Python 实现，命令行回测并输出 HTML 报告 |
| [btc-watcher](projects/btc-watcher/) | .NET Framework 4.x | 多交易所价格「领先榜」，滞后互相关分析（只读） |

### 跨所扫描 / 套利 / 实盘（需要 API Key）

| 项目 | 运行环境 | 说明 |
|---|---|---|
| [btc-cross](projects/btc-cross/) | .NET Framework 4.x | 币安 / OKX / Gate 现货跨所价差扫描（只读，无需 Key） |
| [btc-basis-live](projects/btc-basis-live/) | .NET Framework 4.x | 现货-永续基差 + 资金费率套利 |
| [btc-live](projects/btc-live/) | .NET Framework 4.x | Gate / Binance / OKX 多交易所动量机器人 |
| [btc-scan](projects/btc-scan/) | .NET Framework 4.x | OKX 永续全市场扫描 + 自动多空 |
| [btc-xarb](projects/btc-xarb/) | .NET Framework 4.x | OKX ↔ Gate 跨所价差套利 |
| [gate_tri_arb](projects/gate_tri_arb/) | Python 3.10+ | Gate 现货三角套利机器人（扫描 + 逐腿 IOC 下单 + DryRun） |
| [gate_tri_arb_cs](projects/gate_tri_arb_cs/) | .NET Framework 4.x | Gate 三角套利的 C# 单文件 WinForms 版 |

> 「实盘」类项目需要你自己的交易所 API Key：**只开交易权限，不要开提现权限**，并建议绑定 IP 白名单。仓库中的示例配置已清空凭证，并把 `Live` 置为 `false`。

## 快速开始

> 仓库只包含源码、文档和截图，不包含编译好的 exe。下面按运行环境给出编译 / 启动方式，各项目 README 里有更详细的参数说明。

### Node.js 项目

```bash
cd projects/btc-surge-radar
node server.js --open      # 打开 http://127.0.0.1:8787
```

需要 Node.js 22 或更高版本（用到内置 `WebSocket` / `fetch`，无第三方依赖）。

### .NET 8 WinForms 项目（FuturesRadar / KlineWatch / KlineWatchPredict / IctTrader）

安装 .NET 8 SDK 后，在项目目录执行：

```powershell
dotnet build -c Release
# 发布成自包含目录（目标机器无需装 .NET）：
dotnet publish KlineWatch.csproj -c Release -r win-x64 --self-contained true -o dist/KlineWatch-app
```

`FuturesRadar` 额外提供了 `publish.ps1`。`IctTrader` 的 `data/` 里有真实 BTCUSDT 15m 样本，可离线演示。

### .NET Framework 4.x 单文件工具（btc-cross / btc-basis-live / btc-live / btc-scan / btc-xarb / btc-watcher / gate_tri_arb_cs）

Windows 10/11 自带 .NET Framework 4.x 编译器，无需 Visual Studio：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`gate_tri_arb_cs` 也提供了 `build.ps1`。

### Python 项目

```bash
cd projects/ict-crypto-sim
pip install -r requirements.txt
python run.py demo                 # 合成行情回测 → out/report.html

cd ../gate_tri_arb
pip install -r requirements.txt    # 可选：requests
python selftest.py                 # 离线自检
python main.py --check             # 查看当前三角机会
python main.py --dry-run           # 全自动模拟（不下单）
```

## 数据与密钥

- 仓库**不包含**任何交易所 API Key / Secret、钱包助记词 / 私钥、账户状态、真实成交记录、浏览器登录态或构建产物。
- 实盘类项目在仓库里的示例 `config.json` 已把 `Key`、`Secret`、`Passphrase` 清空，并设置 `Live=false`；`gate_tri_arb_cs` 的示例 `DryRun=true`。
- 配置密钥时建议只开交易权限、绑定 IP 白名单、使用独立子账户和少量资金。`key.txt`、`keys.txt`、`venues.json`、`settings.json` 等已写入 `.gitignore`。
- 提交前可以先跑一次自检：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\check-secrets.ps1
```

- 如果你曾把这些目录打包发给别人或上传过网盘，建议先去交易所把相关 API Key 轮换一遍，再公开本仓库。

## 目录结构

```text
crypto-trading-toolkit/
├── README.md               # 本文件
├── SECURITY.md             # 安全说明与密钥建议
├── LICENSE                 # MIT
├── .gitignore
├── tools/
│   ├── check-secrets.ps1   # 发布前一键检查密钥 / 本机路径
│   └── set-contact.ps1     # 把联系方式写进 README（替换 {{...}} 占位符）
└── projects/
    ├── btc-surge-radar/
    ├── FuturesRadar/
    ├── KlineWatch/
    ├── KlineWatchPredict/
    ├── IctTrader/
    ├── ict-crypto-sim/
    ├── gate_tri_arb/
    ├── gate_tri_arb_cs/
    ├── btc-cross/
    ├── btc-basis-live/
    ├── btc-live/
    ├── btc-scan/
    ├── btc-xarb/
    └── btc-watcher/
```

## 已验证

发布前做过以下检查（Windows，2026-12）：

- `btc-surge-radar`：`node test/run.js`，20 项测试全部通过。
- `ict-crypto-sim`：`python tests/test_smoke.py`，4 项测试全部通过。
- `gate_tri_arb`：`python selftest.py` 离线自检全部通过。
- 4 个 .NET 8 项目（FuturesRadar / KlineWatch / KlineWatchPredict / IctTrader）编译通过，0 错误 0 警告。
- 6 个 .NET Framework 单文件工具用各自的 `build.ps1` 编译通过。
- 密钥扫描：未发现原始 API Key、本机路径或构建产物。

> 实盘类工具未做真实资金测试；任何策略的历史回测都不代表未来表现。

## 联系与交流

- QQ：`1515236183`
- 微信：`akuizi775`
- 飞机（Telegram）：`@akuizi775`
- GitHub：[@akuizi775](https://github.com/akuizi775)

欢迎交流行情接口、策略回测、风控和工程实现，也欢迎提 Issue / PR。加好友请备注「交易工具」。

## 许可

MIT License，详见 [LICENSE](LICENSE)。转载或引用请保留出处与联系方式。
