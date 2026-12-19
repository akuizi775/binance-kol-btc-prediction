# 一键自检：确认仓库没有明显的密钥、密钥文件、编译产物或本机路径。
# 用法：powershell -ExecutionPolicy Bypass -File tools\check-secrets.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$issues = New-Object System.Collections.Generic.List[string]

$textExt = @('.md','.txt','.cs','.js','.json','.py','.ps1','.cmd','.sh','.csproj','.config','.html','.css','.svg')
$files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue |
           Where-Object { $_.FullName -notmatch '\\\.git\\' })

foreach ($f in $files) {
    $rel = $f.FullName.Substring($root.Length + 1)

    if ($f.Name -match '^(key\.txt|keys\.txt|venues\.json|settings\.json|\.env|id_rsa|id_ed25519)$' -or
        $f.Extension -in @('.pem', '.key', '.pfx', '.p12')) {
        $issues.Add("密钥类文件: $rel"); continue
    }
    if ($f.Extension -in @('.exe', '.dll', '.pdb', '.zip', '.pyc')) {
        $issues.Add("编译/打包产物: $rel"); continue
    }
    if ($f.Name -match '^\.gitignore$' -or $textExt -contains $f.Extension) {
        if ($f.Length -gt 2000000) { continue }
        $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        $patterns = @(
            @{ name = '私钥';        re = '-----BEGIN [A-Z ]*PRIVATE KEY-----' },
            @{ name = '疑似密钥赋值'; re = '(?i)(api[_-]?key|api[_-]?secret|secret|passphrase)\s*[:=]\s*["'']?[A-Za-z0-9/+_-]{24,}' },
            @{ name = '长十六进制串'; re = '\b[0-9a-fA-F]{32,64}\b' },
            @{ name = '本机用户路径'; re = 'C:\\Users\\[^\\\s]+' },
            @{ name = '助记词';      re = '(?i)(mnemonic|seed[_-]?phrase)\s*[:=]\s*["'']?[a-z]{3,8}(\s+[a-z]{3,8}){5,}' }
        )
        foreach ($p in $patterns) {
            if ([regex]::IsMatch($text, $p.re)) { $issues.Add("$($p.name): $rel") }
        }
    }
}

Write-Host ("已扫描 {0} 个文件。" -f $files.Count)
if ($issues.Count -eq 0) {
    Write-Host '检查通过：未发现明显的密钥、密钥文件或编译产物。'
    exit 0
}
$issues | Sort-Object -Unique | ForEach-Object { Write-Host "  [!] $_" }
Write-Host ''
Write-Host '请先处理以上问题再提交 / 发布。'
exit 1
