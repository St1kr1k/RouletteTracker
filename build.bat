@echo off
chcp 65001 >nul
cd /d "%~dp0"
where dotnet >nul 2>nul || (
  echo Нужен .NET 8 SDK: winget install Microsoft.DotNet.SDK.8
  pause & exit /b 1
)
dotnet test tests\RouletteTracker.Tests || (pause & exit /b 1)
dotnet publish src\RouletteTracker.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish || (pause & exit /b 1)
echo.
echo Готово: publish\RouletteTracker.exe
pause
