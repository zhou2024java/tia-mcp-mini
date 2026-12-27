@echo off
setlocal
cd /d "%~dp0"
echo ============================================
echo  tia-mcp-mini one-click build
echo  Finds .NET, or downloads a portable SDK
echo ============================================
echo.

set "DOTNET="
where dotnet >nul 2>nul && set "DOTNET=dotnet"
if defined DOTNET goto build

if exist ".tools\dotnet\dotnet.exe" (
  set "DOTNET=%~dp0.tools\dotnet\dotnet.exe"
  goto build
)

echo [1/3] .NET not found. Downloading portable SDK (about 200MB, once)...
if not exist ".tools" mkdir ".tools"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop';" ^
  "Invoke-WebRequest 'https://dotnetcli.azureedge.net/dotnet/Sdk/8.0.404/dotnet-sdk-8.0.404-win-x64.zip' -OutFile '.tools\dotnet-sdk.zip';" ^
  "Expand-Archive '.tools\dotnet-sdk.zip' -DestinationPath '.tools\dotnet' -Force;" ^
  "Remove-Item '.tools\dotnet-sdk.zip'"
if errorlevel 1 (
  echo Download failed. Check network, then double-click this script again.
  pause
  exit /b 1
)
set "DOTNET=%~dp0.tools\dotnet\dotnet.exe"

:build
echo [2/3] Building Release exe...
"%DOTNET%" build -c Release --nologo -v q
if errorlevel 1 (
  echo.
  echo Build failed. Screenshot the red errors above and send to Muse.
  pause
  exit /b 1
)

if not exist "dist" mkdir "dist"
copy /y "bin\Release\net48\tia-mcp-mini.exe" "dist\tia-mcp-mini.exe" >nul

echo [3/3] Running self-test...
"dist\tia-mcp-mini.exe" --selftest
if errorlevel 1 (
  echo.
  echo Self-test did not fully pass. Screenshot the output above.
  pause
  exit /b 1
)

echo.
echo ============================================
echo  Success! exe is here:
echo  %~dp0dist\tia-mcp-mini.exe
echo.
echo  Next: double-click the exe, paste the
echo  printed config to your AI. See INSTALL.md.
echo ============================================
pause
