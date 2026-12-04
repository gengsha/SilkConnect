# 01-quests · 全任务清单与完成效果扫描报告

- run-id：`20261130T153814Z-7f3c9a21`
- 扫描时间（UTC）：2026-11-30T15:38Z – 2026-11-30T16:08Z
- 范围：静态扫描；运行时未执行（`runtime_status=not_run`）
- 本轮仓库资料/脚本身份：见 `result.json` 的 `repository_inputs`（16 个文件含 SHA-256）
- result.json：`docs/game-scan-prompts/results/01-quests/20261130T153814Z-7f3c9a21/result.json`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/01-quests/20261130T153814Z-7f3c9a21/`
- 同目录交付：`quests.csv`（89 行，UTF-8 无 BOM）

## 目标与输入身份

| 项 | 值 | 证据 |
| --- | --- | --- |
| 安装路径 | `E:\SteamLibrary\steamapps\common\Hollow Knight Silksong` | e0001 |
| Steam appid / buildid | 1030300 / **22479045**（`appmanifest_1030300.acf`） | e0002 |
| Unity | `6000.0.50f1-uum-100966-branch1`（资产加载返回值） | e0003 |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | e0001 |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | e0001 |
| baseline_match | **true**（与 `scripts/game-target.json` 的哈希/MVID/buildid 全部一致） | e0001,e0002 |

全局 `globalgamemanagers` 哈希也与 `scripts/game-target.json` 一致。未启动游戏、未读存档、未改安装目录。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 任务资产枚举（Quest/MainQuest/SubQuest） | 89 | 89 | 0 | 0 | 完整；62/20/7 与本轮独立复核一致 |
| 逐任务场景/FSM/任务板映射（590 场景包） | 89 | 89 | 0 | 0 | 场景包全扫；非场景 prefab 包未全量扫描 |
| 奖励与 ProgressCatalog 对照 | 31 个有奖励资产的任务 | 31 | 0 | 0 | 无奖励资产的任务记“无” |
| CIL 完成/发奖/持久化链 | 9 组类型（QuestCompletionData、FullQuestBase、QuestBoardInteractable、QuestRewardHolder、GetQuestReward/V2、DeliveryQuestItem、SubQuest、MainQuest、QuestYesNoV2） | 9 | 0 | 0 | 只读 CIL，无 ilspycmd |

- `candidates_discovered = 89 = processed(89) + failed(0) + deferred(0)`，`records_emitted = 89`（items 与 CSV 一致）。
- **complete=false**：89/89 候选均已处理且无失败/暂缓；置 false 的唯一原因是有明确排除范围——非场景 prefab/资产包（如 `materium.bundle`）只做针对性探测、未全量 PPtr 扫描，以及构建不含 localization（display_name 全为 null）。
- 89 个任务资产中：**2 个 item status=unknown**（`Extractor Blue`、`Huntress Quest`），87 个 processed。历史参考值 62/20/7 与本轮实际统计**完全一致**；独立复核见 e0004（按 MonoBehaviour `m_Script.m_ClassName` 直接统计，0 解析错误，其他 dataassets 包无 Quest 类）。

## 全量覆盖差异与最容易卡住 NPC / 门 / 后续任务的证据（优先）

### 1. 资产数量与任务板归属

- 89 = 62 Quest + 20 MainQuest + 7 SubQuest（e0003/e0004）。
- 只有 4 个 `QuestBoardList` 资产，但场景中只有 4 个 `QuestBoardInteractable` 实例、分布在 3 个场景（e0018/e0019）：

| 任务板资产 | pathId | 场景实例 | 列出任务数 |
| --- | --- | --- | --- |
| Belltown Quest Board | 8378000805418082309 | Belltown/9839 | 15 |
| Bonetown Quest Board | -2687879039201136914 | Bonetown/20771 | 8 |
| Enclave Quest Board | -7334529989433685033 | Song_Enclave/8252,8253 | 10 |
| Pilgrims Rest Quest Board | 7968703267282037361 | **无场景实例** | **0** |

- **最容易卡住后续任务**：33 个任务只出现在任务板列表里，没有 NPC `BeginQuest` 引用（如 `Destroy Thread Cores`、`Fine Pins`、`Building Materials` 链、`Songclave Donation 1/2`、`Skull King`）。它们的接取与交付都依赖任务板 UI 队列；远程结算若跳过任务板，这些任务在本档无法推进。
- `Pilgrims Rest Quest Board` 列表为空且无场景实例 → 该板在 22479045 是未使用/停用资产（未知项 u0006）。

### 2. 任务板交付会排队、会抢英雄控制

- `QuestBoardInteractable.ProcessQueuedCompletions`（token `0x060033D2`）从 `queuedCompletions` 逐个 `TryEndQuest(cb,false,true,true)`；回调 `b__0`（token `0x06009360`）先 `preSpawnedItems.PreSpawnGet`，否则 `SavedItem.Get(RewardCount, true)`，再 `ExecuteDelayed(1f)` 递归处理队列（e0010、e0021）。
- 回调里若 `SavedItem.GetTakesHeroControl()` 为真会直接 `ret`，由原生拾取流程接管；这是**异地结算最容易卡住 NPC/奖励台**的点：不能只写 `IsCompleted` 就结束，还要处理奖励预生成/英雄控制（未知项 u0009，实机 case r0003）。
- 奖励数量走 `FullQuestBase.get_RewardCount()`：`PlayerData.blackThreadWorld && rewardCountAct3>0` 时用第三幕数量（e0016），7 个 Courier Delivery 任务受影响（180/200/410/480/650 等）。

### 3. 主线任务靠“下一阶段 BeginQuest”静默完成

- `FullQuestBase.BeginQuest`（token `0x06003376`）先 `SilentlyCompletePrevious()`：沿 `previousQuestStep` 链把已接取的前一阶段 `SilentlyComplete()`，并置 `WasEverCompleted`（e0007）。`TryEndQuest` 也会把整条 previous 链静默完成（e0008）。
- 因此 **16 个任务**（Black Thread Pt0–Pt6 链、Citadel Ascent 链、Diving Bell 链等）没有直接 `EndQuest` 调用，由下一阶段的接取点完成。共享结算必须**按任务链顺序**应用，不能只发最终阶段，否则中间阶段的 `IsCompleted`/`WasEverCompleted` 与本档接取状态不一致（推导项，见“静态推导”）。

### 4. 子阶段完成依赖场景外标记

- `SubQuest` 继承 `SavedItem`：`IsAccepted` 恒 true；`IsCompleted = !CanGetMore()`；`CanGetMore()` 只在 `linkedBool==false` 或 `targetCounter` 完成数 < `targetCount` 时返回 true（e0014）。
- `linkedBool` 的读取/写入点已定位到场景（e0021）：
  - `HasMelodyArchitect`：Cog_09/6654（puzzle cylinders）、Song_Enclave/7847（Enclave Simple NPC Short Horned）
  - `HasMelodyConductor`：Hang_12/3283（Last Conductor NPC）、Song_Enclave/7847
  - `HasMelodyLibrarian`：Library_08/8972（Librarian）、Song_Enclave/7847
- **卡点**：`CollectedHeartHunter/Coral/Flower` 在 590 场景与 IL 字符串里都没有写入点；只在 `materium.bundle`（绝对路径见 evidence e0022 的 `input_path`）的 MateriumItem（Hunter/Coral/Flower Heart）`playerDataCondition` 中被读取（e0022，未知项 u0004）。Heart 子阶段的完成无法仅靠场景数据落地。
- `SubQuest.Get(bool)`（token `0x060034AC`）会写 `linkedBool=true` 并 `targetCounter.Get()`，但 CIL 调用者与场景 FSM 动作里都没找到调用点（未知项 u0003）。

### 5. 可重复递送任务的失败/重接会改写完成记录

- `DeliveryQuestItem.CancelQuest`（token `0x0600117C`）：若 `WasEverCompleted` → `SilentlyComplete`；否则向 `PlayerData.QuestCompletionData.SetData(name, default)` **清空该任务的接取/完成记录**；`BreakAllInternal` 会把携带物 `Take(0)` 并置 `BelltownCouriersBrokenDlgQueued`（e0013）。
- 7 个 `Courier Delivery*` 通过 Belltown `SimpleQuestsShopOwner`（10152）的 `quests[]` 接取，`IsRepeatable`/`AppearCondition`/`PurchasedDlg` 在资产里（e0020）。重复完成、受击/超时失败、重接的共享去重规则未定（p0003）。

### 6. 全局状态与场景效果分离

- `QuestManager` 实例在 `Menu_Title/17927`（常驻），完成/接取状态写入 `PlayerData.QuestCompletionData`（e0005/e0006），因此**跨场景可读**。
- 但完成时的 NPC/门/后续任务效果来自调用 `EndQuest` 的当前场景 FSM（如 `Song_09b/10405`、`Belltown_basement/5255`、`Cog_Dancers/5640`、`Ward_09/3611`）——跨场景持久效果未逐项证明（u0009）。门/剧情完整路线交 06-story-gates，费用/重复奖励规则交 08-rewards-shops-crafting。

## 已确认事实与证据

1. **持久化结构**：`PlayerData.QuestCompletionData : SerializableNamedList<Completion, NamedCompletion>`；`savedData: List<NamedCompletion>`（Name + Data），反序列化重建 `RuntimeData` 字典；`Completion` 字段 `HasBeenSeen/IsAccepted/CompletedCount/IsCompleted/WasEverCompleted`（e0005）。
2. **接取写入**：`FullQuestBase.set_Completion` 按 `quest.name` 调 `SetData`，再 `QuestManager.IncrementVersion`（token `0x06003368`，e0006）；`BeginQuest` 置 `IsAccepted=1`、清 `IsCompleted/HasBeenSeen`、曾完成则 `WasEverCompleted=1`（e0007）。
3. **完成写入**：`TryEndQuest`（token `0x0600337C`）`SetCompleted()`，可选 `ConsumeTargets`（42 个任务 `consumeTargetIfApplicable=1`，e0009），`InventoryPaneList.SetNextOpen("Quests")`、`UpdatedQuest`、成就、`QueueSaveGame`、`QuestType.OnQuestCompleted`（e0008）。
4. **前置判定**：`get_IsAvailable`（token `0x0600335A`）依次检查 `requiredCompleteQuests`、`requiredUnlockedTools`、`requiredCompleteTotalGroups`、`persistentBoolTests`、`playerDataTest`（e0017）。`MainQuest.CanComplete` 还要求子阶段完成数 ≥ `subQuestsRequired`（e0015）。
5. **发奖入口**：
   - 任务板：`SavedItem.Get(RewardCount,true)`，或 `preSpawnedItems.PreSpawnGet`（e0010）。
   - 奖励台：`QuestRewardHolder` 只在 `quest.IsCompleted && !pickupPdBool` 时显示；`OnItemPickup` 调 `RewardItem.TryGet(false,true)`、写 `pickupPdBool=true`（e0011）。`Song_09b/9979 pale_oil_holder` 是当前唯一实例，`pickupPdBool=GotGourmandReward`（e0021）。
   - FSM：`GetQuestReward/GetQuestRewardV2` 只把 `RewardItem` 写进 `StoreReward`（V2 另写 `StoreAmount=RewardCount`），实际发放由后续 `SavedItemGet/CreateObject` 完成（e0012）。
6. **奖励与现有 ID 对照**（`ProgressCatalog.cs`）：11 个任务奖励已有 `ProgressId`（Longneedle 346、Tack 337、Pinstress Tool 351、Flea Brew 326、Shakra Ring 334、Poison Pouch 352、Lifeblood Syringe 329、Tool Kit→ToolKitCrowFeathers 287、Tool Pouch→ToolPouchJournal 282、Pale_Oil→GreatGourmandPaleOil 7、四任务面具碎片 292–295、Save Sherma 线轴 304）；13 个是货币/念珠串（按 TODO 排除共享）；`Plasmium Gland`、`Growstone` 无匹配 ID，给出候选稳定身份 `QuestReward/<quest>`（不分配协议号）。
7. **互斥/隐藏**：仅 `Huntress Quest Runt.cancelIfIncomplete=[Huntress Quest]`、`Citadel Ascent Silk Defeat.hideIfComplete=[Silk Defeat Snare]`；`markCompleted` 全为空；`Beastfly Hunt.requiredCompleteQuests` 含空引用（u0010）。

## 与现有实现的差异

| 任务/来源 | 现有实现 | 状态 |
| --- | --- | --- |
| Great Gourmand | `GourmandProgress.cs`：`BeginReward/TryGetReward/TryComplete/MarkRewardCollected`，读取 `GotGourmandReward`，自建 `SilkConnect/GreatGourmand/PaleOil` 回执 | 已定位原生完成流程；仅有样本实测记录（协议 10） |
| Journal | `ProgressId.Journal` (1)、`ToolPouchJournal` (282)；`SharedItemProgress.HasCoopQuestRewardReceipt` 读 `QuestCompletionData` | 奖励来源已登记；接取/交付未实现 |
| Crow Feathers | `ToolKitCrowFeathers` (287)，QuestCompletion key=Crow Feathers | 奖励来源已登记 |
| Ant Trapper / Beastfly Hunt / Destroy Thread Cores / Sprintmaster Race | 面具碎片 `FragmentSource(QuestCompletion)` 292–295 | 奖励来源已登记 |
| Save Sherma | 线轴 `SpoolQuestSaveSherma` (304)；`BeforeCreateObject` 跳过 `Ward_09 Get Spool Piece` | 奖励来源已登记 |
| Rock Rollers | `Bone10MemoryLocket` (263) `linkedQuest=Rock Rollers` | 关联拾取来源已登记；任务本身未接 |
| Courier Delivery ×7 | 无；奖励是货币 | 仅资产元数据 |
| 其余 70 个任务 | 无任务专用实现 | 仅资产元数据（已枚举） |

- 没有任何任务的“接取 → 目标 → 交付 → 发奖 → 持久效果”被整体实现；现有代码是**按奖励来源**接入，不是“任务已同步”。`SharedItemProgress.PatchGetQuestReward/V2` 与任务板去重只处理重复发奖，不推进任务状态。
- `ProgressCatalog.cs` 的 `FragmentSource/UpgradeSource(QuestCompletion, key="<quest>")` 依赖 `QuestCompletionData.IsCompleted`，可作为后续任务同步的现成读取点，但目前只用于奖励去重。

## 静态推导与假设

- **derived**：任务链完成。16 个任务没有直接 `EndQuest`，按 `previousQuestStep` + `BeginQuest→SilentlyCompletePrevious` 推导为“下一阶段接取时完成”。支持：e0007/e0008；缺：实机链式接取顺序。
- **derived**：33 个任务板任务可在板交付，依据 `canTurnInAtBoard=1` + `QuestBoardList.list` + `ProcessQueuedCompletions`。缺：Pre 条目可见性（u0008）。
- **derived**：Courier Delivery 通过 Belltown `SimpleQuestsShopOwner.quests[]` 接取；缺：`IsRepeatable` 的运行时分支。
- **derived**：SubQuest 完成 = `linkedBool` 且 `targetCounter` 达标；`SubQuest.Get` 的调用点未知（u0003）。
- **inferred**：`CollectedHeart*` 由 Heart 记忆/Materium 授予流程写入（`materium.bundle`，e0022）；未在场景/IL 找到写入点，不能推导为“不存在”。
- **inferred**：跨场景效果（NPC 移位、门、后续任务）只由当前场景 FSM 触发；是否另有持久标记驱动，需 06/逐任务探针。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查/决策 |
| --- | --- | --- | --- | --- |
| u0001 | Extractor Blue 的接取/完成/发奖入口 | e0003；仅 questTypeColors 引用 | 无 BeginQuest/EndQuest/奖励引用 | 查 Crawl_08 Blue Scientist 的 FSM 模板参数与 dataassets prefab |
| u0002 | Huntress Quest 是否有独立接取点 | e0003；room_huntress/853 CheckQuestState | 只有 Runt 变体有 BeginQuestV2 | dump room_huntress/853 变量槽 |
| u0003 | SubQuest.Get 的调用点 | e0014,e0021 | CIL/场景 FSM 均未命中 | 搜 SavedItemGet 的 FsmObject 是否指向 SubQuest |
| u0004 | CollectedHeart* 写入点 | e0022 | 场景/IL 无写入，仅 MateriumItem 读取 | 解码 materium.bundle 授予流程 |
| u0005 | 显示名/本地化 | e0003 | 构建无 localization | 语言表或实机任务面板 |
| u0006 | Pilgrims Rest 任务板是否启用 | e0018,e0019 | list=[] 且无场景实例 | 查场景 Quest_Board 启用状态 |
| u0007 | 第三幕奖励数量按哪方幕次 | e0016 | 读 `blackThreadWorld`，共享时可能跨幕 | 第一/三幕隔离档交付同一任务 |
| u0008 | 任务板 Pre 任务可见性 | e0018,e0003 | 空 target 的链式阶段 | 实机打开任务板记录 |
| u0009 | 哪些完成效果只对当前场景生效 | e0008,e0014 | 只证明同场景 FSM 事件 | 逐任务完成瞬间记录对象事件并重进 |
| u0010 | Beastfly Hunt 空前置槽含义 | e0017,e0003 | describe_pointer 对 m_PathID=0 返回 null | 读原始 typetree 数组槽 |
| u0011 | 其他安装是否同哈希 | e0001,e0002 | 仅本机核验 | 目标机复算哈希/buildid |
| u0012 | Extractor Blue Worms 接取点 | e0003；crawl_08/2655 CallMethodProper | 无 BeginQuest/QuestYesNo | dump crawl_08/2655 方法参数 |

待决策规则（不自行定答案）：`p0001` 互斥任务远程完成集如何处理本档分支；`p0002` `rewardCountAct3` 按哪方幕次；`p0003` 可重复递送任务的共享 ID 规则；`p0004` 远程结算是否允许代跑任务板交付动画。详见 `result.json.policy_questions`。

## 待实机的最小场景

全部 `status=not_run`，仅作后续功能开发的测试计划：

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| r0001 Great Gourmand 异地交付 | 双隔离档；房主已接并持 5 食材 | Belltown 接取 → Song_09b 交付 → pale_oil_holder | 完成记录只写一次、油按来源去重、重启后 NPC/门一致 |
| r0002 递送失败/重复 | 隔离档；Belltown Couriers 已解锁 | 商店对话接取 → 受击破碎 → 重接 → 再完成 | 空 Completion 重置、重复奖励、保存后重连 |
| r0003 任务板交付 | 隔离档；Ant Trapper 可接 | Belltown/9839 接取 → 收集 Heart Piece → 回板交付 | 碎片只加一次、队列不重复、Pre 条目可见性 |
| r0004 主线链静默完成 | 隔离档；Bellbeast Rescue 未完成 | Bellway 救援 → TryEndQuestV2 | Begin/End 持久写入、跨场景效果范围 |

## 可复现命令与原始输出

- 全部命令（24 条，含 UTC/参数/退出码/原始输出路径）见 `result.json.commands`；raw 文件 65 个，哈希见 `raw_manifest`。
- 关键脚本（均在 `artifacts/game-scans/01-quests/20261130T153814Z-7f3c9a21/scripts/`）：
  - `run_logged.sh`（命令记录）、`verify_quest_counts.py`（独立计数，e0004）
  - `dump_cecil.ps1` + `read_quest_il.ps1`（CIL，e0005–e0017）
  - `scan_quest_pptrs.py`（590 场景 PPtr 全扫，109 s，0 错误）
  - `dump_assets.py`（任务板/场景 typetree）、`query_indexes.py`（共享索引哈希+查询）
  - `build_routes.py`、`make_outputs.py`（派生表与交付物）
- 共享索引复算哈希与主控给出一致：scenes `7B02B7…68E3`、fsm-states `3978CF…0F48C`、scene-strings `B59851…A671F`、il-string-literals `7A3EAA…A667`（e0021，`raw/out/index-queries.log`）。
- 复现顺序：`run_logged.sh quest-enum …` → `verify_quest_counts.py` → `scan_quest_pptrs.py` → `dump_assets.py` → `read_quest_il.ps1` → `query_indexes.py` → `build_routes.py` → `make_outputs.py`。
- 自检（`raw/out/selfcheck.log`，26/26 PASS）：`result.json` 可解析；111 个 evidence 全部被 items/unknowns/policy 引用且无悬空引用；CSV 89 行、UTF-8 无 BOM、任务键与 items 一致；manifest 与命令输出路径均存在。注：`raw_manifest` 中 `commands.jsonl` 与 `selfcheck.log` 的哈希是生成时快照，之后追加以外的自检记录不改变结论。
