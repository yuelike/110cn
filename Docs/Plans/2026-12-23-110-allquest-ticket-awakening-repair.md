# 修复流程：110 级全任务券导致二觉主动技能无法学习

> 适用对象：拿到本仓库（或其后续版本）的新项目。  
> 修复基线提交：`1eab0ad`（`[任务] 修复 110 全任务券跳过二觉卷轴导致二觉主动技能无法获得`）。  
> 目标：不手工改库、不改客户端、不改 PVF，用服务端规则修复新用券与旧存档两类问题。  
> 参考实现：本文所有路径、行号均以本仓库该提交为准；新项目若结构或行号不同，按“定位方式”一节搜索，不要照抄行号。

---

## 一、问题现象与判定标准

### 1.1 现象
- 角色已三觉（110 级），用「完美的110级任务完成券」等全任务券一次清扫任务后，**所有职业**的二觉主动技能在技能窗口里都学不了；阿修罗 **243「雷神降世 : 裁决」** 只是其中一个实例。
- 客户端**不发送** `BUY_SKILL`（Opcode 29）请求：技能窗口自己判定费用/条件不满足，直接拦截。因此不能靠抓包等 C2S 请求来定位，要查服务端规则与存档。
- 用券后重新登录、切技能页也不会好；手动点学习没有反应。
- 另一条独立触发路径：新角色用「每月支援」升到 110 级后，**手动**接受并完成 12313 领悟者卷轴。服务端已经保存了 6413 折扣与自动等级，但普通任务完成（C34）只在三觉/副职业奖励时才重发技能投影，客户端技能窗口仍显示 0，必须重新选择角色触发入场恢复才恢复正常。

### 1.2 先确认角色状态（只读，不改库）
用只读查询看存档（不要打印凭据，不要直接 UPDATE 玩家库）：
1. 角色已三觉（`GrowType` 高位为 3，例如 `0x33` / `0x34` 等，按 `profile.Progression.GrowType>>4==3` 判断）。
2. 角色任务完成表里**没有** `12313`，也**没有** `6413`。
3. 但 `12301`、`6420`、`6421`、`6422`、`6423` 都已完成（6423 是升三觉的奖励任务）。
4. 角色的任务券冷却/使用记录（存档里 `QuestTicketCooldowns`）里有实际用过的全任务券，例如 **`490033795`**，而**不是**只有旧代码识别的 `10319239`。
5. 角色当前已学技能里，目标二觉主动技能等级低于按规则应自动达到的等级（甚至完全没有该技能）。

满足以上即可判定为本文问题。可先用一个受影响的存档或合成角色做最小复现，再动代码。

---

## 二、根因（为什么用券后技能学不了）

按“任务顺序 → 折扣丢失 → 技能自动等级无法恢复 → 旧档补丁只认一张券”四步理解。

### 2.1 任务链依赖（全职业共用，不是阿修罗专属）
- 卷轴任务 **12313「领悟者卷轴」**（`n_quest/room_for_memory/room_for_memory1_04_new.qst`）是**全职业共用**的任务：`[target character]` 对 `[all]` 0..5 全部生效，`[job change quest] 4` 要求角色仍是二觉身份，`[pre required quest] 12301`，`[casecade clear] 6413`，`[check skill on clear]` 含 **196 条 `sp discount`**，覆盖 **17 个职业（job 0..16）** 的二觉主动技能。
- 被级联的 **6413**（`n_quest/room_for_memory/room_for_memory1_04.qst`）同样 `[job change quest] 4`、`[pre required quest] 6412`，其 `[check skill on clear]` 也对全 17 个职业声明了同样的 196 条折扣。
- 例如阿修罗二觉主动 **243** 在 `skill/swordman/lightninggod.skl` 声明 `[purchase cost] 200 100`、`[sp discount quest] 6413 200 100`、`[awakening] 2`；**每一个职业的二觉主动**都在自己的 `.skl` 里用相同格式引用 `[sp discount quest] 6413 ...`，6413 完成后每级 SP 费用才归零。
- 按 PVF 的 `[awakening] 2` + `[type] [active]` + `[sp discount quest] 6413` 统计，全 17 职业都有二觉主动受此折扣影响（各职业 1–5 个，共 65 个；含无契约时初始费用为 0 的缔造者等）。具体到魔枪士（job 13）按分支分别对应技能 66/62/110/114，不能只拿阿修罗 243 判断。
- 服务端 `LocalAutomaticAwakeningRules.FreeLevel` 对任意职业：已三觉、等级 110、该技能是 `OrdinarySp` 主动、`SecondFitness` 含 2、`QuestDiscount.QuestId==6413` 且折扣金额 >0、6413 已完成、`Available` 成立、且 `Cap` 内各级 `Cost(rank,quests)==0` 时，自动补到 `Cap`；110 级无契约时 `1+(110-85)/5 = 6` 级（有达人契约按 `level+5` 计算）。**不依赖客户端手动点 C29**。
- 反过来，6413 未完成 → 各级费用非零 → `FreeLevel` 返回 0 → 服务端不自动授予、客户端也拒绝手动学习。**这是所有职业共同的失败方式**。
- PVF 中 **12313 要求角色仍是二觉身份**（`[job change quest] 4`），而 **6423 的奖励是升到三觉（stage 3）**（`[reward type] [awakening type]`、`[reward int data] 3`）。
- 所以正确顺序必须是：先完成 12313 → 级联 6413 并落下折扣 → 再结算 6423 升三觉。顺序反了，角色已三觉后 12313 的资格检查就匹配不上，直接跳过；6413 从未完成，所有职业二觉主动的各级 SP 费用仍非零，`FreeLevel` 不会自动授予，客户端也拒绝手动学习。

### 2.2 触发条件被限窄
- 一次全任务券清扫时，服务端在 `LocalQuestTicketRules.Plan`（`Server/src/Serve100.Game/LocalQuestTickets.Rules.cs`，约 172–176 行）对候选任务排序：
  ```csharp
  var candidates=scoped.OrderBy(q=>q.MinimumLevel)
      .ThenBy(q=>ticket.VerifiedPerfectAll110&&q.AwakeningAward?.Stage==3)
      .ThenBy(q=>q.Id).ToArray();
  ```
- 第二排序键只在 `ticket.VerifiedPerfectAll110 == true` 时把“三觉奖励任务”排到最后。实际只有 **10319239** 被资源解析标记为 `VerifiedPerfectAll110`；其他 110 全任务券（包括用户存档里的 **490033795**）都是普通 `Kind=All`，该键恒为 `false`，于是 12313 与 6423 同级时按 ID 升序处理，**6423 先执行并升三觉**，12313 因不再是二觉身份被跳过，6413 及其折扣全部丢失。

### 2.3 旧档恢复漏掉其他券
- `LocalAutomaticAwakeningRules.Recover`（`Server/src/Serve100.Game/LocalAutomaticAwakening.cs`，约 90–124 行）原本只在
  `profile.QuestTicketCooldowns.ContainsKey(10319239)` 时执行旧档修复。
- 但用券事实记录的是券的模板 ID。使用 490033795 的存档永远不命中，旧档不会被修复。

---

## 三、修复方案（两处代码，不含数据库迁移）

### 修复 A：所有 `Kind=All` 全任务券先处理二觉卷轴、后结算三觉奖励
文件：`Server/src/Serve100.Game/LocalQuestTickets.Rules.cs`，`LocalQuestTicketRules.Plan` 内约 172–177 行。

把第二排序键从“仅认证券”改成“所有全任务券”：
```csharp
// 全任务券需先完成仍要求二觉身份的卷轴任务，再结算三觉奖励。否则同级的 6423 会按 ID
// 抢在 12313 前把觉醒阶段推到三觉，导致卷轴任务、级联 6413 与二觉主动折扣一起丢失。
// 该顺序不能只看 VerifiedPerfectAll110：其他 110 全任务券同样会一次清扫三觉链。
var candidates=scoped.OrderBy(q=>q.MinimumLevel)
    .ThenBy(q=>ticket.Kind==LocalQuestTicketKind.All&&q.AwakeningAward?.Stage==3)
    .ThenBy(q=>q.Id).ToArray();
```
说明：
- 只改排序键的资格条件，不动券的准入门槛、作用域、级联/冲突处理、奖励结算等其他逻辑。
- 任何 `LocalQuestTicketKind.All`（PVF `[all quest clear]`）券都会把带 `AwakeningAward.Stage==3` 的任务放到同一等级段的最后；12313 这类二觉卷轴会先执行，6423 最后升三觉。
- `Kind` 为其他值的券行为不变，仍按 `MinimumLevel`、`Id` 处理。

### 修复 B：旧档自动恢复识别全部可用的 110 级全任务券
文件：`Server/src/Serve100.Game/LocalAutomaticAwakening.cs`，`LocalAutomaticAwakeningRules` 内。

1. 顶部加 `using System.Collections.Frozen;`。
2. 在 `LocalAutomaticAwakeningRules` 类中新增 19 张券的只读集合（必须写成带目标类型的 `new uint[]{ ... }.ToFrozenSet()`，直接 `[...]` 在旧语言版本会报 CS9176）：
```csharp
// 110CN 资源中带 [all quest clear]、最低等级 110 且可用的全任务券模板。
// 这类券的冷却记录只会由实际成功使用该券写入；旧档修复据此判断曾经用过全任务券。
// 490017395 为频道测试券、490033796 为任意任务券、10327587/490021624 为 100 级券，均不在此列。
private static readonly FrozenSet<uint> LegacyAllQuest110Tickets=new uint[]
{
    10319239u,10334821u,10336589u,10339004u,10339441u,10347798u,10350617u,
    490027364u,490027729u,490027958u,490028235u,490029399u,490029508u,
    490031532u,490031651u,490031840u,490033276u,490033539u,490033795u
}.ToFrozenSet();
```
3. 把 `Recover` 中的触发条件
```csharp
&&profile.QuestTicketCooldowns.ContainsKey(10319239)
```
改为
```csharp
&&LegacyAllQuest110Tickets.Any(profile.QuestTicketCooldowns.ContainsKey)
```
并同步更新上方注释。

**保留不变的门槛**（不要放宽）：
- 角色 `Level >= 110`；
- 已三觉：`profile.Progression.GrowType >> 4 == 3`；
- 任务状态：`6413`、`12313` 均未完成且不在 `Active` 中；
- `12301`、`6420`、`6421`、`6422`、`6423` 均已 `Cleared`；
- 触发依据是实际成功使用过上述 19 张券之一留下的冷却记录，而不是“背包里有券”或“等级到了”。

**修复动作**（原逻辑已具备，不需要改）：
- 只补 `12313`、`6413` 两个完成标记；
- 对角色已学技能（含当前页、副页、已有决斗页）中 `OrdinarySp && QuestDiscount.QuestId==6413` 的技能，调用 `LocalSkillsRules.ApplyQuestEffects` 按 PVF 实际折扣退还已付 SP 差额；
- 随后 `RestorePage` 按 `FreeLevel` 自动提升等级（**所有职业**的二觉主动都会到规则允许的自动等级，不只阿修罗 243）；
- **不补发**卷轴物品 `10313702` 或其他实物奖励，不发 GM 邮件，不改货币；
- 第二次调用返回同一实例，幂等，不重复退款。

### 修复 C：普通任务完成（C34）后立即投影技能页
文件：`Server/src/Serve100.Host/Client110QuestsCommerceModule.cs`，`QuestHandler` 的 opcode 34 分支约 760–770 行。

原实现只在 `(awakening is not null || expertJob != 0)` 时（三觉奖励/副职业奖励）才 `LocalSkillsModule.ProjectAsync`；普通任务（12313 的 `AwakeningAward` 为 null、`ExpertJobAward` 为 0）即使带有 `SkillEffects`、`CascadeClear` 或升级，也不会在 ACK34 后重发技能页。结果是服务端已保存自动等级，客户端窗口仍显示旧值，直到重新选角入场恢复。修复：
```csharp
await SendAckAsync(context, 34, packet.Sequence, completeBody, token);

// 普通任务（如 12313 领悟者卷轴）完成时也可能发放永久技能折扣、级联清除折扣任务
// 或升级触发自动觉醒等级。原实现只在三觉/副职业奖励时重投影技能，导致服务端已保存
// 自动授予的二觉主动，客户端技能窗口仍显示 0，直到重新选角入场才刷新。
if (character is not null && awakening is null && expertJob == 0
    && (definition is { SkillEffects.IsEmpty: false } || definition is { CascadeClear.IsEmpty: false } || leveledUp))
    await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);
```
说明：
- 仅在 ACK34 之后发送，保持“先 ACK、后投影”的既有顺序；三觉/副职业分支已有投影，不重复发送。
- 投影的是已提交的 `outcome.Account.Selected`，不重新计算或修改存档。
- 仅对带技能效果、级联清除或升级的普通任务触发，避免无技能变化的任务多发 NOTI19。
- 这同时覆盖所有职业：任何职业手动完成 12313 都会走这条 C34 路径并立即收到 NOTI19。

### 如何核对这 19 张券名单
名单来自本仓库 PVF（`Script.pvf` 的 stackable 条目）中同时满足以下条件的可用模板：
- `[action type]` 为 `` `[all quest clear]` ``；
- `[minimum level]` 为 `110`。

本仓库实测映射（stackable 路径 → 券模板 ID）：
- 10319239、10334821、10336589、10339004、10339441、10347798、10350617：`stackable/103xxxxx/...`（商城/活动系 110 全任务券）。
- 490027364、490027729、490027958、490028235、490029399、490029508、490031532、490031651、490031840、490033276、490033539、490033795：`stackable/490xxxxxx/chn_*.stk`（490033795 即「完美的110级任务完成券」，`[all quest clear]`、`[minimum level] 110`、`[stackable type] [etc]`）。

明确**排除**（不要加入名单）：
- `490033796`：`[action type]` 不是 all quest clear（任意任务券/AnyQuest）；
- `490017395`：频道测试券；
- `10327587`、`490021624`：100 级全任务券（最低等级不是 110）。

> 新项目若 PVF 版本不同，应重新用只读资源解析核对 `[action type]` 与 `[minimum level]` 后再定名单；不要盲目沿用。名单保持 `uint`，因为存档 `QuestTicketCooldowns` 的键是券模板 ID（`uint`）。

---

## 四、调用链与生效时机（无需新增触发点）

旧档修复已挂在既有命令上，只要部署新服务端并让角色重新进入，就会自动执行：

1. **角色进入/选角后初始化**：`Server/src/Serve100.Host/Client110AssetsSkillsModule.cs` 约 190 行 `ProjectEntryAsync`，先 `LocalGameplayInitializeCommand`，再 `SubmitAsync(new LocalAutomaticAwakeningRecoverCommand())`；若返回 `Initialized` 会重新投影技能（`ProjectSkillsAsync`，发 NOTI 19）。
2. **选角后的技能模块初始化**：`Server/src/Serve100.Host/LocalSkillsModule.cs` 约 147 行，同样提交 `LocalAutomaticAwakeningRecoverCommand()`。
3. **实际执行**：`Server/src/Serve100.Game/LocalGameplayExecution.cs` 约 154 行处理 `LocalAutomaticAwakeningRecoverCommand`，调用 `LocalAutomaticAwakeningRules.Recover(account, skills, now)`；若结果与 `profile` 同一引用返回 `Unchanged`，否则以 `LocalGameplayStatus.Initialized` 形成带 `LocalAutomaticAwakeningRecovery` 证明的更新，走既有 prepared/COMMIT 流程保存并发布投影。
4. **切技能页时**：`LocalGameplayExecution.cs` 约 246 行 `LocalSkillStyleSwitchCommand` 分支也会先调用 `Recover`，再把恢复结果与切页结果合并保存（`SwitchCurrent` 记录在恢复证明里）。

因此新项目不需要另写登录钩子、数据库迁移或客户端发包；**只需把两处规则改对并部署服务端**。

---

## 五、修改清单（最小集合）

| 文件 | 改动 |
| --- | --- |
| `Server/src/Serve100.Game/LocalQuestTickets.Rules.cs` | 排序第二键由 `VerifiedPerfectAll110` 改为 `Kind==LocalQuestTicketKind.All` |
| `Server/src/Serve100.Game/LocalAutomaticAwakening.cs` | 新增 `using System.Collections.Frozen;`、19 张券 `LegacyAllQuest110Tickets`、`Recover` 触发条件改为 `Any(...ContainsKey)` |
| `Server/src/Serve100.Host/Client110QuestsCommerceModule.cs` | C34 完成后，对带技能效果/级联清除/升级的普通任务补发 `LocalSkillsModule.ProjectAsync`（约 760–770 行） |
| `Server/tests/Serve100.Tests/Client110HostM3Tests.cs` | 新增 `QuestSkillDiscountProjection` 用例及合成目录可选 `SkillEffects` |
| `Server/tests/Serve100.Tests/QuestTicketRuleTests.cs` | 新增 `AllTicketsKeepScrollBeforeStageThree` 用例与注册（约 22、284 行） |
| `Server/tests/Serve100.Tests/LocalGameplayRulesTests.AutomaticAwakening.cs` | 新增 `AutomaticAwakeningTicketRepair` 用例与注册（约 47、146 行） |
| `Docs/Modules/Quests.md` | 更新「110 级全任务券与二觉主动技能」一节，说明排序对所有全任务券/全职业生效、旧档恢复覆盖全部 110 全任务券、C34 后立即投影技能页 |

不需要改：客户端、启动器、PVF、数据库结构、协议编解码、其他技能模块。`LocalAutomaticAwakeningRules.Recover` 内原有的补标记、退 SP、`RestorePage`、`ValidatePlan` 均复用，未改。

---

## 六、定位方式（新项目若文件/行号不同）

按以下关键词搜索即可定位等价位置：

1. **全任务券排序**：在 `Server/src/Serve100.Game` 搜 `VerifiedPerfectAll110` 或 `AwakeningAward?.Stage==3`。找到按 `MinimumLevel` 排序候选任务的位置，把“仅认证券把三觉奖励排后”的条件改成“所有全任务券（`LocalQuestTicketKind.All`）把三觉奖励排后”。
2. **旧档修复触发**：在 `Server/src/Serve100.Game` 搜 `QuestTicketCooldowns.ContainsKey(10319239)` 或 `LocalAutomaticAwakeningRules`。找到 `Recover` 中同时检查 `GrowType>>4==3`、`Level>=110`、`6413/12313` 未清未接、`12301/6420..6423` 已清的条件，把单券判断替换为 19 张券集合的 `Any`。
3. **券分类与认证来源**：`Server/src/Serve100.Infrastructure/Resources/LocalQuestCatalog.Tickets.cs`（`Kind`、`VerifiedPerfectAll110` 解析）；`LocalQuestTicketResources.cs`（`VerifiedPerfectAll110` 判定，仅 10319239）。本修复不改这里，避免扩大范围。
4. **技能折扣来源**：`Server/src/Serve100.Infrastructure/Resources/LocalSkillCatalog.cs`（`QuestDiscount`）、`Server/src/Serve100.Game/LocalSkills.cs`（`ApplyQuestEffects`）、`LocalAutomaticAwakening.cs`（`FreeLevel`/`RestorePage`）。
5. **触发入口**：搜 `LocalAutomaticAwakeningRecoverCommand`（Host 两处入口）与 `LocalAutomaticAwakeningRules.Recover(`（Game 命令执行与切页两处）。

---

## 七、验证步骤（本仓库实际命令与结果）

### 7.1 构建与测试入口
在仓库根 `D:\DOF110\110cn` 下（新项目替换为自身根目录；dotnet 路径按本机实际，确保 `dotnet` 在 PATH 或用完整路径）：
```powershell
$env:PATH = "D:\DOF110\tools\dotnet;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File Server/Tool/Test-Source.ps1 -Root "D:\DOF110\110cn\Server" --case "All-quest tickets clear the second-awakening"
```
- `--case` 可按测试名子串匹配，可多次传 `--case`。
- 首次或源码变更会编译；已通过的匹配构建可复用。

### 7.2 本次已跑的定向回归（在本仓库提交 `1eab0ad` 上实测通过）
1. 单独排序用例：
   - 命令 `--case "All-quest tickets clear the second-awakening"` → `PASS All-quest tickets clear the second-awakening scroll before the third-awakening reward changes the stage`，断言 40。
2. 规则/资源/宿主相关组合：
   - `--case "quest ticket" --case "awakening" --case "DPL upper coupon" --case "Equipment slot manual candidates"` → `Tests 64/64 of 4472 available; assertions 2631` 全部 PASS（含本次两条新用例）。
3. 自动觉醒与固定觉醒组合：
   - `--case "automatic awakening" --case "fixed first awakening"` → `Tests 12/12`，断言 332 全部 PASS。
4. 另外跑过 `--case "Quest ticket" --case "DPL upper coupon" --case "Equipment slot manual candidates" --case "Verified all-quest ticket" --case "legacy 110 all-quest ticket repair"` → `Tests 25/25`，断言 626 全部 PASS。
5. Host 任务投影回归（追加修复 C 后实测）：
   - `--case "110CN Host C34 quest with skill discount effects"` → `PASS 110CN Host C34 quest with skill discount effects projects committed skills after ACK`，断言 4。
   - `--case "110CN Host M3" --case "110CN Host C34" --case "110CN Host C876" --case "110CN Host town unlock"` → `Tests 12/12 of 4473 available; assertions 235` 全部 PASS。

> 注意：`Test-Source.ps1` 的测试报告 `Server/artifacts/test-results/latest.json` 可能被后续构建或部署覆盖/清理；以终端 PASS 行为准，或重跑上述命令。不要声称跑过未执行的用例。

### 7.3 新增测试的要点（新项目可等价移植）
1. `QuestTicketRuleTests.AllTicketsKeepScrollBeforeStageThree`：
   - 合成阿修罗二觉→三觉结构：`12313`（`achievement`、`meet npc`、`AdvancementChain=4`、`CascadeClear=[6413]`、`Collisions=[6413]`、`Required=[[12301]]`）；`6423`（`achievement`、`meet npc`、`AdvancementChain=4`、`AwakeningAward=new(-1,-1,3)`、`Required=[[6422]]`）。
   - 角色 `Level=110`、`packed=0x24`（branch 4, stage 2），已清 `12301/6420/6421/6422`。
   - 循环 8 张券（490033795、490033276、490033539、10319239、10334821、490027364、490031840、10350617），只有 10319239 设 `VerifiedPerfectAll110=true`，其余为 `Kind=All` 普通券。
   - 断言：`Completed` 含 `12313` 与 `6413`；`GrowType==0x34`（升到三觉）；`Cleared[12313]==1`、`Cleared[6413]==1`。
   - 反例意义：旧实现下 6423 先升阶段，12313 会被跳过，断言失败；修复后全部通过。
2. `LocalGameplayRulesTests.AutomaticAwakeningTicketRepair`：
   - 合成 `AutomaticAwakeningCatalog()`（二觉主动 238、任务折扣 6413、二觉上限等）；老存档形态：`Level=110`、`GrowType=0x33`、`Skills=[new(238,2,7)]`（已付费学到 2 级）、`Cleared={12301,6420,6421,6422,6423}`、无 12313/6413、`QuestTicketCooldowns` 分别放 19 张券之一（值为 `123456789`）。
   - 对 19 张券逐一断言：修复后 `6413`、`12313` 完成标记为 1，238 等级 > 2；再次调用 `Recover` 返回同一实例（幂等）。
   - 负例：`490033796`、`490021624`、`10327587`、`490017395`、`490710141`、无记录（键 0 不写入），修复后不得出现 6413/12313，238 等级仍为 2。
   - 额外断言修复后 `6420`/`6423` 仍已完成、6413/12313 不在 `Active` 中（不补发、不改流程）。
3. `Client110HostM3Tests.QuestSkillDiscountProjection`：
   - `Harness.CreateAsync(LocalEntryPhase.TownReady, skillDiscountQuest: true)`：合成目录中任务 3145 带 `SkillEffects=[new LocalSkillQuestEffect(0,1,true,false)]`（模拟 12313 的折扣效果）。
   - 派发 C34 完成任务 3145，断言返回 `Client110QuestsCompleted`；`Sent` 中存在 `Class 1 Opcode 34` 的 ACK，且其之后存在 `Class 0 Opcode 19`（NOTI19）技能投影；N561 仍在 ACK 之后。
   - 修复前：仅三觉/副职业奖励才发 N19，此用例找不到 Opcode 19 而失败；修复后通过。

### 7.4 静态复核建议（可选）
- `git show --stat 1eab0ad` 核对修改面仅上述 5 个文件。
- 若要证明旧代码确实失败：可在独立分支/worktree 把 `Kind==LocalQuestTicketKind.All` 改回 `ticket.VerifiedPerfectAll110`，跑排序用例应失败；再恢复修复。不要在脏工作树或玩家运行中的服务端上做。
- 若要验证修复 C 的旧行为：临时去掉 C34 分支中新增的 `LocalSkillsModule.ProjectAsync`，新用例 `QuestSkillDiscountProjection` 会因 `Sent` 中缺少 ACK 之后的 `Class 0 Opcode 19` 而失败；恢复后通过。

---

## 八、部署与旧档恢复步骤（本仓库实际做法，新项目按自身入口）

1. **确认现有进程归属**：只处理本仓库/本机 `D:\DOF110\110cn` 的服务端与 MySQL，核对完整路径、PID、命令行；不要动其他目录的同名进程。
2. **部署构建**：本仓库使用快速编译并原子部署（仅编 Host 及其依赖，不编测试）：
   ```powershell
   $env:PATH = "D:\DOF110\tools\dotnet;$env:PATH"
   $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tool/Build-LocalCandidate.ps1 -Root "D:\DOF110\110cn" -Fast
   ```
   - 成功后 `Server/runtime/installed-source.json` 的 `HostSHA256` 更新为新产物哈希（本次为 `2D08FA5060F48DDBBAF5BF781B7FA4B0408294106C7084305E396F4E97136BD3`，`BuildMode=ServerOnly`）。
   - 脚本要求旧服务端已停止，否则拒绝部署；失败会回滚旧产物。候选与回滚保留在 `Work/LocalBuilds/`。
3. **启动**：本仓库 `一键启动服务器.bat` 会依次启动 MySQL(3306)、Host(28001/28019)、网关(7443)、GM 管理台(17871)。
   - 若服务本来在运行，先 `一键关闭服务器.bat`（会停 GM 台、网关、Host、MySQL）。
   - 本次启动时 GM 管理台 17871 因本机 PowerShell 5.1 环境变量 `NO_PROXY`/`no_proxy` 大小写重复导致 `Start-Process` 报参数错未起来；**与本次修复无关**，MySQL/Host/网关均正常。新项目遇到时清理重复环境变量或单独启动 GM 台即可。
4. **验证部署版本**：`Server/runtime/next-ready.json` 的 `ProcessId`、`HostSha256` 应与 `installed-source.json` 一致；端口 28001 由新 Host 监听。
5. **触发旧档恢复**：让角色（例如「约里克」）**重新登录/重新选角进入**，或切换一次技能页。入口自动提交 `LocalAutomaticAwakeningRecoverCommand`，`Recover` 命中后会：
   - 存档写入 `12313`、`6413` 完成标记；
   - 按实际折扣退 SP 并把**所有职业**的二觉主动提到自动等级；
   - 通过既有事务保存并投影（NOTI 19 / 技能列表），**不需要 GM 命令，不需要手动 UPDATE 数据库**。
6. **验收项（游戏内由用户确认，代码测试不代表 UI 已验）**：
   - 所有职业已三觉角色：重新登录后打开技能窗口，各职业二觉主动技能出现且等级符合规则（110 级三觉无契约自动上限 6 级；有契约按 `FreeLevel` 规则加）。具体技能 ID 以各职业 PVF `.skl` 的 `[sp discount quest] 6413` 与 `[awakening] 2` 声明为准；例如阿修罗是 243，魔枪士（job 13）按分支分别对应 66/62/110/114，不能只看阿修罗一个技能。
   - 手动接受并完成 12313 的新角色（如用每月支援升到 110 后完成卷轴）：ACK34 之后立即收到 NOTI19，技能窗口当场出现二觉主动，不需要重新选角。
   - 技能窗口不再拦截；不能手动退款降到自动等级以下（客户端原有行为）。
   - 重复登录不重复退款；其他任务/物品/货币无变化。
   - 其他未受影响的角色/职业不应被改动。

---

## 九、风险、边界与常见坑

1. **只改服务端规则**：本修复没有修改客户端、PVF、协议；若目标项目版本中 12313/6423/6413 的 ID 或 PVF 声明不同，必须先按 PVF 重新核对任务链与 `[sp discount quest]`，不能盲目照搬 ID。
2. **不要扩大券名单**：仅 `[action type] [all quest clear]` 且 `[minimum level] 110` 的可用券才写入冷却记录并触发旧档修复；任意任务券、100 级券、频道测试券、GM 测试券都不应纳入，否则会误补任务标记。名单在 `LocalAutomaticAwakening.cs` 中是私有的，测试通过反射/同项目行为覆盖，不要在别处复制一份。
3. **不要放宽 `Recover` 门槛**：必须同时满足 110 级、三觉、有全任务券用券记录、6413/12313 均未清未接、12301 与 6420–6423 已清。否则可能给未用券角色凭空补任务或重复退 SP。
4. **幂等**：`Recover` 第二次执行应返回同一实例（`ReferenceEquals(restored, again)`），不要改成每次重新构造或重复退款。
5. **C# 语言版本**：集合表达式 `[...]` 在旧语言版本可能报 `CS9176`，使用 `new uint[]{ ... }.ToFrozenSet()` 并显式 `using System.Collections.Frozen;`。
6. **测试断言 API**：本仓库测试框架的 `Check.Equal` 没有 3 参数重载；带消息断言用 `Check.True(condition, "message")`。新项目若测试框架不同，按自身断言写。
7. **数据保护**：全程不 `git add` 玩家库、运行日志、抓包或本机配置；不向远端推送（除非用户明确要求）。只提交本次修改的文件。
8. **提交约定**：标题 `[任务] 修复 110 全任务券跳过二觉卷轴导致二觉主动技能无法获得`，正文中文说明根因、两处修复、名单与测试。本次提交为 `1eab0ad`（仅在本地，未推送）。
9. **不要把 GM 管理台启动告警误判为修复失败**：本次环境 `NO_PROXY/no_proxy` 大小写重复是 PowerShell 5.1 `Start-Process` 的环境问题，不影响 28001 Host、7443 网关、3306 MySQL 的部署与恢复逻辑。

---

## 十、交付清单（新项目照做即可）

- [ ] 只读核对目标角色：110 级、三觉、6413/12313 缺失、12301 与 6420–6423 已清、`QuestTicketCooldowns` 有 110 全任务券记录（如 490033795）。
- [ ] 只读核对 PVF：12313/6413 的 `[check skill on clear]` 覆盖全 17 职业共 196 条 `sp discount`（各职业二觉主动 `.skl` 的 `[sp discount quest] 6413`）；12313 要求二觉、`[casecade clear] 6413`；6423 奖励 stage 3；重新核对 19 张 `[all quest clear]` 且 `[minimum level] 110` 券名单。
- [ ] 修改 `LocalQuestTickets.Rules.cs` 排序键为 `ticket.Kind==LocalQuestTicketKind.All && q.AwakeningAward?.Stage==3`。
- [ ] 修改 `LocalAutomaticAwakening.cs`：加 `using System.Collections.Frozen;`、19 张券 `LegacyAllQuest110Tickets`、`Recover` 条件改为 `Any(...ContainsKey)`。
- [ ] 修改 `Client110QuestsCommerceModule.cs`：C34 完成且 `awakening is null && expertJob==0` 时，对 `SkillEffects`/`CascadeClear` 非空或 `leveledUp` 的任务补发 `LocalSkillsModule.ProjectAsync`。
- [ ] 新增/移植三条回归测试（排序、旧档恢复、C34 后技能投影）并全部通过；对旧逻辑能复现失败、新逻辑通过。
- [ ] 更新 `Docs/Modules/Quests.md` 对应行为说明（以及需要时的模块文档）。
- [ ] 本地 `git commit`，只提交本任务文件；不推送。
- [ ] 部署新 Host，核对 `installed-source.json` / `next-ready.json` 哈希与 PID；重启后让角色重登触发自动恢复。
- [ ] 游戏内验收二觉主动技能已出现且等级正确、可正常使用；未实际观察的 UI 行为如实标注待验。
