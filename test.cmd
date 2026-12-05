@echo off
setlocal EnableExtensions
cd /d "%~dp0"

rem Usage:
rem   test.cmd             -> dotnet test (unit + FFmpeg integration when available)

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: the .NET 8 SDK is required ^(https://dot.net^).
  exit /b 1
)

dotnet test "%~dp0src\TaskmgrVideo.Tests\TaskmgrVideo.Tests.csproj" %*
exit /b %errorlevel%