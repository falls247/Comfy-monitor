@echo off
rem ComfyMonitor をビルドし、単一の exe を publish\ComfyMonitor.exe に出す。
rem ダブルクリックで実行できる。テストを飛ばすときは「build.bat notest」。
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "EXE=%~dp0publish\ComfyMonitor.exe"
set "SKIPTEST="
if /i "%~1"=="notest" set "SKIPTEST=1"

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [エラー] dotnet が見つからない。.NET 10 SDK を入れてから実行する。
    goto :fail
)

rem publish\ComfyMonitor.exe が実行中だと上書きできないので、先に確かめる
powershell -NoProfile -Command "$p = Get-Process ComfyMonitor -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $env:EXE }; if ($p) { exit 1 } else { exit 0 }"
if errorlevel 1 (
    echo [エラー] publish\ComfyMonitor.exe が実行中。トレイのメニューから「終了」してから、もう一度実行する。
    goto :fail
)

if not defined SKIPTEST (
    echo === テスト ===
    dotnet test tests\ComfyMonitor.Tests
    if errorlevel 1 (
        echo [エラー] テストが失敗した。exe は作っていない。
        goto :fail
    )
)

echo === ビルド（publish） ===
dotnet publish src\ComfyMonitor -c Release -p:PublishSingleFile=true -o publish
if errorlevel 1 (
    echo [エラー] ビルドに失敗した。
    goto :fail
)

echo.
echo 完了: %EXE%
endlocal
call :pause_if_clicked
exit /b 0

:fail
endlocal
call :pause_if_clicked
exit /b 1

rem エクスプローラーからダブルクリックしたときだけ、結果を読めるように止める
:pause_if_clicked
echo %cmdcmdline% | find /i "/c" >nul
if not errorlevel 1 pause
exit /b 0
