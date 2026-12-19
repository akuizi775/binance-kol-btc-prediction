# 使用 Windows 自带的 .NET Framework 4.x 编译器生成 CrossArb.exe / CloseAll.exe（无需 Visual Studio）
$ErrorActionPreference = 'Stop'
$fw  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { throw '未找到 .NET Framework 4.x csc.exe（Windows 10/11 默认自带）' }
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll') |
        ForEach-Object { "/r:$fw\$_" }

& $csc /nologo /target:winexe /optimize+ /out:CrossArb.exe @refs CrossArb.cs
if ($LASTEXITCODE -ne 0) { exit 1 }
& $csc /nologo /target:winexe /optimize+ /out:CloseAll.exe @refs CloseAll.cs
if ($LASTEXITCODE -ne 0) { exit 1 }
Write-Host '已生成 CrossArb.exe / CloseAll.exe'
