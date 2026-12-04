# 06-story-gates · 深渊、牢狱、针琴、旋律、终局与转幕扫描报告

- run-id：20261130T161311Z-6a1f0d37
- 扫描时间（UTC）：2026-11-30T16:13:11Z 起（本报告生成于 2026-12-01）
- 范围：静态扫描；运行时未执行
- 本轮仓库资料/脚本身份：见 `result.json` 的 `repository_inputs` 与 `input_manifest`（AGENTS.md、00-COMMON.md、06-STORY-GATES.md、模板、TODO、01/02/03 结果 CSV、Progress 源码）
- result.json：`docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/result.json`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/06-story-gates/20261130T161311Z-6a1f0d37/`

## 目标与输入身份

| 项 | 值 | 读取来源 |
| --- | --- | --- |
| 安装路径 | `E:\SteamLibrary\steamapps\common\Hollow Knight Silksong` | 实际选中路径 |
| Steam build | 22479045 | `E:\SteamLibrary\steamapps\appmanifest_1030300.acf`（buildid/TargetBuildID） |
| gameVersion | 1.0.30000 | `scripts/game-target.json`（本轮未重新读取 exe 资源版本，沿用基线标签） |
| Unity | 6000.0.50f1-uum-100966-branch1 | `Hollow Knight Silksong_Data/globalgamemanagers` 头部字符串 |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | 本轮实测 |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | 本轮 Read-GameIL 输出 + 共享索引 |
| globalgamemanagers SHA-256 | `6B68A9CAFD0856EFC8357AF92F939E80564C361F77FB2C61AB067BB59356DA49` | 本轮实测 |
| baseline_match | true | 与 `scripts/game-target.json` 的 MVID/哈希一致 |

36 个相关场景 bundle 的 SHA-256 与字节数记录在 `result.json.input_manifest`（kind=`scene_bundle`）与 `raw/input-hashes.json`。共享索引按 README 记录的哈希与本轮安装一致后只读使用；本轮未重建或修改 `artifacts/game-scans/_shared-index/`。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | ---: | ---: | ---: | ---: | --- |
| 流程（6 条必扫流程） | 6 | 6 | 0 | 0 | 静态流程级已全部处理 |
| 场景对象（typetree/FSM/组件） | 73 | 73 | 0 | 0 | 见 `raw/fsm-detail/fsm-detail.json`；无 FSM 的组件按组件字段记录 |
| 字段（FieldRefs 枚举） | 60 | 60 | 0 | 0 | `raw/fieldrefs/fieldrefs-all.json`；0 引用也记为已处理 |
| CIL 方法（关键方法体） | 13 | 13 | 0 | 0 | ApplyCaptured + GameManager 9 + PlayerData SetBool/GetBool/OnBeforeSave |
| 写入点解析（外部资产/动态 boolName） | 6 | 0 | 0 | 6 | HasSlabKeyA/B、HasMelodyArchitect/Conductor/Librarian、defeatedLastJudge |
| **合计** | **158** | **152** | **0** | **6** | `complete=false`（存在暂缓与未解析引用） |

候选集合的枚举方式：先用共享索引 `scene-strings` 精确定位字段值，再用 `scenes`/`fsm-states` 取场景、pathId、FSM 名；随后对 73 个对象以 `silksong_assets.open_scene_bundle` 重读 typetree（`raw/fsm-detail`），关键对象再用私有 `probe_actiondata.py` 解出 action 参数；CIL 用 `Read-GameIL.ps1` 的 `-FieldRefs`（60 字段）、`-Type/-Method`、`-Callers`。60 个字段的全部字符串/FSM 位置（366 行）保存在 `raw/scene-strings-story-fields.json`，全部 CIL 读写保存在 `raw/fieldrefs/fieldrefs-all.json`；下文只列决定剧情分支的关键位置。历史 pathId 只作线索，本轮全部按 bundle 重新确认。`-Limit` 均未触发截断（`truncated=false`）；`il-string-literals.jsonl` 不含这些剧情旗标的 `ldstr`，因此不能据此推断无写入。

`records_emitted=32` 与 `candidates_discovered=158` 不同：`items` 是 32 条状态转换记录，与 `story-transitions.csv` 1:1；6 条流程级汇总另存于 `result.json.flow_summaries`。候选按对象/字段/CIL 方法计数，故数值不同。

## 已确认事实与证据

### 1. 潜水钟 / 高跳

- **给钥匙**：`Dock_12` 的 `Ballow Diving Bell NPC`（pathId 3255，FSM `Dialogue`；pathId 3368，FSM `Normal World Dialogue`）在 `Give Key` 状态执行 `SetPlayerDataVariable(BallowGivenKey=true)` + `CollectableItemCollect` 发放 Dock Key。`Post Ver?`（11）读 `hasSuperJump`；`Given Key?`（7）读 `BallowGivenKey`；`Talked Post?`（12）读 `BallowTalkedPostRepair`。证据 `06-story-gates:e0001`、`e0002`。
- **巴洛移位**：本轮静态定位到的写入者是 `Room_Forge` 的 `Forge Worker` `Fade Down and Disappear` 状态（12393，状态 15）`SetPlayerDataVariable(BallowMovedToDivingBell=true)` + `BeginQuestV2`（不能排除任务回调/动态 boolName 的其它写入）。`Dock_12` 的陷阱门（3052 `TestGameObjectActivator`）、原位置 NPC（3300/3427 `DeactivateIfPlayerdataFalse`）、控制台（3094 `DeactivateIfPlayerdataTrue`）均读该旗标。证据 `e0003-e0006`。
- **下潜路线**：`Room_Diving_Bell` 的 `Travel Sequence Control`（432）与 `Room_Diving_Bell_Abyss_Fixed`（410）的 `Going Down`（状态 15）都执行 `GetPlayerDataVariable(hasSuperJump)` → 本地 `Is Fixed` → 两次 `ConvertBoolToString` 写 `Target Scene`/`Target Door`：false = `Room_Diving_Bell_Abyss`/`door_wakeOnGround`，true = `Room_Diving_Bell_Abyss_Fixed`/`door_cinematicEnd`；`Hornet Grab` 再按 `Is Fixed` 选 `Descend Sequence` 或 `Descend Sequence Fixed`。证据 `e0007`、`e0008`，转场 `e0013`。
- **首次醒来**：`Room_Diving_Bell_Abyss` 的 `Wake Up Scene`（298）`Take Control`→`Set Respawn`（`SetDeathRespawnMarker`）→`Save`（`SaveGame`）。证据 `e0009`。
- **神龛授予**：`Abyss_08` 的 `Shrine Weaver Ability`（8890）`Check Type`→`Set Super Jump`→`Collected Check`（21，`PlayerDataBoolTest` on `hasSuperJump`）：未拥有→交互/绑定流程，状态 12 `End` 用 `SetPlayerDataBool(hasSuperJump=true)` 并 `ToolItemManager.ReportToolUnlocked`、`HeroController.SetBenchRespawn`；状态 31 `Set Finished` `SaveGameV2` + 发送 `SHRINE SEQUENCE END`。证据 `e0010`。
- **提前共享分支**：同一 `Collected Check` 在 `hasSuperJump=true` 时走 `COLLECTED→Ability Collected`（16），没有绑定对话、没有状态 12/31 的授予/保存/`SHRINE SEQUENCE END`。证据 `e0011`。
- **逃离**：`Abyss_08` 的 `weaver_spire_base control`（8675）`Idle` 读 `hasSuperJump` 与 `respawnScene==Abyss_08`，等待 `SHRINE SEQUENCE END` 或 `HERO RESPAWNING HERE`；`Set Completed`（11）写 `completedSuperJumpSequence=true`、`SetDeathRespawn('Death Respawn Marker SequenceEnd')`、`SaveGame`。证据 `e0012`。
- CIL 侧 `hasSuperJump` 只有 3 个读者（`HeroController.CanSuperJump`、`GameManager.TimePasses` act3 分支、`PlayerData.CountGameCompletion`），无 CIL 写。证据 `e0014`、`e0015`。

### 2. 罪石牢狱

- **ApplyCaptured**：`HeroSlabCapture.ApplyCaptured` 依次 `CurrencyManager.TempStoreCurrency`（IL_0005）、`HeroController.MaxHealth`、`GlobalSettings.Gameplay.CloaklessCrest` + `BindOrbHudFrame.ForceNextInstant` + `ToolItemManager.AutoEquip(CloaklessCrest,true,true)`（IL_001A-0022）、`GameManager.SetDeathRespawnSimple('Caged Respawn Marker')`（IL_0033）、`PlayerData.respawnScene='Slab_03'`（IL_0043）、`mapZone=7`（IL_0049）、`DeliveryQuestItem.BreakAllNoEffects`（IL_004E）。证据 `e0017`。
- **调用点**：CIL 内无方法调用者；`Bone_East_04c`（2767）、`Greymoor_05`（10462）、`Shadow_21`（4377）的 `Slab Fly Large Cage` FSM 状态 47 `Start Caged Sequence` 以 `CallStaticMethod class=HeroSlabCapture method=ApplyCaptured` 调用，并 `BeginSceneTransition Slab_03/door_slabCaged`；同状态还写 `disableSilkAbilities/disableInventory/disableSaveQuit/disablePause`。证据 `e0018`、`e0019`、`e0020`。
- **Slab_16 分支**：`Event Control`（12772）`Init` 用 `CheckIfCrestEquipped` 得 `Is Cloakless`、`GetQuestState(Broodmother)`、`defeatedBroodMother`；`Idle` 读 `slab_cloak_battle_completed` 和入口 gate 选择 `Visit/Battle Cloaked/Battle Cloakless/Battle Completed`。证据 `e0022`。
- **取回装备/货币**：`Start Inspect`（12845）状态 7 `Attack End` 调 `ToolItemManager.ResetPreviousCrest`、写 `PreviousCrestID`、写 `cloakOdour_slabFly`、`HeroController.RestoreTempStoredCurrency`、`AutoEquipCrestV2`；状态 12 `Return to Cloakless` 写 `slab_cloak_battle_completed=false` 并 `AutoEquipCrest`，注释明确说明这是回到 Cloakless 时的反设。证据 `e0023`。
- **完成旗标**：`BossScene` 组件 13302 `setPDBoolOnEnd=slab_cloak_battle_completed`，13301 `setExtraPDBoolOnEnd` 同值、`openGatesOnEnd=1`。证据 `e0024`。
- **牢门重开**：12942 `Jail Gate Door - Persistent` 读 `slab_cloak_gate_reopened`，`Open` 写 true。证据 `e0025`。
- **三把牢狱钥匙**：`Slab Lock`（14248/14249 为 B；Slab_03/05/14/15/21/23 分别映射 A/B/C）状态 4 `Has Key?` 读 `Required Key`，`YES→Map Bool To Key(StringSwitch)→Use Dialogue(DialogueYesNoItemV3，Key Item)→Set PD Bool` 写对应 `HasSlabKey* = true` 再 `Unlock`。`Aqueduct_04` 的 `Collectable Item Pickup Slab Key`（9477）`PersistentBoolItem ID='Collectable Item Pickup Slab Key'`、`SceneName='Aueduct_04'`，相邻 9345 `DeactivateIfPlayerdataTrue boolName=HasSlabKeyC`。证据 `e0026`、`e0027`。
- **保存期纹章交换**：`PlayerData.OnBeforeSave` 若 `slab_cloak_battle_completed=false` 且场景 Slab_16 且 `CurrentCrestID!=Cloakless` 且 `PreviousCrestID==Cloakless`，交换 Current/Previous；否则若 `IsCurrentCrestTemp`，用 `PreviousCrestID` 还原并清空。证据 `e0028`。
- 原生落点 `Slab_03/door_slabCaged`（14188，is_door=1），`AreaTitleController`（13908）把它列入 `doorException`。证据 `e0029`。

### 3. 钟镇针琴

- **授予**：`Belltown_Shrine` 的 `Spinner Boss`（5979）`Final Bind Burst`（148）`SetPlayerDataBool(hasNeedolin=true)`、`spinnerDefeated=true`、`RecordJournalKillV2`；149 `Fade To Black`→151 `Get Needolin`（`SpawnPowerUpGetMsg`）→150 `To Memory Scene`（`BeginSceneTransition Memory_Needolin/door_wakeOnGround`）。证据 `e0030`。
- **首胜后任务分支**：`Boss Scene`（5669）`Check State` 读 `spinnerDefeated/encounteredSpinner`；`Sequence End`（16）写 `spinnerDefeated`、`EndQuest`；随后 `Has Needolin?`（13）读 `hasNeedolin`：FALSE→`Start Needolin Quest`（`BeginQuest`），TRUE→`Already Has Needolin`。证据 `e0031`。
- CIL 读者仅 `HeroController.HasNeedolin`、`PlayerData.CountGameCompletion`、`MazeController.LinkDoors`，无 CIL 写。证据 `e0032`。

### 4. 三乐章 / 升降机

- **三项身份**：`HasMelodyArchitect`（Under_17 Architect NPC）、`HasMelodyConductor`（Hang_12 Last Conductor NPC）、`HasMelodyLibrarian`（Library_08 Librarian）是三个独立 PlayerData 布尔；`Song_Enclave` 7847 `Met State` 同时读三项 + `defeatedLaceTower`，全真后 `Disable Self/Disable FSM`。证据 `e0033`、`e0034`、`e0035`、`e0036`。
- **升降机**：`Cog_Dancers` 5640 `Check` 读 `defeatedCogworkDancers`；`Defeated` 读 `UnlockedMelodyLift`（UNLOCKED→`Gates Opened`，LOCKED→`Gates Opened 2`，LOCKED IN→`Gates Closed`）；`Break Lock Pt2`（51）写 `UnlockedMelodyLift=true`、`QueueSaveGameV2`、`BeginQuestV2`。证据 `e0037`。
- **返程**：`Song_Tower_01` 2732 状态 2 读 `MelodyLiftCanReturn`；`Tube_Hub` 10644 以 `SetPlayerDataBool` 写该旗标。证据 `e0038`。
- `Cog_09` 6654 圆柱谜题状态 0 读 `HasMelodyArchitect` 决定跳过谜题，是消费方；CIL 对三项旋律只有读（`GameManager.TimePasses/TimePassesElsewhere/CheckSubQuestAchievements`），无 CIL 写。证据 `e0039`、`e0040`。

### 5. 摇篮终局 / 第三幕

- **soulSnareReady 写入**：`Song_Enclave` 的 `Enclave Caretaker`（7925）`Wish Granted`（36）`SetPlayerDataVariable(soulSnareReady=true)`、`DeliveryQuestItem.ClearGenericQuests`、`EndQuest`；`Gone?`（38）读该旗标。该字段 CIL 引用为 0，唯一静态写入在此。证据 `e0041`。
- **Cradle_03 路径**：10976 `Death Sequence` Init 读 `soulSnareReady`；`Path Check`（52）FINISHED→普通死亡链，EMBRACE→拥抱链。证据 `e0042`。
- **结局分支**：普通死亡 `Final Bind`（24）→`To End Cinematic A`（25）`SetEndingCompleted(ENDING_A)`；`To Bind 2`（15）另写 `UnlockSilkFinalCutscene=true`。拥抱链 53→55→56→57→58→61→`To End Cinematic B`（59）`ENDING_B`。Needolin/Soul Snare 链 27→30→…→50→63→`To End Cinematic C`（51）`ENDING_C` + `CallMethodProper GameManager.StartBlackThreadWorld`。10942 `Death Sequence Cursed` 的 `To Ending D`（7）`ENDING_D` + `ChangeToScene`。证据 `e0043-e0046`。
- **StartBlackThreadWorld**：只写 `PlayerData.blackThreadWorld=true`（IL_0007）与 `act3_wokeUp=false`（IL_0013）；CIL 无调用者，唯一触发为 Cradle_03 Ending C。证据 `e0047`。
- **第三幕醒来**：`Song_Tower_Destroyed` 3836 `Act3 Intro Cutscene` Init 读 `act3_wokeUp`；非完成时 `End`（5）写 `act3_wokeUp=true`、`bindCutscenePlayed=true`、`blackThreadWorld=true`、`SetDeathRespawnMarker`、`BeginQuestV2`、`SaveGameV2`。证据 `e0048`。
- **Enclave 醒来**：`Song_25` 10618 `Weakness Scene Act3 Final` Init 读 `blackThreadWorld` 与 `act3_enclaveWakeSceneCompleted`（ACTIVATED→Deactivate）；状态 25 `To Enclave Scene` `BeginSceneTransition Song_Enclave/door_act3_wakeUp`。`Song_Enclave` 7813 状态 9 `End` 写 `act3_enclaveWakeSceneCompleted=true`、`act3MapUpdated=true`、`SetDeathRespawnMarker`、`BeginQuestV2`、`SaveGame`、`DoGameMapUpdate`。证据 `e0049`、`e0050`。
- **StartAct3**：只在 `RunContinueGame` 协程（`GameManager/<RunContinueGame>d__474.MoveNext` IL_0138）调用：`respawnScene='Song_Tower_Destroyed'`、`respawnMarkerName='Death Respawn Marker Init'`、`mapZone=29`、`EndQuest('Silk Defeat Snare')`、`SeenLastJudgeGateOpen=true`、`DeliveryQuestItem.BreakAllNoEffects`、AutoEquip Hunter crest。证据 `e0051`。

### 6. 首胜影响交通/地形

- **Bell Beast**：`Bone_05_boss` 910 `Battle Start` 写 `encounteredBellBeast=true`；844 `Battle End` 状态 2 写 `defeatedBellBeast=true`、`bonebottomQuestBoardFixed=true`、BG OPEN。证据 `e0053`。
- **Bone_05 loader**：`Boss Additive Loader`（6301）在 `defeatedBellBeast=false` 时加载 `Bone_05_boss`；`Bellway Additive Loader`（6283）在 true 时加载 `Bone_05_bellway`；845 `DeactivateIfPlayerdataTrue` 同时隐藏 Boss 对象。证据 `e0054`、`e0055`。
- **Bonetown**：19665 `PlayerDataTestResponse`、19700 Mapper Control、19838 Fixer、19839 Churchkeeper 都读 `defeatedBellBeast`。证据 `e0056`。
- **Last Judge**：`Coral_Judge_Arena` 4466 Init 读 `defeatedLastJudge`/`blackThreadWorld`/`encounteredLastJudge`；`Gate Open Scene`（15）写 `SeenLastJudgeGateOpen=true` 并开门；`Cinematic Ended`（18）写 `SeenLastJudgeGateOpen`、`visitedGrandGate`；`Next Scene`（19）→`Coral_10/left_firstEntrance`；`Set Black Thread`（37，仅 act3）补写 `encounteredLastJudge/defeatedLastJudge/SeenLastJudgeGateOpen`。`Attack Detector`（5221）读 `SeenLastJudgeGateOpen` 并 `EndQuestV2`。证据 `e0057`、`e0058`、`e0059`。
- `Coral_19` 11835 以 `BoolNoneTrue(..., defeatedLastJudge, ...)` 选择附加场景；`Coral_38`/`Coral_03` 的 `PersistentBoolItem.saveCondition` 与 `Coral_10` 的门 `boolName` 都读 `defeatedLastJudge`。证据 `e0060`、`e0061`。

### 状态转换表与图

- 32 条逐转换记录：`story-transitions.csv`（列含 flow_key、阶段、前置、场景/入口、对象/FSM、state_path、读/写、授予/消费、保存点、复活点/世界版本、下一节点、提前共享分支、异常判据、evidence_ids）。
- 6 条流程的 Mermaid 状态图：`state-diagrams.mmd`（静态可定位转换；无法证明的可达性在报告中标 unknown）。

## 与现有实现的差异

| 项 | 现有实现 | 原生静态事实 | 差异/结论 |
| --- | --- | --- | --- |
| 高跳资格 | `ProgressCatalog.GatedAbilities` 把 `hasSuperJump`/`SilkSoar` 列为 gated；`GatedAbilityProgress.RecordEligibility` 只写 `SilkConnect` receipt | 原生授予在 `Abyss_08 8890` 状态 12，且 `Collected Check` 会在旗标已存在时跳过整段 | 现有实现方向与原生“只在本地授予”一致；提前写原生旗标会造成神龛/逃离跳段，现有代码未写原生旗标 |
| 潜水钟钥匙 | `DivingBellKeyProgress` 拦截 Dock_12 `Give Key` 的 CollectableItemCollect；`HasClaim=BallowGivenKey||receipt` | Dock_12 状态 7/8 以 `BallowGivenKey` 去重；`BallowMovedToDivingBell` 由 Room_Forge 写入，钥匙逻辑不涉及 | 已接入；但 `BallowMovedToDivingBell` 与下潜路线不在现有实现中，提前共享高跳不会自动补巴洛移位 |
| 针琴 | `ProgressCatalog` 列为 gated，receipt `Belltown_Shrine/NeedolinEligibility` | `hasNeedolin` 在 5979 状态 148 授予并立即进 Memory；5669 状态 13 决定是否接任务 | 现有 receipt 不写原生旗标；首胜前共享针琴会导致本地 5669 跳过任务接取（静态分支） |
| 牢狱 | TODO 提到 `HeroSlabCapture.ApplyCaptured`、Slab_16、三把钥匙；源码无牢狱实现 | ApplyCaptured 的货币/纹章/复活点/任务物品清理与 OnBeforeSave 交换已定位 | 目录无对应 ProgressId/临时态处理；现有 `GatedAbilityProgress` 不覆盖 Cloakless 临时纹章 |
| 三乐章 | 源码未找到旋律实现；01-quests 负责任务 | 三项是独立布尔；授予写入未定位（quest/动态 boolName） | 不能按显示名合并；升降机 `UnlockedMelodyLift` 与三旋律分离 |
| 终局/第三幕 | 源码未找到结局实现 | Ending A/B/C/D、`StartBlackThreadWorld`、`StartAct3`、两个醒来保存点已定位 | 结局与世界版本必须按本档推进；共享 `soulSnareReady` 会改变 Cradle 路径 |
| Bell Beast / Last Judge | 源码无首胜同步 | Bone_05 loader 直接按 `defeatedBellBeast` 切换 additive 场景；Last Judge 门/地形按 `defeatedLastJudge`/`SeenLastJudgeGateOpen` | 首胜旗标不能直接共享，否则跳过 Boss/门演出 |

## 静态推导与假设

- **derived**：`hasSuperJump` 同时是“能力”和“潜水钟已修复/可走 Fixed 路线”的静态开关（Room_Diving_Bell 432/Fixed 410 的 `Going Down` 直接读它）。因此提前共享高跳不仅改变能力，还改变下潜落点。支持证据 `e0007`、`e0008`、`e0011`。
- **derived**：`soulSnareReady` 是 Cradle 路径的开关，而不是结局 A 的必要条件；`Cradle_03 10976 Path Check` 的 EMBRACE 分支由该旗标选择。支持证据 `e0041`、`e0042`、`e0044`。
- **inferred**：`UnlockedMelodyLift` 的解锁任务与三旋律的关系。`Cog_Dancers` 的 `BeginQuestV2` 使用 FsmObject，字符串不可见；`GameManager.TimePasses` 只用该旗标放置 Pilby，未显示三旋律前置。若任务本身要求三旋律，则解锁仍受三旋律约束，但静态无法证明。
- **inferred**：`defeatedBellBeast` 的首次击杀写入在 Bone_05_boss；`defeatedLastJudge` 的常规首胜写入点未定位（4466 状态 37 只在 `blackThreadWorld` 下补写）。
- **unknown**：提前 `hasSuperJump` 时 Abyss_08 的逃离 tendril 是否仍能触发；静态只看到 `SHRINE SEQUENCE END`/`HERO RESPAWNING HERE` 两个入口，无法证明其它触发路径。

### “提前/错位”组合的静态分支

| 组合 | 静态选择的分支 | 依据 |
| --- | --- | --- |
| `hasSuperJump=true` 且未做深渊神龛 | 8890 `Collected Check` → `Ability Collected`，跳过状态 12/31；432/410 `Going Down` → Fixed 房间 + `door_cinematicEnd` | `e0011`、`e0007`、`e0008` |
| `BallowGivenKey=true` 但钥匙物品已消费 | Dock_12 `Given Key?` → `Talk Repeat`，不再发放；`DivingBellKeyProgress` 仅在 receipt 缺失时补发 | `e0001`、`e0002`、`e0071` |
| `spinnerDefeated=true` 但 `hasNeedolin=false` | 5979 状态 148 未执行（无授予）；5669 `Has Needolin?` → `Start Needolin Quest` | `e0030`、`e0031` |
| `hasNeedolin=true` 但首胜未做 | 5669 `Has Needolin?` → `Already Has Needolin`，跳过 `Start Needolin Quest` | `e0031` |
| `defeatedBellBeast=true` 但未击杀 | Bone_05 6301 不加载 Boss、6283 加载 bellway、845 隐藏 Boss → 首胜遭遇不可达 | `e0054`、`e0055` |
| `defeatedLastJudge=true` 但未击杀 | Coral_19 选择非遭遇附加场景；Coral_10 门/`saveCondition` 按已击败处理 | `e0057`、`e0060`、`e0061` |
| `soulSnareReady=true` 但 Caretaker 任务未完成 | Cradle_03 `Path Check` → EMBRACE/Ending B 分支；11039 灵魂陷阱提前激活 | `e0041`、`e0042`、`e0044` |
| `slab_cloak_battle_completed=false` 且在 Slab_16 存档 | `OnBeforeSave` 交换 Current/Previous 以保存真实纹章；`IsCurrentCrestTemp` 分支还原 | `e0028` |

## 正常阶段所需的最小持久证据与候选缺项判据

| 流程 | 最小持久证据 | 候选缺项/异常模式 |
| --- | --- | --- |
| 潜水钟 | `BallowGivenKey`、`BallowMovedToDivingBell`、`hasSuperJump`、`completedSuperJumpSequence`；复活点 `Abyss_08/Death Respawn Marker SequenceEnd`；首次醒来 SaveGame | 钥匙/移位/高跳三者不一致；`hasSuperJump=true` 但未经过神龛；`completedSuperJumpSequence=false` 且复活点不在 Abyss；进入 gate 与 hasSuperJump 不符 |
| 牢狱 | `respawnScene=Slab_03` + `Caged Respawn Marker`；`CurrentCrestID=Cloakless`/`PreviousCrestID`；`slab_cloak_battle_completed`、`encountered`、`gate_reopened`；`HasSlabKeyA/B/C` | 临时纹章未还原；`completed=false` 且已离开 Slab_16；有钥匙物品但 `HasSlabKeyX=false`；牢门重开旗标与逃离状态不符 |
| 针琴 | `spinnerDefeated`、`hasNeedolin`；是否进入过 `Memory_Needolin` | `spinnerDefeated=true` 但 `hasNeedolin=false`；`hasNeedolin=true` 但任务未接取 |
| 三乐章 | 三独立布尔、`UnlockedMelodyLift`、`MelodyLiftCanReturn`、`defeatedCogworkDancers` | 三旗标不一致；Lift 已解锁但捷径未开；有旋律但 NPC 仍索要 |
| 摇篮/第三幕 | `soulSnareReady`、`CompletedEndings/LastCompletedEnding`、`blackThreadWorld`、`act3_wokeUp`、`act3_enclaveWakeSceneCompleted`；两个醒来保存点 | `soulSnareReady=true` 但任务未完成；`blackThreadWorld=true` 但未醒来；`act3_wokeUp=true` 但未过 Song_25；复活点与世界版本不一致 |
| 首胜地形 | `encounteredBellBeast`/`defeatedBellBeast`、`bonebottomQuestBoardFixed`；`encounteredLastJudge`/`defeatedLastJudge`/`SeenLastJudgeGateOpen`；Coral_10 门状态 | `defeatedBellBeast=true` 但无 journal；`defeatedLastJudge` 与 `SeenLastJudgeGateOpen` 不一致；loader 与旗标不一致 |

以上只给检测依据与需补的原生步骤，不构成改存档修复方案。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| u001 | HasSlabKeyA/B 的拾取写入点 | `e0026`、`e0027` | 场景字符串只显示锁与 Aqueduct 的 C 键拾取；A/B 可能在笼内掉落物或任务奖励 | 只读解析 CollectableItem/ItemData 外部资产与 Slab 各场景 pickup 的 playerDataBool |
| u002 | 三把 Slab Key 与共用库存条目的精确对应 | `e0026`、`e0027` | Key Item 为对象资产，未解析 | 解析 Key Item ItemData，核对 DialogueYesNoItemV3 数量判定 |
| u003 | 三项旋律的授予节点 | `e0034-e0036`、`e0040` | 场景 FSM 只读，CIL 只读 | 查任务奖励/动态 boolName |
| u004 | UnlockedMelodyLift 的任务 ID 与三旋律前置 | `e0037`、`e0040` | BeginQuestV2 为 FsmObject | 解析 Cog_Dancers 5640 Quest 对象 |
| u005 | Belltown 5669 Start Needolin Quest 的任务 ID | `e0031` | BeginQuest 为 FsmObject | 解析 Quest 对象或对照任务日志 |
| u006 | Ending C 后进入 Song_Tower_Destroyed 的路径 | `e0046`、`e0047`、`e0051` | ChangeToScene 参数未解析；doors 不直连 | 读取 ChangeToScene 参数与 StartAct3 调用时机 |
| u007 | UnlockSilkFinalCutscene 的语义 | `e0043`、`e0042` | CIL 只在 SilkSpool/SilkChunk 读 | 核对丝轴容量/结局前置 |
| u008 | 提前高跳时 Abyss_08 tendril 可达性 | `e0011`、`e0012` | 只看到两个触发入口 | 隔离档实机观察，不改存档 |
| u009 | 被捕期间共享纹章与 OnBeforeSave 的顺序 | `e0028`、`e0017`、`e0023` | 静态无法确定注入时点 | 隔离档注入并比较保存前后字段 |
| u010 | slab_cloak_battle_completed 最终值 | `e0023`、`e0024`、`e0022` | true/false 写入并存 | 对照正常通关档字段 |
| u011 | defeatedLastJudge 常规首胜写入点 | `e0057`、`e0058`、`e0060` | 只找到 act3 补写与读取 | 扫描 Last Judge 死亡 FSM 的 SetPlayerDataBool 参数 |
| u012 | Slab Key 共享与协议 26 表述冲突 | `e0026`、`e0027`、`e0071` | TODO 与协议 26 摘要表述不同 | 由产品/协议负责人裁定 |

### 待决策规则（policy questions）

- **pq001**：三把 Slab Key 的共享边界。选项：(a) 按 `HasSlabKeyA/B/C` 三个独立来源同步与去重；(b) 只同步库存条目 `Slab Key`，本档锁仍按本地 `HasSlabKey*`；(c) 保持本地不同步（协议 26 当前摘要）。本扫描不启用同步。
- **pq002**：提前共享 `hasSuperJump`/`hasNeedolin`/`soulSnareReady` 是否允许改写本档剧情分支。选项：(a) 只记录资格（现有 `GatedAbilityProgress` 方向）；(b) 直接写原生旗标接受跳段；(c) 按能力分策略。

## 待实机的最小场景

以下全部 `status=not_run`，只供后续功能开发使用；不构成验收通过。

| case | 前置 | 原生入口 | 关键交互 | 预期落点/复活点 | 需观察字段 |
| --- | --- | --- | --- | --- | --- |
| rt.diving-bell.first-dive | 隔离档：BallowGivenKey=true、hasSuperJump=false、BallowMovedToDivingBell=true、未下潜 | Dock_12 door1 → Room_Diving_Bell | 坐钟下潜→首次 Abyss 醒来→神龛→逃离 | `Room_Diving_Bell_Abyss/door_wakeOnGround`；复活点 Abyss 醒来点→SequenceEnd | hasSuperJump、completedSuperJumpSequence、respawnScene/respawnMarkerName |
| rt.diving-bell.early-superjump | hasSuperJump 提前 true、未完成神龛/逃离 | Dock_12 → Room_Diving_Bell 或 Abyss_08 | 下潜、神龛交互、尝试逃离 | `Room_Diving_Bell_Abyss_Fixed/door_cinematicEnd` | 是否 Ability Collected、SHRINE SEQUENCE END、tendril、completedSuperJumpSequence |
| rt.slab.capture-escape | 可进三处大型笼子；披风/货币普通；至少一把 HasSlabKey | 走进 Slab Fly Large Cage | 被抓→Slab_03 醒来→Slab_16 战斗→牢门→原生出口 | Slab_03/door_slabCaged | respawnScene、Caged Respawn Marker、CurrentCrestID/PreviousCrestID、TempStoreCurrency、slab_cloak_* |
| rt.belltown.needolin | 一档 spinnerDefeated=false/hasNeedolin=false；一档 hasNeedolin 提前 true | Belltown_Shrine top1/right1 | 击败 Spinner→Memory→回 Boss Scene | Memory_Needolin/door_wakeOnGround | hasNeedolin、spinnerDefeated、是否接 Needolin 任务 |
| rt.melody.lift | defeatedCogworkDancers=false、UnlockedMelodyLift=false；三旋律部分/全 true | Song_Tower_01/door_cutsceneEndLaceTower → Cog_Dancers | 击败 Cogwork Dancers→乘升降机往返 | Cog_Dancers/door_arriveFromTower | UnlockedMelodyLift、QueueSaveGameV2、MelodyLiftCanReturn、三旋律 |
| rt.cradle.endings-act3 | soulSnareReady true/false 两档；act3 队友/第一幕存档 | Cradle_03 left2/right2 | 分别走普通/拥抱/Needolin 分支→第三幕醒来 | Song_Tower_Destroyed；Song_Enclave/door_act3_wakeUp | CompletedEndings、blackThreadWorld、act3_wokeUp、act3_enclaveWakeSceneCompleted、respawn |
| rt.firstkill.terrain | defeatedBellBeast true/false；defeatedLastJudge true/false | Bone_05/door_cinematicEnd；Coral_Judge_Arena/right1 | 重进 Bone_05；击败/跳过 Last Judge | Bone_05_boss 或 bellway；Coral_10 | defeatedBellBeast、bonebottomQuestBoardFixed、defeatedLastJudge、SeenLastJudgeGateOpen |

## 可复现命令与原始输出

本轮私有脚本与原始输出均在 `artifacts/game-scans/06-story-gates/20261130T161311Z-6a1f0d37/`：

- `scripts/dump_strings.py` → `raw/scene-strings-story-fields.json`（60 字段精确值位置）
- `scripts/dump_fsm.py` → `raw/fsm-story-scenes.json`（26 场景的 FSM 状态摘要）
- `scripts/extract_fsm_detail.py` → `raw/fsm-detail/fsm-detail.json`（73 个对象的 action/transition/参数）
- `scripts/probe_actiondata.py`（按需单状态参数探针）
- `scripts/run-il-1.ps1` → `raw/il-HeroSlabCapture-ApplyCaptured.txt`、`raw/il-HeroSlabCapture-signatures.txt`、`raw/il-PlayerData-fields.txt`
- `scripts/run-il-2.ps1` → `raw/il-GameManager-story.txt`、`raw/il-PlayerData-save.txt`、`raw/il-Ending-types.txt`、`raw/il-support-types-sigs.txt`
- `scripts/run-fieldrefs.ps1` → `raw/fieldrefs/fieldrefs-all.json`（60 字段 CIL 读写）
- `scripts/run-callers.ps1` → `raw/callers/*.json`（ApplyCaptured/StartAct3/StartBlackThreadWorld/TempStoreCurrency/BreakAllNoEffects 等调用者）
- `scripts/prep_hashes.py` → `raw/input-hashes.json`（36 bundle + 16 仓库文件）
- `scripts/story_evidence.py`、`story_items.py`、`story_csv.py`、`build_result.py` → `result.json`、`story-transitions.csv`、`state-diagrams.mmd`

关键命令（完整 arguments 见 `result.json.commands`）：

```powershell
& .\scripts\Read-GameIL.ps1 -Type @('HeroSlabCapture') -Method @('ApplyCaptured') -GamePath $game -Limit 2000
& .\scripts\Read-GameIL.ps1 -Type @('GameManager') -Method @('TimePasses','TimePassesElsewhere','StartAct3','StartBlackThreadWorld','SetDeathRespawnSimple','GetRespawnInfo','FixUpSaveState','PreparePlayerDataForSave','SaveStatusRecords') -GamePath $game -Limit 2000
& .\scripts\Read-GameIL.ps1 -FieldRefs 'hasSuperJump' -GamePath $game -Limit 2000 -Json
python artifacts/game-scans/06-story-gates/20261130T161311Z-6a1f0d37/scripts/extract_fsm_detail.py
```

### 自检

实际执行：

```text
python artifacts/game-scans/_shared-tools/validate_scan_result.py \
  --result docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/result.json \
  --raw artifacts/game-scans/06-story-gates/20261130T161311Z-6a1f0d37 \
  --csv docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/story-transitions.csv \
  --report docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/report.md
```

结果记录在 `raw/` 的校验输出中；JSON 可解析、evidence_id 唯一且被 items/unknowns 引用、CSV 32 行 = 32 条转换记录、manifest 路径存在。`coverage.complete=false` 的唯一原因是 6 个写入点解析候选暂缓与外部资产未解析；无扫描失败。

### 对 TODO 的覆盖

- 覆盖“潜水钟与深渊（待验证）”的静态部分：路线选择、首次醒来、神龛授予、逃离保存与复活点；运行时待验。
- 覆盖“其他需要单独验收的剧情关口”中的牢狱、针琴、三乐章/升降机、摇篮/第三幕、首胜地形；实机验收仍全部未运行。
- 未解决：HasSlabKeyA/B 写入点、三旋律授予节点、defeatedLastJudge 常规写入、Ending C 后进入 destroyed tower 的参数、Slab Key 共享边界（pq001）。
