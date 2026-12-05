@echo off
setlocal EnableExtensions
cd /d "%~dp0"

rem Usage:
rem   build.cmd            -> Debug build (x64 host, AnyCPU)
rem   build.cmd Release    -> Release build

set "CONFIG=Debug"
if /I "%~1"=="Release" set "CONFIG=Release"
if /I "%~1"=="Debug" set "CONFIG=Debug"

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: the .NET 8 SDK is required ^(https://dot.net^).
  exit /b 1
)

echo Building TaskmgrVideo (%CONFIG%)...
dotnet build "%~dp0src\TaskmgrVideo.sln" -c %CONFIG%
if errorlevel 1 exit /b 1

echo.
echo Build OK.
echo   src\TaskmgrVideo.App\bin\%CONFIG%\net8.0-windows\TaskmgrVideo.exe
exit /b 0