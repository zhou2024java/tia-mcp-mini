@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
echo ============================================
echo  tia-mcp-mini 一键构建
echo  自动找 .NET，没有就下载便携版，不装系统
echo ============================================
echo.

set "DOTNET="
where dotnet >nul 2>nul && set "DOTNET=dotnet"
if defined DOTNET goto build

if exist ".tools\dotnet\dotnet.exe" (
  set "DOTNET=%~dp0.tools\dotnet\dotnet.exe"
  goto build
)

echo [1/3] 本机没找到 .NET，下载便携版 SDK（约 200MB，只下这一次）...
if not exist ".tools" mkdir ".tools"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop';" ^
  "Invoke-WebRequest 'https://dotnetcli.azureedge.net/dotnet/Sdk/8.0.404/dotnet-sdk-8.0.404-win-x64.zip' -OutFile '.tools\dotnet-sdk.zip';" ^
  "Expand-Archive '.tools\dotnet-sdk.zip' -DestinationPath '.tools\dotnet' -Force;" ^
  "Remove-Item '.tools\dotnet-sdk.zip'"
if errorlevel 1 (
  echo 下载失败。检查网络后重新双击本脚本即可。
  pause
  exit /b 1
)
set "DOTNET=%~dp0.tools\dotnet\dotnet.exe"

:build
echo [2/3] 编译 Release 版 exe...
"%DOTNET%" build -c Release --nologo -v q
if errorlevel 1 (
  echo.
  echo 编译失败。把上面的红色报错截图发给 Muse。
  pause
  exit /b 1
)

if not exist "dist" mkdir "dist"
copy /y "bin\Release\net48\tia-mcp-mini.exe" "dist\tia-mcp-mini.exe" >nul

echo [3/3] 跑自检...
"dist\tia-mcp-mini.exe" --selftest
if errorlevel 1 (
  echo.
  echo 自检没全过，把上面的输出截图发给 Muse。
  pause
  exit /b 1
)

echo.
echo ============================================
echo  成功！exe 在这里：
echo  %~dp0dist\tia-mcp-mini.exe
echo.
echo  下一步：双击 install.cmd 自动生成配置，
echo  或者看 INSTALL.md 三步上手。
echo ============================================
pause
