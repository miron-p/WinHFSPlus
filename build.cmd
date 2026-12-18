@echo off
cd /d "%~dp0"
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "FLAGS=/nologo /codepage:65001 /r:System.Management.dll /unsafe /optimize+ /platform:x64"
"%CSC%" %FLAGS% /win32icon:Manager\WinHFSPlus.ico /out:WinHFSPlus-CLI.exe *.cs vendor\*.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /r:System.Web.Extensions.dll /target:winexe /define:WRITE_LAB /main:Manager /win32icon:Manager\WinHFSPlus.ico /out:WinHFSPlus.exe *.cs vendor\*.cs Manager\*.cs Lab\*.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /define:WRITE_LAB /main:Lab /win32icon:Manager\WinHFSPlus.ico /out:WinHFSPlus-Lab.exe *.cs vendor\*.cs Lab\*.cs
if errorlevel 1 exit /b 1
WinHFSPlus-CLI.exe test
if errorlevel 1 exit /b 1
WinHFSPlus-Lab.exe test

if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /define:WRITE_LAB /main:GenerateFixtures /out:GenerateFixtures.exe *.cs vendor\*.cs Lab\*.cs tools\GenerateFixtures.cs
if errorlevel 1 exit /b 1
.\GenerateFixtures.exe
