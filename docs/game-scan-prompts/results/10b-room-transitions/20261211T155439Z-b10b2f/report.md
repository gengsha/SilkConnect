# 10b-room-transitions · 房间、转场与 DLC 入口扫描报告

- run-id：`20261211T155439Z-b10b2f`
- 扫描时间（UTC）：2026-12-11T15:54Z 起，2026-12-11T16:34:17Z 前完成
- 范围：静态扫描；运行时未执行。未启动游戏，未调用 `Start-Debug`/`Test-RoomSuite`/MCP 运行时入口，未修改游戏、存档、插件、生产源码或共享扫描器，未执行 git add/commit。
- 本轮仓库资料/脚本身份：`AGENTS.md`、`docs/game-scan-prompts/00-COMMON.md`、`10-DLC-COVERAGE-SCAN.md`、报告/JSON 模板、`docs/TODO.md`、`docs/DEVELOPMENT.md`、`docs/ROOM-SYNC-20261203.md`、`scripts/game-target.json`、`scripts/silksong_assets.py`、`scripts/Read-GameIL.ps1` 及 03/05 旧报告表的 SHA-256 见 `result.json` 的 `repository_inputs`。
- result.json：`docs/game-scan-prompts/results/10b-room-transitions/20261211T155439Z-b10b2f/result.json`
- 派生表：`rooms.csv`、`transitions.csv`、`special-transitions.csv`（特殊入口边）、`graph.mmd`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/10b-room-transitions/20261211T155439Z-b10b2f/`

## 目标与输入身份

本轮实测身份与分派提示给出的数值一致。旧版用于基线，新版是 `target`。

| 项目 | 旧版（baseline_target） | 新版（target） |
| --- | --- | --- |
| 游戏路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000`（branch `release-1`） | `33339`（branch `release-1`） |
| PlayerSettings.bundleVersion（实测） | `1.0.30000` | `1.1.33339` |
| BuildMetadata.json SHA-256 | `CDFBBC693EF41225AF96F8C58570895D5DF634AA8F887D1E49187853BA3CE400` | `562E0EB7D7DE6BA7E20F43DE9EF68CED98EF90CD991F4358ECEA1DFDA232C937` |
| Assembly-CSharp.dll SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| scenes bundle 数 | 590 | 662 |
| Steam build | `22479045`（`scripts/game-target.json` 基线） | `27278562`（`appmanifest_1030300.acf`） |
| `baseline_match` | `true` | `false` |

身份证据：`10b:e0001`、`10b:e0002`；索引：`10b:e0003`、`10b:e0004`；bundle 文件级差分：`10b:e0005`。两版索引均在本轮 raw 下用 `scripts/silksong_assets.py --build-index` 重建，记录了 Unity 版本、sceneCount、输入路径和完整参数；没有沿用 `artifacts/scene-index.sqlite`（该旧索引无 game-path/输入哈希，只作线索）。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 新版 TransitionPoint 行 | 1768 | 1768 | 0 | 0 | 枚举完整；108 行为无目标到达点/占位 |
| 新版非空目标边的目标入口解析 | 1660 | 1610 | 50 | 0 | `complete=false`：45 条 `[dynamic]`、3 条目标场景缺失、1 条目标入口缺失、1 条入口为空 |
| 旧版 TransitionPoint 行 | 1506 | 1506 | 0 | 0 | 枚举完整；66 行为无目标到达点/占位 |
| 旧版非空目标边的目标入口解析 | 1440 | 1392 | 48 | 0 | `complete=false`：47 条目标场景缺失（含 `[dynamic]`）、1 条入口为空 |
| 新版场景（rooms） | 662 | 662 | 0 | 0 | 索引级完整；特殊入口 typetree 明细只覆盖 75 个候选场景 |
| 特殊入口 typetree 场景（72 新 + Aqueduct_05/Shadow_23/Belltown） | 75 | 75 | 0 | 0 | 选定集合完整，0 解析错误；2,257 条相关 FSM action |
| 特殊入口边（special-transitions.csv） | 42 | 17 | 25 | 0 | 静态可确认 17；25 条为 `[dynamic]`/未解析，非解析异常 |
| DLC 外部连接边（2 正向 + 2 反向） | 4 | 4 | 0 | 0 | 完整；两门均为新增 TransitionPoint |
| 与 bay_* 相关的新版边 | 262 | 262 | 0 | 0 | 枚举完整；216 条 bay 内部边，2 条旧场景入口，2 条 bay 到旧场景返回边 |
| 同名旧版 bundle 哈希变化场景 | 590 | 590 | 0 | 0 | 哈希可读；但 590 个同名 bundle 全部变化，哈希不能区分房间改动，改用结构/组件/FSM 差分 |

覆盖口径：`candidates = processed + failed + deferred`。JSON 的主口径为“新版非空目标边的目标入口解析”：候选 1,660 = 已解析 1,610 + 失败 50 + 暂缓 0；失败逐条列在 `coverage.failures`。旧版解析、新版 rooms、特殊入口场景等按上表分别统计，不计入 JSON 主口径；因此总体 `complete=false`，原因列在 `coverage.limits`。`records_emitted=3978` = transitions.csv 3,274 行（新旧两版）+ rooms.csv 662 行 + special-transitions.csv 42 行，不等于候选数，已在 JSON 中说明。

候选枚举方法：两版各自建 SQLite 索引（scripts/fsms/transitions/flags），从 `transitions` 表枚举全部 `(scene, path_id, gate, target_scene, entry_point, is_door)`；目标入口先在目标版本的 `scripts` 表按 `(scene, game_object)` 定位，未命中时回退读取目标场景全部 GameObject 名称。特殊入口用 75 个候选场景的 typetree 与 PlayMakerFSM action 参数池解析；附加场景关系用全部 37 个 `SceneAdditiveLoadConditional` 组件。FSM 参数池中 type 12/39/42（enum/array/变量引用）未完全解码，涉及这些参数的条件按 unknown 处理（`10b:u0012`）；本轮查询未触发 `--limit` 截断。`rooms.csv` 的 `title` 使用规范场景名，未解析本地化区域标题；`area` 由场景名前缀推导。

失败项与截断单列：

- 新版 50 条非空边未解析，逐条见 `result.json` 的 `coverage.failures`：45 条 `[dynamic]`、3 条目标场景缺失、1 条目标入口缺失、1 条入口为空。
- 特殊入口边 42 条中 25 条 `failed` 是 `[dynamic]`/未解析（23 条空 `BeginSceneTransition` + 潜水器最终目的地 + StagTravel 节点），不是解析异常；静态可确认 17 条。
- 旧版 48 条非空边未解析：47 条目标场景缺失（含 `[dynamic]`）、1 条入口为空；旧版按基线统计，不进入 JSON 主口径。
- 未解析 PPtr：TransitionPoint 的 `targetScene/entryPoint` 均为内嵌字符串，不需要外部 PPtr 解析；目标入口对象按各自场景重新定位。`m_Script` 的 MonoScript 映射由索引一次构建，未出现脚本名为空的特殊入口记录。
- 截断：本轮所有 `--find-name`/`--limit` 查询均未达到上限（最大命中 184）；索引构建未使用 `--limit-scenes`。共享 `--build-index` 对单个对象的 typetree 解析失败静默跳过且不计数，本轮无法给出索引内解析失败条数；该限制已写入 `coverage.limits`。

## 已确认事实与证据

### 1. 普通出口：新版 1768 行、旧版 1506 行，pathId 不跨版本稳定

- 新版：1,609 条边的目标入口是目标场景的 `TransitionPoint`，1 条目标入口位于附加场景（`Room_Caravan_Interior` → `Greymoor_08/door1`），108 条为无目标到达点/占位，48 条目标场景缺失，1 条目标入口缺失，1 条入口为空（`Abyss_Cocoon` 同场景空入口）。证据 `10b:e0006`、`10b:e0029`。
- 旧版：1,391 + 1 条附加场景入口解析成功，66 条无目标，47 条目标场景缺失，1 条入口为空。旧版索引 590 场景 / 1,506 行（`10b:e0003`），新版 662 场景 / 1,768 行（`10b:e0004`）。
- 结构差分：新增 259 条边，删除 0；其中 257 条位于 71 个新 bay 场景，2 条位于旧场景 `Aqueduct_05`、`Shadow_23`。913 条同名边的 pathId 变化，说明 pathId 不能跨构建复用；同名对象必须按各自构建重新定位。证据 `10b:e0027`。
- 旧场景中只有 `Aqueduct_05`、`Shadow_23` 的 TransitionPoint 元组发生变化；其余旧场景的转场结构未变。`Greymoor_08` 的 `door1` 不在基础包，而在附加场景 `Greymoor_08_caravan`（TransitionPoint pathId 1927，loader pathId 8025，条件 `CaravanTroupeLocation==1`）。证据 `10b:e0023`。

### 2. DLC 入口：旧场景各新增一个步行入口

| 入口 | 新版源对象 | 目标 | 证据 |
| --- | --- | --- | --- |
| A | `Aqueduct_05/right1` TransitionPoint pathId `8814`（`isADoor=0`、`isInactive=0`、`entryOffset=(-1.7,0)`、respawnMarker 8294） | `Bay_05/left1`（pathId 12216） | `10b:e0010`、`10b:e0012` |
| B | `Shadow_23/right1` TransitionPoint pathId `1555`（`isADoor=0`、`isInactive=0`、`entryOffset=(0,0)`、respawnMarker 1406） | `Bay_04/left1`（pathId 10976） | `10b:e0011`、`10b:e0013` |

旧索引中 `Aqueduct_05` 只有 `left1 → Aqueduct_03`，`Shadow_23` 只有 `left1 → Shadow_02`；两个 `right1` TransitionPoint 是新版新增。目标入口均为新版各自构建中的真实 `TransitionPoint`，不是沿用旧 pathId。两条入口脚本本身没有 PlayerData/物品/剧情条件字段（`gate_conditions_read=none_found_on_transitionpoint`），但房间可达性、能力前置和剧情门未静态证明，记为 `10b:u0001`。

返回边均存在：`Bay_05/left1 → Aqueduct_05/right1`（`10b:new:0179`），`Bay_04/left1 → Shadow_23/right1`（`10b:new:0177`）。`Bay_05` 返回出口附近未发现门控；`Bay_04` 返回出口内侧 3.07 单位、同高处有 `One Way Wall`（GameObject 200，Transform x=5.57/y=11.51；left1 Transform x=2.5/y=11.0），挂 `PersistentBoolItem` pathId 10978（持久 ID `BayReturnOnewayWall`）和 `break_floor` FSM（`NAIL HIT→Hit`、`HEAVY→Instant Break`）。从 Bay 侧返回需先破墙；单向方向与 `bay04_brokeReturnWall` 的写入关系未静态证明，记为 `10b:u0002`。证据 `10b:e0013`、`10b:e0030`。

### 3. 有证据的 DLC 入口到出口路线

以下路线全部由新版 TransitionPoint 边组成，目标入口均验证为对应版本的 `TransitionPoint`（证据 `10b:e0026`，每条边的 row 见 `transitions.csv`）：

```text
Shadow_23/right1 --(10b:new:1348)--> Bay_04/left1
Bay_04/right1     --(10b:new:0178)--> Bay_03/left1
Bay_03/right1     --(10b:new:0175)--> Bay_01/left1
Bay_01/top1       --(10b:new:0157)--> Bay_02/bot1
Bay_02/top1       --(10b:new:0168)--> Bay_05/bot1
Bay_05/left1      --(10b:new:0179)--> Aqueduct_05/right1
```

即：从 `Shadow_23` 入口进入 `Bay_04`，经 `Bay_03` 到 `Bay_01` 主镇，再经 `Bay_02` 到 `Bay_05`，从 `Aqueduct_05` 出口回到旧世界。反向走同一路线可回到 `Shadow_23`，但 `Bay_04` 出口需先破 `BayReturnOnewayWall`；`Bay_05 → Aqueduct_05` 出口附近无门控证据。

静态 TransitionPoint 边中，通向旧世界的只有上述两个入口/出口；但 DLC 内部还有水下交通与船坞路线，它们不是额外的旧世界静态出口。`Bay_Submersible/Machine → Cinematic_Submarine_travel` 是静态可确认的过场加载边，最终目的地由 `BaySubmersibleLocation`/`BaySubEnteredFromScene` 在运行时决定；`Cinematic_Submarine_travel/StagTravel` 同样只作为动态过场节点。`Bay_01/BayBoatbugShop.travelLocations` 的 8 个目标场景均静态可确认，但 `entryGateName` 为空、落点入口由运行时决定；`Bay_02/Present→Bay_Pirate_Intro`、`Bay_Open_Sea/Catching Game Control→Bay_01`、`Bay_Ship_03→Bay_Ship_Escape`、`Bay_Ship_Escape/door_escape→Bay_Treasure_Island`、`Bay_01/Bay Boatbug Game Pre→Bay_Open_Sea`、`Bay_Pirate_Intro/Cutscene Group→Bay_House` 是 FSM 字面量过场边。上述特殊入口统一记录在 `special-transitions.csv`；静态边与 `[dynamic]` 边分列，详见第 7 节。

### 4. DLC 开场与剧情链

- `Bay_02` 的 `Present/Sequence Control` FSM（pathId 24446）在 `Blackout` 预载 `Bay_Pirate_Intro`，在 `Change Scene` 调用 `BeginSceneTransitionV2` 到 `Bay_Pirate_Intro`，`entryGateName=door_wakeTiedUp`。这是脚本触发的过场入口，不在 TransitionPoint 表中（证据 `10b:e0017`）。
- `Bay_Pirate_Intro` 的 `Cutscene Group/Control` FSM（pathId 4156）在 `Transition` 状态 `BeginSceneTransitionV2` 到 `Bay_House`，`entryGateName=door_wakeOnGround`（证据 `10b:e0016`）。
- `Bay_House` 的 `door_wakeOnGround` FSM（pathId 863）在 `Save?` 状态写 `bayIntroSequenceCompleted=1`，并启动信使相关任务（`CheckQuestStateV2`/`BeginQuestV2`）；该房间由 `Bay_01/door2 → Bay_House/right1` 进入（证据 `10b:e0015`、`10b:e0014`）。
- 因此，DLC 开场完成标记是 `bayIntroSequenceCompleted`，由 `Bay_House` 写入；`GameManager.TimePasses()` 读取该字段（CIL，证据 `10b:e0022`）。它不是入口门：两个入口 TransitionPoint 均不读取该字段。

### 5. DLC 快速旅行、船坞与附加场景

- `Bay_Submersible` 的 `Machine/Sub Map` FSM（pathId 3799）：`Ensure Unlocked` 写 `UnlockedBaySubmersible=1`；`Can Travel?` 读 `BaySubEnteredFromScene`、`upgradedSeafarerCrest`；`Set Respawn` 写 `BaySubmersibleLocation`；`Armada Saves` 设置 `Bay_Armada/Death Respawn Marker Sub`；`Load Next Scene` 写 `nextScene=Room_Town_Stag_Station` 并 `LoadSceneSingleCustom Cinematic_Submarine_travel`；`Shells` 安装 `SubmersibleInstalledShells`（证据 `10b:e0018`）。
- `Cinematic_Submarine_travel` 挂 `StagTravel`（pathId 26），`cinematicType=1`、`achievementKey=BAY_GET_SUB`，并有 normal/children 视频引用；与 `Cinematic_Stag_travel` 的 `StagTravel` 同一机制（证据 `10b:e0019`）。
- `Bay_01` 的 `BayBoatbugShop`（pathId 18791）序列化 `travelLocations`（目标场景、显示名键、`DiscoveredLocation_*` 出现条件、费用）；C# `BayBoatbugShop.OnPurchasedItem` 写 `PlayerData.BayBoatbugTargetScene`，FSM 17776 在 `Load Scene` 读取该字符串后 `BeginSceneTransition`（证据 `10b:e0020`、`10b:e0022`）。
- 附加场景：`Bay_01` 的 `invasion loader`（pathId 17632）在 `defeatedBayTownAssault=false`、`UnlockedBaySubmersible=true`、`completedMemory_seafarer=true` 时加载 `Bay_01_boss`；`Bay_Island_Basement` 的 `Boss Scene Loader`（pathId 17642）在 `BaySubmersibleDidFirstTravel=false` 时加载 `Bay_Island_Basement_boss`（证据 `10b:e0021`、`10b:e0060`）。

### 6. 信使与稳定标记

- `Belltown` 的 `Couriers Quest Giver/Dialogue` FSM（pathId 9998）在 `Has Met?` 读取 `bayIntroSequenceCompleted` / `BelltownCouriersOpenedBay`，在 `Bay Notify`、`Bay Complete Convo 2` 等状态写 `BelltownCouriersOpenedBay=1`，在 `Bay Quest Available` 写 `BelltownCouriersBayQuestAvailableDlg=1`（证据 `10b:e0014`）。
- CIL 直接引用：`BelltownCouriersOpenedBay` 0 处、`UnlockedBaySubmersible` 0 处（都是 FSM-only 标记）；`BaySubmersibleLocation` 7 处（含 `RecordDoorEntry.RecordEntry` 写入）；`bayIntroSequenceCompleted` 1 处（`GameManager.TimePasses` 读取）；`BayBoatbugTargetScene` 2 处（`BayBoatbugShop.OnPurchasedItem` 写入）；`BaySubEnteredFromScene` 3 处（`FastTravelCutscene` 读、`GameManager.FixUpSaveState` 写、`GameMap.GetSceneName` 读）。证据 `10b:e0022`。
- PlayerData 字段从 1,359（旧）增至 1,533（新），新增 175 个字段；与 DLC 入口/房间相关的稳定标记包括 `bayIntroSequenceCompleted`、`UnlockedBaySubmersible`、`BaySubmersibleDidFirstTravel`、`BaySubmersibleLocation`、`BaySubEnteredFromScene`、`BelltownCouriersOpenedBay`、`BelltownCouriersBayQuestAvailableDlg`、`BayBoatbugTargetScene`、`visitedBay*`、`DiscoveredLocation_*`。

### 7. 特殊入口与区域机制（选定 75 场景）

75 个场景共记录 1,472 个特殊组件和 2,257 条相关 FSM action，0 解析错误（`10b:e0025`）。特殊入口边单独落在 `special-transitions.csv`：42 条，其中静态可确认 17 条（6 条字面量 FSM 过场、8 条船坞目标、2 条附加场景、1 条潜水器到过场场景），`[dynamic]`/未解析 25 条（23 条空 `BeginSceneTransition` + 潜水器最终目的地 + StagTravel 节点）；`SetHeroSceneTransitionBlock` 35 条、`OpenBaySubTravelMap` 1 条、`StartPreloadingScene` 7 条不建边（临时锁/UI/预载重复）。主要机制：

- 交通/过场：`StagTravel`（`Cinematic_Stag_travel`、`Cinematic_Submarine_travel`）、`BayBoatbugShop`（Bay_01）、`SceneTransitionZone`（Clover_01b、Memory_Ant_Queen、Memory_Coral_Tower、Memory_Red、Shellwood_11b_Memory）。
- 长椅/出生点：`RestBench`（新版 128 个，含 Bay 场景的 `RestBench_Boat`）、`BellBench`（12 个旧场景付费钟椅）、`RespawnMarker`/`HazardRespawnMarker` 与 `HazardRespawnTrigger`。
- 附加场景：37 个 `SceneAdditiveLoadConditional`，其中 Bay 相关为 `Bay_01 → Bay_01_boss`、`Bay_Island_Basement → Bay_Island_Basement_boss`；旧场景 `Greymoor_08` 的 `Caravan Scene Loader → Greymoor_08_caravan` 解释了 `door1` 附加入口。
- 水下/游泳：Bay 场景普遍挂 `SaltWater`/`DeepSaltRegion`/`SwimBumpResponse`/`SwimSpeedDamper` 等；`Bay_01` 有 6 个水机制组件，`Bay_05` 有 12 个。`Bay_Cave_05`/`Bay_Island_Clam` 的 `Clam Goomba` FSM 在抓取期间调用 `SetHeroSceneTransitionBlock`，属于临时锁定而非入口。
- 到达点：`Bay_01` 的 `door_arriveAtBay`、`door_arriveAtBay_BlueIslandReady`、`door_wakeAfterCatchingGameDeath`、`door_gameEnd`、`door_arriveByBoat`、`door_fastTravelExit` 均为无目标 TransitionPoint/到达点，由 `Arrive At Bay`/`Sub Arrive`/`Arrive By Boat` FSM 处理重生点、暂停与落位；`Bay_Submersible/top1` 为 15 条 `bot_sub` 边的到达点，再由 Machine FSM 选择旅行目的地。

### 8. 未配对与待核边

- `Bay_Fort_08b/left1 → Bay_Fort_01/right2`（`10b:new:0276`）：`Bay_Fort_01` 只有 `right1` 和两个名为 `right` 的对象，无 `right2`，也无附加加载器。目标入口缺失（`10b:u0003`）。
- 目标场景 bundle 不存在：`Belltown_06/door1 → Belltown_Room_Fisher`、`Hang_08/right2 → Cog_11_Destroyed`、`Bay_Island_Basement/right1 → Bay_Island_Basement_02`；前两个旧版也缺，第三个为新版新增引用（`10b:u0004`）。
- 45 条边目标为 `[dynamic]`，主要来自 Dust_Maze、Room_Caravan_Spa 等；实际目标由运行时脚本/FSM 设置（`10b:u0005`）。
- `Abyss_Cocoon/door_entry` 目标为同场景、entryPoint 为空，`isADoor=1`；用途未静态确认（`10b:u0011`）。
- `Shadow_23` 的 `bay_one_way_blocker`（GameObject 279，PersistentBoolItem 1556）位于 right1 左侧 2.25 单位、同高，但只有 Transform+PersistentBoolItem，没有碰撞体；未找到读取该持久 ID 的 FSM/CIL，消费方未知（`10b:u0007`）。

## 与现有实现的差异

- `src/SilkConnect/Room/RoomPlugin.cs` 的 `SupportedGameBuild` 仍要求 `Application.version == "1.0.30000"`；新版 PlayerSettings.bundleVersion 实测为 `1.1.33339`，尚未进入当前版本门。该门控属于任务 A（10a-version-hooks），本任务不扩展。
- 生产源码没有按场景/入口维护的转场目录；现有 `DeferredNativeGc`、`SpectateRuntime`、`DiagnosticsAndRecovery` 只监听 `GameManager.SceneTransitionBegan`/`IsInSceneTransition` 并对个别转场做处理，不是房间图。本报告提供的是原生场景/入口身份与边，不修改现有实现。
- `BossStageSync`/`BossOutcomeSync` 已用 `TransitionPoint` 组件做 Boss 门的本地判定；本轮没有把这些判定扩展到普通房间或 DLC 门。若后续接入房间同步，建议以 `transitions.csv` 的 `stable_id` 和 `evidence_ids` 为对账基线，并参考任务 A 的版本门控结论。

## 静态推导与假设

- **derived**：路线 `Shadow_23 → Bay_04 → Bay_03 → Bay_01 → Bay_02 → Bay_05 → Aqueduct_05` 由新版 TransitionPoint 边拼接；每条边的 `targetScene/entryPoint` 与目标场景的 `TransitionPoint` 均已在同一构建核对。该推导不声称运行时一定可走通（能力/剧情/门可能挡路）。
- **derived**：`Bay_04` 的 One Way Wall 位于 left1 与房间内部之间（x=5.57 vs 2.5，同 y），因此“从 Bay 侧返回 Shadow_23 需破墙”是基于位置的推断；未证明墙的单向方向。
- **inferred**：`BelltownCouriersOpenedBay` 是信使任务完成后的对话/通知标记，不是入口门；依据是它只由 Belltown 信使 FSM 写入、无 CIL 直接引用、入口 TransitionPoint 不读它。仍待运行时确认（`10b:u0008`）。
- **assumption**：`Cinematic_Submarine_travel` 的实际目的地由 `BaySubmersibleLocation`/`BaySubEnteredFromScene` 在运行时决定；`StagTravel` 组件本身只提供过场与视频。
- 590 个同名旧 bundle 哈希全部变化，说明整包重打包；因此没有把“哈希变化”当作房间改动证据，而用 TransitionPoint/组件/FSM 集合差分。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| 10b:u0001 | 每条边的剧情/能力/钥匙/战斗门控 | `10b:e0006`、`10b:e0010`、`10b:e0011`、`10b:e0025` | TransitionPoint 无序列化条件；未逐房间读门/闸/Trigger FSM | 按房间读门/闸 FSM 的 PlayerData/物品条件；DLC 两门用隔离档实测可达性 |
| 10b:u0002 | `Bay_04` One Way Wall 单向方向与 `bay04_brokeReturnWall` 写入关系 | `10b:e0013` | 只证明墙/标记/破墙 FSM 与位置，未证明方向及标记写入点 | 从 Shadow_23 进入 Bay_04，破墙前后原路返回，观察两个布尔 |
| 10b:u0003 | `Bay_Fort_08b → Bay_Fort_01/right2` 入口在哪 | `10b:e0024`、`10b:e0029` | 基础包无 right2，无附加加载器 | 运行时观察是否触发及实际落点；检查后续构建改名 |
| 10b:u0004 | 三个目标场景是否存在 | `10b:e0024` | 662 个 scenes bundle 中无同名文件 | 运行时观察边是否被调用；检查其他 Addressables 分组/后续版本 |
| 10b:u0005 | 45 条 `[dynamic]` 边的运行时目标选择 | `10b:e0006`、`10b:e0027` | 索引只记录占位字符串 | 读 Dust_Maze/Room_Caravan_Spa 等触发 FSM 的场景名字段与 `GameManager.nextScene` |
| 10b:u0006 | `Bay_02 Present → Bay_Pirate_Intro` 的确切触发条件 | `10b:e0017` | 已确认动作与入口门，未定位触发事件/首次进入标志 | 读取 Present FSM 完整状态转移与 Trigger/PlayerData 条件 |
| 10b:u0007 | `Shadow_23/bay_one_way_blocker` 的消费方 | `10b:e0030` | 对象只有 Transform+PersistentBoolItem，无碰撞体；FSM/CIL 未引用 | 全局字符串/字段搜索与运行时入口观察 |
| 10b:u0008 | `BelltownCouriersOpenedBay` 是否影响房间/入口可用性 | `10b:e0014`、`10b:e0022` | 仅信使 FSM 写入、无 CIL 直接引用 | 任务前后观察 Bay 相关门/NPC/快捷入口 |
| 10b:u0009 | 水下/游泳/潜水机制的完整区域入口集合 | `10b:e0025` | 只有 75 个候选场景的 typetree 明细 | 对全 662 场景按 SaltWater/DeepSaltRegion/Swim* 做字段级扫描 |
| 10b:u0010 | 旧版 590 场景中哪些房间因 DLC 行为变化 | `10b:e0005`、`10b:e0007` | 590 个同名 bundle 全部变化，无法用哈希定位 | 按组件类型分批做字段级差分 |
| 10b:u0011 | `Abyss_Cocoon/door_entry` 同场景空入口语义 | `10b:e0024` | 未查其过场/重生用途 | 读取该门 FSM 与 `GameManager` 转场调用 |
| 10b:u0012 | FSM 参数池中未解码类型（12/39/42 等）承载的条件值 | `10b:e0018`、`10b:e0025` | 解码器只覆盖常用 PlayMaker 参数池，enum/array/变量引用保留为 unmapped | 读取相关 action 的 paramName/paramDataType/paramDataPos 或运行时用 `fsm.getVars` |

待决策问题（`policy_questions`）：

- `10b:p0001`：DLC 两个入口按“始终可通行”处理，还是需要同步本档 `bayIntroSequenceCompleted`/信使任务状态？
- `10b:p0002`：`UnlockedBaySubmersible`/`BaySubmersibleLocation` 是否作为共享设施解锁（各自选择目的地）？
- `10b:p0003`：`BelltownCouriersOpenedBay`/`BelltownCouriersBayQuestAvailableDlg` 是否纳入任务同步范围？

## 待实机的最小场景

`10b:rt0001`（状态 `not_run`）：前置为两份隔离存档、Host 可正常步行到 `Shadow_23/right1` 与 `Aqueduct_05/right1`。步骤：从 `Shadow_23/right1` 进入 `Bay_04/left1`；在 `Bay_04` 内击破 `One Way Wall` 并原路返回；再走 `Bay_04→Bay_03→Bay_01`，从 `Bay_01/top1→Bay_02/bot1→Bay_02/top1→Bay_05/bot1→Bay_05/left1→Aqueduct_05/right1`；Guest 在 Host 进入 Bay 后加入/重连。观察到达场景/入口、破墙前后返回结果、`bay04_brokeReturnWall`/`BayReturnOnewayWall` 值与 `Bay_05→Aqueduct_05` 双向通行。通过标准：每条边到达的场景与入口与 `transitions.csv` 一致，原路返回符合门控，且不修改本档复活点/任务状态之外的原生字段。

## 可复现命令与原始输出

完整命令、UTC、退出码与输出路径见 `result.json` 的 `commands`；输入/原始文件 SHA-256 与字节数见 `input_manifest`/`raw_manifest`。关键命令：

```text
python identity.py
python scripts/silksong_assets.py --build-index <raw>/scene-index-old.sqlite --game-path E:/projects/SilkConnect/test-runtime/Host
python scripts/silksong_assets.py --build-index <raw>/scene-index-new.sqlite --game-path "E:/SteamLibrary/steamapps/common/Hollow Knight Silksong"
python scan_edges.py --raw <raw> --old-game ... --new-game ... --hashes --edges --diff
python scan_special.py --raw <raw> --game ... --scenes-file <raw>/special-scenes.json --name-source <raw>/scene-index-new.sqlite --playerdata <raw>/playerdata-fields-new.json --out-dir <raw>/special --workers 2
python scan_additive.py
python positions.py
python diff_scene_sets.py
powershell -File scripts/Read-GameIL.ps1 -Type PlayerData -Fields -Json -GamePath <old|new>
powershell -File scripts/Read-GameIL.ps1 -FieldRefs <field> -GamePath <new> -Limit 2000 -Json
python scripts/silksong_assets.py <scene> --object-id <pathId> --typetree --game-path <new>
python build_tables.py
```

关键 raw 文件：`scene-index-old.sqlite`、`scene-index-new.sqlite`、`bundle-diff.json`、`edges-old.json`、`edges-new.json`、`edges-diff.json`、`scene-set-diff.json`、`additive-loaders-new.json`、`positions-boundary.json`、`playerdata-fields-{old,new}.json`、`fieldrefs-*.json`、`special/summary.json`、`special/<Scene>.json`、`tt-*.json`、`build-index-*.log`、`scan-*.log`。派生交付：`rooms.csv`、`transitions.csv`、`special-transitions.csv`、`graph.mmd`、`report.md`、`result.json`。`graph.mmd` 只画 TransitionPoint 图，未包含 special-transitions.csv 的 FSM/旅行/附加场景边。

## 本轮解决的 TODO 与剩余阻塞

- 解决：旧版缺少的有向连接图已补到 TransitionPoint 级别（旧 1,506 行）；新版 1,768 行已枚举；DLC 两处入口/返回与一条完整步行路线有证据；附加场景、快速旅行、信使/开场标记已定位。
- 剩余阻塞：50 条新版非空边目标入口未解析（45 动态、3 缺场景、1 缺入口、1 空入口）；逐边剧情/能力/战斗门控未静态证明；`Bay_04` 单向墙方向与 `bay04_brokeReturnWall` 写入点未证明；75 场景之外的特殊入口只有索引级计数。完整全套回归留到功能完成后统一安排。
