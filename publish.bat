@echo off
setlocal
rem 本番ビルド用（単一exeを発行する）
cd /d "%~dp0"

dotnet publish QTBarExtension.csproj -c Release -r win-x64
if errorlevel 1 goto :failed

set "OUT=%~dp0bin\Release\net10.0-windows\win-x64\publish"
echo.
echo ビルドが完了しました。
echo "%OUT%\QTBarExtension.exe"
explorer "%OUT%"
pause
exit /b 0

:failed
echo.
echo ビルドに失敗しました。上のエラーを確認してください。
echo QTBarExtensionが起動中の場合は、終了してからやり直してください。
pause
exit /b 1
