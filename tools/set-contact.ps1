# 把联系方式写进 README.md / SECURITY.md，替换其中的 {{EMAIL}}、{{GITHUB}} 等占位符。
# 用法示例：
#   powershell -ExecutionPolicy Bypass -File tools\set-contact.ps1 -Email "me@example.com" -Github "your-id" -Wechat "wxid_xxx"
# 只想填一部分也可以；没填的占位符会保留，下次再运行即可。
param(
    [string]$Email = "",
    [string]$Github = "",
    [string]$Wechat = "",
    [string]$QQ = "",
    [string]$Telegram = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$map = @{
    '{{EMAIL}}'    = $Email
    '{{GITHUB}}'   = $Github
    '{{WECHAT}}'   = $Wechat
    '{{QQ}}'       = $QQ
    '{{TELEGRAM}}' = $Telegram
}
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$targets = @('README.md', 'SECURITY.md')
$left = @()
foreach ($name in $targets) {
    $path = Join-Path $root $name
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    foreach ($k in $map.Keys) {
        if ($map[$k] -and $map[$k].Trim().Length -gt 0) {
            $text = $text.Replace($k, $map[$k].Trim())
        }
    }
    [System.IO.File]::WriteAllText($path, $text, $utf8NoBom)
    $matches = [regex]::Matches($text, '\{\{[A-Z]+\}\}') | ForEach-Object { $_.Value }
    $left += $matches
    Write-Host "已处理: $name"
}
$left = @($left | Sort-Object -Unique)
if ($left.Count -gt 0) {
    Write-Host ("仍为空（可再次运行填写）: {0}" -f ($left -join ', '))
} else {
    Write-Host '联系方式已全部填写。'
}
