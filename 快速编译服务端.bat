@echo off
setlocal EnableExtensions
title DNF110 快速编译服务端（不含测试工程）

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "DOTNET_DIR=%ROOT%\..\tools\dotnet"
set "PATH=%DOTNET_DIR%;%PATH%"
set "NuGetAudit=false"

echo ==========================================
echo   DNF110 快速编译服务端（不含测试工程）
echo ==========================================
echo.

if not exist "%DOTNET_DIR%\dotnet.exe" (
    echo [错误] 未找到本机 .NET 10 SDK：%DOTNET_DIR%\dotnet.exe
    pause
    exit /b 1
)
if not exist "%ROOT%\Tool\Build-LocalCandidate.ps1" (
    echo [错误] 未找到编译脚本：%ROOT%\Tool\Build-LocalCandidate.ps1
    pause
    exit /b 1
)

netstat -ano | findstr /c:":28001 " | findstr /c:"LISTENING" >nul
if not errorlevel 1 (
    echo [提示] 检测到服务端正在运行，请先执行 一键关闭服务器.bat 后再编译。
    pause
    exit /b 1
)

echo [1/1] 正在快速编译并部署服务端（仅 Host/Protocol/Game/Infrastructure，不编译 Serve100.Tests），请稍候...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Tool\Build-LocalCandidate.ps1" -Root "%ROOT%" -Fast
set "build_exit=%errorlevel%"
echo.
if not "%build_exit%"=="0" (
    echo [失败] 服务端编译失败，旧产物已保留。请查看上面的错误信息。
    pause
    exit /b %build_exit%
)
echo [完成] 快速编译并部署成功（未编译测试工程）：
echo   Server\artifacts\bin\Serve100.Host\release\Serve100.Host.dll
echo 可运行 一键启动服务器.bat 启动服务。
echo 注意：此模式未编译 Serve100.Tests；运行 TEST.bat / CHECK.bat 或正式发布前请先用 编译服务端.bat 全量编译。
pause
exit /b 0
