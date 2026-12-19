# 把 API Key / Secret 写进 config.json
# 用法：右键「使用 PowerShell 运行」，或在终端里执行：
#   powershell -ExecutionPolicy Bypass -File .\set-key.ps1

$cfg = Join-Path $PSScriptRoot 'config.json'
if (-not (Test-Path $cfg)) {
    Write-Host "找不到 config.json，确认本脚本和它放在同一目录" -ForegroundColor Red
    Read-Host "按回车退出"
    exit 1
}

$j = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json

Write-Host "当前 Key: $($j.Key)" -ForegroundColor DarkGray
$key = Read-Host "粘贴你的 API Key"
$sec = Read-Host "粘贴你的 API Secret"

if ([string]::IsNullOrWhiteSpace($key) -or [string]::IsNullOrWhiteSpace($sec)) {
    Write-Host "Key 或 Secret 为空，已取消" -ForegroundColor Red
    Read-Host "按回车退出"
    exit 1
}

$j.Key = $key.Trim()
$j.Secret = $sec.Trim()
$j | ConvertTo-Json -Depth 6 | Set-Content $cfg -Encoding UTF8

Write-Host ""
Write-Host "已写入 config.json" -ForegroundColor Green
Write-Host "现在关掉 BTCLive.exe 重新打开，点『检查 API』验证" -ForegroundColor Yellow
Read-Host "按回车退出"
