@echo off
setlocal EnableExtensions
cd /d "%~dp0"

rem Usage:
rem   pack-release.cmd                  -> all four win-x64 zips, version 1.0.2
rem   pack-release.cmd 1.2.0            -> explicit version
rem   pack-release.cmd 1.2.0 win-arm64  -> explicit version and runtime
rem
rem Env:
rem   FFMPEG_DIR  folder holding ffmpeg.exe (and ideally ffprobe.exe). When set, the
rem               "with-ffmpeg" zips are produced with the binary pre-bundled, so the
rem               player works without a system-wide FFmpeg install.
rem   PACK_NAME   stem base used by CI (default TaskmgrVideo-<ver>-<rid>).
rem
rem Four packages:
rem   TaskmgrVideo-<ver>-<rid>.zip                       framework-dependent, ~1 MB, needs .NET 8 Desktop Runtime
rem   TaskmgrVideo-<ver>-<rid>-with-ffmpeg.zip            same + bundled ffmpeg
rem   TaskmgrVideo-<ver>-<rid>-standalone.zip            self-contained, ~66 MB, no runtime needed
rem   TaskmgrVideo-<ver>-<rid>-standalone-with-ffmpeg.zip same + bundled ffmpeg

rem Keep in sync with <Version> in src\TaskmgrVideo.App\TaskmgrVideo.App.csproj.
set "VER=%~1"
if "%VER%"=="" set "VER=2.0.0"

set "ARCH=%~2"
if "%ARCH%"=="" set "ARCH=win-x64"

set "FFMPEG_OK="
if defined FFMPEG_DIR if exist "%FFMPEG_DIR%\ffmpeg.exe" set "FFMPEG_OK=1"
if defined FFMPEG_DIR if not defined FFMPEG_OK echo WARNING: FFMPEG_DIR is set but has no ffmpeg.exe - skipping the bundled variants.

call :pack "%ARCH%" "%VER%" ""
if errorlevel 1 exit /b 1

call :pack "%ARCH%" "%VER%" "-standalone"
if errorlevel 1 exit /b 1

if not defined FFMPEG_OK goto :skip_ffmpeg

call :pack "%ARCH%" "%VER%" "-with-ffmpeg"
if errorlevel 1 exit /b 1

call :pack "%ARCH%" "%VER%" "-standalone-with-ffmpeg"
if errorlevel 1 exit /b 1
goto :done

:skip_ffmpeg
echo.
echo Skipped the bundled-FFmpeg zips (set FFMPEG_DIR to build them).

:done
echo.
echo Packed into dist\:
dir /b dist\*.zip
exit /b 0

:pack
setlocal EnableExtensions
set "RID=%~1"
set "VERSION=%~2"
set "SUFFIX=%~3"

set "SELF_CONTAINED=true"
set "COMPRESS=-p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true"
if "%SUFFIX%"=="" (
  set "SELF_CONTAINED=false"
  rem Bundle compression is only supported for self-contained publishes (NETSDK1176).
  set "COMPRESS="
)
if "%SUFFIX%"=="-with-ffmpeg" (
  set "SELF_CONTAINED=false"
  set "COMPRESS="
)

set "WITH_FFMPEG="
echo %SUFFIX% | findstr /i "with-ffmpeg" >nul && set "WITH_FFMPEG=1"

set "STEM=TaskmgrVideo-%VERSION%-%RID%%SUFFIX%"
if defined PACK_NAME set "STEM=%PACK_NAME%%SUFFIX%"

set "STAGE=dist\%STEM%"
if exist "%STAGE%" rd /s /q "%STAGE%" 2>nul

echo Publishing %STEM% (self-contained=%SELF_CONTAINED%, bundled ffmpeg=%WITH_FFMPEG%)...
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

rem ffmpeg\ next to the exe is on the default lookup path, so no code switch is needed.
rem Both the static and the shared build layout work: FFMPEG_DIR must be flat, holding
rem ffmpeg.exe plus the DLLs it needs (the DLLs are resolved from the exe's own folder).
if defined WITH_FFMPEG (
  if not exist "%STAGE%\ffmpeg" mkdir "%STAGE%\ffmpeg"
  copy /y "%FFMPEG_DIR%\ffmpeg.exe" "%STAGE%\ffmpeg\" >nul
  if errorlevel 1 (
    echo ERROR: ffmpeg.exe not copied from %FFMPEG_DIR%
    endlocal & exit /b 1
  )
  if exist "%FFMPEG_DIR%\ffprobe.exe" copy /y "%FFMPEG_DIR%\ffprobe.exe" "%STAGE%\ffmpeg\" >nul
  copy /y "%FFMPEG_DIR%\*.dll" "%STAGE%\ffmpeg\" >nul 2>&1
)

set "ZIP=%STAGE%.zip"
if exist "%ZIP%" del /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 endlocal & exit /b 1

for %%A in ("%ZIP%") do echo   %ZIP%  (%%~zA bytes)
endlocal & exit /b 0