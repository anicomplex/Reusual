# 打开每个页面截图，并检查界面异常与数据绑定错误
param([string]$Out = 'shots')
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null
$dir = (Resolve-Path $Out).Path
$runs = @(
    @{ Name = '演示数据 浅色'; Args = @("--shots=`"$dir`"", '--demo', '--shots-theme=light') },
    @{ Name = '演示数据 深色'; Args = @("--shots=`"$dir`"", '--demo', '--shots-theme=dark') },
    @{ Name = '真实数据 浅色'; Args = @("--shots=`"$dir`"", '--shots-theme=light') })
foreach ($r in $runs) { $r.P = Start-Process $Exe -ArgumentList $r.Args -PassThru; $null = $r.P.Handle }
foreach ($r in $runs) {
    $done = $r.P.WaitForExit(240000)
    if (-not $done) { $r.P.Kill() }
    Check ($done -and $r.P.ExitCode -eq 0) "$($r.Name)（退出码 $(if ($done) { $r.P.ExitCode } else { '超时' })）"
}
Get-ChildItem $dir -Filter '*errors.txt' | ForEach-Object { $t = Get-Content $_ -Raw; if ("$t".Trim([char]0xFEFF).Trim()) { Write-Host "--- $($_.Name)`n$t" } }
Check ((Get-ChildItem $dir -Filter '*.png').Count -ge 40) "截图数量 $((Get-ChildItem $dir -Filter '*.png').Count)"
Write-Host '--- 真实数据日志中的警告与错误'
Get-Content (Join-Path $dir 'real-light-log.txt') -Encoding utf8 | Select-String '\[(警告|错误)\]' | ForEach-Object { Write-Host "  $_" }
Finish
