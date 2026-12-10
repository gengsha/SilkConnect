# 通用任务同步框架实现与验证记录（2026-12-01）

本记录对应 [TODO.md](TODO.md#任务同步方案) 的“通用任务同步框架”范围，严格隔离在 `src/SilkConnect/Progress/*`、`tests/ProgressRules/*` 与独立脚本/文档内，未改动 `Combat/*`、`Room/*`、`SilkConnect.TestHarness/*`、`SilkConnect.csproj`、`docs/TODO.md` 或 `docs/COOP-VERIFICATION.md`。

## 目标运行环境与构建身份

- 游戏版本：`Hollow Knight: Silksong` `1.0.30000`（Steam build `22479045`）
- Unity 版本：`6000.0.50f1-uum-100966-branch1`
- 目标程序集：`Assembly-CSharp.dll`（SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- 实测插件构建（`Release` + `WITH_SSMP`）：`SilkConnect.dll` SHA-256 `08DBD5DED51C64D22C715D99558C43AAB367DC2937512F8BDF7EDB328B5AA579`
- 实测探针构建（`Release`）：`SilkConnect.TestHarness.dll` SHA-256 `1E582EC9B816068C79FD27058930278C6D117716DCEF0346196B29283EB7FEE1`
- 非 SSMP 独立编译检查（`Release`，无 SSMP API）：0 警告、0 错误

## 实现清单与 89/89 任务资产分类

基于静态扫描资产 [quests.csv](game-scan-prompts/results/01-quests/20261130T153814Z-7f3c9a21/quests.csv)、原生 CIL（`FullQuestBase`、`QuestBoardInteractable`、`DialogueBox`、`YesNoBox`、`GameManager.TimePasses`、`GameManager.LoadedFromMenu`）及场景 FSM 数据，实现以下模块：

1. **[ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs)**：
   - 在枚举末尾追加 74 个稳定任务 `ProgressId`（`500..573`），保留既有 `ProgressId.GreatGourmandCompleted = 6` 与全部旧编号不变。
   - 将 `QuestCatalog.GenericQuests` 注册进 `ProgressCatalog.AllIds()`，自动复用 `RoomServer` / `ProgressPacket` 通用进度广播。
2. **[QuestCatalog.cs](../src/SilkConnect/Progress/QuestCatalog.cs)**：完整覆盖本版本全部 **89** 个任务资产（62 个 `Quest` + 20 个 `MainQuest` + 7 个 `SubQuest`，与 `quests.csv` 逐项 1:1 匹配）：
   - **47 项 `AcceptGatedSettle` 愿望（`500..545` 加 `Brolly Get`）**：房间内按 ID 取完成并集，**仅在本档已接且未完成时**进入统一结算；奖励分为 `SharedProgressId`（复用公共来源 ID 去重发奖）、`LocalAssetOnce`（按 `SilkConnect / QuestReward/<Id>` 单档一次性发放非共享奖励，如念珠串、`Plasmium Gland`、`Growstone`）与 `None`；仅清理显式白名单内的临时任务掉落物（绝不消耗念珠、甲壳碎片、`Pale_Oil`、`Extractor`、`Mossberry`）。城镇建设/捐献及 NPC 救援愿望的跨场景状态变更由游戏原生 `GameManager.TimePasses()` 读取 `QuestCompletionData.IsCompleted` 自动驱动；`Shakra Final Quest` 另同步已验证的 `shakraAidForumBattle` 标记。`Brolly Get` 保留本地接取/裁缝交付，房间完成事实只在本档接取后结算。
   - **1 项 `Dedicated` 愿望（`Great Gourmand`，沿用 ID `6`）**：继续走既有 `GourmandProgress` 专项流程。
   - **7 项 `LocalStoryGate` 愿望（`546..553` 排除 `Brolly Get`）**：`A Pinsmiths Tools`、`Doctor Curse Cure`、`Flea Games Pre`、`Flea Games`、`Soul Snare Pre`、`Soul Snare`、`Wood Witch Curse`。完成记录进入房间并集，但因涉及针升级、诅咒纹章切换、跳蚤庆典或第三幕终局开关，不自动远程完成，保持本档原生流程。
   - **20 项 `LocalStoryGate` 主线（`554..573`）**：全部 `MainQuest`（含 `Bellbeast Rescue`、`The Threadspun Town`、`Grand Gate Bellshrines`、`Citadel*`、`Diving Bell*`、`Black Thread*` 及互斥分支 `Citadel Ascent Silk Defeat` <-> `Silk Defeat Snare`）。完成记录进入房间并集，不自动跳过本档首领、潜水钟、深渊或转幕关口。
   - **7 项 `ExcludedRepeatable` 递送愿望（`ProgressId.None`）**：7 个 `Courier Delivery*` 可重复/失败重置念珠递送任务，保持纯本档独立。
   - **7 项 `DerivedSubQuest` 子阶段（`ProgressId.None`）**：`SubQuest` 为原生标记/道具派生视图（非 `FullQuestBase`），纳入目录统计但不独立结算。
3. **[QuestSyncRules.cs](../src/SilkConnect/Progress/QuestSyncRules.cs)**：
   - 纯 C# 规则引擎：`CanOfferCompletion`、`Evaluate`（接取门槛、对称互斥分支保留 `BlockedByBranchConflict`、前置任务顺序检查 `BlockedByPrerequisite`、原生已完成保留与中断恢复 `RecoverPartialEffects`）、`OrderByDependencies`（`PreviousStep` / `RequiredCompleteQuests` 拓扑排序）与按 `(slot, questId)` 去重合并的 `QuestSettlementQueue`。
4. **[QuestProgress.cs](../src/SilkConnect/Progress/QuestProgress.cs)** 与 **[ProgressRuntime.cs](../src/SilkConnect/Progress/ProgressRuntime.cs)**：
   - **三路触发**：
     1. 本档原生接取（`FullQuestBase.BeginQuest` Harmony Postfix）命中房间完成集立即入队；
     2. 联机期间收到新房间完成记录（`ProgressRuntime.Receive` -> `OnRoomCompleted`）立即检查本档已接未完成任务；
     3. 入房/重连全量同步（`Sample` -> `SyncRoomCompletions`）按依赖顺序扫描全部已接未完成任务及未落盘中断恢复项。
   - **交互忙态与重入保护**：`FullQuestBase.BeginQuest` / `TryEndQuest` 回调深度计数 + `DialogueBox.isDialogueRunning/isBoxOpen` + `YesNoBox.currentYes/currentNo` + `IsInQuestBoardDepositSequence` + `ProgressRuntime` 原有输入/转场/暂停/商店/设施/存档锁。
   - **可重入结算顺序**：先写 `QuestSettling/<Id>` -> **在 `TryEndQuest` 之前**执行奖励逻辑（避免 `QuestCompletion` 类来源被提前视为已领取，同时对已领取来源严格去重）-> 清理白名单临时掉落并调用原生 `TryEndQuest(null, consumeCurrency: false, forceEnd: true, showPrompt: false)` -> 写入已验证后置标记与 `QuestEffect/<Id>` 回执并刷新同场 `QuestBoardInteractable` -> 随 `ProgressRuntime.SubmitSave` 原子保存后再显示弹窗。
   - **任务板捐献去重**：`QuestBoardInteractable.TakeDonateCurrency` 前缀在房间已完成该捐献愿望时跳过重复扣费。

## 验证结果

### 1. 单元测试（`ProgressRules`）

命令：`dotnet run --project tests/ProgressRules/ProgressRules.csproj -c Release`

- 结果：**301 项断言全部通过**（涵盖 89/89 目录完整性、74 个新 `ProgressId` 唯一性与注册校验、对称互斥分支、前置链拓扑排序、三路触发决策、队列按 `(slot, questId)` 合并与槽位隔离、中断恢复 `RecoverPartialEffects`、以及 `ProgressLedger` 合并去重）。

### 2. 隔离双端实机联机回归（`scripts/Test-QuestSync.ps1`）

- 测试脚本：[Test-QuestSync.ps1](../scripts/Test-QuestSync.ps1)（已通过 `scripts/Test-ScriptSyntax.ps1` 语法检查）
- 运行证据：[report.json](../artifacts/quest-sync/20261201-133953-860-d26fea1c/report.json)（`status = "passed"`，独立端口 `61365`，隔离档位 `qsync-a` 槽 1 与 `qsync-b` 槽 2，窗口隐藏且静音）
- 保存日志：[host-bepinex.log](../artifacts/quest-sync/20261201-133953-860-d26fea1c/host-bepinex.log)、[guest-rejoin-bepinex.log](../artifacts/quest-sync/20261201-133953-860-d26fea1c/guest-rejoin-bepinex.log)（两端 SilkConnect 警告与错误均为 `0`）

通过的 6 项实机场景：

1. **先房间完成、后本档接取（`Ant Trapper`）**：房主完成后，未接取的客机保持 `unseen` 且通过共享碎片先获得 1 枚面具碎片（`21`）；客机后续接取后立即异地结算为 `completed`，日志确认 `rewardGranted=False`，面具碎片仍为 `21`（无双倍发放），写入 `QuestEffect/QuestAntTrapper` 并提交保存。
2. **先本档接取、后房主联机完成（`Pilgrim Rags` + `Shakra Final Quest`）**：客机先接取两项愿望并持有 2 个临时掉落物 `Pilgrim Rag`；房主完成后客机异地完成两项愿望，获得 1 串 `Rosary_Set_Medium`、`Pilgrim Rag` 清理为 `0`、解锁 `Shakra Ring` 工具、写入 `shakraAidForumBattle = True` 与 `QuestEffect/*`/`QuestReward/*` 回执。
3. **跨幕、`LocalStoryGate`、未接取与前置门控安全**：房主完成第三幕主线 `Black Thread Pt1 Shamans`、`Rock Rollers` 及第三幕愿望 `Destroy Thread Cores` 后，第一幕客机的 `Black Thread Pt1 Shamans` 不自动完成、`Rock Rollers` 保持 `unseen`、`Destroy Thread Cores` 因缺少前置 `Black Thread Pt1 Shamans` 保持 `accepted`、世界状态 `blackThreadWorld` 保持 `False`。
4. **互斥分支保留（`Huntress Quest` vs `Huntress Quest Runt`）**：客机已接 `Huntress Quest` 时收到房主完成的 `Huntress Quest Runt`，记录 `[progress] quest.conflict ... preserved=local`，客机原分支保持 `accepted` 且互斥分支保持 `unseen`。
5. **离线完成与重连结算（`Fine Pins`）**：客机接取后离线，房主在客机离线期间完成；客机离线时保持 `accepted`，重连后自动一次性异地结算为 `completed` 并获得 1 串 `Rosary_Set_Large`。
6. **重启、读档与重连幂等**：客机保存退出、重启读档并重新入房后，4 项已结算愿望、道具/工具与 `QuestEffect/*`/`QuestReward/*` 回执全部持久化；`Rosary_Set_Medium` 与 `Rosary_Set_Large` 均未重复增加；`Huntress Quest` 保留 `accepted`、`Rock Rollers` 保持 `unseen`、`blackThreadWorld` 保持 `False`；重连后 `quest.settled` 重复触发次数为 `0`（同时确认 `shakraAidForumBattle` 遵循游戏原生 `GameManager.LoadedFromMenu()` 读档清零语义）。

## 已确认边界与后续待验证项

- 本次实机回归使用 `@state` 探针驱动任务接取/完成状态并覆盖 `Tut_02` 异地结算；全部 46 项 `AcceptGatedSettle` 愿望的逐任务原生 NPC 对话/任务板交互（含 `TakeDonateCurrency` 现场捐献免扣费、原生 `BeginQuest` 对话退出瞬间队列延迟结算、以及 `TimePasses()` 换场景后城镇建筑/NPC 表现）仍需在后续联机回归中逐项实操确认。
- 8 项 `LocalStoryGate` 愿望与 20 项 `MainQuest` 当前按保守策略仅共享完成记录而不自动推进本档关口，与 [TODO.md](TODO.md#其他需要单独验收的剧情关口) 中“潜水钟、罪石牢狱、针琴、三乐章、摇篮终局与跳蚤迁营”的独立验收要求保持一致。
