@echo off
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:"%~dp0KeepAwake.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "%~dp0KeepAwake.cs"
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Built "%~dp0KeepAwake.exe"
