@echo off
setlocal EnableExtensions
title DNF110 服务器关闭

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "TOOLS=%ROOT%\..\tools"
set "DOTNET_DIR=%TOOLS%\dotnet"
set "DOTNET=%DOTNET_DIR%\dotnet.exe"
set "MYSQL_HOME=%TOOLS%\mysql"
set "MYSQLADMIN=%MYSQL_HOME%\bin\mysqladmin.exe"
set "SERVER_DIR=%ROOT%\Server"
set "HOST_DLL=%SERVER_DIR%\artifacts\bin\Serve100.Host\release\Serve100.Host.dll"
set "GW_DIR=%ROOT%\Work\Gateway110"
set "PATH=%DOTNET_DIR%;%PATH%"

echo ==========================================
echo   DNF110 服务器关闭
echo ==========================================
echo.


echo [1/4] 关闭网页 GM 管理台...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$dotnet = [IO.Path]::GetFullPath('%DOTNET%'); $procs = Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.ExecutablePath -and ([IO.Path]::GetFullPath($_.ExecutablePath) -ieq $dotnet) -and $_.CommandLine -like '*Serve100.Host.dll*' -and $_.CommandLine -like '*--gm-web*' }; if($procs){ $procs | ForEach-Object { Write-Host ('  结束GM管理台 PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } } else { Write-Host '  网页 GM 管理台未在运行。' }"

echo [2/4] 关闭网关...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$dotnet = [IO.Path]::GetFullPath('%DOTNET%'); $procs = Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.ExecutablePath -and ([IO.Path]::GetFullPath($_.ExecutablePath) -ieq $dotnet) -and $_.CommandLine -like '*HF100.CloudGateway.dll*' }; if($procs){ $procs | ForEach-Object { Write-Host ('  结束网关 PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } } else { Write-Host '  网关未在运行。' }"

echo [3/4] 关闭服务端 Host...
if exist "%HOST_DLL%" (
    "%DOTNET%" "%HOST_DLL%" --request-stop --root "%SERVER_DIR%" >nul 2>&1
    call :wait_port_gone 28001 30
    if errorlevel 1 (
        powershell -NoProfile -ExecutionPolicy Bypass -Command "$dotnet = [IO.Path]::GetFullPath('%DOTNET%'); $procs = Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.ExecutablePath -and ([IO.Path]::GetFullPath($_.ExecutablePath) -ieq $dotnet) -and $_.CommandLine -like '*Serve100.Host.dll*' }; if($procs){ $procs | ForEach-Object { Write-Host ('  强制结束服务端 PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } }"
    ) else (
        echo       服务端已正常退出。
    )
) else (
    echo       服务端产物不存在。
)

echo [4/4] 关闭 MySQL...
netstat -ano | findstr /c:":3306 " | findstr /c:"LISTENING" >nul
if not errorlevel 1 (
    if exist "%MYSQLADMIN%" "%MYSQLADMIN%" -uroot -h127.0.0.1 -P3306 --protocol=TCP shutdown >nul 2>&1
    call :wait_port_gone 3306 30
    if errorlevel 1 (
        powershell -NoProfile -ExecutionPolicy Bypass -Command "$mysqld = [IO.Path]::GetFullPath('%MYSQL_HOME%\bin\mysqld.exe'); $procs = Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'mysqld.exe' -and $_.ExecutablePath -and ([IO.Path]::GetFullPath($_.ExecutablePath) -ieq $mysqld) }; if($procs){ $procs | ForEach-Object { Write-Host ('  强制结束 MySQL PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } }"
    ) else (
        echo       MySQL 已正常退出。
    )
) else (
    echo       MySQL 未在运行。
)

echo.
echo 已关闭本项目服务端、网关和 MySQL。
echo 按任意键关闭本窗口。
pause >nul
exit /b 0

:wait_port_gone
set "WP_PORT=%~1"
set /a "WP_TRIES=%~2"
:wait_port_gone_loop
netstat -ano | findstr /c:":%WP_PORT% " | findstr /c:"LISTENING" >nul
if errorlevel 1 exit /b 0
if %WP_TRIES% leq 0 exit /b 1
set /a WP_TRIES-=1
ping -n 2 127.0.0.1 >nul
goto wait_port_gone_loop
