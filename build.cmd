@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo 未找到 .NET SDK。请从 https://dotnet.microsoft.com/download 安装 .NET SDK 6 或更高版本。
  pause
  exit /b 1
)
echo 正在编译 归常 Reusual ...
dotnet build "src\Reusual.csproj" -c Release -nologo
if errorlevel 1 (
  echo 编译失败。
  pause
  exit /b 1
)
echo.
echo 编译完成：%~dp0src\bin\Release\net48\Reusual.exe
pause
