# 内网穿透与远程联机指南

本文记录本机 110CN 云直连模式给外网朋友游玩的方案、必须放通的端口与本机配置改动。端口来自当前工程的监听与配置，不是公网云服部署说明；正式 Linux 云部署见 [CloudServer110 部署指南](../CloudLauncher/Deployment110/README-110CN.md)。

> 注意：本机 `Server/config/local.json` 是 gitignore 的本机配置；登录器证书、`Work/Gateway110/cloud.env.bat`、`一键启动服务器.bat` 也属于本机运行材料。按本文改动后不要把这些本机文件或证书密钥提交到 Git。

## 1. 先理解连接方式

本机登录器 `DNF110CloudLauncher.exe` 不是把全部游戏流量交给网关中转，而是：

1. 登录器通过 HTTPS `https://<主机>:7443` 注册、登录并申请启动票据；
2. 网关 `/api/v1/info` 和 `/api/v1/launch` 向登录器返回游戏直连地址：`S9A1_CLOUD_DIRECT_ADDRESS` 指定的 IPv4 + `28001`；
3. 登录器把该 IPv4 和票据交给 `DNF.exe`，客户端直接连主机端口（`28001` 目录/频道端口及 `28019`、其他 `28xxx` 频道端口）。

因此朋友必须能直接访问到**服务端通告的那个 IPv4 的全部 28xxx 端口**，不只是 7443；如果通告的是 `192.168.5.3`，外网朋友一定连不上游戏。

## 2. 工具选择

| 方案 | 适合情况 | 说明 |
| --- | --- | --- |
| **Tailscale**（首选） | 你和朋友都愿意安装客户端 | 免费虚拟局域网，不需要公网 IP，也不需要在路由器逐个开端口。朋友加入同一 tailnet 后即可访问你主机的 Tailscale IPv4（通常 `100.64.0.0/10` 段）。国内直连质量取决于网络，必要时可能走 DERP 中继。 |
| ZeroTier / EasyTier | 不想用 Tailscale，或想自选节点 | 同为虚拟局域网。EasyTier 可选公共节点，配置稍多。 |
| 自建 frp（需公网云服务器） | 不想让朋友装 VPN、希望长期公开给别人玩 | 要逐端口映射 TCP `7443`、所有实际 `28xxx`、可选 `7080` 和组队用的 TCP/UDP 中继；且要求**远程端口号与本地一致**（客户端按相同端口访问各频道）。上传带宽、云服务器流量与安全维护均由你负责。 |
| 官方 `CloudServer110` 云部署 | 长期稳定运营 | 租 Linux 云服务器并按 [部署指南](../CloudLauncher/Deployment110/README-110CN.md) 迁移数据库；朋友用登录器直接连接。 |

不建议用花生壳 / natapp / ngrok 这类“单端口/单域名”免费穿透：本机实际同时监听 34 个 TCP 频道端口，单条映射覆盖不了；这类工具通常限速、限连接且不适合动作游戏的实时性。免费 frp 公共节点同理不可靠。

## 3. 需要放通的端口

以下按当前机器实际监听整理（`netstat -ano | findstr LISTENING`）：

| 用途 | 协议 | 端口 | 必要性 |
| --- | --- | --- | --- |
| 登录器账号注册/登录、签发直连票据 | TCP | `7443` | 必须 |
| 110CN 频道目录服与城镇/副本/团本频道 | TCP | `28001-28510`（当前实际开启 34 个，见下表） | 必须 |
| 客户端/PVF/资源自动更新 | TCP | `7080` | 可选；启用客户端自动更新或分发资源时放通 |
| 组队 P2P 中继 | TCP | `11003` | 多人组队/团本建议放通 |
| 组队 UDP识别 | UDP | `11001`、`11002` | 多人组队/团本建议放通 |
| 组队 UDP 中继池 | UDP | `11100-11483` | 多人组队/团本建议放通 |

当前实际监听的 28xxx 端口（共 34 个）：

```text
28001, 28011-28017, 28019, 28023, 28032, 28036, 28045,
28050, 28052, 28063, 28067-28069, 28072-28073, 28076, 28078,
28080-28084, 28087-28088, 28091, 28252, 28317, 28501
```

> 官方云部署文档给的范围是 `TCP 28001-28510`。如果新增了频道配置，须重新核对 `Server/config/local.json` 的 `ChannelPort`、`GamePort`、`AdditionalGameChannels` 及 `netstat` 实际监听。选择 Tailscale / ZeroTier / EasyTier 虚拟局域网时，上述 28xxx 与 7443 无需路由器映射，由虚拟网卡直连；仅需确保 Windows 防火墙允许对应程序或端口通过该虚拟网卡。

### 绝对不要暴露的端口

- `3306`：MySQL。当前只监听 `127.0.0.1`，保存账号凭据哈希与全部玩家数据。
- `17871`：网页 GM 管理台。当前只监听 `127.0.0.1`，绝不映射到公网或加入穿透；需要管理时使用 SSH 隧道或直接在本机打开。

## 4. 以 Tailscale 为例的本机配置步骤

假设已安装 Tailscale 并登录，当前主机在 tailnet 内的 IPv4 为 `<TAILSCALE_IP>`，朋友的设备也加入同一 tailnet。

### 4.1 修改服务端通告地址

编辑 [Work/Gateway110/cloud.env.bat](../Work/Gateway110/cloud.env.bat)，将：

```bat
set "S9A1_CLOUD_DIRECT_ADDRESS=192.168.5.3"
```

改为：

```bat
set "S9A1_CLOUD_DIRECT_ADDRESS=<TAILSCALE_IP>"
```

该变量被 `一键启动服务器.bat` 同时带给 Host 和网关；Host 用它作为 `AdvertisedAddress`，网关用它作为 `channelHost`。

### 4.2 让网关在所有网卡监听 7443（或仅 Tailscale IP）

[一键启动服务器.bat](../一键启动服务器.bat) 中当前写死：

```bat
set "HF100_GATEWAY_URLS=https://127.0.0.1:7443"
```

只监听回环时，朋友的电脑连不进来。改为以下任一种：

```bat
set "HF100_GATEWAY_URLS=https://0.0.0.0:7443"
```

或更收敛：

```bat
set "HF100_GATEWAY_URLS=https://<TAILSCALE_IP>:7443"
```

Host 在 `Server/config/local.json` 的 `Server.Address` 已是 `0.0.0.0`，`ChannelPort=28001`、`GamePort=28019` 及 `AdditionalGameChannels` 均为 `0.0.0.0` 监听，无需改 Host。

> 网关 `HF100_GATEWAY_URLS` 只接受 HTTPS 且主机必须是 IP 或 `localhost`；Tailscale IP 是 IPv4，可直接使用。

### 4.3 重新签发包含新 IP 的 TLS 证书并更新指纹

当前证书 [gateway.crt](../Work/Gateway110/tls/gateway.crt) 的 SAN 只有 `IP:127.0.0.1, IP:192.168.5.3`，不含 Tailscale IP。改了通告地址后须重新生成网关证书（保留旧 `gateway.pfx`/`cloud.env` 备份以便回滚）。

可参照官方 [configure-tls.sh](../CloudLauncher/Deployment110/configure-tls.sh) 的思路，用本机已有的 `openssl` 生成自签名证书（示例，PowerShell/OpenSSL 均可用；实际密码自行保管，不要写进 Git）：

```bash
# 在 Work/Gateway110/tls 目录，先生成含新 IP 的证书请求配置
cat > openssl-public.cnf <<'EOF'
[req]
distinguished_name=dn
x509_extensions=v3
prompt=no
[dn]
CN=<TAILSCALE_IP>
[v3]
subjectAltName=IP:<TAILSCALE_IP>,IP:127.0.0.1
keyUsage=digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
EOF
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes \
  -keyout gateway-public.key -out gateway-public.crt -config openssl-public.cnf
openssl pkcs12 -export -out gateway-public.pfx -inkey gateway-public.key \
  -in gateway-public.crt -passout pass:<NEW_PFX_PASS>
```

然后把新密码写入 [Work/Gateway110/tls/gateway.env](../Work/Gateway110/tls/gateway.env)：

```text
PFX_PASS=<NEW_PFX_PASS>
```

并让 [一键启动服务器.bat](../一键启动服务器.bat)（以及任何引用 `Work/Gateway110/tls/gateway.pfx` 的本机启动脚本）改用新 `gateway-public.pfx`（或先备份旧文件后用新文件覆盖 `gateway.pfx`）。

读取新证书 SHA-256 指纹（去掉冒号、转大写，登录器要求 64 位十六进制）：

```bash
openssl x509 -in gateway-public.crt -noout -fingerprint -sha256
```

### 4.4 更新登录器设置

- 你自己的登录器设置文件 `%LOCALAPPDATA%\DNF110CloudLauncher\settings.json` 中 `serverUrl` 改为 `https://<TAILSCALE_IP>:7443`，`certificateSha256` 改为新指纹；重新从“一键启动服务器.bat”启动游戏。
- 朋友的 `DNF110CloudLauncher.exe`：**服务器设置**里填入同一 `https://<TAILSCALE_IP>:7443` 和新指纹，**选择目录**指向他本地的 110CN 客户端目录；若提示未就绪，让他按登录器提示“一键准备客户端”；然后**注册账号**并登录。本机数据库 `dnf110_cloud.accounts` 当前只有 `localtest`，朋友需要自己注册，不能共用一个账号（除非你愿意共享，但不建议）。
- 登录器内置自更新只对内置服务器地址和内置指纹生效；改成 Tailscale 地址后自更新不会生效，属正常现象，后续手动替换登录器文件即可。

### 4.5 重新启动并验证

改完后须先 `一键关闭服务器.bat` 再 `一键启动服务器.bat`（只重启网关/Host不会重读证书和 env）。

在主机本机验证：

```text
curl -sk https://127.0.0.1:7443/api/v1/info
```

应看到 `adapterReady:true`、`transport:"native-c1-direct-v1"`，且 `channelHost:"<TAILSCALE_IP>"`、`channelPort:28001`。从主机用 Tailscale IP 也应能连 `https://<TAILSCALE_IP>:7443/health`。

朋友设备上验证（PowerShell）：

```powershell
Test-NetConnection <TAILSCALE_IP> -Port 7443
Test-NetConnection <TAILSCALE_IP> -Port 28001
```

两者 `TcpTestSucceeded` 应为 True。游戏内实际登录、角色列表、进城镇和进副本由朋友验收。

### 4.6 Windows 防火墙

游戏由四个本机程序组成：`D:\DOF110\tools\mysql\bin\mysqld.exe`（只监听 127.0.0.1）、Host `Serve100.Host.dll`（28001/28019/28xxx 等）、网关 `HF100.CloudGateway.dll`（7443/7080）、GM 管理台（17871，仅 127.0.0.1）。Tailscale 虚拟网卡直连时，若 Windows 防火墙拦截，可为 `dotnet.exe` / Host、网关放通专用网络或 Tailscale 网卡入站；不需要也不要把 MySQL、17871 放通到公网。

## 5. frp 方案补充（仅当你不让朋友装虚拟局域网时）

需要一个带公网 IP 的云服务器运行 frps，你本机运行 frpc。典型 `frpc.toml` 片段（`<FRP_SERVER_IP>`、`<FRP_TOKEN>` 换成实际值）：

```toml
serverAddr = "<FRP_SERVER_IP>"
serverPort = 7000
auth.token = "<FRP_TOKEN>"

# 登录/票据 HTTPS
[[proxies]]
name = "dnf-gateway-7443"
type = "tcp"
localIP = "127.0.0.1"
localPort = 7443
remotePort = 7443

# 频道目录/游戏频道：逐端口与本地保持一致
[[proxies]]
name = "dnf-ch-28001"
type = "tcp"
localIP = "127.0.0.1"
localPort = 28001
remotePort = 28001
# ... 对当前实际监听的每一个 28xxx 端口重复上面一条（共 34 条）
```

- frp 的 `remotePort` 是公网服务器端口；云安全组/防火墙同样只需放通 `7443`、实际 28xxx、可选 `7080`、以及多人组队时 TCP `11003` 与 UDP `11001/11002/11100-11483`（frp 的 TCP 代理不转发 UDP；UDP 需另用 frp 的 udp 代理或改用虚拟局域网）。
- 云服务器公网 IP 与本机不同，必须把 `cloud.env.bat` 的 `S9A1_CLOUD_DIRECT_ADDRESS=<FRP_SERVER_IP>`，网关的 `HF100_GATEWAY_URLS` 需监听公网或 `0.0.0.0`（若 frps 与 frpc 同机则回环即可）；TLS 证书 SAN 需包含 `<FRP_SERVER_IP>`（或朋友信任的域名证书），并更新登录器 URL 与指纹；登录器内置自更新同样失效。
- frps 不要开启 dashboard 弱口令；仅放通所需端口，不要把 MySQL 3306 或 GM 17871 通过 frp 映射出去。

## 6. 风险与验收边界

- 本机没有实现过 Tailscale/frp 远程联机；以上端口来自当前工程监听与配置，配置改动后须由你执行第 4.5 节验证。
- 多人组队的 P2P/中继在公网/NAT 后的稳定性、语音/队伍同步依赖实际网络；如组队异常优先确认 UDP 中继端口与 Windows 防火墙。
- 服务端对远程连接的账号、日志、反作弊及带宽限制按当前实现运行；不要把 GM 管理台账号或数据库公开给朋友。
- 当前登录器只把 `channelHost` 作为直连 IPv4 使用，不支持域名；虚拟局域网工具提供稳定 IPv4 即可，更换公网 IP 或 Tailscale 地址后需要重新签发证书并更新登录器指纹。

## 7. 相关依据

- 本机当前监听：`netstat -ano | findstr LISTENING` 与 `Server/config/local.json` 的 `Server.Address`/`ChannelPort`/`GamePort`/`AdditionalGameChannels`；
- 网关通告地址：`CloudLauncher/Gateway/Client110DirectGateway.cs`、`CloudLauncher/Gateway/GatewayApplication.cs` 的 `/api/v1/info`、`/api/v1/launch`，Host `Server/src/Serve100.Host/Program.cs` 读取 `S9A1_CLOUD_DIRECT_ADDRESS`；
- 官方部署端口表：[CloudLauncher/Deployment110/README-110CN.md](../CloudLauncher/Deployment110/README-110CN.md)；
- 登录器设置与证书校验：[CloudLauncher/UI110/Cloud110Client.cs](../CloudLauncher/UI110/Cloud110Client.cs)、[Launcher110Settings.cs](../CloudLauncher/UI110/Launcher110Settings.cs)；
- 本机证书 SAN 与路径：`Work/Gateway110/tls/gateway.crt`、`Work/Gateway110/tls/gateway.env`、`Work/Gateway110/cloud.env.bat`、`一键启动服务器.bat`（均为本机运行材料，不进 Git）。
