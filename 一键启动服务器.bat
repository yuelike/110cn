@echo off
setlocal EnableExtensions
title DNF110 服务器启动

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "TOOLS=%ROOT%\..\tools"
set "DOTNET_DIR=%TOOLS%\dotnet"
set "DOTNET=%DOTNET_DIR%\dotnet.exe"
set "MYSQL_HOME=%TOOLS%\mysql"
set "MYSQLD=%MYSQL_HOME%\bin\mysqld.exe"
set "SERVER_DIR=%ROOT%\Server"
set "HOST_DLL=%SERVER_DIR%\artifacts\bin\Serve100.Host\release\Serve100.Host.dll"
set "GW_DIR=%ROOT%\Work\Gateway110"
set "GW_PUBLISH=%GW_DIR%\publish"
set "GW_DLL=%GW_PUBLISH%\HF100.CloudGateway.dll"
set "PATH=%DOTNET_DIR%;%PATH%"

echo ==========================================
echo   DNF110 服务器启动
echo ==========================================
echo.

if not exist "%DOTNET%" (
    echo [错误] 未找到 .NET 10 SDK：%DOTNET%
    pause
    exit /b 1
)
if not exist "%MYSQLD%" (
    echo [错误] 未找到 MySQL：%MYSQLD%
    pause
    exit /b 1
)
if not exist "%GW_DIR%\cloud.env.bat" (
    echo [错误] 未找到环境配置：%GW_DIR%\cloud.env.bat
    pause
    exit /b 1
)
if not exist "%GW_DIR%\tunnel.key" (
    echo [错误] 未找到网关隧道密钥：%GW_DIR%\tunnel.key
    pause
    exit /b 1
)
if not exist "%GW_DIR%\tls\gateway.pfx" (
    echo [错误] 未找到网关证书：%GW_DIR%\tls\gateway.pfx
    pause
    exit /b 1
)
if not exist "%HOST_DLL%" (
    echo [提示] 未找到服务端产物，开始构建，请稍候...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Tool\Build-LocalCandidate.ps1" -Root "%ROOT%"
    if errorlevel 1 (
        echo [错误] 服务端构建失败。
        pause
        exit /b 1
    )
)
if not exist "%GW_DLL%" (
    echo [提示] 未找到网关产物，开始构建，请稍候...
    dotnet publish "%ROOT%\CloudLauncher\Gateway\HF100.CloudGateway.csproj" -c Release -r win-x64 --self-contained false -o "%GW_PUBLISH%" -m:1 /nr:false -p:NuGetAudit=false
    if errorlevel 1 (
        echo [错误] 网关构建失败。
        pause
        exit /b 1
    )
)

if not exist "%SERVER_DIR%\runtime" mkdir "%SERVER_DIR%\runtime"

echo [1/4] 启动 MySQL (3306)...
netstat -ano | findstr /c:":3306 " | findstr /c:"LISTENING" >nul
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%MYSQLD%' -ArgumentList @('--defaults-file=%MYSQL_HOME%\my.ini','--console') -WindowStyle Hidden"
    call :wait_port 3306 30 "MySQL"
    if errorlevel 1 (
        echo [错误] MySQL 启动失败或超时，请检查 %MYSQL_HOME%\data\mysqld.err
        pause
        exit /b 1
    )
    echo       MySQL 已就绪。
) else (
    echo       MySQL 已在运行。
)

call "%GW_DIR%\cloud.env.bat"
for /f "usebackq delims=" %%k in ("%GW_DIR%\tunnel.key") do set "S9A1_CLOUD_TUNNEL_KEY=%%k"
for /f "usebackq tokens=2 delims==" %%p in ("%GW_DIR%\tls\gateway.env") do set "PFX_PASS=%%p"
set "S9A1_CLOUD_ENABLED=true"
set "S9A1_CLOUD_DIRECT_ENABLED=true"
set "HF100_GATEWAY_CERTIFICATE=%GW_DIR%\tls\gateway.pfx"
set "HF100_GATEWAY_CERTIFICATE_PASSWORD=%PFX_PASS%"
set "HF100_GATEWAY_URLS=https://127.0.0.1:7443"
set "HF100_GATEWAY_CLIENT110=true"
set "HF100_GATEWAY_CHANNEL_PORT=28001"
set "HF100_GATEWAY_GAME_ROOT=%SERVER_DIR%"
set "HF100_CLIENT_UPDATE_HTTP_PORT=7080"

echo [2/4] 启动服务端 Host (28001/28019)...
netstat -ano | findstr /c:":28001 " | findstr /c:"LISTENING" >nul
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%DOTNET%' -ArgumentList @('%HOST_DLL%','--root','%SERVER_DIR%','--bounded-console') -WorkingDirectory '%SERVER_DIR%' -WindowStyle Hidden"
    call :wait_port 28001 180 "服务端"
    if errorlevel 1 (
        echo [错误] 服务端启动失败或超时，请查看 %SERVER_DIR%\runtime\local-server.stdout.log
        pause
        exit /b 1
    )
    echo       服务端已就绪。
) else (
    echo       服务端已在运行。
)

echo [3/4] 启动网关 (7443)...
netstat -ano | findstr /c:":7443 " | findstr /c:"LISTENING" >nul
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%DOTNET%' -ArgumentList @('%GW_DLL%','--bounded-console') -WorkingDirectory '%GW_PUBLISH%' -WindowStyle Hidden"
    call :wait_port 7443 30 "网关"
    if errorlevel 1 (
        echo [错误] 网关启动失败或超时，请查看 %GW_PUBLISH%\runtime\local-server.stdout.log
        pause
        exit /b 1
    )
    echo       网关已就绪。
) else (
    echo       网关已在运行。
)

echo [4/4] 启动网页 GM 管理台 (17871)...
netstat -ano | findstr /c:":17871 " | findstr /c:"LISTENING" >nul
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%DOTNET%' -ArgumentList @('%HOST_DLL%','--gm-web','--root','%SERVER_DIR%','--assets','%SERVER_DIR%\artifacts\bin\Serve100.Host\release','--port','17871') -WorkingDirectory '%SERVER_DIR%' -WindowStyle Hidden -RedirectStandardOutput '%SERVER_DIR%\runtime\gm-web.stdout.log' -RedirectStandardError '%SERVER_DIR%\runtime\gm-web.stderr.log'"
    call :wait_port 17871 60 "GM管理台"
    if errorlevel 1 (
        echo [错误] 网页 GM 管理台启动失败或超时，请查看 %SERVER_DIR%\runtime\gm-web.stderr.log
        pause
        exit /b 1
    )
    echo       网页 GM 管理台已就绪。
) else (
    echo       网页 GM 管理台已在运行。
)

echo.
echo 启动完成。正在验证网关...
curl -sk --max-time 5 https://127.0.0.1:7443/health
echo.
curl -sk --max-time 5 https://127.0.0.1:7443/api/v1/info
echo.
echo 登录器地址：https://127.0.0.1:7443
echo 游戏频道：%S9A1_CLOUD_DIRECT_ADDRESS%:28001
echo 网页GM管理台：http://127.0.0.1:17871/gm110/
echo 网页GM管理台：http://127.0.0.1:17871/gm110/
echo 日志位置：
echo   服务端: %SERVER_DIR%\runtime\local-server.stdout.log
echo   网关:   %GW_PUBLISH%\runtime\local-server.stdout.log
echo.
echo 按任意键关闭本窗口（服务继续在后台运行）。
pause >nul
exit /b 0

:wait_port
set "WP_PORT=%~1"
set /a "WP_TRIES=%~2"
set "WP_NAME=%~3"
:wait_port_loop
netstat -ano | findstr /c:":%WP_PORT% " | findstr /c:"LISTENING" >nul
if not errorlevel 1 exit /b 0
if %WP_TRIES% leq 0 exit /b 1
set /a WP_TRIES-=1
if %WP_TRIES%==0 echo     等待 %WP_NAME% 端口 %WP_PORT% 超时...
ping -n 2 127.0.0.1 >nul
goto wait_port_loop
