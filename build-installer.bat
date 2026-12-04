@echo off
rem Собирает программу (если ещё не собрана) и делает установщик в папке installer\
if not exist "publish\WavelogDesk.exe" (
  echo publish\WavelogDesk.exe not found, building the program first...
  call build.bat
  if errorlevel 1 exit /b 1
)

set "ISCC="
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"

if "%ISCC%"=="" (
  echo Inno Setup 6 not found. Install it:  winget install JRSoftware.InnoSetup
  pause
  exit /b 1
)

"%ISCC%" installer.iss
if errorlevel 1 (
  echo INSTALLER BUILD FAILED
  pause
  exit /b 1
)
echo.
echo DONE: installer\WavelogDesk-Setup-1.1.4.exe
pause
