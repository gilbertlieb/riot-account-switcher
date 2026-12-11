@echo off
rem Builds RiotAccountSwitcher.exe with the C# compiler that ships with Windows (.NET Framework 4).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll

rem Pass 1: build, then let the app draw its own icon file.
"%CSC%" /nologo /target:winexe /optimize /codepage:65001 /out:RiotAccountSwitcher.exe %REFS% RiotSwitcher.cs || exit /b 1
start "" /wait "%~dp0RiotAccountSwitcher.exe" --make-icon "%~dp0RiotAccountSwitcher.ico"
if not exist "%~dp0RiotAccountSwitcher.ico" exit /b 1

rem Pass 2: rebuild with the icon embedded.
"%CSC%" /nologo /target:winexe /optimize /codepage:65001 /win32icon:RiotAccountSwitcher.ico /out:RiotAccountSwitcher.exe %REFS% RiotSwitcher.cs || exit /b 1
echo Built RiotAccountSwitcher.exe
