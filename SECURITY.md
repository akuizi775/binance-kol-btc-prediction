# 安全说明

## 仓库里有什么 / 没有什么

- 本仓库只包含源码、说明文档与界面截图。
- **不包含**：交易所 API Key / Secret、钱包助记词 / 私钥、账户状态、真实成交记录、浏览器登录态（cookie / profile）以及编译产物（exe / dll / zip）。

## 实盘默认关闭

- `btc-live`、`btc-scan`、`btc-xarb`、`btc-basis-live` 的示例 `config.json` 中 `Live=false`，`Key` / `Secret` 为空。
- `gate_tri_arb_cs` 的示例 `config.json` 中 `DryRun=true`。
- `gate_tri_arb` 请先运行 `python main.py --dry-run`。
- `FuturesRadar` 的实盘需要手动填写 API Key 并勾选「实盘自动下单」，默认只模拟。

## 使用 API Key 的建议

1. 只开启「交易」权限，关闭「提现」以及不需要的「划转」权限。
2. 绑定固定的 IP 白名单。
3. 使用独立的子账户和少量资金。
4. 定期在交易所轮换 Key；不要再次把 `key.txt`、`keys.txt`、`venues.json`、`settings.json` 等文件提交或打包分享。
5. 上述文件已写入 `.gitignore`，但提交前仍建议执行 `tools/check-secrets.ps1` 自检。

## 报告问题

如果你发现本仓库误含敏感信息，请直接联系 QQ `1515236183`、微信 `akuizi775` 或 Telegram `@akuizi775`，不要在公开 Issue 中粘贴完整密钥。
