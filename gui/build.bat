@echo off
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not defined OUT set OUT=..\ZapretGUI.exe
"%CSC%" /nologo /target:winexe /optimize /out:%OUT% /win32manifest:app.manifest /win32icon:app.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Numerics.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ZapretGUI.cs
if errorlevel 1 (
  echo Build FAILED
  exit /b 1
)
echo Build OK: %OUT%
