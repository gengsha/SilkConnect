# 02-abilities-crests · 能力、纹章与原生授予时机 扫描报告

- run-id：20261130T153814Z-4b8e2d15
- 扫描时间（UTC）：2026-11-30T15:38:14Z 起，2026-12-01 完成静态整理
- 范围：静态扫描；运行时未执行
- 本轮仓库资料/脚本身份：见 result.json 的 `repository_inputs`（ProgressCatalog.cs `1D4E09B5…`、UnlockProgress.cs `935283D1…`、ProgressRuntime.cs `3957B5E2…` 等）
- result.json：`E:/projects/SilkConnect/docs/game-scan-prompts/results/02-abilities-crests/20261130T153814Z-4b8e2d15/result.json`
- raw 目录（本地、Git 忽略）：`E:/projects/SilkConnect/artifacts/game-scans/02-abilities-crests/20261130T153814Z-4b8e2d15/`

## 目标与输入身份

| 项 | 实测值 | 来源 |
| --- | --- | --- |
| 安装路径 | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` | 本轮实际读取 |
| gameVersion | 1.0.30000 | 本机 `Hollow Knight Silksong_Data/globalgamemanagers` 实际读取（SHA-256 `6B68A9CAFD0856EFC8357AF92F939E80564C361F77FB2C61AB067BB59356DA49`，偏移 1828 命中 `1.0.30000`） |
| Steam build | 22479045 | `E:/SteamLibrary/steamapps/appmanifest_1030300.acf` |
| Unity | 6000.0.50f1-uum-100966-branch1 | `Hollow Knight Silksong_Data/globalgamemanagers` |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | 实际哈希 |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | Cecil |
| baseline_match | true | 哈希与 MVID 均与 `scripts/game-target.json` 一致 |

版本与输入证据：`02-abilities-crests:env0004` 直接读取 `globalgamemanagers`（SHA-256 `6B68A9CA…`，偏移 1828 的字符串 `1.0.30000`）；`env0001` 为程序集哈希/MVID，`env0002` 为 Steam build 与 Unity 版本，`env0003` 为共享索引。

共享索引按只读方式使用并复核了 SHA-256：`scenes-22479045.sqlite`（590 场景，`7B02B759…`）、`fsm-states-22479045.sqlite`（248,569 状态，`3978CF9A…`）、`scene-strings-22479045.sqlite`（9,189,596 行，`B5985117…`）。meta 的 `errors` 均为空。证据：`02-abilities-crests:env0001`、`env0002`、`env0003`。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 永久能力/丝技能/纹章及纹章开槽/临时状态条目 | 23 | 23 | 0 | 0 | 完整；候选集合见 `unlocks.csv` 与 `items` |
| PlayerData 能力/技能/纹章候选布尔字段（Cecil） | 189（匹配名模式） | 189 导出 | 0 | 0 | 导出到 raw；其中 17 个标记进入逐项 scene-string 扫描 |
| scene-string 精确命中 | 273 行 / 227 对象 | 273 | 0 | 0 | 17 个标记全部返回；最大单标记 51 行，无上限截断 |
| FSM action 归因（typetree） | 69 个对象 | 69 | 0 | 0 | `fsm-classify-errors.json` 为空 |
| CIL FieldRefs | 24 个字段 | 24 | 0 | 0 | 每字段 `-Limit 2000`，全部 `truncated=false` |
| 纹章类型枚举 | 8 个 `GlobalEnums.CrestType` | 8 | 0 | 0 | 含 Hunter/Reaper/Wanderer/Warrior/Witch/Toolmaster/Spinner/Cloakless |

`candidates_discovered = processed + failed + deferred = 23`，`records_emitted = 23`，`complete=true`。`records_emitted` 与候选数一致；额外的支撑字段（`hasSilkSpecial`、槽位、临时纹章字段）作为 `items[].facts` 证据，不另计候选。未纳入：地图/交通/图钉/工具 `Unlocked*`（03、08）、高跳与潜水钟完整路线（06）、物品费用与工具替换链全量目录（08）、运行时动态拼接的字符串。

## 已确认事实与证据

### 1. 六丝技能

| 标记 | 原生授予点 | 写入形态 | 证据 |
| --- | --- | --- | --- |
| `hasNeedleThrow`（Silk Spear） | `Mosstown_02` / pathId `12565` / `Shrine Weaver Ability` / FSM `Inspection` / 状态 20 `Set Silkspear` | 状态 20 把标记赋给局部 String 变量，状态 12 `End` 执行 `SetPlayerDataBool` + `ReportToolUnlocked` + `hasSilkSpecial`，状态 31 `Set Finished` 执行 `SaveGameV2` | `02-abilities-crests:g01` |
| `hasThreadSphere`（Thread Sphere） | `Greymoor_22` / `6406` / 同一神龛 / 状态 23 `Set Silk Sphere` | 同上；`Ability` 枚举=2 | `g02` |
| `hasSilkCharge`（Silk Charge） | `Crawl_05` / `10537` / 同一神龛 / 状态 24 `Set Silk Dash` | 同上；`Ability` 枚举=4 | `g03` |
| `hasParry`（Parry） | `Organ_01` / `20128` / `Phantom` / FSM `Control` / 状态 93 `UI Msg` | 直接 `SetPlayerDataBool hasParry` + `defeatedPhantom` + `SpawnSkillGetMsg`；无神龛 | `g04` |
| `hasSilkBomb`（Silk Bomb） | `Memory_First_Sinner` / `8970` / `Memory Control` / 状态 16 `Get Rune Bomb` | 直接写 `hasSilkBomb`；`Slab_10b` / `3712` 的 `Shrine First Weaver NPC` 以 `Ability=8 (RuneBomb)` 选择分支并进入记忆 | `g05` |
| `hasSilkBossNeedle`（Silk Boss Needle） | `Cradle_03_Destroyed` / `4867` / `Silk Needle Spell Get` / 状态 13 `End` | 直接 `SetPlayerDataBool hasSilkBossNeedle` + `ReportToolUnlocked` | `g06` |

关键机制：丝技能/移动能力共用的 `Shrine Weaver Ability` 模板在同一对象内含全部能力分支。必须读 `fsm.variables.enumVariables` 的 `Ability`（`GlobalEnums.WeaverSpireAbility`）才能确定该场景实际授予哪一项，不能仅凭字符串命中判断。枚举映射（Cecil）：Silkspear=0、Sprint=1、SilkSphere=2、Walljump=3、SilkDash=4、HarpoonDash=5、Needolin=6、SuperJump=7、RuneBomb=8。CIL 直接字段访问为 0 次（六丝技能全部通过 FSM `SetPlayerDataBool`/字符串访问）；这不能证明无写入，FSM 证据已覆盖。

### 2. 六个基础纹章与临时纹章

`Crest Get Shrine` 模板同样包含全部分支；`Crest Type`（`GlobalEnums.CrestType`）选择实际分支，`UnlockCrest` 的 `Crest Object` 是外部 `ToolCrest` PPtr。

| 纹章（ProgressId） | 授予场景/对象/状态 | CrestType | ToolCrest PPtr pathId | 证据 |
| --- | --- | --- | --- | --- |
| Wanderer（CrestWanderer） | `Chapel_Wanderer` / `9529` / 状态 5 `Wanderer` → 21 `Crest Change` | 2 | `5788453860600060951` | `g07` |
| Reaper（CrestReaper） | `Greymoor_20c` / `11130` / 状态 4 `Reaper` | 1 | `4317158447965344822` | `g08` |
| Warrior/Beast（CrestBeast） | `Ant_19` / `14975` / 状态 6 `Warrior` | 3 | `1937123653103864116` | `g09` |
| Toolmaster（CrestArchitect） | `Under_20` / `4210` / 状态 8 `Toolmaster` | 5 | `455281690579697454` | `g10` |
| Spell/Shaman（CrestShaman） | `Tut_05` / `6056`（`Tut_04` / `4989` 同型） / 状态 9 `Spinner` | 6 | `1070944708740162358` | `g11` |
| Witch（CrestWitch） | `Belltown_Room_doctor` / `560` / `Doctor Fly` / 状态 18 `Crest Change` | 无本地枚举 | `-6732603067074693041`（与 `Ant_19` 状态 7 `Witch` 的 PPtr 相同） | `g12` |

纹章读取者（`GetIsCrestUnlocked` / `CheckIfCrestEquipped`）不按 PlayerData 布尔字段出现，无法逐纹章映射，代表性位置：各 `Crest Get Shrine` 的 `Check Unlocked` 自检；`Ant_20`/`Bonegrave`/`Greymoor_20b` 的 `Chapel Door Control`；`Ant_19`/`Chapel_Wanderer`/`Greymoor_20c`/`Under_20` 的 `Music Control`；`Under_17` 的 `Architect NPC` 与 `Architect Shrine Door`；`Weave_10` 的 `Crest Upgrade Shrine`（`CountCrestUnlockPoints`）。这些读取者按纹章对象/条件判断，具体分支仍需运行时确认（`env0003`）。

补充：`PlayerData.SetupNewPlayerData` 默认解锁 `ToolCrest "Hunter"`；`GlobalEnums.CrestType.Spinner` 的资产名在 `HeroController.IsShamanCrestEquipped` 中以 `ldstr "Spell"` 读取，故 CrestType=6 对应 ProgressCatalog 的 `Spell`，枚举名与资产名不同（derived）。`ToolCrest.Unlock()` 会递归解锁 `previousVersion`、复制槽位并写入 `ToolCrestsData/Data.IsUnlocked`（`il0003`）。

临时纹章：`Slab_16` 的被捕流程暂存/恢复 `Cloakless`（状态 `Return to Cloakless`，PPtr `5587408546623100964`）；`Shellwood_25b` 的诅咒序列装备 `Cursed`（PPtr `-7913772844581392707`）；`Memory_Red`/`Tut_05` 用 `AutoEquipCrestV3` 临时演示纹章。恢复逻辑在 `PlayerData.OnBeforeSave`：若 `IsCurrentCrestTemp`，把 `CurrentCrestID` 还原为 `PreviousCrestID`、清空 `PreviousCrestID` 与临时标志并广播装备变化；`Slab_16` 另有 Cloakless 交换分支（`il0001`、`il0007`）。

### 3. 移动能力与原生门槛

| 标记 / ProgressId | 原生授予点 | 枚举/前置 | 证据 |
| --- | --- | --- | --- |
| `hasDash`（SwiftStep） | `Bone_East_05` / `9700` / 状态 26 `Set Sprint` → 12 `End` | Ability=1 | `g13` |
| `hasWalljump`（ClingGrip） | `Shellwood_10` / `10756` / 状态 25 `Set Walljump` → 12 `End` | Ability=3 | `g14` |
| `hasSuperJump`（SilkSoar） | `Abyss_08` / `8890` / 状态 32 `Set Super Jump` → 12 `End` | Ability=7；剧情门槛由 06 负责 | `g15` |
| `hasHarpoonDash`（Clawline） | `Under_18` / `10757` / `Shrine Weaver HarpoonDash` / 状态 13 `End` 直接写；另 `10299` 以 Ability=5 为同型神龛 | 无本地前置标记 | `g16` |
| `hasDoubleJump`（FaydownCloak） | `Peak_08b` / `8413` / `DJ Get Sequence` / 状态 15 `Break Tuning Fork` 直接写 | 状态 33 读取 `hasNeedolin`，为 FALSE 时取消对话；即针琴是前置 | `g17`、`g18` |
| `hasNeedolin`（Needolin） | `Belltown_Shrine` / `5979` / `Spinner Boss` / 状态 148 `Final Bind Burst` 直接写；`Memory_Needolin` / `8410` 状态 9/10、`Memory_First_Sinner` / `8970` 状态 9、`Tut_05` / `5984` 状态 9 为记忆回放写入 | Spinner/Widow 首胜 | `g18` |

故事读取点：`hasSuperJump` 由 `Dock_12`（Ballow 对话）、`Room_Diving_Bell`（Travel Sequence）、`Abyss_03`（Diving Bell States）、`Peak_07`、`Room_Forge` 等读取；`hasNeedolin` 由 `Belltown_Shrine` 的 `Boss Scene` 状态 13 读取，决定进入原生针琴任务分支还是 “Already Has Needolin”，以及 `Peak_08b` 的双跳前置、`Memory_Needolin`、`Room_Caravan_Interior_Travel`、`Greymoor_15b`；`hasDoubleJump` 控制 `Peak_01` 危险复活点、`Greymoor_06` 临时方块、`Coral_42` 偷窃者、`Bone_East_14` 拟态等。逐条读取者见 `grant-readers.csv`。

### 4. 现有目录未覆盖的永久能力

| 标记 | 原生授予点 | 说明 | 证据 |
| --- | --- | --- | --- |
| `hasBrolly`（推断 Drifter's Cloak） | `Bone_East_Umbrella` / `604` / `Seamstress` / 状态 16 `Msg` | `HeroController.CanFloat` 读取；资产名未从本地化字符串确认 | `g19` |
| `hasChargeSlash` | `Room_Pinstress` / `1211` / `Pinstress Interior Ground Sit` / 状态 11 `Save` | 蓄力斩；现有目录未登记 | `g20` |
| `hasNeedolinMemoryPowerup` | `Tut_04` / `4672` / `Snail Shamans Set` / 状态 38 `Update Quest` | 深记忆区域读取（Ant_Queen、Clover_01、Coral_Tower_01、Shellwood_11b、Song_Enclave） | `g21` |

### 5. 纹章永久升级、纪念盒开槽与槽位数据

- `Weave_10` / `3166` / `Crest Upgrade Shrine`：状态 7/54 用 `UnlockCrest` 解锁两个升级版 `ToolCrest`（PPtr `6705178508534042444`、`-6288622698014856631`），状态 16/17 开额外浮空槽（`UnlockedExtraBlueSlot`/`UnlockedExtraYellowSlot`），状态 18 设置 `HasBoundCrestUpgrader`。证据 `g22`、`il0003`。
- 开槽持久化在每纹章的 `ToolCrestsData/Data/Slots[i].IsUnlocked`，不是 PlayerData 全局布尔；`InventoryToolCrestSlot/<UnlockHoldRoutine>d__139` 在动画结束时写 `SlotData.IsUnlocked=true` 并调用 `CollectableItem.Take(1)` 消耗 `SlotUnlockItem`（Crest Socket Unlocker）。证据 `il0004`、`il0005`、`w0018`。
- `Crest Socket Unlocker` 的 20 个世界拾取点各有独立 `PersistentBoolItem` 标记（ProgressCatalog `Pickups`），物品计数由 `CollectableItemManager` 管理，不是 PlayerData 布尔。槽位选择属于本地纹章数据；共享开槽来源不等于共享槽位选择。

### 6. CIL 直接访问概况

`Read-GameIL -FieldRefs` 只找到少量直接读写：

- 写：`PlayerData.GetAllPowerups` 直接置 `hasDash`、`hasBrolly`、`hasWalljump`、`hasDoubleJump`（调试/全能力路径，不是正常授予）；`SetupNewPlayerData` 写 `ToolEquips`/`ExtraToolEquips`；`ToolCrest.Unlock`、`UnlockHoldRoutine`、`ToolItem.Unlock` 写各类 `IsUnlocked`；`GameManager.FixUpSaveState`/`PlayerData.OnBeforeSave`/`ToolItemManager.SetEquippedCrest` 写 `CurrentCrestID`/`PreviousCrestID`/`IsCurrentCrestTemp`。
- 读：`HeroController`（`CanDash`、`CanDoubleJump`、`CanSuperJump`、`CanWallJump`、`HasNeedolin`、`HasHarpoonDash`、`CanFloat`、`CanNailCharge`）、`GameManager.TimePasses`、`PlayerData.CountGameCompletion`、`MazeController.LinkDoors` 等。
- 六个丝技能的直接字段引用为 0，说明它们只经 FSM/字符串路径写入；`hasParry`/`hasSilkBomb`/`hasSilkBossNeedle` 同样为 0。

## 与现有实现的差异

| 项目 | 现有实现 | 原生事实 | 状态 |
| --- | --- | --- | --- |
| 六丝技能 | `ProgressCatalog.Unlocks` 六项，`UnlockProgress.TryGrant` 直接 `SetPlayerDataBool`，前三项同时置 `hasSilkSpecial` | 神龛 `Set <skill>` + `End` 写标记/`hasSilkSpecial` + `Set Finished` 自动保存 | 已实现；协议 14 仅实测 Silk Spear（丝之矛）与 Reaper 纹章，其余丝技能仅资格/回执覆盖 |
| 六基础纹章 | `Unlocks` 六项，`crest.Unlock()`，要求 `IsBaseVersion` | 神龛 `UnlockCrest` + `AutoEquipCrestV2` + `ShowToolCrestUIMsg`；CrestType/PPtr 与目录一致 | 已实现；仅 Reaper 实测 |
| SwiftStep/ClingGrip | `MovementAbilities` 直接写 `hasDash`/`hasWalljump` | 神龛枚举分支 + `End` 写 | 已实现并实测（协议 17） |
| SilkSoar | `GatedAbilities` 只记资格，等原生授予 | `Abyss_08` 神龛枚举 7 | 已实现并实测（协议 16） |
| Clawline | 同上 | `Under_18` 专用神龛直接写 | 已实现并实测（协议 18） |
| FaydownCloak | 资格 | `Peak_08b` 调音叉，前置 `hasNeedolin` | 已实现；完整互动待验（协议 18） |
| Needolin | 资格 | `Belltown_Shrine` Spinner Boss 写；多处记忆回放写 | 已实现；完整互动待验（协议 18/TODO） |
| Drifter's Cloak / Charge Slash / Needolin memory powerup | 未登记 | 均有永久字段和原生授予点 | 目录缺项，是否属于“所有能力”待决策 |
| 纹章永久升级 | 未登记升级版共享 | `Weave_10` 两个升级 PPtr + `previousVersion` 链 | 未接入 |
| 纪念盒开槽 | 仅登记 20 个来源拾取 | 每纹章 `SlotData.IsUnlocked`；消耗 `SlotUnlockItem` | 来源已实现，开槽选择按 TODO 保持本地 |
| 临时纹章（Cloakless/Cursed） | `UnlockProgress.CanApplyRemote` 阻止 `IsCurrentCrestTemp`/Cloakless/Cursed 的远程授予 | 原生 `OnBeforeSave` 还原 | 已防护；仍需实机确认 |

`GatedAbilityProgress` 只写资格回执，不提前写原生字段；与本轮静态事实一致。`UnlockProgress.CanApplyRemote` 排除记忆场景与临时纹章，也与 `Memory_Red`/`Slab_16` 的本地剧情装备一致。现有实现没有按场景检查“神龛是否已到可授予阶段”；对无门槛神龛这是可接受的，但对 `hasDoubleJump`（需 Needolin）与 `hasNeedolin`（需 Spinner 首胜）必须先保留资格。

## 静态推导与假设

- 神龛分支由 `Ability`/`Crest Type` 枚举选择：`derived`。依据是同一对象内 `Set <ability>` 状态、状态 19 `Check Type` 的枚举比较与转移，以及每个场景的枚举默认值（如 Bone_East_05 `Ability=1` 对应 `Set Sprint`/`hasDash`）。
- `CrestType=6` 的资产名为 `Spell`：`derived`。依据 `HeroController.IsShamanCrestEquipped` 的 `ldstr "Spell"` 与 `CrestType` 枚举无 `Shaman` 项。
- Doctor 授予 Witch：`derived`。Doctor 的 `Crest Object` PPtr 与 `Ant_19` 的 `Witch` 分支 PPtr 完全相同。
- `hasBrolly` = Drifter's Cloak：`inferred`。仅由 `HeroController.CanFloat` 与 Seamstress 授予推断，未找到资产名/本地化键。
- `hasSilkBomb` 的 `Slab_10b` 与 `Memory_First_Sinner` 两段关系：`inferred`。`Slab_10b` 用 `Ability=8` 选择 RuneBomb，直接写只出现在 Memory_First_Sinner 状态 16；具体转场事件未逐帧追踪。
- `hasNeedolin` 的 `Belltown_Shrine` 写入：`observed`。Spinner Boss 状态 148 `Final Bind Burst` 在 `SetPlayerDataBool` 列表中包含 `hasNeedolin`；记忆场景的写入视为回放/冗余授予。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| U01 | Weave_10 两个升级版 ToolCrest 的资产名 | `g22`、`il0003` | 只有 PPtr pathId，资产在外部 CAB | 加载 `CAB-2e432c29f721c3f93f86002939e25346` 按 pathId 解析 |
| U02 | Spell 纹章实际由 Tut_04 还是 Tut_05 授予 | `g11` | 两场景均有 CrestType=6 神龛；激活状态/运行分支未验 | 检查两场景对象 active 与运行时交互 |
| U03 | Crest Socket Unlocker 计数的保存结构 | `il0004`、`il0005` | 计数由 CollectableItemManager 而非 PlayerData 布尔管理 | 枚举 CollectableItemManager 序列化字段 |
| U04 | 是否存在反射/动态字符串读写 | `env0001` | 字面量/FSM 之外无法排除 | 运行时 hook `GetBool/SetBool` 或 IL 扫描计算字符串 |
| U05 | `hasBrolly` 是否确为 Drifter's Cloak | `g19` | 无资产名/本地化证据 | 解析 Seamstress 奖励资产与本地化键 |
| U06 | Slab_10b 与 Memory_First_Sinner 的先后关系 | `g05`、`g06` | 只看到两处选择/写入，无逐事件转场 | 追踪 First Weaver 交互后的 SceneTransition/FSM 事件 |
| U07 | `hasNeedolinMemoryPowerup` 是否影响战斗/移动 | `g21` | 读取者主要是深记忆区域 | 枚举全部消费者与深记忆控制器 |

待决策（`policy_questions`）：

| ID | 问题 | 选项 |
| --- | --- | --- |
| P01 | Drifter's Cloak、Charge Slash、Needolin memory powerup 是否纳入共享能力？ | 纳入 / 保持本地 / 仅共享资格 |
| P02 | Crest Socket Unlocker 是否按来源共享，槽位由各档选择？ | 共享来源+本地选槽 / 连槽位一起共享 / 本地 |
| P03 | Weave_10 的纹章永久升级是否共享？ | 共享升级版 / 仅基础款 / 本地 |
| P04 | Cloakless/Cursed 临时纹章是否确认仅本地？ | 确认 / 仅视觉 / 未定 |

## 待实机的最小场景

全部为 `not_run`；按 `AGENTS.md` 用隔离档和原生入口。

| 用例 | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| R01 丝技能异地对齐 | 房主有 Silk Spear；客机无 | `Mosstown_02` 神龛 | 技能可用、神龛显示已收集、无重复弹窗、`hasSilkSpecial=true` |
| R02 Parry | 房主击败 Phantom | `Organ_01` | 客机收到 Parry 后 Boss/技能状态一致 |
| R03 Rune Bomb | 房主完成 First Sinner | `Slab_10b` First Weaver → `Memory_First_Sinner` | `hasSilkBomb` 只写一次，记忆不错误重放 |
| R04 Needolin | 客机未击败 Spinner | `Belltown_Shrine` | 不跳过原生针琴任务分支；`hasNeedolin` 在原生点写入 |
| R05 二段跳 | 客机有 Needolin、无二段跳 | `Peak_08b` 调音叉 | 双跳只授予一次，Peak 门/危险点同步 |
| R06 高跳资格 | 客机未首次下潜 | `Room_Diving_Bell` → `Abyss_08` | 不提前写 `hasSuperJump`；首次下潜路线不变 |
| R07 开槽 | 客机有额外纪念盒来源 | Crest Upgrade Shrine UI | 只开所选纹章一个槽，物品消耗一次，其他纹章不变 |
| R08 临时纹章 | 客机在 `Slab_16` 被捕 | `Slab_16` | 读档后 `CurrentCrestID` 正确、临时标志清除、装备取回 |

## 可复现命令与原始输出

私有脚本（均先经 `scripts/Test-ScriptSyntax.ps1` 检查）：

| 脚本 | 用途 |
| --- | --- |
| `artifacts/game-scans/02-abilities-crests/20261130T153814Z-4b8e2d15/scripts/Export-PlayerDataFields.ps1` | Cecil 导出 PlayerData 1,359 字段与 Crest 相关类型 |
| `.../scripts/Scan-FieldRefs.ps1` | 23 个字段的 CIL FieldRefs |
| `.../scripts/Dump-KeyIL.ps1` | OnBeforeSave/SetupNewPlayerData/ToolCrest.Unlock 等关键方法 |
| `.../scripts/dump_flag_rows.py` | 17 个标记的 scene-string 全量行 + 索引 join |
| `.../scripts/inspect_objects.py`、`inspect_crest_objects.py` | 神龛/纹章对象 typetree 摘要 |
| `.../scripts/classify_fsm_params.py` | 逐状态 action 归因，生成 `grant-readers.csv` |
| `.../scripts/build_deliverables.py` | 生成 `result.json` 并自检证据引用 |

命令与退出码见 result.json `commands`（9 条，全部 `exit_code=0`）；UTC 取自各 raw 输出文件的实际 mtime。关键 raw 文件：

| 文件 | 字节 | SHA-256 |
| --- | --- | --- |
| `raw/playerdata-fields.json` | 789,218 | `F738F18724B186B55E1B10A2DA8A035048FC693A54E5DFC98DEF93CCE8F017A4` |
| `raw/flag-rows.json` | 71,004 | `F8CCB95E04C29C9C1214DA20A81A70B15792FF2A8763BE0FE10A38EFE8D136B0` |
| `raw/enriched-flag-rows.json` | 135,371 | `94D19447522128AF9CAE760788010CE36CAB3EAD9B2192DD8CB9F21D1139B8A2` |
| `raw/object-fsm-summaries.json` | 12,673 | `C52F9D0850A84EEE3B961A08E4D28F66F7327E124523A0BDD0794CC759E8FEF2` |
| `raw/crest-objects.json` | 4,505 | `4229136361E49F2B082A538D6A3DE98BFEF5F676D53567CF29172097793E7E12` |
| `raw/fieldrefs-summary.json` | 7,489 | `FA3FE0AA074C2AB69E9A48F0DDFDA58FD5665290C8E2FADEDD77BF493DD14017` |
| `raw/il-PlayerData.OnBeforeSave.json` | 2,488 | `7945BE597CA8EC7C20F92EDA7A79AF0CB9CD94EC7373D388B850C235BB4EC0A4` |
| `raw/il-UnlockHoldRoutine.json` | 11,180 | `A3D95B61FF990875758BBC074D2D44112FBA2DC14260243E009F852202FF68DB` |
| `result.json` | 557,980 | `443C9E0E868454AF0930F27C2DC76330AAB741551C0B6B9BC38D9020C8E14E97` |
| `unlocks.csv` | 28,678 | `AED3BD449AE6475C74C795AD3345BBD237CB8F9B8B1C6DFB32379DACD6C3D0CD` |
| `grant-readers.csv` | 51,740 | `85C6E77E3A8C6C1CA4032315A5BD731AF4669035FCBFE1BA1F450444C8DE8247` |

## 自检

- `result.json` 可被 Python `json.load` 解析；`items` 23、`evidence` 405、`raw_manifest` 48、`commands` 9。
- 405 个 `evidence_id` 全部可解析，且全部被 `items/unknowns/policy_questions/runtime_cases/target.version_evidence_ids` 引用；无悬空、无未引用。
- `unlocks.csv` 数据行 23，与 `items` 数一致；19 列，含任务要求的 `unlock_key/类型/资产身份/ProgressId/永久字段/资格字段/装备绑定/授予点/前置/授予后写入/读取者/升级链/恢复逻辑/候选时机/证据`。
- `grant-readers.csv` 290 行数据（113 CIL + 177 场景读取者），列含 `flag,read_kind,detail,reader_scene,reader_object,reader_script,fsm_name,field_path,state_name,evidence_id`；所有 evidence_id 均能在 `result.json` 中解析。
- 报告、CSV、raw 路径均存在于本机；raw 位于 Git 忽略的 `artifacts/`。
