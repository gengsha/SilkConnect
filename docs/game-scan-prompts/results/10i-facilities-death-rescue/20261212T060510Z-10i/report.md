# 10i-facilities-death-rescue · 设施、复活、观战与救援扫描报告

- run-id：`20261212T060510Z-10i`
- 扫描时间（UTC）：2026-12-12T06:05:10Z ～ 2026-12-12T06:52Z（纯静态；运行时未执行）
- 范围：静态扫描。未启动游戏，未调用 `Start-Debug`/`Test-RoomSuite`/MCP 运行时入口，未修改游戏、存档、插件、生产源码或共享脚本。
- 本轮仓库资料/脚本身份：`AGENTS.md`、`00-COMMON.md`、`10-DLC-COVERAGE-SCAN.md`、`docs/TODO.md`、`docs/DEVELOPMENT.md`、`scripts/game-target.json`、`Rescue/*.cs`、`Spectate/*.cs`、`Progress/FacilityProgress.cs`、`Progress/ProgressCatalog.cs`、`Progress/DivingBellKeyProgress.cs`、`Progress/WorldMapProgress.cs` 的 SHA-256 见 `result.json` 的 `repository_inputs`。
- result.json：`docs/game-scan-prompts/results/10i-facilities-death-rescue/20261212T060510Z-10i/result.json`
- 派生表：同目录 `facilities.csv`（251 行）、`death-rescue-paths.csv`（25 行）
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/10i-facilities-death-rescue/20261212T060510Z-10i/raw/`

## 目标与输入身份

| 项 | 旧版基线（baseline_target） | 新版目标（target） |
| --- | --- | --- |
| 安装路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000` | `33339` |
| Application.version（PlayerSettings 序列化值） | `1.0.30000` | `1.1.33339` |
| Steam build | `22479045`（`scripts/game-target.json`；测试副本无 appmanifest，未实测） | `27278562`（实测 `appmanifest_1030300.acf`） |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| 场景 bundle | 590 | 662（新增 72 = 71 个 `bay_*` + `cinematic_submarine_travel`，移除 0） |
| 与 `scripts/game-target.json` 匹配 | 是 | 否（`baseline_match=false`） |

版本证据：`10i:e0001`、`10i:e0002`、`10i:e0036`、`10i:e0061`。MVID 由 `Read-GameIL.ps1` 读取程序集时实测；`Application.version` 是从 `globalgamemanagers` 的 PlayerSettings 原始字符串推导，未启动游戏读取运行时值。

复用索引核对（只读）：旧 `scene-index-old.sqlite` SHA-256 `7B02B759…E5E68E3`、Unity `6000.0.50f1-uum-100966-branch1`/590；新 `scene-index-new.sqlite` SHA-256 `D845E8D0…3D95`、Unity `6000.0.61f1`/662。索引只用于候选发现，所有结论回到对应版本的 typetree/FSM/CIL。证据 `10i:e0003`。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 03 设施基线逐项复核（28 地图、11 Bellway、7 Tube、112 长椅组件/146 记录） | 146 | 146 | 0 | 0 | 场景/组件/资产级复核完整；未实机重放 |
| DLC 新设施（28 长椅/25 场景、6 地图、潜水器、船坞、30 恢复组、15 重生 marker） | 103 | 103 | 0 | 0 | 枚举完整；部分 FSM 字面参数未解码，列 unknown |
| 旧场景重生点变更（Aqueduct_05/Shadow_23 新增 HazardRespawnMarker） | 2 | 2 | 0 | 0 | 位置/hierarchy 已核对；运行时效果未测 |
| 死亡/救援/观战分支（含观战 2 条子项） | 25 | 25 | 0 | 0 | 静态定位完整；运行时语义未验证 |
| **合计** | **276** | **276** | **0** | **0** | `complete=false`；records_emitted=276 |

`candidates = processed + failed + deferred = 276`。观战 2 条是死亡/救援分支的子集，`by_scope` 中单列但不重复计数。`complete=false` 的原因：纯静态、未实机；FSM 参数数组按类型索引导致部分字面值（respawnType、SetDeathRespawnMarker 的 marker 名）未解码；水面丝茧与潜水器复活点覆盖只有静态推导。

候选枚举方法：

1. 以 03 的 146 条记录为基线，逐条在新版场景中按“场景 + GameObject 名 + 局部坐标”匹配 RestBench/BellBench，按场景 + 对象名匹配地图源、Bellway/Tube 收费机；再核对 `PlayerData` 字段、`Mapper Stock`、`costs.bundle`。
2. DLC 候选来自 10b 新索引的 `RestBench`/`BellBench`/`RespawnMarker`/`HazardRespawnMarker`/`HazardRespawnRestore`/`RespawnEnemyInScene`/`BayBoatbugShop`/`SaltWater`/`DeepSaltRegion`/`Saltspore`，FSM 名 `Bench Control`/`Sub Arrive`/`Arrive By Boat`/`Notify Boat`/`Sub Map`，以及全部 71 个 `Bay_*` + `cinematic_submarine_travel` 的 typetree 扫描。
3. 部署扫描：新版 178 个场景（106 个旧设施场景 + 72 个 DLC 场景），旧版 106 个设施场景；自写 `scan_facilities.py` 最多 2 worker，0 个对象解析错误（`10i:e0060`）。
4. 死亡/救援：对新旧 `Assembly-CSharp` 的关键方法做签名单与 IL 对照；读 `resources.assets` 的 `SceneTeleportMap`、`costs.bundle`、`shopitems.bundle`；交叉引用 10a/10b/10c/10d/10e/10h 的只读表。

### 跨 run 引用口径

`facilities.csv` 的本地列 `evidence_ids` / `unknown_ids` 只写本次 run 可解析的 `10i:*`。03 基线证据放入 `cross_evidence_ids`，03 未知项放入 `cross_unknown_ids`，统一使用完整 job id `03-maps-transport-benches:*`（包括 `u0002`/`u0007` 这类短 ID 已规范为 `03-maps-transport-benches:u0002`/`u0007`）。03 的原始结果与表：

- `docs/game-scan-prompts/results/03-maps-transport-benches/20261130T153814Z-c6d9e042/result.json`
- `docs/game-scan-prompts/results/03-maps-transport-benches/20261130T153814Z-c6d9e042/facilities.csv`

本轮 facilities 共 146 条基线记录带 cross evidence（146 个 token）；103 条记录带 cross unknown（110 个 token，合并 token 已拆分去重）。

## 已确认事实与证据

### 1. 03 基线：146 条记录在新版全部存在，未发现移除

- 100 个 `RestBench` + 12 个 `BellBench` 的逐场景数量在全部 590 个旧场景中完全一致；25 个新 Bay 场景新增 28 个 `RestBench`，旧场景没有减少。证据 `10i:e0016`、`10i:e0019`。
- 146 条基线全部匹配到新版对象：14 张 Shakra 地图的 `Mapper Stock` ShopItem pathId 与价格逐项相同（40/50/50/50/70/40/70/70/70/70/90/40/90/90），`Has*Map` 字段全部保留；14 张固定地图的来源对象仍在（Clover_20/Cog_bench 的 CollectableItemPickup pathId 和 `item` PPtr 与旧版完全相同）；11 个 Bellway 站的收费机仍在（10 个付费站的 GameObject 9 个 pathId 相同、FSM 组件 6 个相同，`Bellway_02` 的 `Pickup PlayerData Bool`/CostReference pathId 逐项一致，全部收费 CostReference 资产的 pathId/数值与旧版一致）；7 个 Tube 站的 `tube_toll_machine` 仍在；12 个 BellBench 的 `startUnlocked=0`、`fixedPDBool`、升降位置等语义字段一致，仅内部引用因重打包位移。证据 `10i:e0012`、`10i:e0013`、`10i:e0014`、`10i:e0015`、`10i:e0016`。
- 因此 146 条基线在新版统一标 `change_class=unchanged`，没有 `removed`。03 的旧 unknown（如 `u0001` 实际 `respawnMarkerName`、`u0009` FastTravelLocations.Bone）继续保留为 `03-maps-transport-benches:u*`，本轮未重新解决。

### 2. DLC 新设施：28 个 Bay 长椅（16 普通 + 12 船坞）

- 25 个 Bay 场景新增 28 个 `RestBench`：`Bay_01` 3 个（pre/post 两个普通长椅 + `RestBench_Boat`），`Bay_Submersible` 2 个（normal/armada 变体），其余 23 个场景各 1 个。证据 `10i:e0017`、`10i:e0064`、`10i:e0065`。
- 12 个 `RestBench_Boat` 位于共享 `bay_travel_boat` prefab 的同一 hierarchy（`.../art/states/travel/RestBench_Boat`），局部坐标一致；它们仍是普通免费长椅，`Bench Control` 的 `Set Respawn=1`、`PD Bool Name=''`，`Rest Burst -> Set Spawn Location -> Save Game` 写个人复活点。证据 `10i:e0017`、`10i:e0018`。
- 每个 Bay 长椅同 GameObject 上有 `RespawnMarker`（`customWakeUp=0`）；全部注册进 `SceneTeleportMap` 的 `RespawnPoints`。证据 `10i:e0019`、`10i:e0020`。
- 另有 15 个非长椅 `RespawnMarker`：`Bay_01` 抓鱼游戏（`customWakeUp=1`）、各 Crest Shrine/Boss、`Bay_Armada`/`Bay_Island_Basement_03`/`Bay_Treasure_Island` 的 Sub/Escape、`Bay_House` 自动苏醒、`Bay_Pirate_Intro` 被绑、`Bay_Ship_01` Entry、`Bay_Ship_08` Escape。证据 `10i:e0035`、`10i:e0083`。

### 2b. 旧场景重生点变更（新构建，非 Bay）

- `Aqueduct_05`：旧 1 个 `HazardRespawnMarker`（x=3，8173）→ 新 2 个（x=3 8292、x=-3 8294）；`TransitionPoint` 同步 1→2。证据 `10i:e0095`。
- `Shadow_23`：旧 1 个 `HazardRespawnMarker`（x=3，1341）→ 新 2 个（x=3 1402、x=-3 1406）；`TransitionPoint` 同步 1→2，对应 10b 的 courier 路线改动。证据 `10i:e0096`。
- `Shadow_Weavehome`：`HeroCorpseMarker` 8→10（旧 7374-7381，新 7387-7396）；只是旧场景丝茧锚点密度变化，未发现对应设施。证据 `10i:e0097`。

### 3. DLC 新设施：6 张新地图

| flag | 类别 | 来源 | 费用 | 证据 |
| --- | --- | --- | --- | --- |
| `HasBayTownMap` | 商店 | Bay Shopkeeper Stock `8402601031601912481` / Bay Town Map `3186193750840431035` | 80 rosaries | `10i:e0031` |
| `HasBaySeaMap` | 商店 | Bay Undersea Map `-9105816514164728286` | 120 rosaries | `10i:e0031` |
| `HasBayKelpForestMap` | 世界 | Bay_Cave_08 `Bay Kelp Cave Map Inspect` 8280，item `-6746468265745084026` | 0 | `10i:e0030`、`10i:e0032` |
| `HasBayFortMap` | 世界 | Bay_Fort_11 挂图 3068 / Inspect 2523，item `2579774610296109790` | 0 | `10i:e0073` |
| `HasBayGalleonMap` | 世界 | Bay_Ship_01 7582/7980、Ship_06 5440、Ship_08 14066，共享 item `-228922763263968232` | 0 | `10i:e0030` |
| `HasBlueIslandMap` | 世界 | Bay_Island_Lab Inspect 564，item `5701051222440251469` | 0 | `10i:e0074` |

`Kelp Forest Map` 与 `Bay Kelp Cave Map` 共用 `HasBayKelpForestMap`，只有 Bay_Cave_08 的对象在场景中被引用（`10i:u-bay-map-alias`）。6 个 flag 都不在现有 `ProgressCatalog` 的地图目录中。

### 4. DLC 交通：潜水器网络 + 船坞

- **潜水器控制台**：`Bay_Submersible` 的 `Machine` pathId 3799，FSM `Sub Map`。首次交互 `Init -> Ensure Unlocked` 写 `UnlockedBaySubmersible=true`（设施自身即解锁源）；`Shells?` 检查 `SubmersibleInstalledShells`，`Install Shells` 将其置真（没有 Take/消耗动作）；`Check First Travel` 写 `BaySubmersibleDidFirstTravel`；`Set Respawn` 调 `SetDeathRespawnMarker` 并写 `BaySubmersibleLocation`；`Load Next Scene` 先载入 `Cinematic_Submarine_travel` 再载入目标场景。证据 `10i:e0025`、`10i:e0026`、`10i:e0063`。
- **目的地**：`GlobalEnums.BaySubTravelLocations` 共 13 个真实地点，`FastTravelScenes._baySubScenes` 的精确映射为：Bay→Bay_01、Twins→Bay_Island_Twins、Tavern→Bay_Island_Tavern、Clam→Bay_Island_Clam、Long→Bay_Island_Test、PirateCove→Bay_Fort_01、BlueIsland→Bay_Island、BlueIslandBasement→Bay_Island_Basement_03、Mansion→Bay_Mansion、KelpCaves→Bay_Cave_01、Armada→Bay_Armada、Pillars→Bay_Island_Pillars、TreasureIsland→Bay_Treasure_Island；场景中有 15 个 `Sub Arrive` 门（Treasure_Island 2 个）。证据 `10i:e0027`、`10i:e0028`、`10i:e0098`。
- **船坞/船票**：`Bay_01` 的 `Bay Boatbug Shop` pathId 18791 是 `BayBoatbugShop`，按 `travelLocations` 卖 8 条航线：Twins 25、Clam 30、Tavern 15、Reef 30、Raft 20、Laboratory 70、Fort 60、Mansion 45 rosaries。`SimpleShopMenu.ConfirmYes` 先 `CurrencyManager.TakeCurrency(Money,cost,true)`，再 `OnPurchasedItem` 写瞬态 `BayBoatbugTargetScene/Direction`；没有永久回执。Reef/Raft/Laboratory/Fort/Mansion 需要对应 `DiscoveredLocation_*`，Twins/Clam/Tavern 无前置。证据 `10i:e0021`、`10i:e0022`、`10i:e0023`、`10i:e0024`。
- **船到达**：12 个 `Arrive By Boat` 门（door_arriveByBoat）+ 12 个 `Notify Boat`（blue_bolt）+ 12 个 `RestBench_Boat`；到达门自身带 HazardRespawnMarker。证据 `10i:e0029`、`10i:e0086`。

### 5. DLC 战斗/危险恢复设施

- **HazardRespawnRestore 30 个**：Bay_Armada 24 个空艇部件、Bay_Fort_07 3 个、Bay_Treasure_Island 3 个藤壶弹跳舱。危险复活时 `HeroController.HazardRespawn` 调 `OnPrePosition`，按 x/y 阈值重建被摧毁的空艇/障碍，再重定位角色。证据 `10i:e0033`、`10i:e0066`、`10i:e0084`。
- **RespawnEnemyInScene 186 个/20 场景**：订阅本 GameObject 的 `BENCHREST` 事件；死亡后留下尸体，长椅休息时 `Respawn()` 重新激活敌人、恢复 `DamageHero.damageDealt`、`ResetDynamicHierarchy`、满血。它是 DLC 战斗“休息后重置”的原生路径，不是团灭重试本身。证据 `10i:e0034`、`10i:e0067`、`10i:e0085`。
- **盐水**：`SaltWater` 244 个/145 场景（含旧版水域 retrofit），`DeepSaltRegion` 47 个/18 个 Bay 场景，`Saltspore` 206 个/8 场景。`SaltWater.IsActive` 用 `mapZoneMask` 位测试；抽样 mask `30786325594112` = bit 14/42/43/44 = `PHARLOOM_BAY`/`KELP_FOREST`/`BAY_FORT`/`UNDERSEA`，因此旧场景中的 SaltWater 组件只有在这些地图区域才生效。证据 `10i:e0044`、`10i:e0045`、`10i:e0059`。
- `NoWaterInteractionRegion` 16 个/15 场景，只抑制水域交互，不抑制盐水伤害。证据 `10i:e0092`。

### 6. 死亡类型：Normal/Frost/Salt 与两条原生路径

- 新版 `HeroController.TakeDamage` 增加第 6 个参数 `bool playWoundAudio`（只影响受伤音效），死亡分派仍是：扣血后 `health==0 -> Die(nonLethal=(flags&2)!=0, DeathTypes.Normal)`；`health>0` 且 HazardType 2..12（除 8）走 `DieFromHazard`。证据 `10i:e0036`、`10i:e0037`、`10i:e0068`。
- `HeroController/DeathTypes = Normal, Frost, Salt`；`Die` 第二参数由 `bool frostDeath` 变为枚举，`DoSpecialDamage` 末参数同样改为枚举。证据 `10i:e0038`、`10i:e0088`。
- **Salt 是正式死亡**：`HeroController.Update` 每帧 `TickSaltEffect`；盐水/深盐累计 `saltAmount`，达到 `1-Epsilon` 时 `TakeSaltDamage` → `DoSpecialDamage(playerData.health + healthBlue, deathType=Salt=2)` → `Die(false, Salt)`。它不经过 `DieFromHazard`，因此会写丝茧、扣念珠、回长椅，并使用 `heroDeathSaltPrefab`。证据 `10i:e0042`、`10i:e0043`、`10i:e0041`、`10i:e0081`。
- `Die` 新增 `pendingCocoonMoneyPool`：`HeroCorpseMoneyPool = geo + pendingCocoonMoneyPool`（DeadPurse 按比例保留），再清 `silk`/`silkParts`，写 `HeroCorpseScene/MarkerGuid/Type` 与 `IsSilkSpoolBroken=true`。证据 `10i:e0039`、`10i:e0087`。
- `DieFromHazard` 只调 `GameManager.PlayerDeadFromHazard`；后者冻结相机、等待、调 `GameManager.HazardRespawn -> EnterHero`，**不 SaveGame、不写 HeroCorpse**。证据 `10i:e0046`、`10i:e0080`。
- 正式死亡 `PlayerDead`：`FreezeInPlace(true)` → 钢魂判定 → `SaveGame` → `GetRespawnInfo` → `SpawnPreloader` → `ReadyForRespawn(false)` → `LoadScene`；本层新旧一致。证据 `10i:e0047`。
- 危险复活新增 `HazardRespawnRestore.OnPrePosition`、`PlayerData.lastMarker`、`HazardRespawnPreRestore`/`HazardRespawnPre` 事件；旧版没有这些。证据 `10i:e0048`、`10i:e0049`、`10i:e0084`。

### 7. 复活点选择与存档写入

- `GameManager.GetRespawnInfo`：`tempRespawnScene/Marker` 优先于 `respawnScene/respawnMarkerName`；marker 必须出现在 `SceneTeleportMap.RespawnPoints`，否则回退 `Tut_01`/`Death Respawn Marker Init` 并 `ResetTempRespawn()`。证据 `10i:e0050`。
- `SceneTeleportMap` 是 `Resources.Load<SceneTeleportMap>("SceneTeleportMap")` 的资源（`resources.assets` pathId 487），列出 662 个场景的门与复活点。71 个 Bay 场景全部在内，`Bay_01` 列出 `RestBench`、`RestBench_Boat`、`Death Respawn Marker Catching Game`；其他 Bay 场景列出对应 `RestBench`/`RestBench (1)`/`RestBench_Boat` 和特殊 `Death Respawn Marker*`。证据 `10i:e0020`、`10i:e0051`。
- 长椅 `Bench Control` 在 `Rest Burst`/`Set Spawn Location` 写 `respawnScene`/`respawnMarkerName`/`respawnType`，`Resting` 写 `atBench=true`，`Get Off` 写 `atBench=false`；具体 `respawnType` 整数字面值未解码（`10i:u-respawn-type`）。证据 `10i:e0018`。
- 潜水器 `Set Respawn` 额外调 `SetDeathRespawnMarker` 并写 `BaySubmersibleLocation`，marker 名未解码（`10i:u-sub-respawn-marker`）。证据 `10i:e0026`、`10i:e0078`。
- 丝茧回收：`CollectableItem.ConsumeItemResponse` 在 `PlayerData.HeroCorpseScene` 非空时调 `HeroController.CocoonBroken(true,true)`、发 `BreakHeroCorpse`、`AddSilk`；`CocoonBroken` 清 `IsSilkSpoolBroken`。证据 `10i:e0052`。

### 8. 战斗锁门/Boss 场地的死亡与重试

- 10d 的 11 个 Bay `BattleScene`：有 `PDBool`/`PersistentBoolItem` 完成标记的（Bay_Cave_11 `defeatedKelpPirateCrew`、Bay_Fort_04 `Bay_Fort_04_completedBattle`、Bay_Fort_08 `bayFort08_battleCompleted`、Bay_Island_Test `bayCrashedAirshipBattleCompleted`、Bay_Raft/Bay_Ship_06/Bay_Ship_08 PersistentBoolItem）在 EndBattle 后写标记，重进时 `Start` 读标记并 `BattleCompleted`（门/触发器禁用、波次不重放）；其余（Bay_01_boss、Bay_Armada A/B、Bay_Fort_12）没有持久完成标记，重进即重新起波。证据 `10i:e0009`、`10i:e0068`、`10i:e0076`、`10i:e0077`。
- Bay 战斗门是 `BG Control` 子对象；部分触发器 Collider2D 序列化为 disabled，由外部 FSM 开启（10d unknown 仍保留）。死亡会卸载场景；未写完成标记的战斗在下次进入时重新锁门/起波。
- Bay Boss 场地（`Bay_01_boss`、`Bay_Cave_10`、`Bay_Island_Basement_boss`、`Bay_Island_Pillars`、`Bay_Fort_08`、`Bay_Cave_11`、`Bay_Armada`、`Bay_Treasure_Island`）是 additive arena；`Bay_01_boss` 没有 TransitionPoint，出口是 `Bay_01` 的 additive loader 卸载。死亡回长椅后，只要 `defeatedBayTownAssault` 等完成 flag 未写，Boss 开场/阶段会重新触发。证据 `10i:e0008`、`10i:e0069`、`10i:e0075`。
- 团灭重试没有单独的原生“团灭”入口：每个玩家走各自的 `Die`/`PlayerDead` 或救援拦截；战斗重置由场景卸载/重进的 `BattleScene` 与 `setPDBoolOnEnd` 决定。证据 `10i:e0009`、`10i:e0055`。

### 9. 观战与救援：现有挂钩在新版失效的位置

- `RescueClient.InstallPatches` 用 5 参数签名找 `HeroController.TakeDamage`，用 `(bool,bool)` 找 `Die`；新版 `TakeDamage` 是 6 参数、`Die` 第二参数是 `DeathTypes`，两个 `AccessTools.Method` 都返回 null，控制台会打印 `[rescue] warning: ... was not found`，`BeforeTakeDamage`/`BeforeDie`/`AfterTakeDamage` 不会安装。`RescueClient` 还在 line 1775 直接调 5 参数 `hero.TakeDamage(...)`，对新版方法会绑定失败。证据 `10i:e0053`、`10i:e0036`。
- `SpectateRuntime.Install` 同样用 5 参数 `TakeDamage` 和 `(bool,bool)` `Die`；新版下这两个压制不会安装，但 `RegainControl`/`CanInput`/`CameraController.LateUpdate` 仍能绑定。证据 `10i:e0054`。
- `PersonalDeathContext` 缓存 `Die(bool,bool)` 并 `DieMethod.Invoke(hero, new object[]{nonLethal, frostDeath})`；新版 `DieMethod` 为 null，调用会 NRE。证据 `10i:e0056`。
- 救援规则 `ShouldInterceptDie` 只排除 `nonLethal` 与 `permadeathMode != Off`；Salt 死亡是 `nonLethal=false`、非钢魂，若只把 `Die` 签名改成 `DeathTypes` 而不加规则，Salt 会被当普通死亡拦截（`10i:u-rescue-salt`、`10i:p004`）。证据 `10i:e0043`、`10i:e0055`。
- 观战退出 `/unwatch`：恢复保存的 respawn anchor、清 `nonLethal*`/temp 字段、`GetRespawnInfo` 校验后 `ReadyForRespawn(false)`，等待场景 handle/`isHeroInPosition`，再 `FinalizeLocalHeroAfterReturn` 恢复 body/camera/renderer/box。证据 `10i:e0054`、`10i:e0050`。
- 钢魂：`Die` 在 `permadeathMode==On` 且 `nonLethal=false` 时写 `permadeathMode=Dead`，`PlayerDead` 跳过 `GetRespawnInfo/SpawnPreloader/ReadyForRespawn` 并 `LoadScene("PermaDeath")`；救援必须继续让行。证据 `10i:e0072`、`10i:e0055`。

## 与现有实现的差异

| 项目 | 现有实现 | 原生观察 | 差异/结论 |
| --- | --- | --- | --- |
| 地图目录 | `ProgressCatalog.ShopMaps` 14 张 + 固定 14 张（03 报告） | 新版 34 个 `Has*Map`：旧 28 + 6 个 Bay 地图 | 目录缺 6 张 DLC 地图；`ShopMapProgress` 只解析 `Mapper Stock`，不覆盖 Bay Shopkeeper 与 Bay 世界拾取 |
| Bellway/Tube | 10 付费站 + 7 Tube（03 报告），目录未登记 Tube | 11 站 + 7 Tube 全部保留，费用资产 pathId/数值一致 | 无版本差异；目录缺口沿用 03 |
| 付费长椅 | 12 个 BellBench + `FixedDustBellBench` | 12 个 BellBench 语义字段一致 | 无版本差异 |
| 免费/Bay 长椅 | 88 个免费 RestBench 未登记（03 设计） | 新增 28 个 Bay RestBench，全部免费、个人复活点 | 不需共享解锁；若要做“长椅发现”需新增目录（`10i:p005`） |
| 潜水器 | 无 | `UnlockedBaySubmersible` + `BaySubmersibleLocation` + 13 目的地 + `SetDeathRespawnMarker` | 目录缺整类；共享/个人边界需拍板（`10i:p002`） |
| 船坞 | 无 | `BayBoatbugShop` 8 条按次收费航线，无永久回执 | 目录缺整类；按次个人消费（`10i:p003`） |
| 盐水死亡 | `RescueHazardRules` 把地形危险归为可救援 | Salt 走 `Die(false, Salt)`，是正式死亡/丝茧，不是 `DieFromHazard` | 现有规则未区分 Salt；需要显式策略（`10i:p004`） |
| 死亡挂钩 | `TakeDamage` 5 参、`Die(bool,bool)` | `TakeDamage` 6 参、`Die(bool,DeathTypes)` | 新版 Rescue/Spectate 的伤害/死亡压制不安装；`PersonalDeathContext` NRE |
| 复活点 | 现有实现写 `respawnScene/Marker/Type`，`Spectate` 调 `GetRespawnInfo` | `SceneTeleportMap` 校验 marker；无效回退 `Tut_01` | 现有字段写入本身可用；新增 Bay marker 已注册，但自定义 marker 仍需校验 |
| 战斗重置 | `RescueClient.AfterBattleAwake` 等 | `BattleScene` 完成标记 + 场景重进；`RespawnEnemyInScene` 长椅重置 | 现有实现只挂 `BattleScene.Awake`；DLC 敌人重置是独立 BENCHREST 事件 |
| 观战 | 现有 `SpectateRuntime` 压制本地伤害/死亡 | 新版签名变化导致 `TakeDamage`/`Die` 压制失效，`CanInput`/相机仍生效 | 观战可进入但本地死亡不再被完全压制（静态判断） |
| 03 未知 | `u0001`、`u0009` 等 | 本轮未重新解决 | 继续保留 |

## 静态推导与假设

- **derived（`10i:e0016`）**：146 条基线“未变”依据是逐场景组件计数、100 个长椅按坐标匹配、BellBench 语义字段、收费 FSM/CostReference pathId、固定地图 item PPtr 和 28 个 `Has*Map` 字段；这不等于运行时激活/剧情条件完全一致。
- **derived（`10i:e0018`、`10i:e0019`）**：Bay 长椅的 `respawnMarkerName` 取 GameObject 名（`RestBench`/`RestBench_Boat`/`RestBench (1)`），因为 `Bench Control` 的 `GetName` 目标就是同 GO 的 `RespawnMarker`；实际字符串仍需运行时读取（`10i:u-respawn-type` 相关）。
- **derived（`10i:e0043`、`10i:e0044`）**：Salt 死亡的“一击必杀”是把当前 `health+healthBlue` 作为伤害传入 `DoSpecialDamage`，而不是固定伤害；无蓝血时也是当前全部血量。
- **derived（`10i:e0044`）**：旧场景中的 `SaltWater` 只有在 `PHARLOOM_BAY`/`KELP_FOREST`/`BAY_FORT`/`UNDERSEA` 地图区域才激活；这是由 mask 位推导，未逐场景验证 `GetCurrentMapZoneEnum`。
- **inferred（`10i:e0026`）**：潜水器 `SetDeathRespawnMarker` 的 marker 名/类型未解码；只确认调用了该方法并写了 `BaySubmersibleLocation`。
- **inferred（`10i:e0039`、`10i:e0043`）**：Salt 死亡在深盐水中生成丝茧的位置是否可拾取未验证；`Die` 只按当前位置/最近 `HeroCorpseMarker` 写，未发现水域特判。
- **inferred（`10i:e0009`）**：战斗“重试”是场景卸载/重进的自然结果；没有观察到独立的“party wipe”原生入口，团灭语义由救援/观战层决定。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| `10i:u-respawn-type` | Bench Control 写入的 `respawnType` 具体整数 | `10i:e0018` | FSM 参数按类型索引，未解码字面量；`GetRespawnInfo` 不使用 type | 解码 Rest Burst 的 int 参数，或坐下后读 `PlayerData.respawnType` |
| `10i:u-salt-corpse-water` | 盐水死亡丝茧是否落在水中、能否拾取 | `10i:e0039`、`10i:e0043` | `Die` 无水域特判；`HeroCorpseMarker.GetClosest` 无距离上限 | 隔离档在 Deep Salt 死亡，重进读丝茧位置并尝试拾取 |
| `10i:u-bay-map-alias` | `Kelp Forest Map` 与 `Bay Kelp Cave Map` 哪个可达 | `10i:e0030`、`10i:e0032` | 两资产共用 `HasBayKelpForestMap`，只有一个场景对象 | 实机拾取 Bay_Cave_08 地图并对比物品名；或全资产引用扫描 |
| `10i:u-sub-respawn-marker` | Sub Map 的 `SetDeathRespawnMarker` 写哪个 marker、是否覆盖长椅 | `10i:e0026`、`10i:e0078` | marker 是运行时对象引用，静态未解码 | 坐潜水器后死亡，读 `tempRespawnScene/Marker` 与复活位置 |
| `10i:u-boat-trip-repeat` | 船票是否可重复购买、商店是否每次关闭 | `10i:e0021`、`10i:e0023`、`10i:e0024` | 无持久回执；`ClosePaneOnPurchase` 运行时值未读 | 同一航线买两次，记录扣费与商店状态 |
| `10i:u-marker-writer` | 15 个特殊 Bay RespawnMarker 由哪个 FSM 写入 PlayerData | `10i:e0035`、`10i:e0020` | 只确认 marker 注册，未逐 FSM 找 `SetDeathRespawnMarker` 调用点 | dump 每个 marker 所属 FSM，找 SetDeathRespawnMarker/SetBenchRespawn |
| `10i:u-saltspore-hazard-type` | Saltspore 爆炸用哪个 HazardType | `10i:e0010`、`10i:e0082` | explosion prefab 的 DamageHero 字段未序列化读出 | 读爆炸 prefab 的 DamageHero，或实机日志记录 hazardType |
| `10i:u-spectate-new-hooks` | 修正签名后观战能否完全压制本地死亡 | `10i:e0054`、`10i:e0036` | 当前代码在新版不绑定 `TakeDamage`/`Die` | 改成 6 参/枚举后隔离档验证 |
| `10i:u-spectate-anchor` | 跨 DLC 场景 unwatch 是否精确回到保存点 | `10i:e0050`、`10i:e0020`、`10i:e0054` | anchor marker 若不在 `SceneTeleportMap` 会回退 `Tut_01` | 从 Bay 观战，目标离开后 unwatch 并读结果 |
| `10i:u-rescue-signature` | 救援在新版能否安装 Die/TakeDamage 挂钩 | `10i:e0053`、`10i:e0056` | 5 参/2 bool 查找返回 null；`PersonalDeathContext` 会 NRE | 改为 6 参 + `DeathTypes` 后编译/隔离运行 |
| `10i:u-rescue-salt` | Salt 死亡是否允许救援拦截 | `10i:e0043`、`10i:e0055` | 规则未排除 Salt；需要设计决定 | 先定 `10i:p004`，再加显式分支 |
| `10i:u-rescue-landing` | 救援落点与 `RescueCocoonService` 丝茧视觉在 DLC 场景是否可达/可复现 | `10i:e0053`、`10i:e0056` | `RescuePlacement` 只做静态落点搜索，视觉复制 `heroCorpsePrefab`；未验证盐水/船坞/深盐几何下的落点碰撞与原生回收差异 | 双端在 Bay_01 或深盐区触发救援，记录落点、镜头、视觉对象与丝茧回收 |
| `10i:u-party-wipe-policy` | DLC 战斗团灭后的权威重试点 | `10i:e0053`、`10i:e0057`、`10i:e0009` | 救援/观战与原生 bench/BattleScene 各自独立 | 双端在 Bay_Cave_11/Bay_01_boss 团灭，观察两端复活与波次 |

待决策规则见 `result.json` 的 `policy_questions`（`10i:p001`～`10i:p007`）：DLC 地图是否纳入共享目录、潜水器共享/个人边界、船票是否按次个人消费、Salt 是否可救援、Bay 长椅是否只做个人复活点、DLC 战斗完成标记的迟入恢复、HazardRespawnRestore 是否只做场景本地状态。

## 待实机的最小场景

完整 5 条见 `result.json` 的 `runtime_cases`，全部 `status=not_run`。最小集：

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| `rt:bay-bench-respawn` | 隔离档进入 Bay_01；无入侵 | `RestBench` 19668 / `RestBench_Boat` 19670 | 坐下/起身/死亡后 `respawnScene=Bay_01`、marker 名、无扣费 |
| `rt:bay-salt-death` | 有 Bay 通行与念珠；Deep Salt 区域 | `SaltWater`/`DeepSaltRegion` 体积 | Salt 正式死亡、`heroDeathSaltPrefab`、丝茧位置、回长椅、geo 入茧 |
| `rt:bay-sub-travel` | `UnlockedBaySubmersible=true`；升级 Seafarer 纹章 | `Bay_Submersible/Machine` 3799 | 目的地菜单、过场、到达门、死亡后 respawn 字段 |
| `rt:bay-boat-trip` | Bay_01 船坞可见；≥70 念珠 | `Bay Boatbug Shop` 18791 | 扣费一次、到达 `door_arriveByBoat`、重复购买价格 |
| `rt:bay-battle-wipe` | 双端在 Bay_Cave_11 且未写 `defeatedKelpPirateCrew` | `Battle Gate Kelp`/BattleScene | 双端死亡后的复活点、门状态、波次是否重放 |

## 可复现命令与原始输出

私有脚本与完整命令见 `result.json.commands`；raw 文件 SHA-256/bytes 见 `result.json.raw_manifest`。主要命令：

```text
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type HeroController -SignaturesOnly -GamePath "<新版>" -Json
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type HeroController -Method TakeDamage -GamePath "<新版>" -Json
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type "HeroController/<Die>d__1201" -Method MoveNext -GamePath "<新版>" -Json
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type "HeroController/<DieFromHazard>d__1206" -Method MoveNext -GamePath "<新版>" -Json
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type "GameManager/<PlayerDead>d__245" -Method MoveNext -GamePath "<新版>" -Json
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Read-GameIL.ps1 -Type HeroController -Method TickSaltEffect -GamePath "<新版>" -Json
python -I raw/scan_facilities.py --db <10b 新索引> --game "<新版>" --out raw/scenes-new --scenes raw/scenes-newfacility.txt --workers 2
python -I raw/scan_facilities.py --db <10b 旧索引> --game "<旧版>" --out raw/scenes-old --scenes raw/scenes-oldfacility.txt --workers 2
python -I raw/scan_flags_bay.py --game "<新版>" --out raw/flags-bay --scenes raw/scenes-bay.txt
python -I raw/build_tables.py
python -I raw/build_result.py
```

自检：`result.json` 可解析；276 条 item、98 条 evidence、13 个 unknown、7 个 policy_question、5 个 runtime_case；CSV 251 + 25 行；覆盖 `276 = 276 + 0 + 0`，`records_emitted=276`；所有本地 `10i:*` evidence/unknown 引用可解析；146 个 cross evidence 与 110 个 cross unknown token 均能在 03 result 中解析；raw/input 路径存在（自检 `missing=0`）。

本轮只解决设施/死亡/救援的静态目录与原生接口定位，**没有**完成任何双端或单机实机验收；不勾选任何功能完成项。`docs/TODO.md` 中“地图和设施逐个登记”的 DLC 扩展、Salt 死亡策略、潜水器/船坞同步边界仍待主开发拍板与后续实机。
