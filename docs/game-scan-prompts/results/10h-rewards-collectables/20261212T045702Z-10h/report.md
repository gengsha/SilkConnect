# 10h-rewards-collectables · 奖励、商店、制作与收集（DLC 覆盖）扫描报告

- run-id：`20261212T045702Z-10h`
- 扫描时间（UTC）：2026-12-12T04:57Z 起，2026-12-12T05:29:30Z 完成
- 范围：静态扫描；运行时未执行。未启动游戏，未调用 `Start-Debug`/`Test-RoomSuite`/MCP 运行时入口，未修改游戏、存档、插件、生产源码或共享脚本，未执行 git add/commit。
- 本轮仓库资料/脚本身份：`AGENTS.md`、`docs/game-scan-prompts/00-COMMON.md`、`10-DLC-COVERAGE-SCAN.md`、报告/JSON 模板、`docs/TODO.md`、`docs/DEVELOPMENT.md`、`ProgressCatalog.cs` 及 `Progress/*` 的 SHA-256 见 `result.json.repository_inputs`。
- result.json：`E:/projects/SilkConnect/docs/game-scan-prompts/results/10h-rewards-collectables/20261212T045702Z-10h/result.json`
- 派生表：同目录 `reward-sources.csv`（299 行）、`collection-sources.csv`（62 行）
- raw 目录（本地、Git 忽略）：`E:/projects/SilkConnect/artifacts/game-scans/10h-rewards-collectables/20261212T045702Z-10h/raw/`

## 目标与输入身份

本轮实测身份与分派提示一致。`target` 为新版，`baseline_target` 为旧版。

| 项目 | 旧版（baseline_target） | 新版（target） |
| --- | --- | --- |
| 游戏路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000`（branch `release-1`） | `33339`（branch `release-1`） |
| PlayerSettings.bundleVersion（实测） | `1.0.30000` | `1.1.33339` |
| Assembly-CSharp.dll SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| scenes bundle 数 | 590 | 662 |
| Steam build | `22479045`（`scripts/game-target.json` 基线） | `27278562`（`appmanifest_1030300.acf`） |
| `baseline_match` | `true` | `false`（game-target.json 只描述旧版） |

身份证据：`10h:e0001`、`10h:e0002`。场景集合差分：新增 72（71 个 `bay_*` + `cinematic_submarine_travel`），移除 0（`10h:e0003`、`10h:e0048`）。复用 10b 索引前核对了 SHA-256、Unity 版本与场景数，仅用于候选发现（`10h:e0004`）。

## 覆盖率

主口径（`result.json.coverage`）：

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 08 基线 218 个奖励来源 | 218 | 217 | 0 | 1 | `story:extractor` 的 FSM 模板未重解码；27 个碎片对象只核对了存在性；6 个 FSM/NPC 来源只核对了场景存在性 |
| 04 基线 30 个跳蚤来源 | 30 | 30 | 0 | 0 | 27 个 `SavedFlea_*`、3 个 `pdBools`、27 个救援场景全部一致 |
| DLC 新增奖励来源 | 81 | 81 | 0 | 0 | 逐条静态记录；动态 reelbug 捕获、未解码的 tavern dice 分支保留 unknown |
| DLC 收集品/目录对照 | 32 | 32 | 0 | 0 | reelbug 60 种为聚合记录；部分收集标记由字段/FSM 推导 |
| collection-sources.csv 记录行 | 62 行 | 62 | 0 | 0 | 30 条 04 跳蚤基线 + 32 条 DLC/目录；flea 行不新增候选 |
| 合计 | 361 | 360 | 0 | 1 | `complete=false`；无工具级解析失败 |

`records_emitted=361`：`reward-sources.csv` 299 行 + `collection-sources.csv` 62 行，与 `items` 361 条一一对应。62 行收集表 = 30 条 04 跳蚤基线（逐条 `collection_kind=flea`）+ 32 条 DLC/目录记录；30 条 flea 行与上方 04 候选是同一集合，不重复计入 `candidates_discovered`。

`reward-sources.csv` 新增 `cross_unknown_ids` 列：基线行原来的 66 处 `08:uNNNN` 跨 run 引用移到该列（涉及 64 行），本地 `unknown_ids` 只保留本 run 的 `u-*`；`result.json.items` 同样把 `cross_unknown_ids` 与本地 `unknown_ids` 分开。跨 run 引用按 `<run 简写>:<原 unknown_id>` 记录，完整来源见 `cross_refs` 的 08 stable ID。未纳入：运行时动态 reelbug 个体、纯装饰/货币的逐实例清单。

候选枚举方法：

1. 用 08 的 218 行和 04 的 31 行 CSV 作为旧版基线；DLC 候选来自新版 71 个 `bay_*` 场景的 typetree/FSM 扫描。
2. 用 UnityPy 只读解析新版全部相关 dataassets bundle（`shopitems`、`toolitems`、`crestitems`、`collectableitems`、`fakecollectables`、`relics`、`reelbugs`、`quests`、`proxies`、`mainquests`、`types`、`costs`），新旧逐资产差分。
3. 对 71 个 bay 场景逐一读 GameObject 层级、`CollectableItemPickup`、`ItemReceptacle`、`ShopOwner`、`BayBoatbugShop`、`CurrencyCatcher`、`PersistentBoolItem`、`TreasureTrackerItemProxy` 和 PlayMaker FSM 的 reward 相关 action；再对 92 个涉及旧奖励来源的场景做同一扫描（不解析 FSM）。
4. 对 662 个新版场景 bundle 做 8 字节 pathId 扫描，追查未定来源的 `Bay Tavern Lookout Keepsake`、`Linecaster Lures` 和新 ShopItem 引用。
5. 关键结论回到对应版本的 bundle/typetree、FSM action、PlayerData 字段和 Assembly-CSharp CIL；索引与差分只用于选候选。

未解析/截断：无 `--limit` 截断；场景扫描 0 解析错误。10b 索引的共享 `--build-index` 对单对象解析失败静默跳过，本轮未用其作结论，只作候选。

## 已确认事实与证据

### 1. 08 基线 218 条：0 移除、0 物品替换，1 条条件变更、2 条路径包装变化

- 180 条判定 `unchanged`；2 条 `path_changed`（`Aqueduct_05` 的 Tool Metal 拾取父级新增 `scene/` 包装；`Song_Enclave` 的 Ward Key 新增 `Black Thread States/Normal World/...` 包装），物品与场景均未移除（`10h:e0013`、`10h:e0039`）。
- 1 条真实变更：`Bellhart Furnishing Gramaphone` 的 `extraAppearConditions` 新增 `HasMelodyLibrarian=true`（`10h:e0005`、`10h:e0014`）。
- 34 条 `undetermined`：27 个旧世界碎片对象只按索引核对“场景+对象名存在”（`Silk Spool`/`Heart Piece`，脚本含 `PersistentBoolItem`/`SavedItemTrackerMarker`）；6 个 NPC/任务 FSM 来源只核对场景存在（Aqueduct_05_caravan Tool Pouch/Flea Charm、Mosstown_02c、Coral_Judge_Arena、Ward_09、Bone_12）；`story:extractor` 的模板未重解码（`10h:e0047`、`10h:e0054`、`10h:e0013`）。
- 旧版 86 个 ShopItem 的名称、`purchaseType`、`typeFlags`、`cost`、`savedItem`、`requiredItem` 全部保留；所有旧 ShopItemList 的 `shopItems` 列表未变（`10h:e0014`、`10h:e0005`）。旧 62 个 Quest 在忽略新增空字段 `uniqueUpdatedBool` 后无奖励差异（`10h:e0009`）。

### 2. 04 跳蚤基线 30/30 未变

`FleasCollected Target` 仍是 `SavedFlea_` 模板 + 3 个 `pdBools`（`CaravanLechSaved`、`MetTroupeHunterWild`、`tamedGiantFlea`），`FleasCollectedTargetOrder`、`FLEAS_HALF` 未变；新版 PlayerData 仍是同一组 27 个 `SavedFlea_*` 字段，两个索引均仍有 27 个 `Flea Rescue` 场景。旧档迁移可继续按 30/30 目录识别（`10h:e0016`、`10h:e0015`）。

### 3. DLC 新资产总量（旧→新）

- ShopItem 86→94（+8）；ShopItemList 7→8（+Bay Shopkeeper Stock）。
- ToolItem 67→71（+Deep Pearl、Linecaster、Salt Satchel、Treasure Tracker）；旧 `Dustpilo` 的 `baseStorageAmount` 6→5。
- CollectableItem 89→103（+14）；Fake/PlayerDataCollectable 33→41（+8）。
- Quest 62→78（+16）；ToolCrest 11→13（+Seafarer、Seafarer_v2）；CostReference 39→52（+13）。
- 证据：`10h:e0005`、`10h:e0006`、`10h:e0007`、`10h:e0008`、`10h:e0009`、`10h:e0010`、`10h:e0011`。

### 4. 原生扣费/授予/保存顺序

- **商店**：`ShopItem.SetPurchased` 新旧构建均为 191 条指令、IL offset 完全一致（仅 metadata token 不同：新 `0x06004595`、旧 `0x06004145`）。顺序为 `TakeGeo/TakeShards -> spawnOnPurchaseConditionals -> requiredItem.Consume -> playerDataBool/Int -> upgradeFromItem.Consume(全部) -> onPurchase -> setExtra -> map 更新 -> CollectableItemManager.IncrementVersion -> ToolItem.Unlock 或 SavedItem.Get -> callback`；**商店路径没有 SaveGame**（`10h:e0017`、`10h:e0018`）。
- **价格覆盖**：`ShopItem.get_Cost` 先看 `OverrideCostDelegate`，再看 `costReference.Value`，最后才用序列化 `cost`。因此 `Bay Rosary String Medium` 实际 140（字段 50），`Bay Shard Pouch` 实际 50（字段 100）（`10h:e0049`）。
- **世界拾取**：`CollectableItemPickup.DoPickupAction` 先写可选 `playerDataBool`，再 `SavedItem.TryGet`，再触发 `OnPickup`；**拾取路径没有 SaveGame**。标记由 `PersistentBoolItem.SaveValue -> SceneData.PersistentBools.SetValue` 落到场景数据（`10h:e0019`、`10h:e0020`）。
- **物品计数**：`CollectableItem.Collect`/`AddAmount` 走 `CollectableItemManager.AddItem`；`Take` 走 `RemoveItem -> ItemCurrencyCounter -> OnTaken`；均不直接 SaveGame（`10h:e0025`）。
- **FSM 授予/消耗**：`SavedItemGetV2.OnEnter -> SavedItem.Get(amount, showPopup)`；`CollectableItemTakeV2.DoAction -> CollectableItem.Take(amount, showCounter)`（`10h:e0022`、`10h:e0023`）。
- **任务奖励**：`EndQuestV2 -> FullQuestBase.TryEndQuest`；`GetQuestRewardV2` 只把 `RewardItem/RewardCount` 抄进 FSM 变量，实际授予由随后的 `SavedItemGet(V2)` 执行（`10h:e0024`）。
- **工具解锁**：`ToolItem.Unlock` 写 `ToolItemsData`，`getReplaces` 非空时 `ReplaceToolEquips + old.Lock`，最后 `CollectableItemManager.IncrementVersion`；没有 SaveGame（`10h:e0021`）。

### 5. DLC 商店（Bay Shopkeeper）

Bay Shopkeeper Stock 实际 7 件：Bay Town Map(80, HasBayTownMap)、Bay Undersea Map(120, HasBaySeaMap)、Bay Treasure Tracker(350, ToolItemsData)、Bay Memory Locket(320, PurchasedBayMemoryLocket + Crest Socket Unlocker)、Bay Simple Key(660, PurchasedBaySimpleKey)、Bay Shard Pouch(50 实际, costReference)、Bay Rosary String Medium(140 实际, costReference)。`Bay Saltpilo`(360, savedItem=Dustpilo) 是**孤儿 ShopItem**：不被任何 ShopItemList 或场景引用，静态上不可购买（`10h:e0038`、`10h:e0005`、`10h:e0049`）。8 个新 ShopItem 的 `purchaseType` 全为 0（Purchase），DLC 没有新增 Craft/Repair 来源；bay 场景也没有 `ShopMenuStock` 组件，库存由 `ShopOwner.stockList -> ShopItemList` 提供（`10h:e0005`、`10h:e0012`）。

### 6. DLC 世界拾取 36 个（逐条见 CSV）

36 个 `CollectableItemPickup` 分布在 20 个 bay 场景，0 解析错误。主要类别：

- 任务计数/交付：`Bay Gull Egg` ×6（Bay_02）、`Fishing Hook` ×4（Bay_06/Bay_Island_Clam/Bay_Island_Test/Bay_Island_Twins）、`Giant Gull Remains`（Bay_Island_Pillars Boss Scene）、`Bay Wayfinder Stone`（Bay_Cave_11 Battle Return）、`Bay Lightning Shield` 由 Bay_Raft 事件发放。
- 工具：`Deep Pearl`（Bay_Cave_10 Boss Scene/Pickup Return）、`Dustpilo`（Bay_Fort_11）、`Crest Socket Unlocker`（Bay_Fort_07、Bay_Fort_Sub）。
- 钥匙：`Bay Island Lab Key`（Bay_Island_Lab）、`Fort Cell Key`（Bay_Island_Test）、`Mansion Bedroom Key` 由 NPC 发放。
- 地图：`Bay Kelp Cave Map`、`Bay Fort Map`、`BayGalleonMap`（Bay_Ship_01 ×2 / 06 / 08）、`Blue Island Map`。
- 货币/遗物：`Rosary_Set_Medium/Huge_Pearl/Small/Large`、`Psalm Cylinder Bay Kelp Caves`、`Bone Record Bay Fort`、`Seal Chit Bay Mansion Basement`、`Shard Pouch`（Bay_Fort_10）。
- 所有 36 个拾取的 `PersistentBoolItem.itemData.ID` 均为空，运行时身份只能回落到 GameObject 名；这是旧版同类问题的 DLC 复现（`10h:e0012`、`10h:e0039`、`10h:e0045`）。

### 7. DLC 任务 16 条

5 条有具体 `rewardItem`：`Bay Gull Eggs -> Rosary_Set_Large`（目标 6 个蛋）、`Giant Gull Hunt -> Rosary_Set_Huge_White`（目标 1）、`Retrieve Fishing Hooks -> Salt Satchel`（目标 4 个钩）、`Bay Linecaster -> Crest Socket Unlocker`（目标 Reelbugs Target 12）、`Courier Delivery Bay -> Money Reward ×410/480`（目标 5 个 Courier Supplies）。其余 11 条（Bay Final Treasure 链、Courier Bay Access 链、Obtain Lightning Shield、Bay Donation 1/2）`rewardItem=null`；Bay Donation 的 `rewardCount=50` 与空奖励物品并存，需实机/FSM 确认（`10h:e0009`、`10h:e0041`）。

### 8. DLC 新纹章与 Seafarer 记忆（5 个 Shrine 实例）

5 个 `Crest Get Shrine`（Bay_02、Bay_01_boss、Bay_Fort_08、Bay_Treasure_Island ×2）共用同一模板：`Crest Type=8 (Seafarer)`、`UnlockCrest`、`AutoEquipCrestV4`。首次分支写 `Memory Scene=Memory_Seafarer` 与 `completedMemory_seafarer`；升级分支把 `Crest Object` 换成 `Seafarer_v2`（`previousVersion=Seafarer`），写 `upgradedSeafarerCrest`，成就 `BAY_DEFEAT_BLUEBLOOD`，并 `End 2 -> SaveGameV2`；`Finish Quest?` 结束 `Bay Final Treasure Final`。多个 Shrine 是同一纹章的多来源/分阶段实例，具体升级条件未完全解码（`10h:e0026`、`10h:e0027`、`10h:e0028`、`10h:e0029`、`10h:e0053`）。

### 9. NPC/事件奖励

- `Bay Mansion Attendant`：`SetToolUnlocked(Linecaster)`、`SavedItemGetV2(Mansion Bedroom Key)`、`SavedItemGetV2(Lava Lure)`、`SavedItemGetV2(Reelbug Memento)`；相关 PlayerData `BayMansionAttendantGaveKey/GaveMemento`（`10h:e0032`、`10h:e0044`）。
- `Hermit Man`：`SavedItemGetV2(Hornet House Flag)`；另有 `Delivery Quest Reward` 使用可变 `Reward`，静态不绑定物品（`10h:e0033`）。
- `Bay_Raft` 完成事件：`CollectableItemCollect(Bay Lightning Shield)`（`10h:e0034`）。
- `Bay Boatbug Game`：按分数用 `GetCostFromReference` + `AddCurrency(Money)` 发 15/50/100 念珠；首次 `Give Reward` 发 `Sub Hanging Shells` 并置 `BoatbugGaveGameReward`（`10h:e0031`）。
- `Dock_12` Ballow 的 `Give Key` 仍是 `CollectableItemCollect(Dock Key)` + `BallowGivenKey`，与旧版一致（`10h:e0035`）。
- `Hang_09`/`Wisp_06` Craft Pickup、`Peak_12` WebShot 修复链仍存在，顺序与旧版一致（`10h:e0036`、`10h:e0037`）。

### 10. DLC 收集品与目录对照

- **Reelbugs**：`reelbugs.bundle` 60 种 `CollectableItemReelbug`，`Reelbugs Target` 列表 + `Bay Linecaster` 目标 12；`Bay_Open_Sea Catching Game Control` 通过 `CheckActiveReelbugPickup` 动态生成抓捕对象，`Bay_Mansion_Interior` 有 `ReelbugHangingBoard`，PlayerData `ReelbugsDeposited/DeskPlacedReelbugList/seenReelbugMsg`。动态个体无法静态逐个列出（`10h:e0042`）。
- **Memento/Keepsake**：`Sub Hanging Shells`、`Reelbug Memento` 有来源；`Bay Tavern Lookout Keepsake` 只在 Bay_Island_Tavern 的对话里被读取（`CollectableItemGetDataV3`），全 41 个 state 中没有授予动作；`Linecaster Lures` 在 662 个场景中 0 引用。两者保留为未定来源（`10h:e0045`、`10h:e0057`）。
- **地图**：6 个 DLC 地图 flag；`Kelp Forest Map` 与 `Bay Kelp Cave Map` 共用 `HasBayKelpForestMap`，前者没有场景引用（`10h:e0008`、`10h:e0046`）。
- **钥匙/门**：4 个 `ItemReceptacle`：Bay_Fort_08 需 Simple Key；Bay_Island lock machine 需 Ward Boss Key；Bay_Island lock mechanism 需 Bay Island Lab Key；Bay_Mansion gate 需 Mansion Bedroom Key（`10h:e0040`）。
- **DLC 没有新增** Mask Fragment、Silk Spool、Tool Metal 或 Flea Rescue 对象（`10h:e0052`）；旧 30 跳蚤和旧 20+18 碎片目录边界不变。

### 10.1 旧收集物基线汇总（不逐实例重复）

下列三类旧收集物已经在 `08-rewards-shops-crafting/20261130T161311Z-2e8d5f40/reward-sources.csv` 中逐条登记，并由 `ProgressCatalog` 固定 ID 覆盖；它们不是 DLC 新增来源，所以不逐实例重复进 `collection-sources.csv`，只在报告中保留 3 条 summary 行：

| collection_kind | 唯一 ID 数 | 08 范围（reward-sources.csv） | 现有目录 | 不重复原因 |
| --- | --- | --- | --- | --- |
| mask_fragment | 20 | `existing_world_fragment` 14 行（Mask*）+ `mask_fragment` 3 行 + `quest_reward` 4 行；共 21 行，Bonebottom/Grindle 共享 `MaskShopBonebottom` | `ProgressId.Mask*`（43–66、290–295） | 20 个唯一碎片 ID 已逐条在 08 表；重复进收集表会与 reward-sources 双计 |
| silk_spool | 18 | `existing_world_fragment` 13 行（Spool*）+ `spool_fragment` 3 行 + `questnpc` 2 行 | `ProgressId.Spool*`（40–65、300–304） | 18 个唯一线轴 ID 已逐条在 08 表 |
| memory_locket | 20 | `existing_world_pickup` 18 行（MemoryLocket*）+ `memory_locket` 3 行 + `quest_reward` 1 行；共 22 行，PilgrimsRest/Bone10 各共享一个 ID | `ProgressId.MemoryLocket*`（70–85、262–263、274–275） | 20 个唯一 ID 已逐条在 08 表；DLC 新增的 Crest Socket 来源另列 |

这三类没有新增 DLC 实例；DLC 新增的 memento/地图/钥匙/reelbug 已在 `collection-sources.csv` 逐类展开。

### 11. 旧档辨识与多来源

- 新增 PlayerData 字段（+174，0 移除）提供了 DLC 原生持久标记：`PurchasedBaySimpleKey/PurchasedBayTreasureTracker/PurchasedBayMemoryLocket`、`HasBayTownMap/HasBaySeaMap/HasBayFortMap/HasBayGalleonMap/HasBayKelpForestMap/HasBlueIslandMap`、`collectedFortCellKey/collectedGiantGullRemains/collectedPirateLodestone/collectedBayKelpPsalmCylinder`、`BayMansionAttendantGaveKey/GaveMemento`、`upgradedSeafarerCrest/completedMemory_seafarer`、`BoatbugGaveGameReward/SubmersibleInstalledShells`、`ReelbugsDeposited/DeskPlacedReelbugList`（`10h:e0015`、`10h:e0044`）。
- 同一物品多来源：
  - `Crest Socket Unlocker`：2 个世界拾取 + Bay Memory Locket 商店 + Bay Linecaster 任务，共 4 个新来源；现有目录按 20 个 memory locket 来源计。
  - `Seafarer`：5 个 Shrine 实例；`Seafarer_v2` 为同一 Shrine 的升级分支。
  - `Sub Hanging Shells`：Boatbug 游戏首次奖励 + 潜水艇“安装壳”检查/使用。
  - `Dustpilo`：Bay_Fort_11 世界拾取可达；`Bay Saltpilo` 商店资产不可达。
  - `BayGalleonMap`：Bay_Ship_01 两个对象 + 06 + 08 共 4 个拾取点。
- 旧档迁移：DLC 内容在 1.0.30000 不存在，旧档没有对应回执；DLC 商店/任务/纹章的原生 bool 可作为新档首次取得后的权威标记，但不能区分同一物品的多个 DLC 来源（`10h:e0044`、`10h:e0015`）。

## 与现有实现的差异

| 项目 | 现有实现 | 原生观察 | 判断 |
| --- | --- | --- | --- |
| 旧奖励来源 | `ProgressCatalog` 的 Pickups/Fragments/Shop/Key 目录 | 218 条中 180 unchanged、1 changed、2 wrapper、34 未重解码；0 移除 | 基线稳定；只需处理 Gramaphone 新增 `HasMelodyLibrarian` 条件 |
| DLC 商店 | 目录没有 Bay Shopkeeper 条目 | 7 个在售 ShopItem + 1 个孤儿 `Bay Saltpilo` | 目录缺 7 个可购买来源；孤儿不纳入 |
| DLC 地图 | 目录 28 张地图 | +6 个 DLC map flag（Kelp/Fort/Galleon/Blue/Town/Sea） | 目录缺项，待政策 |
| DLC 工具 | 现有 55 个永久工具 + Dustpilo 目录 | +Treasure Tracker/Salt Satchel/Deep Pearl/Linecaster；Dustpilo 新增世界来源 | 目录缺 4 个工具；Dustpilo 旧 unknown 已解 |
| DLC 纹章 | 目录 6 个 Crest | +Seafarer/Seafarer_v2，5 个 Shrine 来源 | 目录缺 2 个 Crest（含升级链） |
| DLC 任务 | 目录 46 个愿望 | +16 个 DLC quest（5 个有具体 rewardItem） | 目录缺 16 个任务；null reward 任务需政策 |
| DLC 收集 | 目录 30 跳蚤、20 面具、18 线轴、20 记忆盒 | +60 reelbug 种、2 memento、6 地图、3 钥匙 | reelbug/地图/钥匙未接入 |
| 商店保存 | `ProgressRuntime.SubmitSave` 在发放后显式 SaveGame | 原生 `ShopItem.SetPurchased` 不 SaveGame；Crest Shrine `End 2` 原生 `SaveGameV2` | 现有实现是必要补充；Crest Shrine 是原生会保存的特例 |
| 价格 | 目录不存价格 | 8 个 DLC ShopItem 的 `cost`/`costReference` 已记录 | 新 ShopItem 建议按 `get_Cost` 的有效值（140/50）记录 |

`NativeInventoryAtlas` 只从 `inventory.spriteatlas` 解析图标，不参与来源、扣费或回执判定，本轮只读对照，不需要为 DLC 奖励扩展。

本次未修改 `ProgressCatalog.cs` 或其他生产源码，因此以上“目录缺项”均为静态对照结论，不构成功能完成或验收。

## 静态推导与假设

- `derived`：DLC ShopItem 的 `costReference` 优先于序列化 `cost`，依据 `ShopItem.get_Cost` CIL（`10h:e0049`）。
- `derived`：`Bay Saltpilo` 不可达，依据“无 ShopItemList 引用 + 662 场景 pathId 0 命中”（`10h:e0038`、`10h:e0045`）。
- `derived`：5 个 Shrine 是同一 Seafarer 模板的多实例，依据相同 FSM 结构、相同 `Crest Type=8`、相同 `UnlockCrest/AutoEquipCrestV4` 参数（`10h:e0026`~`10h:e0029`）。
- `inferred`：所有 bay 拾取的 `PersistentBoolItem.itemData.ID` 为空时，运行时以 GameObject 名作为持久 ID；本轮没有读 `PersistentItem<T>.Awake` 的默认赋值实现，`u-pb-id-empty` 保留。
- `inferred`：`Sub Hanging Shells` 安装是否消耗物品未证明；静态只看到 `Shells?` 检查和 `SubmersibleInstalledShells` 写入，没有 `CollectableItemTake` 动作。
- `inferred`：`Bay Tavern Lookout Keepsake`/`Linecaster Lures` 可能是未使用或纯运行时状态资产；没有匹配不推导为“不存在”，保留 unknown。
- 明确无法静态确定的：动态 reelbug 捕获表、Boatbug 游戏阈值、Dice 游戏结算、Shrine 升级条件的精确 bool、4 个 Shrine 的访问顺序。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| `u-pb-id-empty` | bay 拾取 marker ID 为空，运行时用什么身份？ | `10h:e0012`、`10h:e0020` | 未读 `PersistentItem<T>.Awake` 默认赋值 | 读 CIL；实机读两个同名对象的 marker |
| `u-keepsake-source` | Bay Tavern Lookout Keepsake 从哪来？ | `10h:e0045`、`10h:e0057` | 41 个 state 无授予动作；对话只读取 | 实机走完 Tavern Lookout 任务链/检查未使用资产 |
| `u-linecaster-lures` | Linecaster Lures 的取得方式？ | `10h:e0043`、`10h:e0045` | 0 场景引用 | 解码 Linecaster 工具状态机；实机钓鱼 |
| `u-crest-shrine-multi` | 5 个 Shrine 是并列来源还是分阶段？ | `10h:e0026`~`10h:e0029` | 未逐个实机 | 首次/二次进入 5 个 Shrine 读 ToolCrest/flag |
| `u-crest-upgrade-condition` | Seafarer_v2 升级条件？ | `10h:e0026`、`10h:e0053` | BoolTest/变量覆盖未完全解码 | 解码 BoolTest/SetBoolValue/VariableOverrides |
| `u-shop-orphan-saltpilo` | Bay Saltpilo 是否可达？ | `10h:e0038`、`10h:e0005` | 无 stock/scene 引用 | 实机商店列表；确认是否 cut content |
| `u-shop-costref` | `cost` 与 `costReference` 不一致时价格？ | `10h:e0049` | 静态确认 get_Cost 但未实机 | 实机买 Rosary String/Shard Pouch 核对扣费 |
| `u-boatgame-tiers` | Boatbug 分数阈值/重复性？ | `10h:e0031` | 阈值未解码 | 解码 IntCompare；实机玩 |
| `u-boatgame-first-repeat` | Sub Hanging Shells 首次奖励能否重复？ | `10h:e0031` | Give Reward 分支条件未解码 | 实机重玩 |
| `u-tavern-dice` | 骰子游戏货币结算？ | `10h:e0055` | 未解码 payout | 解码完整 FSM；实机 |
| `u-tavern-service` | 喝酒/听歌是否纯货币消耗？ | `10h:e0055`、`10h:e0010` | 无物品/flag 奖励 | 实机/解码对话效果 |
| `u-donation-reward` | Bay Donation `rewardCount=50` 给什么？ | `10h:e0041` | rewardItem 为空 | 解码 donation FSM；实机捐赠 |
| `u-quest-no-item-reward` | 11 条 null reward 任务的下游后果？ | `10h:e0041`、`10h:e0026` | 无 rewardItem | 追 EndQuest/board 流程 |
| `u-reelbug-dynamic` | 60 种 reelbug 的生成/持久化？ | `10h:e0042` | 动态 `CheckActiveReelbugPickup` | 解码 Catching Game/ReelbugHookup；实机 |
| `u-reelbug-collection` | Reelbug Memento 与 60 种是否共享？ | `10h:e0032`、`10h:e0042` | 只有展示计数 | 政策 + 实机 deposit |
| `u-bay-map-duplicate` | Kelp Forest Map / Bay Kelp Cave Map 谁可达？ | `10h:e0008`、`10h:e0046` | 共用一个 flag；一个无场景引用 | 实机地图 inspect；pathId 扫描 |
| `u-crest-socket-sources` | 4 个新 Crest Socket 来源是否超过原生上限？ | `10h:e0005`、`10h:e0039`、`10h:e0041` | 未实机计数 | 实机取满 4 个来源核对上限 |
| `u-receptacle-consume` | ItemReceptacle 是否消耗钥匙？ | `10h:e0040` | 未 dump CIL | dump `ItemReceptacle` CIL；实机看钥匙数量 |
| `u-sub-hanging-shells` | 安装壳是否消耗 Sub Hanging Shells？ | `10h:e0031`、`10h:e0044` | 过滤后的 action 无 Take | 解码全部 Sub Map action；实机 |
| `u-boat-travel-scope` | 船票属于设施还是奖励？ | `10h:e0030`、`10h:e0010` | 无逐目的地解锁 bool | 政策；交 10i |
| `u-baseline-not-redecoded` | 6 个 FSM + 27 个碎片未重解码 | `10h:e0013`、`10h:e0047`、`10h:e0054` | 本轮只核对存在性 | 需要时按场景重读 FSM/typetree |

待决策规则见 `result.json.policy_questions`（`p-bay-currency`、`p-dlc-maps`、`p-seafarer-crest`、`p-reelbugs`、`p-dlc-mementos`、`p-crest-socket-duplicate`、`p-quest-null-reward`、`p-donation`、`p-boat-travel`、`p-dlc-keys`、`p-unused-assets`、`p-old-save-dlc`），本轮不替用户决定共享粒度。

## 待实机的最小场景

全部 `status=not_run`，完整 5 条见 `result.json.runtime_cases`：

1. `rc-bay-shop-purchase`：Bay Shopkeeper 买 Simple Key(660)/Treasure Tracker(350)/Memory Locket(320)，读 `PurchasedBay*`，重载不重复。
2. `rc-seafarer-shrine`：Bay_Fort_08/Bay_02 Shrine 首次与 Blueblood 后各进一次，读 `completedMemory_seafarer`/`upgradedSeafarerCrest`/`Seafarer_v2`。
3. `rc-dlc-pickup-marker`：Bay_02 Gull Egg、Bay_Fort_11 Dustpilo、Bay_Cave_10 Deep Pearl，重载不回生。
4. `rc-reelbug-quest`：Linecaster 抓 12 种 reelbug，deposit 后交 Bay Linecaster，读 `ReelbugsDeposited` 与 Crest Socket Unlocker。
5. `rc-multi-source-socket`：4 个 Crest Socket Unlocker 来源取满，核对原生上限/重复回执。

## 可复现命令与原始输出

私有脚本在 `artifacts/game-scans/10h-rewards-collectables/20261212T045702Z-10h/raw/scripts/`；完整参数、UTC（raw 文件 mtime）、退出码与输出路径见 `result.json.commands`，raw SHA-256 见 `result.json.raw_manifest`。主要命令：

```text
python -I raw/scripts/identity.py
powershell -File raw/scripts/identity-mvid.ps1 -GamePath <old|new>
python -I raw/scripts/read_playerset_version.py
bash /tmp/dump_all_10h.sh                      # dump_assets.py per dataasset bundle, old+new
python -I raw/scripts/inventory_diff.py
python -I raw/scripts/scan_scenes.py --game-path <new> --scenes-file raw/scenes-bay.txt --out raw/out/scene-scan-new-bay.json
python -I raw/scripts/scan_scenes.py --game-path <new> --scenes-file raw/scenes-baseline.txt --no-fsm --out raw/out/scene-scan-new-baseline.json
python -I raw/scripts/scan_pathids.py --game-path <new> --ids raw/ids-unsourced.json --out raw/out/pathid-scan-new.json
python -I raw/scripts/baseline_compare.py
powershell -File scripts/Read-GameIL.ps1 -Type PlayerData -Fields -SignaturesOnly -GamePath <old|new>
powershell -File raw/scripts/dump_method_il.ps1 -GamePath <new> -TypeName ShopItem -MethodName SetPurchased -OutPath raw/out/il-new-ShopItem-SetPurchased.json
python -I raw/scripts/build_deliverables.py
```

自检结果：`result.json` 可解析；`reward-sources.csv` 299 行、`stable_id` 299 个唯一值；`collection-sources.csv` 62 行（30 flea + 32 DLC）、62 个唯一值；`items` 361 条，`records_emitted=361`；`cross_unknown_ids` 66 处（64 行），本地 `unknown_ids` 只含 `u-*`；57 条 evidence、22 个本地 unknown、12 个 policy、5 个 runtime case 的引用全部可解析；`coverage 361 = 360 processed + 0 failed + 1 deferred`；manifest 与 evidence 路径均存在；`runtime_cases` 全部 `not_run`。本轮**没有**完成任何实机或双端验收，不勾选 TODO 功能完成项。
