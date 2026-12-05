@echo off
setlocal EnableExtensions EnableDelayedExpansion
cd /d "%~dp0"

rem Usage:
rem   pack-release.cmd                 -> self-contained win-x64 zip, version from App.csproj
rem   pack-release.cmd 1.0.0           -> explicit version
rem   pack-release.cmd 1.0.0 win-arm64 -> explicit version and runtime
rem Env: PACK_NAME overrides the zip stem (used by CI).

set "VER=%~1"
if "%VER%"=="" for /f "tokens=2 delims=<>" %%v in ('findstr /i "<Version>" "src\TaskmgrVideo.App\TaskmgrVideo.App.csproj"') do set "VER=%%v"
if "%VER%"=="" set "VER=1.0.0"

set "ARCH=%~2"
if "%ARCH%"=="" set "ARCH=win-x64"

set "STAGE=dist\TaskmgrVideo-%VER%-%ARCH%"
if defined PACK_NAME set "STAGE=dist\%PACK_NAME%"

if exist "%STAGE%" rd /s /q "%STAGE%" 2>nul

rem Self-contained single file: end users do not need to install any runtime.
dotnet publish "src\TaskmgrVideo.App\TaskmgrVideo.App.csproj" ^
  -c Release ^
  -r %ARCH% ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:DebugType=None ^
  -p:Version=%VER% ^
  -o "%STAGE%"
if errorlevel 1 exit /b 1

if not exist "%STAGE%\TaskmgrVideo.exe" (
  echo ERROR: TaskmgrVideo.exe missing in %STAGE%
  exit /b 1
)

set "ZIP=%STAGE%.zip"
if exist "%ZIP%" del /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 exit /b 1

echo.
echo Packed: %ZIP%
for %%A in ("%ZIP%") do echo Size: %%~zA bytes
exit /b 0