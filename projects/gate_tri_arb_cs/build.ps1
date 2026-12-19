# 重新编译 GateTriArb.exe
# 用的是 Windows 自带的 .NET Framework 4.x 编译器，不需要装 VS / .NET SDK
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $MyInvocation.MyCommand.Path)

$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path "$fw\csc.exe")) {
    $fw = "C:\Windows\Microsoft.NET\Framework\v4.0.30319"
}
if (-not (Test-Path "$fw\csc.exe")) { throw "找不到 csc.exe，确认 .NET Framework 4.x 已安装" }

& "$fw\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /out:GateTriArb.exe `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    GateTriArb.cs

if ($LASTEXITCODE -ne 0) { throw "编译失败" }
Write-Host "编译完成：$(Join-Path (Get-Location) 'GateTriArb.exe')"
