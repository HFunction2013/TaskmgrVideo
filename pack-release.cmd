@echo off
setlocal EnableExtensions
cd /d "%~dp0"

rem Usage:
rem   pack-release.cmd                  -> both win-x64 zips, version 1.0.1
rem   pack-release.cmd 1.2.0            -> explicit version
rem   pack-release.cmd 1.2.0 win-arm64  -> explicit version and runtime
rem
rem Produces two packages on purpose:
rem   TaskmgrVideo-<ver>-<rid>.zip             framework-dependent single file (~2.5 MB,
rem                                            needs the .NET 8 Desktop Runtime)
rem   TaskmgrVideo-<ver>-<rid>-standalone.zip  self-contained single file (~66 MB, no runtime)

rem Keep in sync with <Version> in src\TaskmgrVideo.App\TaskmgrVideo.App.csproj.
set "VER=%~1"
if "%VER%"=="" set "VER=1.0.1"

set "ARCH=%~2"
if "%ARCH%"=="" set "ARCH=win-x64"

call :pack "%ARCH%" "" "%VER%"
if errorlevel 1 exit /b 1

call :pack "%ARCH%" "-standalone" "%VER%"
if errorlevel 1 exit /b 1

echo.
echo Packed both variants into dist\
exit /b 0

:pack
setlocal EnableExtensions
set "RID=%~1"
set "SUFFIX=%~2"
set "VERSION=%~3"

set "STEM=TaskmgrVideo-%VERSION%-%RID%%SUFFIX%"
if defined PACK_NAME if "%SUFFIX%"=="" set "STEM=%PACK_NAME%"
if defined PACK_NAME if not "%SUFFIX%"=="" set "STEM=%PACK_NAME%%SUFFIX%"

set "STAGE=dist\%STEM%"
if exist "%STAGE%" rd /s /q "%STAGE%" 2>nul

set "SELF_CONTAINED=true"
set "COMPRESS=-p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true"
if "%SUFFIX%"=="" (
  set "SELF_CONTAINED=false"
  rem Bundle compression is only supported for self-contained publishes (NETSDK1176).
  set "COMPRESS="
)

echo Publishing %STEM% (self-contained=%SELF_CONTAINED%)...
dotnet publish "src\TaskmgrVideo.App\TaskmgrVideo.App.csproj" ^
  -c Release ^
  -r %RID% ^
  --self-contained %SELF_CONTAINED% ^
  -p:PublishSingleFile=true ^
  %COMPRESS% ^
  -p:DebugType=None ^
  -p:Version=%VERSION% ^
  -o "%STAGE%"
if errorlevel 1 endlocal & exit /b 1

if not exist "%STAGE%\TaskmgrVideo.exe" (
  echo ERROR: TaskmgrVideo.exe missing in %STAGE%
  endlocal & exit /b 1
)

set "ZIP=%STAGE%.zip"
if exist "%ZIP%" del /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 endlocal & exit /b 1

for %%A in ("%ZIP%") do echo   %ZIP%  (%%~zA bytes)
endlocal & exit /b 0