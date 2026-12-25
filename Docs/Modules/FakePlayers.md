# 在线假人

入口：[LocalFakePlayerService](../../Server/src/Serve100.Host/LocalFakePlayers.cs)、[GM 管理台接口](../../Server/src/Serve100.Host/GmWebAdminEndpoints.cs)、[GM 管理台页面](../../Server/src/Serve100.Host/GmWeb/110/index.html)。

## 目标与边界

- 假人是**纯服务端合成城镇角色**，不创建账号、不占用角色存档、不写 `local_entry_characters`、不持有资产/技能/任务/邮件。只用于让真实在线玩家在公共城镇里看到有名字、会移动、会说话的角色，营造在线人数和氛围。
- 假人编号固定保留在 `60000–60999`，最多同时配置 `64` 个；保存时若编号与当前在线真实角色冲突会拒绝。
- 仅支持普通城镇频道（`11–19、36`，`LocalChannelCatalog.Client110TownChannels`）和公共城镇区域。赛丽亚房间 `38/1` 是私人房间，拒绝配置；城镇/区域/坐标/等级还会通过 `ILocalTownRoutes.AllowsPosition` 校验，配置时若资源不允许则拒绝保存。
- 假人只投影给同频道、同城镇、同区域的真实在线角色；对方处于 `TownReady`、城镇场景已就绪、不在副本内且非私人房间。换城镇/区域/频道或角色离线后，服务端会按既有 `N6` 移除投影。
- **全局开关优先于单个假人启用状态**：全局开关关闭时，无论单个假人是否 `enabled`，都不投影、不移动、不自动聊天、不允许手动发言；重新开启后按各假人的 `enabled` 配置恢复。

## 配置与持久化

- 持久化文件：`Server/runtime/fake-players.json`，`{ "schemaVersion": 1, "enabled": true, "players": [ ... ] }`，只保存配置和全局开关，不保存存档/运行日志。`enabled=false` 表示全局关闭：保留全部假人配置但停止一切投影、移动、聊天与手动发言。
- 运行状态（当前位置、移动目标、聊天索引）仅在内存中，重启后从配置坐标重新开始。
- 可配置字段：`id`（0 表示自动分配 60000+）、`name`（GB18030 2–30 字节且无空白/控制字符，对应界面 1–15 字符，建议 2–14 个汉字）、`job`（0–16）、`level`（1–110）、`growType`（默认 `0x33` 三觉；例如 `0x11` 一觉、`0x21` 二觉）、`channelId`、`town`、`area`、`x`、`y`、`direction`（0–7）、`enabled`、`moveEnabled`、`moveRadius`（0–2000）、`moveSpeed`（10–500）、`moveIntervalMs`（100–10000）、`chatEnabled`、`chatMessages`（最多 32 条，每条 <256 字符、无控制字符）、`chatIntervalMs`（1000–3600000）、`equipmentTemplateIds`（穿戴装备模板 ID 列表，最多 24 件；留空按职业自动使用完整 110 级默认装备套）、`avatarTemplateIds`（穿戴装扮模板 ID 列表，最多 24 件；留空不额外穿戴，使用职业默认外观）。
- **不同职业/等级/装备/装扮的模拟玩家**：每个假人都可独立设置职业、等级、觉醒外观（GrowType）、装备模板和装扮模板；假人使用真实 PVF 装备模板（武器、防具、首饰、特殊装备）和真实装扮模板，经与真实玩家相同的 `Client110EntryPackets.Mode0` 穿戴摘要投影，客户端会按装备模板 ID 渲染对应武器/防具/装扮外观。GM 网页内置「毕业套/100级明慧套/最高天套/仅武器」装备预设与各职业默认装扮预设，也支持直接填写模板 ID。装备/装扮模板必须存在于本服 PVF 资源，否则保存返回 409 并说明具体模板编号；配置保存后重启保留。
- 名字查重不区分大小写；每次保存整表原子写临时文件后替换。

## 网络投影（110CN 原生包）

假人走与真实角色相同的 110CN 城镇投影编码器，由 `LocalPlayerConnections.SendCompletedAsync` 按真实连接身份和投影 guard 投递：

| 时机 | 通知 | 内容 |
| --- | --- | --- |
| 玩家进入可见场景，或假人被新建/启用/修改场景 | `N2 Mode0`（class 0 opcode 2）+ `N23 Area`（class 0 opcode 23） | 角色外观（名字/职业/等级/GrowType/基础属性/坐标/穿戴装备与装扮摘要，武器含强化等级），N2 在前、N23 在后；与真实玩家城镇入场帧一致 |
| 假人移动 | `N22`（class 0 opcode 22） | `U16(id)+U16(x)+U16(y)+U8(grid 1..9)+U16(speed)`，每次 tick 更新到最新坐标 |
| 假人自动说话或 GM 指令立即说话 | `N12`（class 0 opcode 12） | `Client110SocialPackets.ChatNotice(kind=3 区域聊天, actorId, message)` |
| 玩家切场景/频道，或假人被停用、删除、改场景 | `N6`（class 0 opcode 6） | `LocalSocialPresencePackets.Remove(id)` |

- 假人不广播 `N546` 动作状态（`MotionNotice` 仅保留给真实玩家的 C623），移动只用 N22 连续坐标推演；grid 由坐标增量映射为 1–9（5 为停步，斜向 1/3/7/9，水平 4/6，垂直 2/8），与客户端方向/轴向约定一致。
- 没有可见真实玩家时 tick 只推进内存位置/聊天，不产生任何网络帧；不会阻塞真实玩家请求，所有投递带 750ms 超时并忽略陈旧/离线连接。
- 自动聊天按配置的 `chatMessages` 循环，每 `chatIntervalMs` 产生一条；首次聊天在启用后一个间隔触发。GM 立即说话即时投递一次，不计入自动循环索引。

## GM 管理台

- **非角色相关模块不再显示角色列表**：角色列表与顶部目标角色卡片只在需要选中角色的页面显示（角色总览、物品发放、点券与金币、SP/TP、一键毕业、物品编辑、任务管理、角色维护）。在线与公告、活动管理、在线假人、服务端审计、操作记录直接进入即可使用，不再强制选中角色。
- **在线假人全局开关**：在线假人页顶部提供「在线假人全局开关」。关闭后服务端立即停止所有假人的移动、自动聊天和手动发言，并向当前已看到假人的真实玩家发送 `N6` 移除投影；配置和假人列表保留。重新开启后按各自配置重新向同场景玩家发送入场帧并恢复活动。开关状态写入 `runtime/fake-players.json` 的 `enabled` 字段，重启后保持；旧配置缺少该字段时默认开启。关闭状态下仍可新增/编辑/删除假人配置，但不能让假人发言。

登录 GM 管理台后左侧「在线假人」页可：

- 查看全部假人（名字、ID、频道、城镇/区域、坐标、启用/移动/聊天状态）。
- 新建/编辑假人并保存（立即生效并落盘 `runtime/fake-players.json`）。
- 删除假人（立即向当前可见玩家发 N6 并落盘）。
- 选择假人输入文字点击「让假人说话」，向当前同场景在线玩家立即发送一条 N12。

后端仅 `110CN` 模式开放，接口在 GM Web（默认 `http://127.0.0.1:17871/gm110/`）的 `/api/s9a1/fake-players`、`/api/s9a1/fake-player`、`/api/s9a1/fake-player/delete`、`/api/s9a1/fake-player/say`、`/api/s9a1/fake-player/global`，经 `GmGatewayBridge`（`OperatorAllAccounts` 权限）转发给游戏服务端的 `LocalGmOperatorService` 管理命令 `fake-players`、`fake-player-set`、`fake-player-delete`、`fake-player-say`、`fake-players-enabled`。每次保存/删除/说话/切换全局开关都会写入 GM Web 审计（`FakePlayer`/`FakePlayerDelete`/`FakePlayerSay`/`FakePlayerGlobal`）。`GET /api/s9a1/fake-players` 及保存/删除/全局开关响应都带 `enabled` 布尔值表示全局开关当前状态。

## 验证与边界

- 自动测试 `FakePlayerTests` 覆盖配置校验与重载、同场景 N2+N23 入场、N22 移动、N12 聊天、私人房间/跨频道不投递、删除发 N6、GM 管理命令保存/列表/立即说话/删除、移动半径与 grid 合法性，以及全局开关关闭时向已投影玩家发 N6、停止移动/自动聊天/手动发言、重启保持关闭、重新开启后恢复入场和发言、GM 管理命令切换全局开关。
- 该功能不改变真实玩家存档、任务、技能、资产、登录/选角流程；假人不是可交易/可组队/可攻击实体，不进入排行榜、好友、邮件、公会或数据库角色目录。
- 假人的装备与装扮只是 Mode0 外观投影，不存在于任何账号/背包/存档中，也不能被交易、强化或拾取；装备属性/技能不影响假人（假人不会战斗）。客户端实际渲染的职业模型、装备外观、装扮层次和移动动画由用户游戏内验收。
- 客户端画面（名字渲染、移动动画、聊天显示）由用户游戏内验收；代码测试只验证服务端协议字节、投递范围与 GM 接口。
