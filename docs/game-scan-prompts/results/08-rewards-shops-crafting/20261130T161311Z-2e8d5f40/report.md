# 08-rewards-shops-crafting · 奖励、购买制作、重复领取与升级替换链扫描报告

- run-id：`20261130T161311Z-2e8d5f40`
- 扫描时间（UTC）：2026-11-30T16:13Z 起，2026-12-01 完成
- 范围：静态扫描；运行时未执行。未启动游戏，未调用 `Start-Debug`/`Test-*`/MCP 运行时，未修改生产代码、存档或共享扫描器。
- 本轮仓库资料/脚本身份：`ProgressCatalog.cs`、`SharedItemProgress.cs`、`FragmentProgress.cs`、`ProgressRuntime.cs`、`scripts/silksong_pickups.py`、`docs/TODO.md` 的 SHA-256 见 `result.json` 的 `repository_inputs`。
- result.json：`docs/game-scan-prompts/results/08-rewards-shops-crafting/20261130T161311Z-2e8d5f40/result.json`
- 派生表：同目录 `reward-sources.csv`（218 行）、`policy-questions.md`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/08-rewards-shops-crafting/20261130T161311Z-2e8d5f40/raw/`

## 目标与输入身份

- 安装路径：`E:\SteamLibrary\steamapps\common\Hollow Knight Silksong`
- Steam build：`22479045`（`E:\SteamLibrary\steamapps\appmanifest_1030300.acf`）
- gameVersion：`1.0.30000`；Unity：`6000.0.50f1-uum-100966-branch1`（`globalgamemanagers`）
- `Assembly-CSharp.dll` SHA-256：`70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`；MVID：`d16b7df8-836a-4f56-9471-1c32983a4eee`
- 与 `scripts/game-target.json` 完全一致，`baseline_match=true`（证据 `08:e0001`、`08:e0002`）。
- 共享索引只读复用，实际 SHA-256：`scenes` `7B02B759…68E3`、`fsm-states` `3978CF9A…0F48C`、`scene-strings` `B5985117…A671F`、`il-string-literals` `7A3EAA78…AE667`（证据 `08:e0003`）。
- 关键资产：`dataassets/shopitems.bundle`（86 ShopItem + 7 ShopItemList）、`shopitems/mapperstock.asset.bundle`（Mapper Stock）、`tools/toolitems.bundle`（66 ToolItem）、`collectables/collectableitems.bundle`（87 具名 CollectableItem）、`collectables/fakecollectables.bundle`（Slab Key A/B/C 等）、`questsystem/quests.bundle`、`shopui_assets_all.bundle`（商店 UI FSM）。证据 `08:e0004`~`08:e0010`。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 商店 ShopItem 资产（含地图/货币/家具/钥匙） | 86 | 86 | 0 | 0 | 完整；93 个 MonoBehaviour 中 7 个是 ShopItemList，已排除 |
| 其中制作/修复（Craft/Repair） | 9 | 9 | 0 | 0 | 6 Craft + 2 商店 Repair；另有 Peak_12 Weaver Repair 1（见下行） |
| 任务/NPC 奖励来源（非货币） | 30 | 30 | 0 | 0 | 18 任务 rewardItem + 3 剧情工具 + 9 NPC/FSM 奖励 |
| 世界/Boss/钥匙拾取（工具/钥匙） | 39 | 39 | 0 | 0 | 23 世界 + 9 Boss 门控 + 5 Slab Key 变体 + 2 唯一钥匙 |
| 已有目录：Pickups | 28 | 28 | 0 | 0 | 仅对照，不重测；引用 `ProgressCatalog.cs` 与前序任务 |
| 已有目录：世界碎片 | 27 | 27 | 0 | 0 | 同上 |
| 已有目录：Peak_12 Weaver Repair | 1 | 1 | 0 | 0 | 三选一分支的第三支 |
| Dustpilo 未知来源 | 1 | 1 | 0 | 0 | 记为 unknown_source |
| 世界货币/记忆心（排除） | 4 | 4 | 0 | 0 | Rosary_Set_Huge_White、Rosary_Set_Frayed、Coral Heart ×2（4882/5003） |
| 其它非工具拾取（遗物/任务交付物，排除） | 2 | 2 | 0 | 0 | Weaver Record Sprint_Challenge（relic）、Doctor Curse Cure（quest item） |
| CaravanTroupeHunter 库存 | 4 | 0 | 0 | 4 | 交 04-fleas-caravan |
| SimpleQuestsShopOwner（Belltown Couriers） | 1 | 0 | 0 | 1 | 交 01-quests |
| 合计 | 223 | 218 | 0 | 5 | `complete=false`（有暂缓项） |

候选枚举方法：

1. 商店：解析全部 ShopItemList（7 个 + Mapper Stock + Ant Merchant 内联 stock），并把 32 个 `ShopOwner`、1 个 `SimpleQuestsShopOwner`、4 个 `CaravanTroupeHunter` 的 `stockList`/`stock` 映射到商品（证据 `08:e0004`、`08:e0005`、`08:e0028`）。
2. 工具/钥匙：对全部 590 个场景包做 `ToolItem`/`Slab Key` 路径 id 的 8 字节扫描，逐个命中场景用 UnityPy 读对象类型与字段；再对 `dataassets`、`questsystem`、`collectables` 做同法扫描，区分“资产引用/场景拾取/FSM 授予/UI 噪声”。
3. 任务：复用 01-quests 的 `quests.csv`，并用 `quests.bundle` 的 `rewardItem`、`targets.Counter`、`requiredUnlockedTools` 交叉核对（证据 `08:e0010`、`08:e0021`）。
4. 已有目录：直接解析 `ProgressCatalog.cs` 的 `Pickups`/`Fragments`，仅做差异对照，不重复测量原生证据。

`records_emitted=218` 与 `candidates_discovered=223` 的差额就是上表 5 个暂缓项；`items` 与 CSV 均为 218 行。

## 已确认事实与证据

### 1. 商店购买/制作/修复的原生顺序（关键）

`ShopItem.SetPurchased(System.Action, System.Int32)`（证据 `08:e0012`）的实际顺序：

1. 按 `currencyType` 扣费：`Money` → `CurrencyManager.TakeGeo(cost)`，`Shard` → `TakeShards(cost)`；本构建 86 个 ShopItem 全部 `currencyType=0 (Money)`。
2. `spawnOnPurchaseConditionals` 逐个 `TryInstantiate()`。
3. `requiredItem` 存在时 `QuestTargetCounter.Consume(requiredItemAmount, true)`（制作消耗 Tool Metal）。
4. `playerDataBoolName` 非空 → `PlayerData` 置 true。
5. `playerDataIntName` 且 subItem 索引有效 → 写 `BellhomePaintColours`。
6. `upgradeFromItem` 存在时 `Consume(CollectedAmount, true)`，一次清空（修复消耗 Broken SilkShot）。
7. `onPurchase.Invoke()`，再 `setExtraPlayerDataBools`、`setExtraPlayerDataInts`。
8. `typeFlags & Map` → `GameManager.UpdateGameMap`、`DidPurchaseMap=true`、`CheckMapAchievements`；`MapUpdateItem` → `UpdateGameMapPins`。
9. `CollectableItemManager.IncrementVersion()`。
10. `savedItem is ToolItem` → `ToolItem.Unlock(callback, PopupFlags=2)` 并 **return**；否则 `SavedItem.Get(false)`，最后回调。

`ShopItemStats`（证据 `08:e0014`）负责购买前条件：`HasRequiredItems` 检查 `requiredTools/requiredToolsAmount`、`upgradeFromItem.CollectedAmount>0`、`requiredItem.CollectedAmount>=requiredItemAmount`；`CanBuy` 再比较 `PlayerData.geo` 或 `ShellShards`；`IsAtMax` 只对 `CollectableItem` 生效。

**原生商店流程不保存。** `shopui_assets_all.bundle` 的 `Confirm Control` FSM 在 `Yes` 后进入 `Deduct Geo and set PD`，只执行 `SetPlayerDataBool` + `SetShopItemPurchasedV2` + `ShopMenuStock.SetWasItemPurchased`，随后 `Bob → Thankyou → Particles → Thank Fade → Waiting For UI Control → …`；全 FSM 没有 `SaveGame`/`QueueAutoSave`（证据 `08:e0011`）。因此“扣费→发放→UI 刷新”与“落盘”在原生命中分离；现有 `ProgressRuntime.SubmitSave` 在发放后显式 `SaveGame`，属于实现层补充，不是原生顺序。

### 2. 86 个 ShopItem 的结构

- `purchaseType`：`Purchase=0` 78 个、`Craft=1` 6 个、`Repair=2` 2 个（另有 7 个 ShopItemList 不是商品）。
- `typeFlags`：`Map=2` 14 个、`Item|MapUpdateItem=5` 5 个（4 图钉 + Quill）、`Item=1` 5 个（Map Marker A–E）、`BellhomeFurnishing=8` 5 个、其余 47 个普通物品。
- Craft（6）：Architect Cogwork Saw 360、Architect Brolly Spike 230、Architect Scuttlebrace 140、Forge Lava Charm 110、Forge Tacks 90、Forge Sting Shard 140；全部 `requiredItem=Tool Metal, requiredItemAmount=1`，并在 `SetPurchased` 中 Consume 1 个 Tool Metal。
- Repair（2）：Forge SilkShot 240、Architect SilkShot 130；均为 `requiredItem=Tool Metal x1` + `upgradeFromItem=Broken SilkShot`（Consume 全部）。
- 14 张 Shakra 地图价格与 `Has*Map` 与 03 一致（证据 `08:e0023`）。
- 同 flag 多资产：`PurchasedBonebottomFaithToken`（Bonebottom Faith Token / Grindle Simple Key）、`PurchasedBonebottomToolMetal`（Bonebottom/Grindle Tool Metal）、`PurchasedBonebottomHeartPiece`（Bonebottom/Grindle Mask Shard）、`PurchasedPilgrimsRestMemoryLocket`（Pilgrims Rest/Grindle Crest Socket）、`PurchasedPilgrimsRestToolPouch`（Pilgrims Rest/Grindle Tool Pouch）。

### 3. 三选一 SilkShot/WebShot 修复分支

- 三个产物 `ToolItem`：`WebShot Forge`（baseStorage 15）、`WebShot Architect`（12）、`WebShot Weaver`（8），三者 `countKey=Broken SilkShot`（同一 CollectableItem）且 `getReplaces=null`（证据 `08:e0006`）。
- 入口 1：`Room_Forge` 的 Forge Daughter 商店 `Forge SilkShot`（240 + Tool Metal，Repair）。
- 入口 2：`Under_17` 的 Architect NPC 商店 `Architect SilkShot`（130 + Tool Metal，Repair）。
- 入口 3：`Peak_12` 的 `Webshot Scene` FSM（证据 `08:e0020`）：`Has broken SilkShot?` 检查 Broken SilkShot≥1 → `Inspect Dlg` → `Repair Prompt`（`DialogueYesNoItemV3`，RequiredItem=Tool Metal、Amount=1、ConsumeItem）→ `Get Item`：`CollectableItemTake(Broken SilkShot, 1)` + `SavedItemGet(WebShot Weaver)`。
- 互斥依据：商店分支 `IsAvailable` 要求 `upgradeFromItem.CollectedAmount>0`；Peak_12 分支先 `CollectableItemTake` 再授予。三条路径都消耗同一 Broken SilkShot，故静态上互斥。Broken SilkShot 的世界来源是 `Shadow_Weavehome` 的 `Collectable Item Pickup`（pid 7586，item=Broken SilkShot）。

### 4. 工具升级/替换链：三种行为并不一致

`ToolItem.Unlock`（证据 `08:e0015`）：

- 写 `ToolItemsData.IsUnlocked/AmountLeft`；
- 若 `getReplaces != null`：`ToolItemManager.ReplaceToolEquips(new, old)` 且 `old.Lock()`（`IsHidden=true` + `RemoveToolFromAllCrests`）；
- `ToolItem.CanGetMore() = !IsUnlocked`，所以工具在商店 `IsPurchased` 之后不可重复购买。

三条链的原生数据（证据 `08:e0006`）：

| 链 | countKey | getReplaces | 原生旧工具行为 |
| --- | --- | --- | --- |
| `Dazzle Bind` → `Dazzle Bind Upgraded` | Dazzle Bind | Dazzle Bind | Unlock 时 ReplaceToolEquips + Lock |
| `Mosscreep Tool 1` → `Mosscreep Tool 2` | Tool 1 | Tool 1 | Unlock 时 ReplaceToolEquips + Lock |
| `Curve Claws` → `Curve Claws Upgraded` | Curve Claws | **null** | **不 Lock 旧工具**；只共享 countKey |

现有 `ProgressCatalog.Tools` 把 `Curve Claws` 标为 `ReplacedBy=Curve Claws Upgraded`，并按“替换后旧工具不再可用”保护；这与原生 `Curve Claws Upgraded` 的 `getReplaces=null` 不一致（`u0004`）。

### 5. 55 个永久工具的来源分布（全部 55 个已定位，技能除外）

- 商店：22 个工具资产（14 个 Purchase 含 `Mapper Compass Tool`、6 个 Craft、2 个 Repair）。
- 世界/Boss 拾取（CollectableItemPickup）：`Barbed Wire`（Dust_Barb）、`Flintstone`（Dock_02b）、`Maggot Charm`（Aqueduct_06）、`Lightning Rod`（Arborium_07）、`Curve Claws`（Ant_21，另有 Ant Merchant 商店）、`Curve Claws Upgraded`（Bone_East_22）、`Sprintmaster`（Bone_East_Weavehome）、`Quick Sling`（Shadow_11）、`Zap Imbuement`（Coral_29）、`White Ring`（Weave_03）、`Revenge Crystal`（Bellway_Peak_02）、`Rosary Cannon`（Hang_06_bank）、`Tri Pin`（Greymoor_15b）、`Straight Pin`（Bone_12）、`Bone Necklace`（Bone_17）、`Bell Bind`（Dock_03b）、`Shell Satchel`/`Dead Mans Purse`（Crawl_01）、`Screw Attack`（Under_14）、`Conch Drill`（Coral_Tower_01）、`Harpoon`（Belltown_Room_shellwood）、`Quickbind`（Ward_03）、`Wisp Lantern`（Belltown_08）、`Reserve Bind`（Hang_17b，父对象名 deprecated）。
- Boss 门控拾取：`Library_13`（Trobbio → Dazzle Bind；Tormented Trobbio → Dazzle Bind Upgraded；另有 Grand Stage 的 Re-Entry Pickup/Upgrade）、`Coral_29`（Zap Imbuement ×2）、`Weave_03`（White Ring ×2）、`Belltown_08`（Wisp Lantern）、`Coral_Tower_01`（Conch Drill，Memory Group）。
- 任务奖励：Lifeblood Syringe（Extractor Blue）、Longneedle（Huntress ×2）、Pinstress Tool、Tack（Roach Killing）、Flea Brew（Save the Fleas）、Shakra Ring、Poison Pouch（Shell Flowers）。
- NPC/Craft：`Cogwork Flier`（Hang_09 Craft Pickup，1 Tool Metal）、`Pimpilo`（Wisp_06 Craft Pickup，1 Tool Metal）、`Flea Charm`（Aqueduct_05_caravan Caravan Troupe Leader，SetToolUnlocked）、`Mosscreep Tool 1/2`（Mosstown_02c Moss Creep NPC）。
- 技能（Parry、Silk Bomb、Silk Charge、Silk Spear、Thread Sphere、Silk Boss Needle）属于 02-abilities-crests 范围，本轮只记录其场景对象，不重复展开。
- **Dustpilo 没有找到任何取得来源**：全库路径 id 只命中 `toolitems.bundle` 与 `herodynamic_assets_all.bundle`；`Dust_Shack` 的 “Collectable Item Dustpilo” 实际 item=Tack（`u0001`）。

### 6. Boss 奖励与未绑定的 Boss 掉落

- `Library_13` 有 4 个拾取点：`Boss Scene Trobbio` 的 Dazzle Bind、`Boss Scene TormentedTrobbio/Item Spawn` 的 Dazzle Bind Upgraded、以及 Grand Stage 的 `Re-Entry Pickup`/`Re-Entry Pickup Upgrade`；四个 PersistentBoolItem 的 `itemData.ID` 都为空，运行时以对象名为 ID（`u0006`）。
- `Belltown_08`（Boss Scene/Lantern Item）、`Coral_29`（Boss Scene/Collectable Item Pickup ×2）、`Weave_03`（Battle End / Active After Battle）同样是 Boss 场景内的世界拾取，不是“Boss 死亡瞬间直接发放”。
- `Coral_Tower_01` 的 Conch Drill 在 `Memory Group` 下，属记忆 Boss 场；触发细节交 05。
- Boss 终局触发（`soulSnareReady`、`defeated*`、门/场景状态）由 05 记录；本轮只提供奖励侧对象、marker 与对象路径。

### 7. 三把 Slab Key

- `Slab Key A`：`Slab_14` 的 `slab_item_chain/breakable/Collectable Item Pickup (1)`（pid 4090）；FakeCollectable `linkedPDBool=HasSlabKeyA`。
- `Slab Key B`：`Slab_16` 三个拾取点（pid 13890/13891/13892），分别在 `Battle Cloakless Scene/Wave 9 - Item`、`Battle Cloaked Scene/Wave 5 - Item`、`Battle Completed Scene/Collectable Item Pickup Return`；`linkedPDBool=HasSlabKeyB`。
- `Slab Key C`：`Aqueduct_04` 的 `Breakable_cage/Collectable Item Pickup Slab Key`（pid 9067）；`linkedPDBool=HasSlabKeyC`。
- 锁（Slab_03/05/14/15/16/21/23 的 `Slab Lock*`）读取 `HasSlabKeyA/B/C`；每个 FakeCollectable 带自己的 `linkedPDBool`。
- TODO 说三者“共用库存条目 Slab Key”。静态上能证明的是三个独立 FakeCollectable + 三个 PD bool；共享 `Slab Key` CollectableItem 是目录/UI 层结论，本轮未证明单一库存条目（`u0007`）。
- `Slab_16` 的三个 B 变体中两个 GameObject 同名 `Collectable Item Pickup`，且 marker ID 为空；若运行时按对象名解析，前两个可能碰撞（`u0007`）。

### 8. 排除边界（与 TODO 一致）

- 念珠：货币世界拾取 `Rosary_Set_Huge_White`、`Rosary_Set_Frayed`；商店 `Rosary_Set_Small/Medium` 5 个；`Broodmother Hunt`/`Fine Pins`/`Skull King` 等任务奖励（01 已排除）。
- 甲壳碎片：5 个 `Shard Pouch` 商店商品；`Great Shard` 世界物品（未在工具/钥匙扫）。
- 可兑换念珠/甲壳碎片的道具：`City Merchant Seal Chit`（R Seal Chit）、`Grindle Psalm Cylinder`（R Psalm Cylinder）等遗物；`Mapper Quill` 属地图附属。
- 针等级：`Needle Upgrade` 假道具；不在共享目录。
- 个人弹药/消耗：`ToolItem.baseStorageAmount`/`AmountLeft` 与 `ToolItemManager.TryReplenishTools` 的 `CurrencyManager.TakeCurrency`（可扣 Money 或 Shard）均为各档独立；解锁只共享 `IsUnlocked`（证据 `08:e0017`）。
- 钟居装饰 5 个（Desk/Lights/Paint/Spa/Gramaphone）：明确排除。
- 地图图钉 4 + 地图标记 5 + Quill：TODO 地图范围只列 14 张地图；本轮列为待规则决定，不擅自扩展。

## 与现有实现的差异

| 项目 | 现有实现 | 原生观察 | 差异/结论 |
| --- | --- | --- | --- |
| 商店购买去重 | `SharedItemProgress.BeforeShopPurchase` 按 `TryMatchShopItem` 的资产/flag/pd 匹配，已领则跳过扣费并回调 | `ShopItem.SetPurchased` 的顺序如上；`IsPurchased` = bool/int/CanGetMore | 前缀位置成立；但原生商店不 SaveGame，现有 `SubmitSave` 是必要补充 |
| 工具购买标记 | 只用 `ToolItemsData.IsUnlocked` 判定 | 工具无独立购买布尔；`CanGetMore=!IsUnlocked` | 同一工具多来源（Curve Claws：Ant_21 + Ant Merchant；Rosary Magnet：Bonebottom + Grindle）无法区分来源 |
| 制作 | `TryMatchShopItem` 把 Craft 当普通 ShopItem；`TryGrantShopItem` 对工具 `TryGrantTool` | Craft 的 `requiredItem=Tool Metal` 由 `SetPurchased` 消耗 | 目录已覆盖 6 个 Craft 工具；但 Show/Report 未记录“制作 = Tool Metal + rosaries” |
| 修复 | 目录把 WebShot Forge/Architect 排除为“三选一留本地” | 三条修复分支共享 Broken SilkShot；Peak_12 为第三支 | 排除边界正确；需要确认是否只共享“已修复”资格（`p0002`） |
| 工具升级链 | `ProgressCatalog.Tools` 用 `ReplacedBy` 保护 `Curve Claws`/`Dazzle Bind`/`Mosscreep` | Dazzle/Mosscreep 原生 `getReplaces` + Lock；Curve Claws 原生 `getReplaces=null` | `Curve Claws` 的保护是目录假设，不是原生行为（`u0004`） |
| Tool Pouch 4/4 | 目录 4 个 UpgradeSource：PilgrimsRest、Bellhart、Journal、PinGallery | 原生另有 Aqueduct_05_caravan 的 Award Tool Pouch、Hang_09/Wisp_06 Craft Pickup 的 Awards Tool Pouch；Belltown Tool Pouch ShopItem 未被任何 stock 引用 | 目录集合与原生可用来源不一致（`u0015`、`p0011`） |
| 孤儿 ShopItem | `Belltown Tool Pouch`、`Forge Tacks Tool`、`Grindle Reserve Bind` 在目录中有 ID | 三个 ShopItem 只出现在 shopitems.bundle，未被任何 ShopItemList/场景引用 | 可能不可达；需实机确认（`u0014`） |
| 地图附属 | 目录只有 14 张地图 | 另有 4 图钉 + 5 地图标记 + Quill | 目录缺项；是否纳入待规则（`p0007`） |
| Ward Key | 一个 `WardKey` ID | 世界拾取 `collectedWardKey` 与商店 `MerchantEnclaveWardKey` 两个标记 | 同物品两来源；是否拆分来源待规则（`u0011`） |
| 地图/商店价格 | 03 已记录；目录不存价格 | 86 个 ShopItem 全部 Money；Craft/Repair 另需 Tool Metal | 本轮补齐价格与材料，不改费用边界 |
| 念珠/碎片/遗物 | 已排除 | `CollectableItem.UseTypes` 明确 Rosaries/Shards；遗物可兑换 | 与 TODO 一致，未扩展 |
| 旧档导入 | 现实现按回执/原生标记 | 工具有 `IsUnlocked` 无来源；商店无购买计数；货币只有计数 | 仅 `IsUnlocked` 的工具只能合并为通用解锁（`p0009`） |

## 四类分列

### 已接入（现有目录覆盖，且原生存在）

- 14 张 Shakra 地图（`ShopMaps`，商店 flag=Has*Map）。
- `ShopCollectables` 8 项：Bonebottom/Songclave Simple Key、Bonebottom/Songclave Tool Metal、Bellhart/PilgrimsRest Memory Locket、Architect Key、Ward Key。
- `Upgrades` 8 项：4 个 Tool Pouch + 4 个 Tool Kit（含 Journal/Crow Feathers/PinGallery）。
- 5 个商店碎片来源（覆盖 6 个资产）与 4 个任务碎片来源（覆盖 5 个任务，含 Save Sherma NPC）。
- `Tools` 55 项：22 个商店工具、7 个任务奖励工具、28 个世界/Boss/NPC 工具、Dustpilo 目录内但来源未知。
- `Pickups` 28 项与 27 个世界碎片来源（本轮只做差异对照）。

### 原生存在但未接入

- 地图附属：4 个图钉（`hasPinBench/Tube/Bellway/Shop`）、5 个地图标记（`hasMarker_a`~`e`）、`Quill`（`hasQuill`）。
- 孤儿/旧版 ShopItem：`Belltown Tool Pouch`、`Forge Tacks Tool`、`Grindle Reserve Bind`；`Hang_17b` 的 `Reserve Bind` 拾取位于 deprecated 父对象。
- 额外 Tool Pouch 来源：`Aqueduct_05_caravan` Caravan Troupe Leader 的 `Award Tool Pouch`；`Wisp_06`/`Hang_09` Craft Pickup 的 `Awards Tool Pouch=true`（JAIL_ACT3_POCKET_PROMPT）。
- `Dustpilo`（来源未知）。
- Boss 门控拾取：Dazzle Bind/Dazzle Bind Upgraded、Zap Imbuement、White Ring、Wisp Lantern、Conch Drill（工具本身已在目录，Boss 门控状态未绑定）。
- `Extractor`/`Silk Snare` 剧情工具（目录明确排除；原生有 FSM/世界拾取来源）。

### 明确排除

- 念珠/甲壳碎片及其可兑换遗物（Seal Chit、Psalm Cylinder 等）。
- 钟居装饰 5 个。
- 世界货币/记忆心：`Rosary_Set_Huge_White`、`Rosary_Set_Frayed`、`Coral Heart`（4882/5003 两变体）。
- 其它非工具拾取：`Weaver Record Sprint_Challenge`（relics.bundle 遗物）、`Doctor Curse Cure`（quests.bundle 任务交付物）。
- 三选一 SilkShot 制作分支（WebShot Forge/Architect/Weaver）与剧情工具（Extractor/Silk Snare）——维持 TODO 边界。
- 针等级、个人弹药/消耗、制作台补货（`TryReplenishTools` 的 CurrencyManager 扣费）。
- 三把 Slab Key：维持 TODO “留本地”，本轮只列原生身份与变体。

### 待规则决定

- 地图图钉/地图标记/Quill 是否纳入（`p0007`）。
- 可重复购买（Tool Metal、Rosary String、Shard Pouch）如何逐次结算（`p0008`）。
- 三选一 SilkShot/WebShot 如何共享（`p0002`）。
- 工具升级链是否镜像原生 `getReplaces`（`p0003`）。
- Tool Pouch 来源集合（`p0011`）。
- 同 flag 多资产是否拆分来源（`p0010`）。
- 旧档工具只有 `IsUnlocked` 时如何归属来源（`p0009`）。
- Boss 门控工具奖励是否随首胜共享（`p0006`）。

## 静态推导与假设

- derived：86 个 ShopItem 的 `ShopItemList` 归属由 `ShopOwner.stockList` + 7 个 ShopItemList + Mapper Stock + Ant Merchant 内联 stock 交叉得到；3 个孤儿商品仅按名称推断（`u0014`）。
- derived：三个 WebShot 变体互斥，依据是共享 `countKey=Broken SilkShot`、商店 `IsAvailable` 要求 `upgradeFromItem.CollectedAmount>0`、Peak_12 先 Take 后 Get。
- derived：`Curve Claws Upgraded` 不 Lock `Curve Claws`，依据 `getReplaces=null` 与 `ToolItem.Unlock` 的分支；`Dazzle Bind`/`Mosscreep` 则明确 Lock。
- inferred：PersistentBoolItem 的 `itemData.ID` 为空时，运行时 ID 取对象名（项目工具 `silksong_pickups.py` 与 03 的既有处理）；本轮未读 `PersistentItem<T>.Awake` 的默认赋值实现，故 `Slab_16`/`Library_13` 的同名碰撞保持 unknown。
- inferred：`Dust_Shack` 的 “Collectable Item Dustpilo” 是历史命名，item 实际是 Tack；Dustpilo 可能为未使用内容（`u0001`）。
- 无匹配不推导为不存在：`Dustpilo` 仍保留为候选；Boss 非工具掉落、CaravanTroupeHunter 与 SimpleQuestsShopOwner 明确 deferred。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| `u0001` | Dustpilo 来源 | `08:e0006`、`08:e0007`、`08:e0008` | 全库引用只命中 toolitems + herodynamic；Dust_Shack 同名对象实际是 Tack | 实机/DebugMod 打印全工具与 Dust Traders 奖励 |
| `u0002` | Boss 非工具掉落 | `08:e0024` | 本轮只按工具/钥匙 pid 扫描 | 交 05 逐 Boss 场景 |
| `u0003` | WebShot 三变体严格互斥 | `08:e0010`、`08:e0020`、`08:e0006` | 若可取得第二份 Broken SilkShot 是否可再修未证明 | 隔离档三路实机 |
| `u0004` | Curve Claws Upgraded 是否应 Lock 旧工具 | `08:e0006`、`08:e0015` | 原生 `getReplaces=null`，与目录假设不同 | 实机先后解锁读 IsHidden/纹章 |
| `u0005` | 同物品多来源旧档归属 | `08:e0013`、`08:e0016`、`08:e0026` | 工具只存 IsUnlocked；库存计数共享 | 逐来源 marker 对照 |
| `u0006` | Library_13 四个拾取点的有效变体 | `08:e0024` | marker ID 为空；Boss 阶段未实机 | Trobbio/Tormented 战前战后读 marker |
| `u0007` | Slab_16 三个 B 变体 marker 碰撞 | `08:e0008` | 两个同名 GameObject + 空 ID | 隔离档三分支读 HasSlabKeyB |
| `u0008` | 地图附属是否共享 | `08:e0005`、`08:e0027` | TODO 未列 | 产品决策 |
| `u0009` | 可重复购买的逐次结算 | `08:e0012`、`08:e0013`、`08:e0014` | ShopItem 无购买计数/事件 ID | 决策；需要上层事件 ID |
| `u0010` | Plasmium Gland/Growstone 归属 | `08:e0021` | 无 ProgressId，可能是交付物/遗物 | 按任务流程核对 |
| `u0011` | Ward Key 世界/商店是否同源 | `08:e0025` | 两个原生标记，目录一个 ID | 两条来源实机 |
| `u0012` | SimpleQuestsShopOwner / CaravanTroupeHunter 商品 | `08:e0028` | 本轮只记录归属 | 交 01/04 |
| `u0013` | Extractor/Silk Snare 临时性 | `08:e0006`、`08:e0010`、`08:e0027` | isCounted=0，来源为 FSM/世界拾取 | 实机核对是否常驻 |
| `u0014` | 孤儿 ShopItem 与 deprecated Reserve Bind 拾取 | `08:e0004`、`08:e0028` | 无 stock/场景引用 | 实机商店列表 |
| `u0015` | Tool Pouch 来源集合超出目录 4 个 | `08:e0029`、`08:e0030`、`08:e0032`、`08:e0025` | 上限 4，但来源更多 | 逐来源实机确认 |
| `u0016` | Mosscreep 1/2 取得顺序/二选一 | `08:e0031`、`08:e0006` | 未逐状态解码 | 两种对话分支实机 |

待决策规则见 `policy-questions.md` 与 `result.json.policy_questions`（`p0001`~`p0011`），本轮不替用户选择“一人支付还是各档支付”。

## 待实机的最小场景

| 类别 | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| 商店 Craft（Forge Tacks / Architect Cogwork Saw） | 无对应工具；rosaries + 1 Tool Metal | `Room_Forge`/Forge Daughter、`Under_17`/Architect NPC | 扣 rosaries + Tool Metal、ToolItem.Unlock、重进不再可购 |
| 商店 Repair（三选一） | 1 Broken SilkShot + 1 Tool Metal | Forge / Architect / `Peak_12` | 三档分别修复；Broken SilkShot 归零；仅一个 WebShot 变体解锁 |
| 工具升级链 | 已解锁 Dazzle Bind / Mosscreep 1 / Curve Claws | `Library_13` / `Mosstown_02c` / `Bone_East_22` | Dazzle/Mosscreep 旧工具 IsHidden；Curve Claws 旧工具仍解锁 |
| 任务工具奖励 | 任务可完成 | Huntress/Pinstress/Roach Killing/Save the Fleas | `ToolItemsData.IsUnlocked` 与 QuestCompletionData |
| Boss 门控工具 | 未击败对应 Boss | `Library_13`/`Coral_29`/`Weave_03`/`Belltown_08`/`Coral_Tower_01` | 拾取点仅在对应 Boss 状态出现；marker 置位 |
| 三把 Slab Key | 未取钥匙 | `Slab_14`/`Slab_16`/`Aqueduct_04` | HasSlabKeyA/B/C；Slab_16 三个 B 变体只计一次 |
| 可重复购买 | rosaries 足够、未达上限 | Bonebottom/Grindle/City Merchant | 每次扣费+计数；无购买事件 ID |
| 旧档导入 | 旧档已解锁部分工具/钥匙 | 入房选档确认后 | 有来源标记可归属；仅 IsUnlocked 的工具合并为通用解锁 |

完整 8 条见 `result.json.runtime_cases`，全部 `status=not_run`。

## 可复现命令与原始输出

私有脚本在 `artifacts/game-scans/08-rewards-shops-crafting/20261130T161311Z-2e8d5f40/scripts/`；完整命令、UTC、退出码与输出路径见 `result.json.commands`，raw SHA-256 见 `result.json.raw_manifest`。主要命令：

```text
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type ShopItem -Method SetPurchased -Decompile
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type ShopItemStats -Method HasRequiredItems -Decompile
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type ToolItem -Method Unlock -Decompile
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type ToolItemManager -Method TryReplenishTools -Decompile
python -I scripts/resolve_shopitems.py --shop-bundle dataassets/shopitems.bundle --deps ...
python -I scripts/read_shop_lists.py dataassets/shopitems.bundle
python -I scripts/read_toolitems.py dataassets/tools/toolitems.bundle
python -I scripts/dump_shopowners.py --scenes <29 shop scenes>
python -I scripts/find_pid_refs.py scenes_scenes_scenes --path-ids <66 tool pids>
python -I scripts/dump_scene_pickups.py --scenes <30 scenes> --item-names raw/item-name-map.json
python -I scripts/build_deliverables.py
python artifacts/game-scans/_shared-tools/validate_scan_result.py --result <result> --raw <raw> --csv <csv> --report <report>
```

自检结果：`result.json` 可解析；`items` 218 条且 `stable_id` 218 个唯一值（`Coral Heart` 4882/5003 已按 pathId 区分）；`reward-sources.csv` 218 行、`reward_source_key` 218 个唯一值，与 `items` 一一对应；77 条 evidence 全部可解析并被引用；覆盖数学 `218 + 0 + 5 = 223`；manifest 与 evidence 路径均存在；`runtime_cases` 全部 `not_run`。本次**没有**完成任何实机或双端验收，也不勾选 TODO 功能完成项。
