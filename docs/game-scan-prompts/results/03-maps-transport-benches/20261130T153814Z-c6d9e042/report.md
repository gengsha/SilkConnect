# 03-maps-transport-benches · 地图、交通设施与长椅扫描报告

- run-id：`20261130T153814Z-c6d9e042`
- 扫描时间（UTC）：2026-11-30T15:38Z 起，2026-12-01T00:05Z 前完成
- 范围：静态扫描；运行时未执行。未启动游戏，未调用 `Start-Debug`/`Test-*`/MCP 运行时，未改动生产代码或共享扫描器。
- 本轮仓库资料/脚本身份：`ProgressCatalog.cs`、`ShopMapProgress.cs`、`FacilityProgress.cs`、三个验收脚本、`docs/TODO.md`、`scripts/game-target.json` 的 SHA-256 见 `result.json` 的 `repository_inputs`。
- result.json：`docs/game-scan-prompts/results/03-maps-transport-benches/20261130T153814Z-c6d9e042/result.json`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/03-maps-transport-benches/20261130T153814Z-c6d9e042/raw/`

## 目标与输入身份

- 安装路径：`E:\SteamLibrary\steamapps\common\Hollow Knight Silksong`
- Steam build：`22479045`（`E:\SteamLibrary\steamapps\appmanifest_1030300.acf`）
- Unity：`6000.0.50f1-uum-100966-branch1`（从本机 `globalgamemanagers` 读取）
- `Assembly-CSharp.dll` SHA-256：`70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`；MVID：`d16b7df8-836a-4f56-9471-1c32983a4eee`
- 与 `scripts/game-target.json` 完全一致，`baseline_match=true`（证据 `03-maps-transport-benches:e0001`）。
- 共享索引按提示中的 SHA-256 复核一致：`scenes-22479045.sqlite` `7B02B759…E5E68E3`、`fsm-states-22479045.sqlite` `3978CF9A…20F48C`、`scene-strings-22479045.sqlite` `B5985117…4A671F`、`il-string-literals.jsonl` `7A3EAA78…AE667`。本轮只读，未重建。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 地图（Shakra 商店 14 + Map Machine/固定拾取 14） | 28 | 28 | 0 | 0 | 完整；Has*Map 字段全集来自 PlayerData 字段表，来源用全 590 场景 PPtr 扫描 |
| Bellway 站（10 付费 + Bonetown 剧情站） | 11 | 11 | 0 | 0 | 完整；10 个 Unlocked*Station 与 1 个无标记剧情站 |
| Tube 站（城内管道） | 7 | 7 | 0 | 0 | 完整；7 个 Tube Travel FSM 与 7 个 tube_toll_machine |
| 长椅（100 个 RestBench 组件 + 12 个 BellBench 组件） | 112 | 112 | 0 | 0 | 完整；12 个 RestBench 是 bell_bench 的子对象，合并进 12 条付费长椅记录 |
| 合计（组件级） | 158 | 158 | 0 | 0 | `complete=true`；输出 146 条设施记录 |

候选枚举方法：先用 `scenes-22479045.sqlite` 的 `scripts`/`fsms` 表枚举 `RestBench`、`BellBench`、`ShopOwner`、`Unlock Behaviour`、`Tube Travel`、`Bellway Toll Machine`、`Map Machine`、`tube_toll_machine`；再用 `scene-strings-22479045.sqlite` 的精确值查询定位 `Unlocked*Station`、`Unlocked*Tube`、`Has*Map`、`defeatedBellBeast`、`UnlockedFastTravel` 等字段；地图来源用 UnityPy 读取资产 bundle，并对全部 590 个场景 bundle 做 PPtr 字节扫描。`il-string-literals.jsonl` 未作为排除依据。

首轮 `Get-FacilityTypes.ps1` 使用了错误的类型名 `GlobalEnums.CurrencyType`，属命令错误；修正为 `CurrencyType` 后全部候选处理成功，未丢失候选（该条现记录在 `coverage.limits`，`coverage.failures` 为空）。

记录数 146 小于候选数 158：12 个 `RestBench` 组件的父链包含 `bell_bench`（付费 BellBench 的可见长椅），因此并入对应 BellBench 记录，并在 `facts.nested_rest_bench_path_id` 中保留其 pathId。

## 已确认事实与证据

### 地图：原生 28 张，目录只登记 14 张

- `PlayerData` 实际声明 28 个 `Has*Map` 布尔（证据 `e0002`）。其中 14 个是 Shakra 商店地图，另 14 个来自 Map Machine/固定拾取：
  - `HasCitadelUnderstoreMap`（Under_16）、`HasAbyssMap`（Abyss_12）、`HasCloverMap`（Clover_20）、`HasCogMap`（Cog_bench）、`HasCradleMap`（Cradle_02，另 Tube_Hub 备选）、`HasWeavehomeMap`（Weave_12）、`HasAqueductMap`（Aqueduct_07）、`HasSlabMap`（Slab_20）为拾取或机器来源；
  - `HasSongGateMap`（Song_19_entrance）、`HasHangMap`（Hang_06b）、`HasArboriumMap`（Arborium_11）、`HasWardMap`（Ward_01）、`HasLibraryMap`（Library_04）、`HasHallsMap`（Bellway_City，另 Song_01b）来自 Map Machine。
- 证据：`e0003`（Mapper Stock 资产）、`e0004`（14 个 fakecollectables map SavedItem 的 `linkedPDBool`/`uiMsgName`）、`e0005`（8 台 Map Machine 解析到 7 张不同地图）、`e0006`（全场景 PPtr 扫描，含 5 个 "Map Inspect"、2 个 Collectable Item Pickup、Tube_Hub 备选与 8 台机器）。
- Shakra 库存共 25 个 ShopItem，其中 14 张地图；价格（rosaries，`CurrencyType.Money=0`，证据 `e0013`）：MossGrotto 40、Wilds 50、Boneforest 50、Docks 50、Greymoor 70、Bellhart 40、Shellwood 70、Crawl 70、HuntersNest 70、JudgeSteps 70、Dustpens 90、Peak 40、Coral 90、Shadow 90。`extraAppearConditions` 要求 `SeenMapper<Region>=1`（Bellhart 另需 `visitedBellhart/visitedBellhartSaved`），MossGrotto/Boneforest 无条件。
- Shakra 变体：20 个 `ShopOwner` 对象、17 个场景引用同一 `Mapper Stock` 资产（PPtr 扫描）：Ant_04_mid、Ant_20、Belltown×3、Bone_04、Bone_East_01、Bone_East_21、Bonetown×2、Coral_12、Coral_40、Crawl_01、Dust_10、Greymoor_02、Greymoor_08、Peak_02、Shadow_23、Shellwood_01、Shellwood_16。`mapperConvo_Act3NoStock`、`mapperLocationAct3`、`mapperIsFightingAct3` 说明第三幕另有库存/对话分支，是否仍出售全部地图未静态证明（`u0003`）。
- Map Machine 价格来自 `CostReference` 资产：`City Map Machine Default`=70，`City Map Machine Song Gate`=40；`Arborium_11`、`Hang_06b`、`Cradle_02`、`Library_04`、`Ward_01`、`Bellway_City`、`Song_01b` 使用 70，`Song_19_entrance` 使用 40。Map Machine 的 `Map` 变量是 SavedItem，`Inert` 状态用 `SavedItemCanGetMore`；`Has*Map` 由 SavedItem 的 `linkedPDBool` 落地（`e0005`、`e0006`）。
- 同一地图存在两个来源：`HasHallsMap`（Bellway_City 8812 与 Song_01b 5372）、`HasCradleMap`（Cradle_02 2825 与 Tube_Hub 11134/10699）。其余 12 张非 Shakra 地图各一个来源。
- 原生写入：Shakra 地图走 `ShopItem.SetPurchased(System.Action,System.Int32)`，先 `CurrencyManager.TakeGeo(Cost)`（`CurrencyType.Money`）或 `TakeShards`，再写 `playerDataBoolName=true`、`setExtraPlayerDataBools`、触发 `onPurchase`（CIL 证据 `e0162`；ShopItem 资产字段见 `e0003`）。`SetPurchased` 本身不调用 `SetupMap`；地图 UI 刷新不在该方法内，需由商店/UI 侧完成（`u0008` 的相关未知）。

### Bellway：11 个站，10 个付费 + 1 个剧情站

| 场景 | 原生站点 | 开通标记 | 收费（rosaries） | 到达入口 |
| --- | --- | --- | --- | --- |
| `Bellway_01` | Bonetown | 无（剧情） | 0 | `door_fastTravelExit` 3309 |
| `Bellway_02` | Docks | `UnlockedDocksStation` | 40（`Bellway Toll Lowlands`） | 3380 |
| `Bellway_03` | BoneforestEast | `UnlockedBoneforestEastStation` | 40（`Bellway Toll Lowlands`） | 7394 |
| `Bellway_04` | Greymoor | `UnlockedGreymoorStation` | 60（`Bellway Toll Midlands`） | 5116 |
| `Bellway_08` | CoralTower | `UnlockedCoralTowerStation` | 60（`Bellway Toll Midlands`） | 3501 |
| `Bellway_City` | City | `UnlockedCityStation` | 80（`Bellway Toll Upperlands`，8088）/ 40（`Bellway Toll Lowlands`，8089） | 8205 |
| `Bellway_Shadow` | Shadow | `UnlockedShadowStation` | 80（`Bellway Toll Upperlands`） | 3782 |
| `Bellway_Aqueduct` | Aqueduct | `UnlockedAqueductStation` | 80（`Bellway Toll Upperlands`） | 4583 |
| `Slab_06` | Peak | `UnlockedPeakStation` | 40（`Bellway Toll Lowlands`） | 5026 |
| `Shellwood_19` | Shellwood | `UnlockedShellwoodStation` | 40（`Bellway Bench Toll Midlands` 资产名，金额 40） | 4455 |
| `Belltown_basement` | Belltown | `UnlockedBelltownStation` | 60（`Bellway Toll Midlands`） | 5266 |

- 证据：`e0007`（30 个 `Unlock Behaviour` 收费机的标记、CostReference、状态表）、`e0008`（共享收费模板）、`e0014`（FastTravelLocations 枚举）。
- 首次使用全局条件：`UnlockedFastTravel` 由 `Bellway_01_boss` 的 `Bone Beast NPC` 设置；`Bellway_01`~`Bellway_04` 的 `Fast Travel Additive Loader` 以 `UnlockedFastTravel` 为测试条件。未付费时收费机为 `Inert`，付费后进入 `Map Up` 并通过 EventRegister 发 `BELLWAY UNLOCKED`。
- 再次乘坐：每个站只有一次付费开通；铃/旅行交互没有 `TakeCurrency`，再次乘坐费用为 0（`e0007`、`e0008`）。目的地选择由 `Bone Beast NPC` 的 `FastTravelLocations` 枚举与 `door_fastTravelExit`（`Teleport Arrive`）承担。
- `Bellway_City` 有两个收费机写同一 `UnlockedCityStation`，价格 80 与 40；`Song_01b` 同时是 Tube 站和 Halls 地图机器所在地。两处是否都保持可用未静态证明（`u0005`）。

### Tube：另一类原生交通，7 个站

| 场景 | TubeTravelLocations | 开通标记 | 费用 | 到达门 |
| --- | --- | --- | --- | --- |
| `Tube_Hub` | Hub | 变量为空（未知） | 80 | `door_tubeEnter` 11493 |
| `Song_01b` | Song | `UnlockedSongTube` | 80 | 5575 |
| `Under_22` | Under | `UnlockedUnderTube` | 80 | 1534 |
| `Bellway_City` | CityBellway | `UnlockedCityBellwayTube` | 80 | 9245 |
| `Hang_06b` | Hang | `UnlockedHangTube` | 80 | 2996 |
| `Song_Enclave_Tube` | Enclave | `UnlockedEnclaveTube` | 80 | 2401 |
| `Arborium_Tube` | Arborium | `UnlockedArboriumTube` | 80 | 1437 |

- 证据：`e0007`、`e0015`（TubeTravelLocations 枚举）、各站 `Tube Travel` FSM 的 `Unlocked PD Bool` 字符串值。
- 收费机流程：`Prompt` → `Retract Animation`（`SetPlayerDataBool`）→ `After Retract Pause` → `Stop`；标志值由 Init 从 `Tube Travel` 的 `Unlocked PD Bool` 读取。`Tube_Hub` 的该变量无字符串值，无法确定是默认开放还是另有来源（`u0004`）。
- `StagTravel`（`Cinematic_Stag_travel`，path 26）是 Bellway 乘坐影片组件，不含站点数据（`e0164`）；`Bellway_Peak` 不是站点到达场景（无 `door_fastTravelExit`），Peak 站到达门在 `Slab_06`。

### 长椅：100 个 RestBench 组件中 12 个属于付费 BellBench

- `RestBench` 组件 100 个，`BellBench` 组件 12 个。12 个 RestBench 的父链含 `bell_bench`（Bellway_03/08/Aqueduct/Peak/Shadow、Bone_01c、Bone_East_15、Coral_02、Dock_01、Dust_10、Shellwood_01b、Shellwood_08c），是付费钟椅升起后可见的真实长椅；其余 88 个为独立长椅。证据 `e0011`（统一 `Transform` 父链扫描）。
- 12 个 BellBench 全部 `startUnlocked=0`，都挂了 `bell_toll_machine`；`BellBench.Setup` 仅在 `startUnlocked` 为真时直接 `UnlockablePropBase.Opened`，否则置 `isActivated=false`（`e0163`）；`bell_toll_machine` 的 SceneData `PersistentBoolItem` 是永久开通回执。收费：Bellway_03/Bone_01c/Bone_East_15/Dock_01 30；Bellway_08/Dust_10/Shellwood_01b/Shellwood_08c 40；Bellway_Aqueduct/Bellway_Peak/Bellway_Shadow/Coral_02 60。证据 `e0007`、`e0010`。
- 特殊付费条件：`Dust_10` 的 `BellBench.fixedPDBool=FixedDustBellBench`（维修前置）；`Dust_10` 与 `Shellwood_01b` 另有 `cogController`（齿轮/升降机关）。其余付费长椅无额外 PlayerData 门槛。
- 个人复活点：所有长椅的 `Bench Control` 在 `Rest Burst` 状态写 PlayerData 的 `respawnScene`（`GetSceneNameString`）、`respawnMarkerName`（`GetName` 取长椅的 `RespawnMarker`）、`respawnType`；朝向字段属于同对象上的 `RespawnMarker.respawnFacingRight`（FSM 字符串中有同名参数，不能据此证明写入 PlayerData）。该字段归属来自 `07-death-rescue-primitives` 的 CIL 结论，本任务未单独验证。`Resting` 写 `atBench=true`，`Get Off` 写 `atBench=false`。每个长椅在同一 GameObject 上有名为 `RestBench` 的 `RespawnMarker` 组件。证据 `e0009`、`e0010`、`e0011`。
- 免费长椅无收费机、无永久标记；88 个中 6 个带剧情/陷阱语义：
  - `Bonetown`：`skullKingBenchMended`（Skull King 入侵破坏、`RestBench Control`/`Fixer Pilgrim Bench Repair` 修复）；
  - `Bonetown_boss`：`Fake Bench`（Boss 场内的废弃假长椅）；
  - `Ant_17`：`antBenchTrapDefused`（`Trap Bench` + `ant_lever_persistent`）；
  - `Dock_06_Church`：`SatAtBenchAfterAbyssEscape`（`Record Bench Sit`）；
  - `Shadow_15`：父对象 `Fake Bench Collapser`（假长椅坍塌陷阱）；
  - `Bellshrine`：父对象名为 `Bell Bench`（无 `BellBench` 脚本）。
  证据 `e0011`；准确剧情条件仍未知（`u0002`）。
- 未纳入长椅：`rosary_string_machine`（购买念珠串，`TakeCurrency`）和 `Toll_machine_silk_ration`（丝绸配给机）不是长椅/交通设施；`Bone_East_10` 的 `toll door interactible` 是简易钥匙门，也不在设施范围。

### 收费流程（付费钟道站 / 付费长椅共用模板）

共享模板 `toll_dish_sub`（`fsmtemplates_assets_shared.bundle`，path `-8990696591063553075`）证据 `e0008`：

1. `Get Text`：读取本地化文案（`PAY_TOLL_MSG`/`Fast Travel`）。
2. `Confirm`：`GetCostFromReference` 把 `Cost Reference.value` 写入 int `Cost`；`DialogueYesNoV3` 的 `UseCurrency=1`、`CurrencyType=0`（Money）、`ConsumeCurrency=0`、`WillGetItem=null`；YES → `Start Sequence`，NO/HERO DAMAGED → `Cancel`。
3. `Start Sequence`：播放货币计数动画，`Finish` → `Wait For Currency Counter`。
4. `Wait For Currency Counter`：`TakeCurrency`（`CurrencyType.Money`，`Amount=Cost`）→ `CurrencyCounterMethod` → `Wait` → `Taking Currency`。
5. `Taking Currency` → `Before Sequence Pause` → `End`（`FinishFSM`），回到父收费机。
6. 父收费机（Bellway）：`Return Control` 执行 `SetPlayerDataBool(Pickup PlayerData Bool)`、`GameManager.CheckBellwayAchievements`、`SendMessageV2`、`EndDialogue`，随后 `Sequence Animation` → `Sequence End` → `Stop` → `Open Floor` → `Map Appear` → `Allow Bellbeast Call`。
7. 父收费机（BellBench）：`Return Control` 后 `ACTIVATED` → `Disabled`，调用 `BellBench.Opened`/`Open` 并解除收费机。

收到同源共享时需要核对的节点（不实施）：`DialogueYesNoV3` 的 Confirm 文案与 Currency 状态、`TakeCurrency` 的 `Wait For Currency Counter`、父收费机的 `SetPlayerDataBool`/`PersistentBoolItem` 写入、`Map Up`/`Disabled` 刷新、`BELLWAY UNLOCKED` 事件。`FacilityProgress` 已有的 `BeforeTakeCurrency`、`AfterInactiveYesText`、`ACTIVATED` 重放与本轮静态顺序一致。

## 与现有实现的差异

| 项目 | 现有实现 | 原生观察 | 差异/结论 |
| --- | --- | --- | --- |
| 地图 | `ProgressCatalog.ShopMaps` 14 项；`ShopMapProgress` 只解析 `Mapper Stock` | 28 个 `Has*Map`，其中 14 个来自 Map Machine/拾取 | 目录缺 14 张；`ShopMapProgress` 不覆盖 SavedItem/Map Machine 来源。拾取/机器不经过 `ShopItem.SetPurchased`，现有 `BeforePurchase` 前缀不会命中 |
| Shakra 地图购买 | `ShopItem.SetPurchased` 前缀按 `playerDataBoolName` 匹配 | 原生 `SetPurchased` 直接扣 `TakeGeo(Cost)`，`onPurchase` 后置 | 匹配方式成立；价格/条件来自 ShopItem 资产，目录未记录 |
| Bellway | 10 个付费站 | 10 个付费 + `Bellway_01` Bonetown 剧情站（`UnlockedFastTravel`） | 目录未登记剧情站；`UnlockedFastTravel` 未纳入 |
| Bellway 收费机 | `FindTolls` 按 `Pickup PlayerData Bool` 匹配 | 10 个标记 + `Bellway_City` 两机同标记（40/80） | 同一 station 多机时 `FacilityProgress.Bind` 的 `group.Length` 未限制（Bellway），可覆盖两机；需确认同源免付是否只作用于当前确认 |
| 长椅 | 12 个 `BellBench` + `BenchSource.Marker="bell_toll_machine"` | 12 个 BellBench，全部 `startUnlocked=0`；12 个 RestBench 为其子对象 | 目录的数量正确，但“12 处永久收费钟椅”是全部 BellBench；免费 RestBench 88 个未登记（无需登记） |
| 长椅修复 | `BenchSource.RepairFlag` 仅 `Dust_10`→`FixedDustBellBench` | `BellBench.fixedPDBool` 只在 Dust_10 非空 | 与现有实现一致；仍缺实际修复流程验收 |
| 命名 | `BellwayBlastedSteps`↔`Bellway_08`；`MapMarrow`↔`HasBoneforestMap` | 原生标记 `UnlockedCoralTowerStation`、`HasBoneforestMap` | 名称语义不一致，功能映射正确；是否改名见 `p0005` |
| Tube | 未登记 | 7 个 `Unlocked*Tube` 站，收费 80 | 交通站目录缺整类 |
| 验收覆盖 | 协议 19/20/21 各只实测 1 个代表 | 本轮未运行 | 其余地图/站/长椅仍待实机；`result.json` 的 `runtime_cases` 全部 `not_run` |

## 目录外候选与替代来源

历史登记（14 张地图、10 个付费钟道站、12 处永久收费钟椅）只是已有目录，不是原生总数。本轮目录外候选：

- 地图 14 个：`HasSlabMap`、`HasCitadelUnderstoreMap`、`HasCloverMap`、`HasAbyssMap`、`HasHangMap`、`HasSongGateMap`、`HasHallsMap`、`HasWardMap`、`HasCogMap`、`HasLibraryMap`、`HasCradleMap`、`HasArboriumMap`、`HasAqueductMap`、`HasWeavehomeMap`（来源、费用见 `facilities.csv` 的 `map_fixed:*`）。
- 交通 8 个：`Bellway_01` Bonetown 剧情站（无 `Unlocked*Station`，由 `UnlockedFastTravel` 放行）；7 个 Tube 站（`Unlocked*Tube`，各 80 rosaries）。
- 长椅：另外 88 个独立 `RestBench` 组件（其中 6 个带剧情/陷阱语义）。已登记的 12 个 `BellBench` 各自的可见长椅本身就是这 100 个 `RestBench` 中的 12 个，不应再作为 12 个额外免费设施重复登记。
- 同一地图/站点的替代来源：
  - `HasHallsMap`：`Bellway_City` 8812 与 `Song_01b` 5372 两台 Map Machine；
  - `HasCradleMap`：`Cradle_02` 2825 与 `Tube_Hub` 11134（`HasCradleMap` 的 `Collectable Item Pickup`，boolName 在 10699）；
  - City 站：`Bellway_City` 8088（80，`Bellway Toll Upperlands`）与 8089（40，`Bellway Toll Lowlands`）两台收费机写同一 `UnlockedCityStation`；
  - Bellway_Peak 长椅：收费引用 `Bellway Toll Midlands`（60），资产名与“长椅收费”不一致。
- 第三幕/剧情替代：未发现第三幕专属地图资产或独立地图来源；Mapper 的第三幕库存分支（`mapperConvo_Act3NoStock`、`mapperLocationAct3`、`mapperIsFightingAct3`）是否停售全部地图未静态证明（`u0003`）。`Bellway_01` 是 Bellway 的剧情替代来源（无收费机，`UnlockedFastTravel` 为全局前置）。

## 静态推导与假设

- derived：`Has*Map` 的 28 个字段与 14 张 Shakra 地图 + 14 个机器/拾取来源一一对应，依据 PersistPlayerData 字段、SavedItem `linkedPDBool`、全场景 PPtr 扫描和唯一来源计数。
- derived：`Bellway_01` 是 Bonetown 剧情站，依据其无收费机、`Fast Travel Additive Loader` 以 `UnlockedFastTravel` 为门槛、`Bellway_01_boss` 的 `Bone Beast NPC` 写 `UnlockedFastTravel`；未实机确认首次乘坐的完整剧情顺序（`u0003` 相关）。
- derived：`Bellway_08` 的原生身份是 CoralTower（`UnlockedCoralTowerStation` + `FastTravelLocations.CoralTower`），目录名 `BellwayBlastedSteps` 仅是历史命名。
- inferred：每个长椅的 `respawnMarkerName` 为 `RestBench`（同名 `RespawnMarker` 组件），实际字符串需运行时读取确认（`u0001`）。
- inferred：`Tube_Hub` 可能默认开放（`Unlocked PD Bool` 无值），但收费机仍收 80；静态无法排除另有剧情写入（`u0004`）。
- 无匹配不推导为不存在：`FastTravelLocations.Bone` 在 11 个已定位站点之外，仍保留为未知（`u0009`）。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| `u0001` | 实际 `respawnMarkerName` 字符串 | `e0009`、`e0010`、`e0011` | `GetName` 目标需运行时求值 | 坐下后读 `PlayerData.respawnScene/respawnMarkerName`，对比 BellBench 场景 |
| `u0002` | 特殊免费长椅的准确门槛 | `e0011`、`e0076`、`e0103`、`e0136`、`e0081` | 未追踪完整 Skull King/Trap/Fake Bench 剧情 FSM | 逐场景读条件并复现破坏/修复 |
| `u0003` | 第三幕 Mapper 是否仍售 14 张图 | `e0002`、`e0003`、`e0004` | `mapperConvo_Act3NoStock` 等分支未追踪 | 第三幕接近 Mapper，观察 stock 与标记 |
| `u0004` | `Tube_Hub` 解锁标记 | `e0015`、`e0060` | `Unlocked PD Bool` 无字符串值 | 不付费尝试 tube，读 FSM/PlayerData |
| `u0005` | City 双收费机与 Halls 双售卖点是否同时可用 | `e0005`、`e0006`、`e0043`、`e0049` | 两处存在，运行时激活状态未测 | 分别从两入口购买/开通并核对同一标记 |
| `u0006` | Bellway_Peak 长椅引用 60 rosaries 的站台资产 | `e0065`、`e0010` | 资产名不符，可能是复用/复制错误 | 实机付费核对扣除金额 |
| `u0007` | Dust_10 修复前后收费机可用性 | `e0071`、`e0010`、`e0011` | 修复 FSM 未完整追踪 | 修复前后各交互一次，记录 Prompt/扣费/Opened |
| `u0008` | Map Machine 的 SavedItem 授予/刷新节点 | `e0005`、`e0006` | 只读状态与动作名，未逐步解码 storeValue | 解码参数或实机购买后读标记与地图 UI |
| `u0009` | `FastTravelLocations.Bone` 对应站点 | `e0014` | 12 个枚举值 vs 11 个站点场景 | 拍下 Bellway 目的地列表或运行时枚举映射 |

待决策规则见 `result.json` 的 `policy_questions`（`p0001`~`p0006`）：是否扩展到 28 张地图、Tube 是否纳入交通站、BellBench 是否只共享永久开通、免费/剧情长椅是否完全本地、命名不一致如何处理、同图多来源如何合并回执。

## 待实机的最小场景

完整逐项矩阵见 `facilities-runtime.csv`（146 行，全部 `status=not_run`，每行含入口、原生条件与观察点）。最小集如下：

| 类别 | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| Shakra 地图（代表：MossGrotto/Wilds/Greymoor） | 无对应 `Has*Map`；rosaries 足够；Mapper 在场 | Ant_04_mid / Bonetown / Belltown 的 Mapper NPC 商店 | 扣费一次、`Has*Map=true`、地图可见 |
| Map Machine（Arborium_11 70 / Song_19_entrance 40） | 无对应标记；rosaries ≥ 费用 | `Arborium_11/8340`、`Song_19_entrance/8329` | 确认框金额、扣费、`Has*Map`、机器 `Disabled` |
| 固定地图拾取（Abyss_12/Slab_20/Under_16/Weave_12/Aqueduct_07/Clover_20/Cog_bench） | 无对应标记 | 各场景的 `Get Map Inspect`/`Collectable Item Pickup` | 拾取后 `Has*Map=true`、无扣费 |
| Bellway 付费站（Bone_01c 对应 BenchMossGrotto 已验；新增 Bellway_02/08/City） | `UnlockedFastTravel`；rosaries | 各站 `Bellway Toll Machine` | Prompt 金额、扣费、`Unlocked*Station`、`Map Up`、`BELLWAY UNLOCKED` |
| Bellway Bonetown | 首次 Bellway 流程前 | `Bellway_01_boss` Bone Beast NPC | `UnlockedFastTravel=true`、旅行加载器启用 |
| Tube（7 站，先 Hub/City/Song） | rosaries 80 | 各站 `tube_toll_machine` | 扣费、`Unlocked*Tube`、tube 地图与 `door_tubeEnter` |
| 付费长椅（已验 Bone_01c；新增 Dust_10/Bellway_Peak/Shellwood_01b） | 对应场景/维修标记 | `bell_toll_machine` | 扣费、椅子升起、`bell_toll_machine=true`、休息不另收费、复活点 |
| 免费长椅（代表 Bonetown/Ant_17/Dock_06_Church） | 对应剧情状态 | `RestBench` 交互 | 无扣费、`respawnScene/respawnMarkerName`、剧情门槛 |

## 可复现命令与原始输出

私有脚本均在 `artifacts/game-scans/03-maps-transport-benches/20261130T153814Z-c6d9e042/scripts/`，完整命令、UTC、退出码与输出路径见 `result.json.commands`，raw 文件 SHA-256 见 `result.json.raw_manifest`。主要命令：

```text
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Get-PlayerDataFields.ps1
python -I scripts/dump_bundle_strings.py dataassets_assets_assets/dataassets/shopitems.bundle --output raw/shopitems-strings.json
python -I scripts/dump_bundle_strings.py dataassets/collectables/fakecollectables.bundle --output raw/fakecollectables-strings.json
python -I scripts/map_machines.py            # raw/map-machines.json
python -I scripts/scan_saveditem_refs.py     # raw/map-saveditem-refs.json（全 590 场景 PPtr 扫描）
python -I scripts/extract_tolls.py           # raw/tolls.json（30 个 Unlock Behaviour）
python -I scripts/extract_bellbenches.py     # raw/bellbenches.json
python -I scripts/build_bench_rows.py        # raw/benches.json
# Transform 父链扫描（bench-ancestry.json）与 Map Machine/RestBench 的 UnityPy 探针见 scripts/
python scripts/silksong_assets.py Bellway_02 --game-path "<安装路径>" --object-id 3334 --typetree
python scripts/silksong_assets.py Abyss_09 --game-path "<安装路径>" --object-id 43430 --typetree
python scripts/silksong_assets.py Bone_01c --game-path "<安装路径>" --object-id 5057 --object-id 5110 --typetree
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Get-FacilityTypes.ps1
python -I scripts/build_deliverables.py
python -I scripts/build_result_json.py
python -I scripts/self_check.py
```

自检结果：`result.json` 可解析；164 条 evidence 全部可解析且被引用；`facilities.csv` 146 行 = `items` 146；`facilities-runtime.csv` 146 行 = `runtime_cases` 146，全部 `not_run`；manifest 与证据路径均存在；覆盖数学 `158 = 158 + 0 + 0`，`records_emitted=146` 已在覆盖率说明中解释。

本轮解决了 `docs/TODO.md` 中“地图和设施逐个登记”所需的原生目录与接口定位，但**没有**完成任何双端或单机实机验收；协议 19/20/21 的其余项目仍按原状态保留，`result.json` 不勾选任何功能完成项。
