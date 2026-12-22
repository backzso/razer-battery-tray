@echo off
setlocal
cd /d "%~dp0"

rem Builds RazerBatteryTray.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
rem Nothing to install.

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found. .NET Framework 4.x is required ^(built into Windows 10/11^).
  pause
  exit /b 1
)

rem Embed app.ico as the exe icon and as a resource for window icons, if present
set "ICONARGS="
if exist "app.ico" (
  set "ICONARGS=/win32icon:app.ico /resource:app.ico,RazerBatteryTray.app.ico"
) else (
  echo Note: app.ico not found, the exe will use the default icon.
)

"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu ^
  /out:RazerBatteryTray.exe %ICONARGS% ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  RazerBatteryTray.cs

if errorlevel 1 (
  echo.
  echo Build failed. ^(If RazerBatteryTray.exe is running, exit it from the tray first.^)
  pause
  exit /b 1
)

echo.
echo Done: RazerBatteryTray.exe created. Double-click it to run.
pause
