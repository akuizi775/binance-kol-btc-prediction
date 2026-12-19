# 发布 FuturesRadar（win-x64 自包含，目标机无需安装 .NET）
# 用法：powershell -ExecutionPolicy Bypass -File .\publish.ps1
#       powershell -ExecutionPolicy Bypass -File .\publish.ps1 -Dest dist\FuturesRadar-app
param(
    [string]$Dest = "dist\FuturesRadar-app"
)
$ErrorActionPreference = "Stop"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "未找到 dotnet，请先安装 .NET 8 SDK：https://dotnet.microsoft.com/download"
}

dotnet publish FuturesRadar.csproj -c Release -r win-x64 --self-contained true -o $Dest
if ($LASTEXITCODE -ne 0) { Write-Output "编译失败"; exit 1 }
Write-Output "已生成: $Dest\FuturesRadar.exe"
