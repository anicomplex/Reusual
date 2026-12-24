# 在真 Windows 上验证：命令行退出码、修复是否真的生效、撤销是否真的恢复。
# 会改动系统设置（打印服务、测试打印机），只应在一次性的云主机或虚拟机上运行。
param([string]$Out = 'shots', [switch]$Force)
if (-not $env:CI -and -not $Force) { throw '这个脚本会改动本机的打印服务。确认要在这台电脑上运行时请加 -Force。' }
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null

Write-Host '命令行'
Check ((Invoke-App '--help').Code -eq 0) '--help 退出码 0'
Check ((Invoke-App '--chek').Code -eq 64) '拼错参数时退出码 64'
$r = Invoke-App '--check', '--json'
[IO.File]::WriteAllText((Join-Path $Out 'check.json'), $r.Text)
$j = $r.Text | ConvertFrom-Json
Check ($r.Code -eq $j.exitCode -and $r.Code -in 0, 1) "--check --json（退出码 $($r.Code)，健康度 $($j.healthScore)）"

Write-Host '打印服务：修复被禁用的服务，再撤销'
Stop-Service Spooler -Force; Set-Service Spooler -StartupType Disabled
$r = Invoke-App '--fix=spooler', '--no-restore-point'
Write-Host $r.Text
$s = Get-Service Spooler
Check ($s.Status -eq 'Running' -and $s.StartType -eq 'Automatic') "修复后 $($s.Status) / $($s.StartType)"
$r = Invoke-App '--undo'
Check ($r.Code -eq 0 -and (Get-Service Spooler).StartType -eq 'Disabled') "撤销后启动类型恢复为 $((Get-Service Spooler).StartType)"
Set-Service Spooler -StartupType Automatic; Start-Service Spooler

Write-Host '打印机：脱机、积压任务'
$name = 'OCR 测试打印机'
$port = Join-Path $env:TEMP 'ocr-test.prn'
Add-PrinterDriver -Name 'Generic / Text Only'
Add-PrinterPort -Name $port
Add-Printer -Name $name -DriverName 'Generic / Text Only' -PortName $port
$wmi = { Get-CimInstance Win32_Printer | Where-Object Name -eq $name }
Invoke-CimMethod -InputObject (& $wmi) -MethodName Pause | Out-Null
'hello' | Out-Printer -Name $name; Start-Sleep 3
Check (@(Get-PrintJob -PrinterName $name).Count -gt 0) '已制造一个积压任务'
$r = Invoke-App '--fix=queue', "--printer=`"$name`"", '--no-restore-point'
Start-Sleep 2
Check (@(Get-PrintJob -PrinterName $name).Count -eq 0) '--fix=queue 清空了队列'
Invoke-CimMethod -InputObject (& $wmi) -MethodName Resume | Out-Null

Set-CimInstance -InputObject (& $wmi) -Property @{ WorkOffline = $true }
Check ((& $wmi).WorkOffline) '已把打印机设为脱机'
$r = Invoke-App '--fix=printer', "--printer=`"$name`"", '--json', '--no-restore-point'
$j = $r.Text | ConvertFrom-Json
$j.changes | ForEach-Object { Write-Host "  修改：$($_.title)  $($_.diff)" }
Check (-not (& $wmi).WorkOffline) '--fix=printer 恢复了联机'
for ($i = 0; $i -lt 10; $i++) { $u = Invoke-App '--undo'; if ($u.Code -ne 0 -or $u.Text -match '没有可撤销') { break } }
Check ($u.Text -match '没有可撤销') '逐项撤销直到没有可撤销的修改'
Check ((& $wmi).WorkOffline) '撤销后恢复为脱机'

Write-Host '（参考）WMI 与 PnP 模块看到的设备数量'
Get-CimInstance Win32_PnPEntity | Group-Object Present | ForEach-Object { Write-Host "  Win32_PnPEntity Present=$($_.Name): $($_.Count)" }
Get-PnpDevice | Group-Object Present | ForEach-Object { Write-Host "  Get-PnpDevice   Present=$($_.Name): $($_.Count)" }
Finish
