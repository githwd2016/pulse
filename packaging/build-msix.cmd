@echo off
setlocal enabledelayedexpansion
rem pulse T0.2：发布 Pulse.App，打包成 MSIX 并签名。
rem 用法: build-msix.cmd [证书.pfx 路径] [证书密码]
rem 默认使用 artifacts\certs\pulse-dev.pfx，密码 pulse-dev（由 make-cert.sh 生成）。

set "ROOT=%~dp0.."
set "OUT=%ROOT%\artifacts"
set "PUBLISH=%OUT%\publish"
set "LAYOUT=%OUT%\layout"
set "MSIX=%OUT%\pulse.msix"
set "PFX=%~1"
set "PFXPASS=%~2"
set "SRC_ARG="
if not "%NUGET_SOURCE%"=="" set "SRC_ARG=--source "%NUGET_SOURCE%""
set "DOTNET=dotnet"
where dotnet >nul 2>nul
if errorlevel 1 if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "DOTNET=%USERPROFILE%\.dotnet\dotnet.exe"
if "%PFX%"=="" set "PFX=%OUT%\certs\pulse-dev.pfx"
if "%PFXPASS%"=="" set "PFXPASS=pulse-dev"

echo [1/5] Restore packaging tools...
"%DOTNET%" restore "%ROOT%\packaging\PackagingTools.csproj" %SRC_ARG% -v quiet
if errorlevel 1 exit /b 1

set "NUGETDIR=%NUGET_PACKAGES%"
if "%NUGETDIR%"=="" set "NUGETDIR=%USERPROFILE%\.nuget\packages"
set "MAKEAPPX="
set "SIGNTOOL="
for /f "delims=" %%f in ('dir /s /b /a-d "%NUGETDIR%\microsoft.windows.sdk.buildtools\makeappx.exe" 2^>nul ^| findstr /i "x64"') do if not defined MAKEAPPX set "MAKEAPPX=%%f"
for /f "delims=" %%f in ('dir /s /b /a-d "%NUGETDIR%\microsoft.windows.sdk.buildtools\signtool.exe" 2^>nul ^| findstr /i "x64"') do if not defined SIGNTOOL set "SIGNTOOL=%%f"
if not defined MAKEAPPX for /f "delims=" %%f in ('dir /s /b /a-d "%NUGETDIR%\microsoft.windows.sdk.buildtools\makeappx.exe" 2^>nul') do if not defined MAKEAPPX set "MAKEAPPX=%%f"
if not defined SIGNTOOL for /f "delims=" %%f in ('dir /s /b /a-d "%NUGETDIR%\microsoft.windows.sdk.buildtools\signtool.exe" 2^>nul') do if not defined SIGNTOOL set "SIGNTOOL=%%f"
if not defined MAKEAPPX (
  echo MakeAppx.exe not found in %NUGETDIR%\microsoft.windows.sdk.buildtools
  exit /b 1
)
if not defined SIGNTOOL (
  echo SignTool.exe not found in %NUGETDIR%\microsoft.windows.sdk.buildtools
  exit /b 1
)
echo   MakeAppx: %MAKEAPPX%
echo   SignTool: %SIGNTOOL%

echo [2/5] Publish Pulse.App (win-x64, self-contained)...
if exist "%PUBLISH%" rmdir /s /q "%PUBLISH%"
"%DOTNET%" publish "%ROOT%\src\Pulse.App\Pulse.App.csproj" -c Release -r win-x64 --self-contained true %SRC_ARG% -o "%PUBLISH%"
if errorlevel 1 exit /b 1

echo [3/5] Prepare package layout...
if exist "%LAYOUT%" rmdir /s /q "%LAYOUT%"
xcopy /e /i /q /y "%PUBLISH%" "%LAYOUT%" >nul
if errorlevel 1 exit /b 1
copy /y "%ROOT%\packaging\Package.appxmanifest" "%LAYOUT%\AppxManifest.xml" >nul
xcopy /e /i /q /y "%ROOT%\packaging\Assets" "%LAYOUT%\Assets" >nul
if errorlevel 1 exit /b 1

echo [4/5] Pack MSIX...
if not exist "%OUT%" mkdir "%OUT%"
"%MAKEAPPX%" pack /d "%LAYOUT%" /p "%MSIX%" /o
if errorlevel 1 exit /b 1

if not exist "%PFX%" (
  echo Certificate not found: %PFX%
  echo Run packaging\make-cert.sh ^(WSL^) or follow docs\development\msix-packaging.md first.
  exit /b 1
)

echo [5/5] Sign MSIX...
"%SIGNTOOL%" sign /fd SHA256 /f "%PFX%" /p "%PFXPASS%" "%MSIX%"
if errorlevel 1 exit /b 1

echo.
echo Done: %MSIX%
echo Install: Add-AppxPackage "%MSIX%"
endlocal
