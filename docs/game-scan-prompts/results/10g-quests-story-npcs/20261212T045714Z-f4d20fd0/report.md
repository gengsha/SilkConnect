# 10g-quests-story-npcs · 任务、NPC 与剧情门槛扫描报告

- run-id：`20261212T045714Z-f4d20fd0`
- 扫描时间（UTC）：2026-12-12T04:57Z – 2026-12-12T05:30:27Z
- 范围：静态扫描；运行时未执行（`runtime_status=not_run`）
- 本轮仓库资料/脚本身份：见 `result.json` 的 `repository_inputs`
- result.json：`E:\projects\SilkConnect\docs\game-scan-prompts\results\10g-quests-story-npcs\20261212T045714Z-f4d20fd0\result.json`
- 派生表：同目录 `quests.csv`（113 行）、`story-gates.csv`（50 行）、`npc-transitions.csv`（19 行）
- raw 目录（本地、Git 忽略）：`E:\projects\SilkConnect\artifacts\game-scans\10g-quests-story-npcs\20261212T045714Z-f4d20fd0\`

## 目标与输入身份

| 项 | 新版（target） | 旧版（baseline） |
| --- | --- | --- |
| 安装路径 | `E:\SteamLibrary\steamapps\common\Hollow Knight Silksong` | `E:\projects\SilkConnect\test-runtime\Host` |
| BuildMetadata revision | `33339`（release-1） | `30000`（release-1） |
| Application.version | `1.1.33339`（`globalgamemanagers` 偏移 1820） | `1.0.30000`（偏移 1828） |
| Unity | `6000.0.61f1` | `6000.0.50f1-uum-100966-branch1` |
| 场景包数 | 662 | 590 |
| Assembly-CSharp SHA-256 | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` |
| Assembly-CSharp MVID | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` | `d16b7df8-836a-4f56-9471-1c32983a4eee` |
| Steam build | `27278562`（`appmanifest_1030300.acf`） | `22479045` |
| 证据 | `10g:e0002` | `10g:e0001` |

旧版与 `scripts/game-target.json` 的哈希/MVID/buildid 一致（`baseline_match=true`）；新版为另一构建，`baseline_match=false`。复用的 `10b` 场景索引哈希与元数据核对一致：旧版 `7B02B759...68E3` / `6000.0.50f1-uum-100966-branch1` / 590，新版 `D845E8D0...3D95` / `6000.0.61f1` / 662；只作候选发现，关键结论均回到 typetree/FSM/CIL 与任务资产（`10g:e0003`、`10g:e0004`）。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | ---: | ---: | ---: | ---: | --- |
| 旧版任务系统资产（89 Quest/MainQuest/SubQuest + 4 QuestBoardList） | 93 | 91 | 0 | 2 | `Extractor Blue`、`Huntress Quest` 仍为未判定；4 个任务板以 `questboard:*` 行列 |
| 新版新增任务系统资产 | 20 | 20 | 0 | 0 | 3 MainQuest + 16 Quest + 1 任务板 |
| 旧版剧情转场基线（06） | 32 | 29 | 0 | 3 | db01 变更；sl02/sl07/fk02 组件级节点暂缓 |
| 新版 DLC 剧情门槛 | 18 | 18 | 0 | 0 | 多个字段同步边界待决策 |
| NPC 迁移/分支 | 19 | 17 | 0 | 2 | Tavern Singing Pirate、Hermit Crab Cell 未判定 |
| **合计** | **182** | **175** | **0** | **7** | `complete=false` |

说明：上表按范围分列；`quests.csv` 实际 113 行（89 旧任务 + 4 旧任务板 + 20 新资产 = 113，其中 QuestBoardList 共 5 行），`story-gates.csv` 50 行（32 旧 + 18 新），`npc-transitions.csv` 19 行。`result.json.coverage` 的合计口径为 182 条派生条目（93+20+32+18+19），与 `records_emitted` 一致。

跨 run 引用规则：`quests.csv` 的 `01-quests:u*` 属跨 run unknown，放入 `cross_unknown_ids`；`story-gates.csv` 的 `06-story-gates:e*` 属跨 run evidence，放入 `cross_evidence_ids`；本地 `evidence_ids`/`unknown_ids` 只保留本 run 的 `10g:*`。10h 的 quest 级来源以 `H:quest:<slug>` 记录在 `reward_refs`，并在 `result.json.cross_run_evidence` 给出前缀到 run 路径。

候选枚举方式：

- 任务资产：UnityPy 只读扫描 `dataassets_assets_assets/dataassets/questsystem/*.bundle`，按 MonoScript `m_ClassName` 归为 Quest/MainQuest/SubQuest/QuestBoardList；旧版 93 个、新版 113 个（`10g:e0005`、`10g:e0006`）。顺带扫描全部 dataassets 任务相关类，发现新版新增 `ReelbugListQuestTarget`（`10g:e0018`）。
- 场景引用：对旧版 590、新版 662 个场景包的 MonoBehaviour typetree 递归遍历，匹配全部任务资产 pathId 与 90 余个任务/剧情 PlayerData 字段。旧版 4508 条、新版 5414 条引用，场景解析 0 错误（`10g:e0011`、`10g:e0012`）。
- 剧情门槛：复用 06 的 32 条转场逐行核对（场景存在、FSM 状态名存在、PlayerData 字段存在），再以新版 TimePasses/FSM 补充 18 条 DLC 门槛（`10g:e0023`）。
- NPC：按新版场景索引筛出 `bay_*` 新增 NPC/对话对象，再对 19 个身份做 typetree + FSM action 定向 dump（`10g:e0032`、`10g:e0033`）。

未纳入：本地化文本/显示名（构建无 localization 表）；完整 C# 反编译；运行时状态恢复。10h 奖励来源已产出（run `20261212T045702Z-10h`），本任务把 16 个 DLC Quest 的 `reward_refs` 对到 H 的 `quest:*` stable ID；Bay Crest 与任务板资产在 H 中没有 quest 行，保持无资产奖励（`10g:e0051`）。

## 已确认事实与证据

### 1. 旧版 89 任务基线：资产语义未变，场景引用有 2 处变化

- 旧版 93 个任务系统资产在 590 场景中实枚举为 62 Quest + 20 MainQuest + 7 SubQuest + 4 QuestBoardList，与 01 的 89+4 一致（`10g:e0005`）。
- 新版同一 93 个资产的 pathId **全部不变**。逐字段深比较后，旧任务资产只有序列化结构增加：
  - `uniqueUpdatedBool`：所有非任务板资产新增，默认空字符串；仅新资产 `Bay Linecaster` 设为 `BayMansionAttendantQuestUpdated`（`10g:e0008`、`10g:e0020`）。
  - `descAppendOverride`：82 个资产新增，全部为空。
  - 显示名、前置、目标、互斥、奖励、完成入口均无值变化（`10g:e0008`）。
- Belltown Quest Board 列表由 15 项变为 16 项，在 index 8 插入 `Courier Bay Access Pre`；其余旧任务板列表不变（`10g:e0009`）。
- 场景引用按 `(quest, scene, object, fsm, state, action)` 对比：79 个旧任务资产在新版仍有引用，只有 2 个任务出现语义差异：
  - `Grand Gate Bellshrines`：5 个 `bellshrine*` 的 `Bench Appear` FSM 把状态 `Music & Title` 改名为 `Update Quest`；`ShowQuestUpdatedStandalone` 引用仍在（`10g:e0013`、`10g:e0014`）。
  - `Pilgrim Rags`：`Bone_East_10 / Bone_floor_02` 的 `ActiveCorpse` 掉落引用在新版消失；其余 3 个尸体来源（Arborium_07、Shadow_08 两个）仍在。任务目标 `Pilgrim Rag ×12` 未变（`10g:e0013`、`10g:e0014`）。
  - `Great Gourmand`：Belltown Couriers Quest Giver `Has Met?` 仍引用该任务，但 `fsmObjectParams` 的索引由 `[1]` 移到 `[5]`（插入 Bay 分支导致）；属于参数位移，分支语义未判定（`10g:e0014`、`10g:e0038`）。
- 因此旧版 89 任务的分类：**84 确认未变、3 变更、2 未判定**（`quests.csv`）。

### 2. 30 个跳蚤基线：全部字段与场景仍在

- 新版 PlayerData 仍有 27 个 `SavedFlea_*` 字段；`CaravanLechSaved`、`MetTroupeHunterWild`、`tamedGiantFlea` 三个特殊个体字段均存在（`10g:e0015`、`10g:e0016`、`10g:e0022`）。
- 04 的 27 个普通救援场景在新版全部存在，场景内仍有 `Flea Rescue*` FSM 与 `Rescue`/`End` 状态（`10g:e0022`）。
- `FleasCollected Target` 的 30 计数结构未变；新版新增字段中没有新的跳蚤来源。结论：**30/30 字段与场景层确认未变**；迁营/特殊救援的运行时行为未测。

### 3. 32 条旧剧情转场：结构仍存在，db01 FSM 身份变化

- 32 条转场涉及的场景、引用 FSM 状态名、PlayerData 字段在新版全部存在；没有引用字段被删除（`10g:e0023`）。
- 唯一结构变化是 `db01`：旧 `Dock_12` 的 `3255 Dialogue` + `3368 Normal World Dialogue`，新版变为 `3255 Dialogue` + `3370 Dialogue`（第二个 FSM 被重命名/合并）。`Given Key?`、`Give Key`、`Post Ver?` 等状态仍在（`10g:e0024`）。现有 `StoryGateGuard` 以 owner=`Ballow Diving Bell NPC`、fsm=`Dialogue`、state=`Post Ver?` 匹配，仍可能命中两个实例，但 pathId/FSM 身份需更新核对。
- `sl02`（ApplyCaptured CIL）、`sl07`（Aqueduct_04 PersistentBoolItem/DeactivateIfPlayerdataTrue）、`fk02`（Bone_05 SceneLoader）三个节点不是 FSM 状态，未能用场景索引状态检查覆盖，标记为未判定（`10g:e0023`）。
- 分类：**28 确认未变、1 变更、3 未判定**（`story-gates.csv` 前 32 行）。

### 4. 新版新增 20 个任务系统资产

新版任务系统资产由 93 增至 113，**新增 20、移除 0**（`10g:e0006`、`10g:e0007`）：

| 资产 | 类型 | 目标/前置 | 奖励 | 主要入口 |
| --- | --- | --- | --- | --- |
| Bay Crest / Pt2 / Pt3 | MainQuest ×3 | 链式 previousQuestStep；无 target | 无 | Bay_House 醒来 → Bay_Island_Test 海盗谜题 → Bay_Fort_08 结束 |
| Bay Donation 1 / 2 | Quest | Rosary Quest Target 360 / 580；Donation 2 需 `defeatedBayTownAssault` | 无 rewardItem，rewardCount 50 | Bay Quest Board |
| Bay Final Treasure Pre / 1 / 2 / Final | Quest ×4 | 链式；Pre 需 `smeebugSentQuest`；Final 目标 `Bay Wayfinder Stone` | 无 | Bay Board / Bay Smeebug 对话 |
| Bay Gull Eggs | Quest | `Bay Gull Egg ×6` | `Rosary_Set_Large` | Bay Board / Hermit Man |
| Bay Linecaster | Quest | `Reelbugs Target ×12`（新类 `ReelbugListQuestTarget`）；uniqueUpdatedBool=`BayMansionAttendantQuestUpdated` | `Crest Socket Unlocker` | Bay Mansion Attendant |
| Courier Bay Access Pre / Access / Pt2 | Quest ×3 | Pre 需 `blackThreadWorld + BelltownCouriersMet + visitedAbyss + !bayIntroSequenceCompleted` | 无 | Belltown Board / Couriers Quest Giver |
| Courier Delivery Bay | Quest | `Courier Supplies ×5`；需 `BelltownCouriersOpenedBay` | `Money Reward` 410/480 | Belltown Couriers（可重复） |
| Giant Gull Hunt Pre / Hunt | Quest ×2 | Pre 需 `Bay Donation 1 + UnlockedBaySubmersible`；Hunt 目标 `Giant Gull Remains` | `Rosary_Set_Huge_White` | Bay Board / Tavern Bartender |
| Obtain Lightning Shield | Quest | 无 target | 无 rewardItem | Tavern Lookout |
| Retrieve Fishing Hooks | Quest | `Fishing Hook ×4` | `Salt Satchel` | Bay Board |
| Bay Quest Board | QuestBoardList | 5 项 | — | Bay_01 两个 `Quest_Board Bay Variant` |

证据：`10g:e0007`、`10g:e0010`、`10g:e0025`~`10g:e0031`。

关键入口/完成节点（新版坐标）：

- `Bay Crest`：`Bay_House/door_wakeOnGround/Wake Up Custom/Bay Quest Get`（`CheckQuestStateV2` + `BeginQuestV2`）。
- `Bay Crest Pt2`：`Bay_Island_Test/Inspect Region Pirate Riddle Variant/Inspect/Quest Update`（`BeginQuestV2`）。
- `Bay Crest Pt3`：只有 `Bay_Fort_08/End Scene/Control/State 2` 的 `EndQuestV2` 和 telescope 的 `SetObjectValue`，**未找到 BeginQuestV2 PPtr**（未知项 `10g:u0001`）。
- `Bay Final Treasure`：`Bay_Fort_12/Bay Smeebug/Dialogue/Quest Yes No`（`QuestYesNo`）；`Bay Final Treasure 2` 在 `Battle In Progress`（`BeginQuestV2`）；完成在 `Give Lodestone Prompt`（`QuestCompleteYesNo`）。
- `Courier Bay Access`：Belltown `Bay Quest Start`（`BeginQuest`）；Pt2 完成在 `Bay Wish Granted`（`EndQuest`），并写 `BelltownCouriersOpenedBay`、`DeliveryQuestItem.ClearGenericQuests`。
- `Bay Linecaster`：Bay Mansion Attendant 的 `Quest State`/`Offer Dlg`/`Quest Yes/No`/`End Quest`/`Quest Reward`。
- `Obtain Lightning Shield`：Tavern Lookout `Quest Yes No`；`Bay_Raft/Complete Inspect Region/Complete Quest`（`EndQuestV2`）。
- `Giant Gull Hunt`：Tavern Bartender `Quest Complete Prompt`（`EndQuest`）/`Quest Reward`（`GetQuestReward`）；`Giant Gull Hunt Pre` 仅 Bay Board。
- `Bay Donation 1/2`、`Retrieve Fishing Hooks`：**无场景 PPtr，仅 Bay Board**（`10g:e0031`）。

### 5. 新版任务/剧情代码变化

签名与 CIL 对比（`10g:e0017`、`10g:e0018`）新增：

- `BasicQuestBase.IsAlreadyUpdated` / `set_IsAlreadyUpdated`：读 `uniqueUpdatedBool`，为空返回 false；非空时读写 `PlayerData.GetBool/SetBool(uniqueUpdatedBool)`（`10g:e0019`、`10g:e0020`）。这是“任务已更新提示”类一次性布尔，不是完成判定。
- `FullQuestBase.HasDescAppendOverride` 及 `GetDescription` 对 `descAppendOverride` 的读取（`10g:e0021`）；全部新资产为空。
- `ReelbugListQuestTarget`：新任务目标类，包含 `EnumerateSubTargets`、`CanGetMore`、`GetCompletionAmount`、`GetQuestCounterSprite`；Bay Linecaster 的 `Reelbugs Target` 使用该类（`10g:e0018`、`10g:e0030`）。
- `SavedItem.IsTreasureTrackable`；`SimpleQuestsShopOwner.ShopItemInfo.GetPurchasedDialogue` / `TryGetRePurchasedDialogue`；`QuestManager.MaybeShowQuestUpdated` 的弹窗参数由 `CollectableUIMsg` 改为 `UIMsgPopupBaseBase`（`10g:e0018`）。
- 旧 `QuestPlaymakerActions` 的 `BeginQuestV2`/`EndQuestV2`/`CheckQuestStateV2`/`CanEndQuestV2`/`GetQuestRewardV2` 不是新增类型，DLC 场景大量复用（`10g:e0012`）。

`GameManager.TimePasses` 新版新增 DLC 块（`10g:e0041`）：

- `SethNpcLocation` 0→1/4/5；stage 5 需要 `SethJoinedFleatopia + bay04_brokeReturnWall + defeatedBayTownAssault + 不在 Aqueduct_05 + Seth Sit NPC Fleatopia int>0 + Bay Final Treasure IsAccepted`（`10g:e0043`）。
- `defeatedBayTownAssault=true && smeebugSentQuest=false && 不在 Bay_01/Bay_Submersible` → 自动写 `smeebugSentQuest=true`（`10g:e0042`）。
- `bayIntroSequenceCompleted=true` → 非 14/44 场景写 `bayTownGreeter_doSimpleMeet=true`（`10g:e0041`）。
- `Bay Linecaster` accepted → `BayMansionAttendantPutUpBoards=true`（`10g:e0044`）。
- 另有 tavern 平台重置、`tavernMollusc_hugeGull`/`left`、`hugeGullPlumeState`、`TavernDiceGameBank`、`shadow23_rosaryPilgrimAppeared` 等（`10g:e0041`）。

### 6. DLC NPC 与迁移/互斥（摘要）

完整 19 行见 `npc-transitions.csv`。关键事实：

- **Bay Boatbug**：Bay Boatbug Shop 两个 `DeactivateIfPlayerdataTrue` 分别读 `BoatbugReturned`、`UnlockedBaySubmersible`；Boatbug Game Pre 用 `DeactivateIfPlayerdataFalse BoatbugReturned`；Boat 的 `Control/Offer` 读 `UnlockedBaySubmersible`，`Return Accept`/`Load Scene` 写/读 `BayBoatbugTargetScene`（`10g:e0034`）。即 Boatbug 在“商店 → 小游戏 → 船运”之间按旗标切换。
- **Bay Gull Smeebug Variant**：`Appearance/Check` 读 `smeebugSentQuest`/`smeebugGullLeft`，命中即 `Deactivate`；Bay_Fort_12 的 `Bay Smeebug` 才是任务对话对象（`10g:e0035`）。
- **Seth Bay NPC**：`Location` FSM 读/写 `SethNpcLocation`，分支 `Fleatopia`/`Bay`；TimePasses 再按 `SethJoinedFleatopia`/`defeatedBayTownAssault`/`Bay Final Treasure` 推进 stage 5（`10g:e0036`、`10g:e0043`）。
- **Bay Mansion Attendant**：`MetBayMansionAttendant`、`BayMansionAttendantOfferedRodQuest`、`PutUpBoards`、`GaveKey`、`GaveMemento`、`KeyAfterConvo` 控制 `Bay Linecaster`、key/lure/memento 与 Reelbug 板（`10g:e0037`、`10g:e0044`）。
- **Belltown Couriers Quest Giver**：`Has Met?` 读 `blackThreadWorld`/`BelltownCouriersMet`/`bayIntroSequenceCompleted`/`BelltownCouriersOpenedBay`；`Bay Quest Start` 接 Access，`Bay Wish Granted` 完成 Pt2 并写 `BelltownCouriersOpenedBay`（`10g:e0038`）。
- **Tavern Lookout / Bartender / Mollusc**：分别负责 `Obtain Lightning Shield`、`Giant Gull Hunt`、gull/blue-island/Seafarer 反应（`10g:e0039`）。
- **Bay Shopkeeper**：`bayShopkeep_met`、`defeatedBayTownAssault`、`upgradedSeafarerCrest` 控制 post-assault/end 对话（`10g:e0040`）。
- **Crest Get Shrine / Return**：`Seafarer Upgrade` 写 `upgradedSeafarerCrest` 与 `SetEndingCompleted(BAY_DEFEAT_BLUEBLOOD)`；`Seafarer` 读 `completedMemory_seafarer`；`Finish Quest?` 对 `Bay Final Treasure Final` 调 `EndQuestV2`（`10g:e0046`）。

## 与现有实现的差异

| 项 | 现有实现 | 新版原生事实 | 判断 |
| --- | --- | --- | --- |
| DLC 任务目录 | `QuestCatalog.AllQuests` 恰为 89 项，无任何 Bay/DLC 任务（`10g:e0052`） | 新版 113 项（+20） | **目录缺 20 项** |
| 主线 Bay Crest | 无 | 3 段 MainQuest 链，Begin/End 分布在 Bay_House/Bay_Island_Test/Bay_Fort_08 | 未接入；建议按 MainQuest LocalStoryGate 评估（待决策） |
| DLC 愿望 | 无 | 16 个 Quest，含 board-only、repeatable、Reelbug 新目标类 | 未接入；10h quest 级来源已对账；物品级去重见 H |
| Courier Bay 链 | 现有 Courier Delivery 7 项均为 `ExcludedRepeatable` | 新增 Pre/Access/Pt2/Delivery Bay；Access 写 `BelltownCouriersOpenedBay` | 目录缺 4 项；重复递送规则需扩展 |
| 任务“已更新”提示 | `QuestManager.MaybeShowQuestUpdated` 旧弹窗类型 | 新 `BasicQuestBase.IsAlreadyUpdated` + `uniqueUpdatedBool`；Bay Linecaster 使用 `BayMansionAttendantQuestUpdated` | 现有代码未使用新 API；旧任务 uniqueUpdatedBool 为空，语义等价 |
| 故事门禁止字段 | `StoryGateRules.ForbiddenDirectRemoteFlags` 不含任何 DLC 字段（`10g:e0054`） | 新增 `BoatbugReturned`/`UnlockedBaySubmersible`/`bayIntroSequenceCompleted`/`defeatedBayTownAssault`/`smeebugSentQuest`/`SethNpcLocation`/`BayMansionAttendant*`/`BelltownCouriersOpenedBay`/`upgradedSeafarerCrest` | **目录缺项**；是否禁止直接远程写需决策 |
| 旧任务完成/奖励 | 46 项 AcceptGatedSettle + 主线本地 | 旧资产语义不变；仅 2 个场景引用变化 | 现有分类可沿用，需处理 Pilgrim Rags 来源减少与 Great Gourmand 参数位移 |
| 旧剧情转场 | 32 条基线已实现守卫 | 28 条结构未变、db01 FSM 身份变化、3 条组件级待核 | 需更新 db01 定位；其余保持 |
| 跳蚤 | 30/30 目录 | 27 字段 + 3 特殊字段仍在 | 目录未过期；迁营仍本地 |

## 静态推导与假设

- **derived**：`defeatedBayTownAssault` 是 Bay 镇袭击 Boss 的首胜/世界状态（10c 的 `boss:Bay_01_boss:BayPirateBossAssault` 与 `boss:Bay_Treasure_Island:BayPirateBossAssaultVariant` 都以 `Bay Defeat NPC Control:End` 写该字段并清 `BayTownAssaultIsActive`）。支持：`10g:e0048`。
- **derived**：`smeebugSentQuest` 不是“与 Smeebug 对话”才会写；TimePasses 会在 `defeatedBayTownAssault=true` 且玩家不在 Bay_01/Bay_Submersible 时自动写 true。支持：`10g:e0042`。
- **derived**：`Bay Gull Smeebug Variant` 的 `Appearance/Deactivate` 由 `smeebugSentQuest`/`smeebugGullLeft` 触发；因此共享 `defeatedBayTownAssault` 的玩家若尚未见 Smeebug，会先看到变体消失，且 `Bay Final Treasure` 链可能无法接取。支持：`10g:e0035`、`10g:e0042`。
- **derived**：`SethNpcLocation=5` 需要 `Bay Final Treasure` 处于 accepted；如果共享进度只写 `SethJoinedFleatopia`/`SethNpcLocation` 而不满足本档任务状态，Seth 会停在错误地点或无法迁移。支持：`10g:e0043`、`10g:e0036`。
- **derived**：`BoatbugReturned`/`UnlockedBaySubmersible` 同时是 NPC 变体开关与交通解锁，提前写会跳过 Bay Boatbug Shop/小游戏与首次船运。支持：`10g:e0034`、`10g:e0047`。
- **inferred**：`Bay Crest Pt3` 的 BeginQuest 可能由 telescope `SetObjectValue` 或任务链变量间接触发，静态 PPtr 未给出 BeginQuestV2；不推导为“不存在”。支持：`10g:e0025`。
- **inferred**：`Bay Donation 1/2` 的 `rewardCount=50` 已由 10h 对账确认为捐献计数/无 rewardItem；交付与计数落盘仍需实机。支持：`10g:e0031`。
- **unknown**：`BoatbugReturned` 的写入点、`Bay Fort Lock` 动态 SetPlayerDataBool 参数、`Hermit Man` 与 `Hermit Crab Cell` 的身份关系。

## 未知项与待决策规则

完整 21 条见 `result.json.unknowns`，12 条见 `policy_questions`。优先项：

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查/决策 |
| --- | --- | --- | --- | --- |
| `10g:u0001` | Bay Crest Pt3 的接取节点 | `10g:e0025` | 只有 EndQuestV2/SetObjectValue，无 BeginQuestV2 PPtr | 读 Bay_Fort_08/Bay_Island_Test telescope 变量与 QuestManager 对象 |
| `10g:u0002` | Bay Donation 1/2、Retrieve Fishing Hooks 的奖励/交付 | `10g:e0031` | 无 rewardItem，只有 rewardCount=50 | 10h 已对账 quest 级；Bay Donation 交付仍待实机 |
| `10g:u0003` | Bay Linecaster Reelbug 计数与 Crest Socket Unlocker | `10g:e0030` | 新类未反编译方法体 | 读 ReelbugListQuestTarget CIL 与 ReelbugBoardOwner |
| `10g:u0004` | db01 FSM 合并后 StoryGateGuard 是否仍精确 | `10g:e0024` | 旧 3368 Normal World Dialogue 新 3370 Dialogue | 实机 Post Ver? 分支或按新 pathId 更新 |
| `10g:u0005` | sl02/sl07/fk02 组件级节点语义 | `10g:e0023` | FSM 状态检查未覆盖 CIL/组件 | 复读 ApplyCaptured/Aqueduct pickup/Bone_05 loader |
| `10g:u0008` | `defeatedBayTownAssault` 共享触发 `smeebugSentQuest` 自动写 | `10g:e0042`、`10g:e0035` | 无运行时证据 | **产品决策**：保持本地或接收端阻止自动写 |
| `10g:u0009` | `SethNpcLocation/SethJoinedFleatopia` 共享导致 Seth 错位 | `10g:e0043`、`10g:e0036` | 迁移条件跨多字段 | **产品决策**：迁移本地化或只共享对话资格 |
| `10g:u0010` | `UnlockedBaySubmersible/BoatbugReturned` 共享切换 NPC/船运 | `10g:e0034`、`10g:e0047` | 写入/迁移链未全定位 | **产品决策**：交通/迁移是否本地 |
| `10g:u0011` | `BoatbugReturned` 写入点 | `10g:e0034` | CIL 0 引用；场景只读；Fort Lock 参数为空 | 解码 Bay Fort Lock FSM 变量 |
| `10g:u0013` | Bay Final Treasure Final 接取与 Seafarer 升级 | `10g:e0027`、`10g:e0046` | Final 无 BeginQuest PPtr | 读 Crest Get Shrine Return 变量 |
| `10g:u0020` | 10h 已产出 quest 级来源行；Bay Crest/board 无对应行，物品级去重以 10h reward-sources 为准 | `10g:e0051` | Bay Crest/board 未被 10h 覆盖 | 按 H `quest:*` 对账；物品级去重见 H |

待决策规则（不自行定答案）：

- `10g:p0001` Bay Crest 主线是否沿用 MainQuest LocalStoryGate。
- `10g:p0002` `defeatedBayTownAssault` 共享与 `smeebugSentQuest` 自动写的处理。
- `10g:p0003` Courier Bay Access 链与 `BelltownCouriersOpenedBay` 的共享边界。
- `10g:p0004` `UnlockedBaySubmersible`/`BoatbugReturned` 交通/NPC 迁移共享边界。
- `10g:p0005` `SethNpcLocation`/`SethJoinedFleatopia` 迁移共享边界。
- `10g:p0006` `BayMansionAttendant*`/Bay Linecaster key/memento/boards 共享边界。
- `10g:p0007` `upgradedSeafarerCrest`/`completedMemory_seafarer` 是否共享。
- `10g:p0008` Bay Donation/Fishing Hooks board-only 任务结算。
- `10g:p0009` Bay Linecaster Reelbug/Crest Socket Unlocker 奖励同步。
- `10g:p0010` db01 StoryGateGuard 定位更新。
- `10g:p0011` Pilgrim Rags 少一个来源后目标数量。
- `10g:p0012` Great Gourmand 参数位移是否仅索引变化。

## 待实机的最小场景

全部 `status=not_run`，仅给后续功能开发使用；不做验收通过。

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| `10g:rc01` | 双端第一/三幕；一端完成 Bay 初见/Courier Access | `Aqueduct_05/right1 -> Bay_05/left1`；`Bay_01 -> Bay_House` | Bay 任务板、Couriers 对话、`bayIntroSequenceCompleted`/`BelltownCouriersOpenedBay` |
| `10g:rc02` | 双端 `defeatedBayTownAssault` 不同；一端未见过 Smeebug | `Bay_01 -> Bay_Fort_12` | `smeebugSentQuest` 自动值、Smeebug Variant active、Bay Final Treasure 可接取性 |
| `10g:rc03` | 双端 Seth 阶段不同；一端已接 Bay Final Treasure | `Bay_01` Seth Bay NPC；`Aqueduct_05_festival` | `SethNpcLocation`/`SethJoinedFleatopia`/`SethBayConvoFleatopia` |
| `10g:rc04` | 双端 `UnlockedBaySubmersible`/`BoatbugReturned` 不同 | `Bay_01` Boatbug Shop/Game；`Bay_Submersible` | Shop/Game/Boat 变体、`BayBoatbugTargetScene` |
| `10g:rc05` | 双端 Bay Linecaster 阶段不同 | `Bay_Mansion_Interior` | Attendant 对话/板/key/memento、`ReelbugsDeposited` |
| `10g:rc06` | 双端 Giant Gull/Lightning Shield 阶段不同 | `Bay_Island_Tavern`、`Bay_Island_Tavern_Interior`、`Bay_Raft` | Tavern 对话/平台/奖励、`hugeGullPlumeState`/`pickedUpLightningBulb` |
| `10g:rc07` | 双端 Bay Crest 章节进度不同 | `Bay_House -> Bay_Island_Test -> Bay_Fort_08` | Bay Crest/Pt2/Pt3 状态、Fort 门、Bay_Fort_15 入口 |

## 可复现命令与原始输出

本轮私有脚本均在本 run 的 raw 目录旁 `scripts/`（本地、Git 忽略）：

- `identity.py` / `identity.ps1`：新旧安装版本、BuildMetadata、哈希、MVID、bundle 计数；输出 `raw/identity.json`。
- `enumerate_quests.py`：UnityPy 任务系统资产枚举；输出 `raw/quest-assets-{old,new}.json`。
- `build_object_map.py`：dataassets pathId→(class,name) 映射；输出 `raw/dataasset-object-map-new.json`。
- `scan_scene_refs.py`：590/662 场景 typetree 引用与字段扫描；输出 `raw/scene-refs-{old,new}.json`（4508/5414 条，0 错误）。
- `dump_playerdata_fields.ps1`、`dump_quest_signatures.ps1`：`Read-GameIL` 字段/签名 dump。
- `check_baselines.py`：04/06 基线逐行核对；输出 `raw/baseline-check-new.json`。
- `build_new_quest_details.py`：20 个新资产的结构化摘要；输出 `raw/new-quest-details.json`。
- `dump_npc_objects.py`、`dump_fsm_actions.py`：19 个 NPC 身份与关键 FSM action dump；输出 `raw/npc-objects-new.json`、`raw/npc-fsm-actions-new.json`。
- `build_outputs.py`：生成三张 CSV 与 `result.json`；`selfcheck.py` 自检（当前 PASS：113/50/19 行，54 条证据，182 items，21 unknowns，12 policy，7 runtime not_run）。

关键 `Read-GameIL` 命令：

```powershell
& ./scripts/Read-GameIL.ps1 -Type @('GameManager') -Method @('TimePasses','SethTravelCheck') -GamePath 'E:/SteamLibrary/steamapps/common/Hollow Knight Silksong' -Limit 2000
& ./scripts/Read-GameIL.ps1 -FieldRefs 'uniqueUpdatedBool' -GamePath 'E:/SteamLibrary/steamapps/common/Hollow Knight Silksong' -Limit 2000 -Json
& ./scripts/Read-GameIL.ps1 -FieldRefs 'descAppendOverride' -GamePath 'E:/SteamLibrary/steamapps/common/Hollow Knight Silksong' -Limit 2000 -Json
& ./scripts/Read-GameIL.ps1 -Type @('BasicQuestBase') -Method @('get_IsAlreadyUpdated','set_IsAlreadyUpdated') -GamePath 'E:/SteamLibrary/steamapps/common/Hollow Knight Silksong' -Limit 200
```

原始输出、脚本与所有输入哈希见 `result.json` 的 `raw_manifest` / `input_manifest`；命令记录见 `commands`。全部命令退出码 0，场景扫描 `errors=0`，未触发 `-Limit/--limit` 截断。

## 对 TODO 的覆盖

- 覆盖 `docs/TODO.md` 中“任务同步方案”的旧版 89 项分类核对：旧资产语义未变，DLC 新增 20 项未登记。
- 覆盖“其他需要单独验收的剧情关口”的静态部分：32 条旧转场仍存在，db01 FSM 身份变化；新增 DLC 剧情门槛 18 条。
- 覆盖“跳蚤商队迁营”的基线段：30/30 字段与场景仍在。
- 未解决：DLC 奖励 quest 级已对账，物品级/实机待核；Bay Crest Pt3 接取、BoatbugReturned 写入点、组件级 sl02/sl07/fk02 复核；全部实机用例保持 `not_run`。
