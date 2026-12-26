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
| 假人移动 | `N546 MotionNotice`（class 0 opcode 546） | `U16(id)+U16(x)+U16(y)+U8(grid 1..9)+U16(speed)+...`，位置/朝向变化时发送 |
| 假人自动说话或 GM 指令立即说话 | `N12`（class 0 opcode 12） | `Client110SocialPackets.ChatNotice(kind=3 区域聊天, actorId, message)` |
| 玩家切场景/频道，或假人被停用、删除、改场景 | `N6`（class 0 opcode 6） | `LocalSocialPresencePackets.Remove(id)` |

- 假人移动使用 `N546 MotionNotice` 广播（与指南一致）；grid 由坐标增量按小键盘轴映射为 1–9（5 为停步，斜向 1/3/7/9，水平 4/6，垂直 2/8）。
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

## 按《城镇假人与云网关部署指南》对齐的行为

- **投影协议改为普通城镇契约 `N2 Mode0 + N24 TownSnapshot`**：首次对某观察者可见时先发该假人的 `N2 Mode0`（角色外观/穿戴/真实 PVF 属性），随后发一次覆盖本 tick 全部可见假人的 `N24 TownSnapshot`（`U32(town)+U32(area)+U16(count)+count*[U16(id)+U16(x)+U16(y)+U8(direction)+U8(areaState)+U8(1)]`）。指南明确记录仅发 N2+N23 时客户端不渲染，因此不再使用 N23/N22。
- **移动改发 `N546 MotionNotice`**（opcode 546，15B：`U16(id)+U16(x)+U16(y)+U8(grid)+U16(speed)+U8(0)+U16(0)+U8(0)+U16(0)`），`grid` 按小键盘轴：1 左上、2 上、3 右上、4 左、5 停、6 右、7 左下、8 下、9 右下。入场 tick 已由 N24 带出位置，不重复发 N546。
- **三种行为 Kind**：
  - `Stand`：固定坐标站街（入场 N2+N24）；如勾选旧版「自动随机走动」则继续在半径内随机走动并改用 N546 广播。
  - `Stroll`：按 `waypoints[]` 路点循环巡街，坐标在两点间线性插值，`pixelsPerSecond` 控制移动速度，到点停留 `waitMilliseconds` 后前往下一路点；`gridDirection=0` 自动按位移方向计算，1–9 可覆盖朝向。
  - `Disassembler`：站街并在入场后向同场景观察者下发 `N525 Opened`（分解机开启，含等级/手续费/坐标），不再可见时先 `N526 Closed` 再 `N6`；配置校验要求本服加载 3 号分解师副职业目录且等级/手续费符合规则。
- **真人占位抑制**：投影前收集当前所有真实在线角色的角色 ID；若某假人 ID 与任一在线真人角色 ID 相同，则对该观察者隐藏该假人，避免两个 actor 抢同一 ID。

## 玩家交互（110CN 原生请求）

假人没有真实账号、会话或存档，交互由 Host 适配到现有真实玩家的事务与投影；仅对满足可见条件的真实在线玩家开放（全局开启、假人启用、同频道、同城镇同公共区域、非 38/1 私人房间、查看者 `TownReady` 且不在交易中，假人 ID 不与在线真实角色冲突）。

| 交互 | 客户端请求 | 服务端行为与限制 |
| --- | --- | --- |
| 附近玩家右键菜单 | `C10 kind=15`（13B） | 真实查看者先经既有 `LocalPartyAuthorityCommand` 授权；命中当前可见假人时返回 `ACK10 [1]` 与 11B `N7`（目标假人 ID、kind 15、`partyId=0xFFFF` 表示无真实队伍、`viewerUid` 为真实查看者角色 ID）。只读菜单入口；对假人发起组队邀请/申请/交易等仍按真实 peer 查找拒绝。错误频道/区域、停用、全局关闭、目标为查看者自己或未知 ID 回 `ACK10 [0,err,15]`。 |
| 查看角色信息（按角色名） | `C2147`（52/56B，`actionType=0, lookupMode=0`） | 真实在线角色按既有规则优先；未命中真实角色时，若名字精确匹配（不区分大小写、去首尾空白）当前可见假人，则回 `ACK2147`：`[1]+U32(0)+U32(fakeId)+Mode0 体+Mode3 体`。Mode0/Mode3 用假人真实职业/等级/属性/装备投影，频道字节为查看者当前频道，`ServerGroup=DefaultServerGroup`。`lookupMode=1`（冒险团名）及未知/不可见假人回 `[0,1,0]`，记录 `Client110ExpandingPartyUserInfoNotFound`。 |
| 查看角色信息（C8 mode3） | `C8` 3B `[U16 target][U8 mode=3]` | 真实查看者先经既有 `LocalCharacterInfoCommand` 授权；无同频道真实目标匹配时，若 `target` 是当前可见假人，则先发 `N2 Mode0` 再发 `N2 Mode3`（class 0 opcode 2 seq 0），guard 复核查看者与假人版本/可见性；成功记录 `LocalCharacterInfoProjected`（detail 含 `fake=true`）。未知/不可见/停用/全局关闭/查看者自己仍走既有 `N488` + `LocalCharacterInfoUnavailable`。冒险团资料（`LocalAdventureModule` 的 Profile）不投影假人。 |

### 假人分解机

- **配置与投影**：`kind=Disassembler` 的假人经 `N525 Opened` 投影（kind 0、owner=fakeId、机器等级、城镇/区域/坐标、手续费、已部署状态）。耐久是内存运行时状态：新配置/重新保存/重启从满耐久开始，满耐久取 `ILocalExpertJobCatalog.FindJob(3).Repairs` 中该机器等级的 `MaximumDurability`，缺失时回退 `InitialDurability`，再回退 `200`。假人不创建真实角色、真实摊位状态、真实资产或数据库行。
- **进入 `C591`**：请求体 `U16 fakeId`。命中配置中的分解师假人时，要求查看者 `Eligible`（存活、城镇就绪、无交易）、同频道且假人当前 `ShopOpen`、耐久>0；经真实查看者会话提交 `LocalFakeDisassemblerVisit`（记录 Owner/Epoch/Character/Keeper/FakeVersion/ShopId/Fee/ChannelId/当前城镇区域）作为该查看者的当前报价，并回 `ACK591` 11B：`[1, 0, level, I32(fee), I32(durability)]`。假人关闭/停用/不在同区域/版本变化时进入拒绝（`ACK591 [0,19,0]`，`LocalExpertJobShopRejected`）。
- **分解 `C235`**：请求 `U16 owner + U8 list + U8 count + U16 slots[count]`。仅支持 `list=0` 普通背包、`owner` 为分解师假人、槽位为不重复的普通装备槽 `9..64`。要求存在当前激活的 `LocalFakeDisassemblerVisit` 且 Owner/Epoch/Character/Keeper/FakeVersion/ShopId/Fee/频道/城镇区域全部匹配，假人当前仍可见且耐久>0，真实查看者 `Eligible`。按假人机器等级、手续费与现有 `LocalExpertJobDisassemblyOperations.Plan`（`selfService:false`）逐件规划：在真实查看者会话 owner 锁内读取持久化背包快照（移动/位置保存后缓存快照可能仍停在旧 Revision，此时经 `ILocalAssetsStore.ReadAssetsAsync` 读取当前持久化事实）、验证源装备、消耗真实源装备、按 `commerce`/机器表生成产物、按件累计手续费 `Fee × 件数`；耐久按表定 `DurabilityLoss` 累计，整批提交前校验足够。产物按既有 `LocalGiftBoxRules.Grant` 生成普通堆叠物品，通过 `LocalAssetMutations.PlanChange` 合并到真实查看者的共享材料固定槽（3033..3037、3262、10100115/10100116 等）或普通背包槽，钱包扣金币，经 `ILocalAssetsStore.PrepareInventoryChangeAsync(..., LocalInventoryAction.Disassemble, townScene)` 准备并 `LocalSocialOwners.TryCommit` 与真实查看者会话状态同事务提交；成功后真实查看者的 `LocalAccountSnapshot`/`LocalAssetsSnapshot`（Revision/AccountRevision/Gold/Items）原子替换，假人运行态扣耐久。回包顺序：`ACK235`（成功 `[1]+count+slots+list+owner+grants[Slot,Template,Granted]+U32(gold)+I32(remainingDurability)`，`grants` 为 `LocalAssetMutations.Granted(before,proposedAssets)` 按 Location/Slot 排序的实际增量，金币为提交后余额）→ 既有 110CN `N14` 背包增量投影（`Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110`）→ `N2 Mode0` 资产同步 → 若查看者本身有副职业则既有 `N205` → 若定制词条收集发生变化则 `N2431 CustomOptionCollectionNotice`。真实查看者自身 `Gameplay.ExpertJob` 不变；不向假人发送 N203/N531，不产生真实摊主收入、经验、回执、教学进度或存档。
- **关闭 `C592`**：110CN 接受 0B 或 1B。若该查看者存在激活的假人访问状态，则提交 `Active=false` 使当前报价失效并返回 `LocalExpertJobShopClosed`，无 ACK、不改变假人店铺开关或耐久；重新 `C591` 生成新报价（`ShopId`/访问状态）可再次分解。真实摊主的 `LocalExpertJobShopState` 不受影响。
- **失败与边界**：未进入/已关闭/报价失效、错频道/区域/停用/全局关闭、假人重设（GM 保存/删除/全局关闭导致版本或 ShopId 变化）、槽位不存在/锁定/过期/已融合、宠物装备 `list=47`、附魔 `C593`、金币不足、背包/共享槽满、模板不可用、耐久不足或为 0、存储准备失败（`InvalidDataException`/`LocalEntryPersistenceException` 等）均回 `ACK235 [0,19,0]`（`C593` 同 `ACK593 [0,19,0]`），记录 `LocalExpertJobShopRejected`，不提交真实资产、不扣假人耐久。并发分解由每假人 `SemaphoreSlim` 串行化，并持有真实查看者的会话 owner 预留直到提交完成，规划/准备/提交期间不会被移动/位置保存插入或改变快照，避免超扣耐久；提交前复核查看者资格、进入报价与假人版本/ShopId。
- **耐久耗尽**：成功分解使耐久归零时假人 `ShopOpen=false`；下一次 tick 对曾看到 N525 的真实查看者发 `N526 Closed`（假人 actor 仍按普通可见角色显示，但店铺关闭），之后不可进入或分解。GM 重新保存该假人（`Set`）或重启进程恢复满耐久并重新开店；`Set` 也会生成新 `ShopId`/版本，使旧的访问报价失效。`Set` 会重写 `runtime/fake-players.json` 中的该假人配置，但不会写入耐久、金币或经验等运行态。全局开关关闭期间假人不可见且进入/分解请求被拒绝；关闭时也会刷新分解师的 `ShopId`，重新开启后旧的访问报价失效，需要重新 `C591`。
- **观察者位置跟随 live 坐标**：若存在 `LocalTownLivePosition` 且与账号匹配，按其 Town/Area 判断可见性，区域切换后立刻跟随；仍在副本内、未 TownReady 或处于私人房间 38/1 的玩家不投影。
- **频道目录「人气」**：`LocalChannelCatalog.Directory` 的频道负载 = 该频道已启用假人数（全局开启时）+ 同频道真实在线且已选角玩家数，封顶 500；仅影响频道目录显示，不创建任何可登录/可入队会话。
- **真实 PVF 属性**：生产 DI 注入已准备的基础 `LocalCharacterTemplates`，按假人职业取真实角色模板生成 92 字节属性块；模板/成长目录尚未就绪、不可用或离线测试环境时回退到内置基础属性，避免假人 tick 中断。
- **GM 网页**：在线假人编辑表单新增「行为类型」、巡街路点（每行 `X,Y,停留毫秒,方向`）、巡街速度、动作速度、分解机等级/手续费；列表显示行为类型。

### 与指南的差异及尚未实现项

- 指南的独立 `--bot-console`（18111 端口、`config/townbots.json`）网页在本仓库改为集成到现有 GM 管理台 110「在线假人」页，配置仍保存在 `Server/runtime/fake-players.json`，由 GM 网页直接管理并带全局开关；没有另起第二个网页进程。
- 指南中「拍卖买手 `AuctionBuyers`」需要复用已存在、离线、未选角的真实账号走双边拍卖事务；本仓库现有社交/拍卖事务要求参与者在库中可读取并经过完整 proof 校验，本次未接入该买手机制，`AuctionBuyers` 字段未启用。
- 指南中「玩家点击假人分解机走真实分解事务」已接入：`LocalExpertJobShopModule` 的 `C591` 进入、`C235` 分解、`C592` 关闭识别分解师假人身份，并由真实查看者会话完成资产事务；不支持附魔 `C593`、宠物装备 `list=47`、修理/升级机器或假人真实收入/熟练度。假人仍是纯服务端合成角色，不参与组队/交易/好友/公会/邮件等需要真实账号或会话的后续操作。
- 云直连网关 `CloudLauncher/Deployment110`、`HF100.CloudGateway`、`Launcher110` 属于独立部署套件，本次只改假人服务端投影与 GM 管理台，未改动/部署云网关。

## 验证与边界

- 自动测试 `FakePlayerTests` 覆盖配置校验与重载、同场景 N2 Mode0+N24 TownSnapshot 入场、N546 移动、N12 聊天、私人房间/跨频道不投递、删除发 N6、GM 管理命令保存/列表/立即说话/删除、移动半径与 grid 合法性、全局开关行为，以及 Stand/Stroll/Disassembler 三种 Kind（路点线性插值与停留、N525/N526 分解机开关、N24 共享快照含多 actor、频道负载统计）。交互用例（无 MySQL，纯内存 `ILocalAssetsStore` 夹具）：`C10 kind=15` 假人菜单成功与错频道/错区域/停用/全局关闭/自身/未知 ID 拒绝；`C2147` 假人角色名查询的 Mode0+Mode3 字节、真实在线同名优先、`lookupMode=1` 与不可见/未知拒绝；`C8 mode3` 的 `N2 Mode0`+`N2 Mode3` 顺序与不可见 N488；`C591`/`C235`/`C592` 的成功事务（扣手续费、消耗真实源装备、产物入包/共享槽合并、真实角色/资产 Revision、假人耐久扣减、ACK 顺序与投影）、未进入/关闭后/宠物列表/附魔/金币不足/耐久不足/源槽缺失/存储准备失败拒绝且不扣耐久不提交、耐久归零后 N526 关闭并拒绝进入、GM 重设回满耐久且旧报价失效、重新进入后再分解、移动/位置保存推进角色 Revision 后已发布资产快照落后时仍从持久化事实正确分解、配置文件仅保存配置。客户端 UI 实际展示与点击流程待游戏内验收（NOT_OBSERVED）。
- 该功能不改变真实玩家存档、任务、技能、资产、登录/选角流程；假人不是可交易/可组队/可攻击实体，不进入排行榜、好友、邮件、公会或数据库角色目录。假人分解机只读/只写真实客户会话的既有资产事务，不创建假人账号或存档。
- 假人的装备与装扮只是 Mode0 外观投影，不存在于任何账号/背包/存档中，也不能被交易、强化或拾取；装备属性/技能不影响假人（假人不会战斗）。客户端实际渲染的职业模型、装备外观、装扮层次和移动动画由用户游戏内验收。
- 客户端画面（名字渲染、移动动画、聊天显示、右键附近菜单/查看信息、点击分解机进入/选择装备分解/奖励入包/手续费与耐久显示）由用户游戏内验收；代码测试只验证服务端协议字节、投递范围、事务计划与 GM 接口，未观察到的客户端行为记为 NOT_OBSERVED。
