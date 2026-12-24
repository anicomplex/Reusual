# 供其他脚本点引用（. common.ps1）
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$script:Root = (Resolve-Path "$PSScriptRoot/../..").Path
$script:Exe = Join-Path $Root 'src/bin/Release/net48/Reusual.exe'
$script:Failures = 0

function Check([bool]$ok, [string]$name) {
    if ($ok) { Write-Host "  ok   $name" } else { Write-Host "  FAIL $name" -ForegroundColor Red; $script:Failures++ }
}

# 运行命令行模式，返回 @{ Code; Text }。标准输出重定向到文件，因此输出是 UTF-8。
function Invoke-App([string[]]$Arguments, [int]$TimeoutSec = 180) {
    $f = [IO.Path]::GetTempFileName()
    $p = Start-Process $script:Exe -ArgumentList $Arguments -PassThru -NoNewWindow -RedirectStandardOutput $f
    $null = $p.Handle   # 不先取句柄，进程退出后读不到 ExitCode
    if (-not $p.WaitForExit($TimeoutSec * 1000)) { $p.Kill(); throw "超时：$Arguments" }
    @{ Code = $p.ExitCode; Text = [IO.File]::ReadAllText($f, [Text.Encoding]::UTF8) }
}

function Save-Desktop([string]$Path) {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size)
    $bmp.Save($Path); $g.Dispose(); $bmp.Dispose()
}

function Finish {
    if ($script:Failures) { Write-Host "$($script:Failures) 项失败" -ForegroundColor Red; exit 1 }
    Write-Host '全部通过'; exit 0
}
