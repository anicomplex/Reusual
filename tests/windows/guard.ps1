# 后台守护：以 --tray 冷启动（主窗口从未打开），停掉打印服务，等右下角弹出提醒，再用全局快捷键 Ctrl+Alt+R 修复
param([string]$Out = 'shots', [switch]$Force)
if (-not $env:CI -and -not $Force) { throw '这个脚本会停止本机的打印服务。确认要在这台电脑上运行时请加 -Force。' }
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null
$out = (Resolve-Path $Out).Path
$data = Join-Path $env:APPDATA 'OneClickRepair'
New-Item -ItemType Directory -Force $data | Out-Null
Add-Content (Join-Path $data 'settings.ini') "`r`nGuard=1`r`nRestorePoint=0" -Encoding utf8

Set-Service Spooler -StartupType Automatic; Start-Service Spooler
$p = Start-Process $Exe -ArgumentList '--tray' -PassThru; $null = $p.Handle
Start-Sleep 30
Check (-not $p.HasExited) '--tray 启动后留在后台'
Stop-Service Spooler -Force
Add-Type -Namespace Native -Name Keys -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern System.IntPtr FindWindow(string cls, string title);
'@
$title = '归常 · 提醒'
$found = $false
for ($i = 0; $i -lt 60 -and -not $found; $i++) { Start-Sleep 2; $found = [Native.Keys]::FindWindow([NullString]::Value, $title) -ne [IntPtr]::Zero }
Start-Sleep 1; Save-Desktop (Join-Path $out 'desktop-alert.png')
Check $found "停止打印服务后弹出提醒（约 $($i * 2) 秒）"
if ($found) {
    foreach ($k in 0x11, 0x12, 0x52) { [Native.Keys]::keybd_event($k, 0, 0, [UIntPtr]::Zero) }
    foreach ($k in 0x52, 0x12, 0x11) { [Native.Keys]::keybd_event($k, 0, 2, [UIntPtr]::Zero) }
    for ($i = 0; $i -lt 20 -and (Get-Service Spooler).Status -ne 'Running'; $i++) { Start-Sleep 2 }
    Check ((Get-Service Spooler).Status -eq 'Running') 'Ctrl+Alt+R 修复了打印服务'
}
Start-Sleep 2; Save-Desktop (Join-Path $out 'desktop-after.png')
# 正常退出时程序才会保存日志；这里直接结束进程，所以从历史记录里看它做了什么
$history = Join-Path $data 'history.jsonl'
if ($script:Failures -and (Test-Path $history)) { Write-Host '--- 程序的历史记录（最后 10 条）'; Get-Content $history -Encoding utf8 -Tail 10 }
if (-not $p.HasExited) { $p.Kill() }
Start-Service Spooler
Finish
