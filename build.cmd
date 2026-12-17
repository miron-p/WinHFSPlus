@echo off
cd /d "%~dp0"
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "FLAGS=/nologo /codepage:65001 /r:System.Management.dll /unsafe /optimize+ /platform:x64"
"%CSC%" %FLAGS% /out:MapleFS.exe *.cs vendor\*.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /target:winexe /main:Manager /win32icon:Manager\Maple.ico /out:MapleFS-Manager.exe *.cs vendor\*.cs Manager\*.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /define:WRITE_LAB /main:Lab /out:MapleFS-Lab.exe *.cs vendor\*.cs Lab\*.cs
if errorlevel 1 exit /b 1
MapleFS.exe test
if errorlevel 1 exit /b 1
MapleFS-Lab.exe test

if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /define:WRITE_LAB /main:GenerateFixtures /out:GenerateFixtures.exe *.cs vendor\*.cs Lab\*.cs tools\GenerateFixtures.cs
if errorlevel 1 exit /b 1
.\GenerateFixtures.exe
