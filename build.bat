@echo off
where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET SDK not found. Install it:  winget install Microsoft.DotNet.SDK.8
  pause
  exit /b 1
)
dotnet publish WavelogDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
if errorlevel 1 (
  echo BUILD FAILED
  pause
  exit /b 1
)
echo.
echo DONE: publish\WavelogDesk.exe
pause
