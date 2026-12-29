@echo off
setlocal

echo ========================================================
echo  TH3D EZFinder Release Builder (.NET 8 Single-File EXE)
echo ========================================================

cd /d "%~dp0"

dotnet test -c Release
if errorlevel 1 (
    echo ERROR: Unit tests failed.
    exit /b 1
)

dotnet publish src\EZFinder\EZFinder.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -o publish

if errorlevel 1 (
    echo ERROR: Publish failed.
    exit /b 1
)

echo.
echo Build complete: publish\EZFinder.exe
dir publish\EZFinder.exe
endlocal
