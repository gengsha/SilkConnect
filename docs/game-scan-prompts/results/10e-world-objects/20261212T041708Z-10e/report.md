# 10e-world-objects · 普通敌人、陷阱与动态战斗物件（新版 DLC 覆盖）扫描报告

- run-id：`20261212T041708Z-10e`
- 扫描时间（UTC）：2026-12-12T04:17:08Z 起
- 范围：静态扫描；运行时未执行（所有 runtime_cases 为 `not_run`）
- 本轮仓库资料/脚本身份：`scripts/game-target.json`、`docs/TODO.md`、`docs/DEVELOPMENT.md` 与 10a/10b、09、05 结果只读引用；哈希见 result.json 的 `repository_inputs`
- result.json：`docs/game-scan-prompts/results/10e-world-objects/20261212T041708Z-10e/result.json`
- 派生表：同目录 `object-types.csv`（55 类）、`object-instances.csv`（658 组实例）
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/10e-world-objects/20261212T041708Z-10e/`

## 目标与输入身份

本轮重新实测两版身份，与任务给定基线逐项一致：

| 项 | 旧版（baseline） | 新版（target） |
| --- | --- | --- |
| 安装路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | 30000（branch release-1） | 33339（branch release-1） |
| Application.version | `1.0.30000`（PlayerSettings 序列化） | `1.1.33339`（PlayerSettings 序列化） |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| 场景 bundle | 590 | 662 |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| Steam build | 22479045（`scripts/game-target.json` 历史目标） | 27278562（`appmanifest_1030300.acf` 实测） |

证据：`10e:e0001`–`e0004`。`target.baseline_match=false`（新版与 `scripts/game-target.json` 的旧版基线不同），`baseline_target.baseline_match=true`。

复用的场景索引（只读，已核对哈希与 meta）：

- `artifacts/game-scans/10b-room-transitions/20261211T155439Z-b10b2f/scene-index-old.sqlite`，SHA-256 `7b02b759588b302b24cfefe172202aae6917fae9bd7c562cd9e1c0796e5e68e3`，meta Unity `6000.0.50f1-uum-100966-branch1` / 590（空值见任务文件），scripts 524,873 行，fsms 覆盖 585 场景。
- `scene-index-new.sqlite`，SHA-256 `d845e8d0ebecb37b62f8be89ac461f3ee5c717cfb1918a8b280f29ec27303d95`，meta Unity `6000.0.61f1` / 662，scripts 627,729 行，fsms 覆盖 656 场景。
- 索引仅用于候选发现；关键结论均回到 typetree/FSM/CIL（`10e:e0005`/`e0006`）。

索引的两个已知限制（影响计数解释，见“覆盖率”）：

1. 索引的 `scripts.script` 是 MonoScript 资源名，不一定等于托管类名（例：`LiftEventListener` 实际类型为 `LiftEventListenerPlayMakerFSM`，`10e:e0041`）。
2. 索引扫描的是场景 bundle 内全部对象，包含随包打包的 prefab 依赖对象，因此某些计数（如 `FloatingPlatform` 32 个在 Bay_Armada 的 `terrain collider` 上）是 bundle 级而非确定场景放置。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 组件脚本类型（两版索引正则池，候选单位=脚本名） | 117 | 61 | 0 | 56 | 否：61 个已处理脚本映射为 55 个对象类型；56 个暂缓逐条见 `deferred-types.csv`；61+56=117 |
| 对象类型（逻辑分组） | 55 | 55 | 0 | 0 | 是：`object-types.csv`；每个类型消费 1..n 个已处理脚本，映射见 `processed-type-scripts.csv` |
| DLC + 受影响旧房实例组（类型 × 场景） | 658 | 658 | 0 | 0 | 是：588 组 `version=new`（DLC 场景 + 受影响旧房 90 组）+ 70 组 `version=old`；每组给出代表 pathId 与最多 20 个完整 pathId |
| DLC 场景（71 个 `Bay_*` + `Cinematic_Submarine_travel`） | 72 | 72 | 0 | 0 | 是：全部通过 scripts/fsms 普查；cinematic 场景仅 6 scripts/2 fsms，无 E 范围对象 |
| 受影响旧房间（含 `Aqueduct_05`、`Shadow_23`、Dust/Cog/Coral/Dock 系列共 21 个） | 21 | 21 | 0 | 0 | 是：20 个场景有 `version=old` 行；`Dust_12` 只有新版新增行（`10e:i0220`，GrabTrigger=1，`version=new`、`dlc_member=false`），旧索引 GrabTrigger=0 |

账目说明（与 `result.json.coverage` 一致）：

- 候选单位是“组件脚本名”，117 = 61 个已处理脚本 + 56 个暂缓脚本。61 个已处理脚本落在 55 个对象类型上；`processed-type-scripts.csv` 共 65 行 = 61 个池内候选 + 4 个池外已处理脚本（`LifebloodVinePustule`、`LiftEventListenerPlayMakerFSM`、`RecycleResetHandler`、`WallClinger`）。
- `records_emitted` 为 713 = 55 条对象类型（`object-types.csv`）+ 658 条实例组（`object-instances.csv`）。同一账目在 result.json 的 `coverage.records_breakdown` 中给出（`object_type_rows=55`、`instance_group_rows=658`、`meta_items_not_candidates=7`、`processed_type_script_rows=65`）。
- 受影响旧房间的两个口径：21 个场景按“新版/DLC 行”统计（含 `Dust_12` 的新增 GrabTrigger 行）；`version=old` 基线行覆盖其中 20 个场景、共 70 组。`Dust_12` 没有旧版行是实测事实（旧索引 GrabTrigger=0），未补重复行。
- 新增两个派生表：`docs/game-scan-prompts/results/10e-world-objects/20261212T041708Z-10e/deferred-types.csv`（56 行）与同目录 `processed-type-scripts.csv`（65 行）。`result.json.items` 共 62 条 = 55 个类型项 + 7 条汇总项（含 M-accounting）；7 条汇总项不是候选，不计入 candidates/processed/deferred，也不计入 records。
- 10c/10d 结果与本任务并行运行，本轮未等待也未消费其派生表；Boss/波次排除依据 09 与 05 的既有结果。

相对上一轮旧版普查的差异（只作对照，不替代本轮实测）：

- 脚本名 964（旧）→ 1022（新）；新版独有 60，旧版独有 2（`CorpseRegular`、`MenuScroller`）。
- FSM 名 652 → 743；新版独有 92（`harpoon_evade`、`Seafarer Control`、`Water Control`、`Spawn Bombs`、`Spurt Bullets`、`Ambient Heatseekers`、`Death Check` 等），旧版独有 1（`Custom Stun Control`）。
- 场景集合新增 72、移除 0（`10e:e0007`–`e0009`）。

暂缓的 56 个脚本名逐条记录在 `deferred-types.csv`（列：`stable_id`、`script_name`、`reason_code`、`reason`、`evidence_ids`、`unknown_ids`），按 `reason_code` 分组恰好 56 条：

| reason_code | 数量 | 脚本 |
| --- | --- | --- |
| `spline_math` | 11 | `HermiteSpline`、`HermiteSplineFullPath`、`HermiteSplinePath`、`LinearSpline`、`CubicBezierSpline`、`QuadraticBezierSpline`、`PinTransformToSpline`、`SplineWalker`、`SplineRunner`、`SplineBladeTrap`、`SplineDepress` |
| `platform_variant` | 16 | `DustyPlatform`、`HeroPlatformCollisionSplit`、`HeroPlatformStick`、`HitSlidePlatform`、`HitSlidePlatformNode`、`LiftChain`、`LiftControl`、`MovePlatform`、`PositionToHeroClamped`、`SuspendedPlatform`、`SuspendedPlatformCut`、`VinePlatform`、`WeaverLift`、`WalkArea`、`Walker`、`WalkerV2`（`LiftPlatform/FloatingPlatform/ActivatorPlatform/ManualLift` 已归入 E-T48，不在此列） |
| `currency_ui` | 9 | `CurrencyCounter`、`CurrencyCounterAppearRegion`、`CurrencyCounterIcon`、`CurrencyCounterStack`、`CurrencyManager`、`CurrencyObjectLimitRegion`、`ItemCurrencyCounter`、`InventoryItemSpool`、`InventoryItemSpoolPieces` |
| `minigame_apparatus` | 6 | `CatchingGameCatcher`、`CatchingGameNet`、`ReelbugBoardOwner`、`ReelbugDestroyer`、`ReelbugHangingBoard`、`ReelbugSource` |
| `breakable_or_damage_helper` | 4 | `BreakablePoleSimple`、`ExtraDamageable`、`TagDamager`、`DeactivateOnHeroRespawnPoint`（`BreakableGenerateCorpse`/`BreakableHolder`/`BreakableTriggerBreak`/`DropFloorBreaker` 已归入 E-T55，不在此列） |
| `other_out_of_scope` | 10 | `AudioPlayParticleSpawn`、`BattleWave`（任务 D）、`GrabPassBatcher`、`MazeCorpseSpawner`、`MenuButtonListPlatformCondition`、`PlatformSpecificLocalisation`、`RespawnMarker`（任务 I）、`SceneManagerCopyOutside`、`SilkSpool`、`WaveEffectControl` |

合计 11+16+9+6+4+10 = 56。上一版报告的平台组写成 18、货币组写成 10、破坏组写成 8，是把已归入 E-T48/E-T55 的脚本重复计入；本表与 CSV 已去重，`build_tables.py` 内断言 `56 条唯一脚本 == 正则池 − 已处理脚本`。

## 已确认事实与证据

### 1. 类型普查与范围

- 两版组件脚本/FSM 普查完成（`10e:e0007`/`e0008`），并按 `HealthManager`+同名 FSM 归并出 DLC 敌人清单（`10e:e0012`）：72 个 DLC 场景中共 177 个“名字 + FSM 集”敌人身份，主要族为 Bay Pirate Cannon/Hookshot/Bomber/Crab/Hulk、Bay Gull Small/Large（含 Call/Blue 变体）、Bay Prawn（含 Kelp）、Bay Jelly Tiny/Giant（含 EggHatch）、Bay Squid（含 BlueBlood）、Bay Fisher、Clam Goomba、Woodtock、Blade Spider、Swamp Goomba、Blue Angel（含 Bubble）。
- Boss 终局/阶段对象（`Bay Pirate Boss`、`Head`、各 `*_boss` 场景对象）与 `BattleSceneEnemy`/`BattleWave` 波次控制不在本表重复；只读引用 09 `bosses.csv` 与 05 `encounters.csv`（`10e:e0005`、`M-crossrefs`）。
- `Cinematic_Submarine_travel` 只有 6 个脚本/2 个 FSM（`StagTravel`、`FadeSequence`、`CustomSceneManager`、`CinematicSequence`），无 E 范围对象。

### 2. 静态放置敌人（代表：Bay Pirate Cannon，Bay_Fort_02）

- `Bay Pirate Cannon` 组件：`HealthManager` hp=60、enemyType=0、smallGeoDrops=6、shellShardDrops=5；`DamageHero` damageDealt=1、hazardType=1；`PersonalObjectPool` startupPool 2+1（`10e:e0013`，pathId 9882/11029/11165）。
- `Control` FSM 117 状态，start=`Set Hook Parameters`；`Rest Ground/Rest Wall/Rest Work` 经 `CheckAlertRangeByName(Wake Range)` 或 `TOOK DAMAGE` 唤醒；`Death`→`Spawn Corpse`；`Summon Init/Ready/Pos` 支持再次召唤；唤醒状态带 `HazardRespawnRestoreEnableParentRestore`（`10e:e0014`）。
- `Shoot` 状态 action[10]、[12] 均为 `SpawnObjectFromGlobalPool`，解码出的 prefab 与 `PersonalObjectPool.startupPool` 完全一致：`CAB-643033e586322174ded155be77c03304` 的 pathId `-81085134893601184`（池 2）与 `-7836839297900786871`（池 1），spawnPoint 为 FSM 变量 `Shoot Point`（`10e:e0015`/`e0016`）。外部 CAB 的 prefab 名称未能静态解析（u0002）。

### 3. 生成后回收（pooled）

- `Bay Jelly` 的 `Control` FSM 含 `Splash`=`SpawnObjectFromGlobalPool`（prefab fileId 37 / pathId `5316812620653411019`，以 Self 为 spawnPoint）、`Recycle`=`ActivateGameObject + RecycleSelf + AddHP`、`Hatch/Emerge` 蛋→水母、`Attack Spawn A/B/C`；`DamageHero` damageDealt=1、damagePropertyFlags=256（`10e:e0019`，Bay_Cave_02 pathId 8392/8149/9458）。即“被池化的敌人”，死亡/离场通过 `RecycleSelf` 回池。
- `RecycleResetHandler`：`OnPreRecycle` 依次执行并清空 `resetActions`，再执行并清空 `resetSelfActions`；`Add/AddTempAction` 在目标上按需挂组件。新版 110 个实例集中在 9 个 `Bay_Cave_*` 场景的 `Depart Pop`/`Explosion 1/2/3`/`Bay_Tiny_Jelly_Impact_Pop`（`10e:e0023`/`e0043`）。
- 旧版托管程序集已存在 `RecycleResetHandler`、`WallClinger`、`ClampPositionToCamera`、`CopyPosition`、`WalkSlope` 类型，但旧场景实例数为 0（`10e:e0035`）。

### 4. 动态生成（spawner）

- `BounceBubbleSpawner.Start`：按 `bubblePrefab.MoveSpeedY` 与 `spawnDelay` 计算 pool size，`AddComponentIfNotPresent<PersonalObjectPool>()`，设置 `startupPool.prefab/size` 后 `CreateStartupPools()`，再 `ObjectPoolExtensions.Spawn<BounceBubble>` + `StartMove` + 越过高度后 `Recycle`（`10e:e0021`，Bay_Cave_11 pathId 12309；bubblePrefab 外部 fileId 50 / pathId `-2013638461054252869`）。
- `Bay Pirate Bomber/Hulk` 的 `Spawn Bombs`、`Blue Angel` 的 `Spurt Bullets` 只确认了 FSM 状态/动作名，具体 prefab 未静态展开（u0002；`10e:e0008`/`e0012`）。
- `Saltspore`（见下）以 `TriggerExplode` 生成 `explosionPrefab`（外部 fileId 91 / pathId `-3453672504692089182`），非对象池。

### 5. 持续伤害区/环境机关

- `SaltWater`：与 `SurfaceWaterRegion` 同挂一个 GameObject；`IsActive` 由 `overrideActive` 或当前 MapZone 位掩码决定；`OnHeroEnteredWater` 维护静态 `_insideSaltWater` 并调用 `HeroController.EnteredSalt()`；`IsInside` 返回 `GlobalSettings.SaltWaterAddSpeed/SaltWaterDeepAddSpeed`。在所读方法中没有 HP 伤害调用（`10e:e0025`/`e0038`；Aqueduct_05 pathId 8784/8333，mapZoneMask=`30786325594112`）。
- `DeepSaltRegion.IsInsideAny` 依据 `requireSwimming` + `TrackTriggerObjects.IsInside` 返回深盐速度修正，`OnEnable` 注册到 `_activeRegions`（`10e:e0026`）。
- `GrabTrigger`：`targetTag=HeroBox`、`blockerMask=256`、`probeRadius=0.08`、`eventName=ENTER`、`fsm` 指向 pathId 11248；`OnTriggerEnter2D` 做重叠点校验后只 `PlayMakerFSM.SendEvent`，不直接造成伤害（`10e:e0027`，Dust_03 pathId 11699）。
- `DamageHeroCooldownTarget`：无字段、仅构造函数；唯一消费者是 FSM 动作 `SetDamageHeroCooldown.OnEnter`（`GetComponent<DamageHeroCooldownTarget>` at IL_0090/IL_00FC）。Cog_05 的 `Shield Collider` 上新增 4+4 个标记，旁边是 `DamageHero` damageDealt=1（`10e:e0028`/`e0039`）。
- `ParticleCollisionDamageHero`：粒子碰撞后调用 `HeroBox.CheckForDamage`（`10e:e0029`，仅 Bay_Island_Basement_boss 2 个实例）。
- `Saltspore`：`BatchedUpdate` 检查 hero/enemy 触发器后 `TriggerExplode`；序列化 `willRespawn=1`、`respawnDelay 3–4s`、`anticDuration 0.75–0.95s`、`explosionPrefab`；8 个 DLC 场景共 206 个实例（`10e:e0020`）。

### 6. 可破坏/可重生

- `TouchBreak`：`OnTriggerEnter2D` 中 `Random.Range(0,1) <= breakChance(0.3)` 才 `Break()`，否则播放 touchSound；`Break()` 置 `isBroken` 并触发 `breakEffect`/`OnBreak`。213 个实例在 9 个 `Bay_Cave_*` 场景（`10e:e0021`/`e0022`）。
- `Breakable`（基础游戏 4964→6207 实例）：`Hit` 先判 `firstHitOnly`、`ignoreDamagers`、nail/manual trigger 与 `hitCooldownEndTime`（`10e:e0046`）。
- `LifebloodVinePustule`：`Hit/ForceBreak/Break` + `Regenerate` 协程，126 个实例仅在 `Bay_Island_Basement_boss`，属 Boss 场地支援物，终局归任务 C（`10e:e0036`）。
- `RespawnEnemyInScene`：`Respawn()` 重新激活、恢复 `DamageHero.damageDealt`、`ResetDynamicHierarchy.DoReset(false)`、`HealthManager.SetIsDead(false)`；`OnCorpseEmitted`/`ResetRoutine` 由长椅休息驱动。186 个实例分布在 20 个 DLC 场景（`10e:e0024`/`e0018`）。
- `HazardRespawnRestore`：`OnPrePosition` 命中 `WillRestore(pos)` 的组时 `CloneActive()`，克隆 `activeObj`、注册 `IHazardRespawnRestoreCaller`、应用 `activeState`；30 个实例在 Bay_Armada/Bay_Fort_07/Bay_Treasure_Island（`10e:e0030`/`e0032`）。

### 7. 移动平台/环境机构

- Dock_02 `Lift Dropper L`：`Move` FSM 状态 `Idle/Raise/Raised/Lower/Lowered`；`LiftEventBroadcaster` 的 listeners 为 pathId 17407/17404/17406，`LiftEventListenerPlayMakerFSM` 在 `LiftStarted/LiftEnded` 写 FSM bool（`10e:e0031`/`e0041`）。`LiftEventListener` 挂在 `Tar Slug` 敌人上，用于随升降台联动。
- `AirshipControl`（Bay_Armada `airship_small_round`）：`enterFromPos(15,20)`、`enterDuration=2`、Enter 曲线、`DoFlyIn/MoveRoutine/DoCrashOut`；同对象 `HazardRespawnRestore`（`10e:e0032`）。
- `PinnedHingeAnimator`（`lamp1/lamp2`）：`angularSpring=80`、`angularDamping=15`、角度限制 ±60°，是摆动装饰而非平台（`10e:e0033`）。
- 平台候选计数：`FloatingPlatform` 9→32（Bay_Armada 32）、`LiftPlatform` 116→144、`ActivatorPlatform` 71、`ManualLift` 1、`WeaverLift` 2、`Walker` 262、`WalkerV2` 84、`CrossSceneWalker` 3（Belltown `Pilgrim Fisher NPC Walker`，跨房 NPC，归任务 G）（`10e:e0050`）。

### 8. 旧房间的 DLC 组件回填（新版差分“变更”）

`10e:e0011`、`e0038`：

| 旧场景 | 新增/变更 |
| --- | --- |
| Aqueduct_05 | `SaltWater` +2（与既有 `SurfaceWaterRegion` 同对象）；`AbyssWater`/`SurfaceWaterRegion` 仍在 |
| Dust_01/03/05/11/12 | `GrabTrigger`（3/11/4/3/1）；Dust_05/11 另加 `SaltWater` 2/1 |
| Cog_05/06/08、Coral_02/12/32 | `DamageHeroCooldownTarget`（8/2/2/3/2/2），位于 `Shield Collider` 等对象 |
| Dock_02/02b/03/03c/04/11 | `LiftEventBroadcaster` 1 + `LiftEventListener`（5/5/2/2/3/2） |
| Shadow_23 | +`MapSceneRegion`、+`TestGameObjectActivator`、+`TriggerEnterEvent`；−`DeactivateIfPlayerdataFalse` 1；`DeactivateIfPlayerdataTrue` 2→1，`PersistentBoolItem` 2→3，`PlayMakerFSM` 4→6 |

`Dust_12` 的 `GrabTrigger` 是新版新增（旧索引计数 0，新索引 1），因此 `object-instances.csv` 中只有 `version=new`、`dlc_member=false` 的一行 `10e:i0220`（pathId 2996），没有 `version=old` 行；这不影响“受影响旧房间 21 个”的范围计数，但旧版实例行覆盖场景数是 20。

## 与现有实现的差异

- 现有联机实现只支持旧版：`src/SilkConnect/Room/RoomPlugin.cs` 的 `SupportedGameBuild` 要求 `Application.version == "1.0.30000"` 且旧 MVID（本轮已实测新版 MVID 不同），新版联机整体未启用。这不改变本任务的静态结论。
- 战斗同步现有符号：`WorldCombat`、`NativeDamageCapture`、`NativeHitSettlement`、`NativeFsmCheckpoint`、`NativeComponentCheckpoint`、`NativeChildOwnership`、`NativeDeathPresentation`。本轮没有发现它们引用任何 DLC 新类型；`GlobProjectiles` 仅调用 `RecycleResetHandler.Add` 复原 glob 的 body constraints（`src/SilkConnect/Combat/GlobProjectiles.cs:389`）。
- 现有目录没有 DLC 对象类型（`SaltWater`、`Saltspore`、`GrabTrigger`、`LiftEvent*`、`AirshipControl`、`BounceBubbleSpawner`、`RespawnEnemyInScene`、`TouchBreak`、`DamageHeroCooldownTarget`、`HazardRespawnRestore` 等）的登记；这些都需要在新版适配时新增。未发现与原生冲突的现有专用逻辑（只存在通用的 HealthManager/DamageHero 捕获）。

## 静态推导与假设

以下均为 derived/inferred，不是实测执行：

- derived：`Bay Pirate Cannon` 的 2 个 pool prefab 与 2 个 `SpawnObjectFromGlobalPool` prefab 相同，因此射击是“自池化”的；玩家侧无需另行实例化。
- derived：`Bay Jelly` 是池化敌人；`RecycleSelf` 回池后由 `Emerge/Hatch` 再次激活（`10e:e0019`）。
- inferred：`SaltWater`/`DeepSaltRegion` 主要影响移动/速度与 `EnteredSalt` 状态，HP 伤害来自同一区域的敌人或独立 `DamageHero`；仍需读 `HeroController.EnteredSalt` 与溺水流程确认（u0004）。
- inferred：`GrabTrigger` 只发 FSM 事件，抓取/伤害由目标 FSM 处理；目标 FSM 的具体动作未逐条读（u0004 相关）。
- inferred：`RespawnEnemyInScene` 的 respawn 与长椅休息绑定（字段 `benchRestRegister`），跨房重进不会额外触发；未实机验证。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| u0001 | 每个敌人族的真实 prefab/控制器身份（超出场景 GameObject 名） | e0012/e0013 | 名称重复带 `(n)` 后缀，prefab 依赖在场景 bundle 外 | 每族取一个实例 typetree + 解析 m_Script CAB |
| u0002 | 外部 prefab `CAB-6430…`、bomb/bullet/bubble prefab 的 bundle 与名称 | e0015/e0016/e0021 | 扫完 1215 个 bundle 超出静态预算 | 解析 Addressables catalog 或补扫剩余 assets bundle |
| u0003 | `RecycleSelf`/炮击池的 pool owner 与迟入可见性 | e0019/e0042 | pool 分配在运行时 | 运行时探针读 pool owner 与 RecycleResetHandler 注册 |
| u0004 | 盐水/深盐是否造成 HP 伤害 | e0025/e0026 | 所读方法只含 `EnteredSalt` 与速度；溺水与敌人 DamageHero 未读 | 读 `HeroController.EnteredSalt`、溺水流程、水面对象上的 DamageHero |
| u0005 | DLC 敌人/平台是否跨房跟随 | e0007/e0050 | 未发现跨房组件；CrossSceneWalker 仅 Belltown NPC | 查场景转场携带者；与 10b additive scene 链接对账 |
| u0006 | Bay Fisher / Blue Angel 的伤害入口 | e0012 | 采样名字行未见 DamageHero/DamageEnemies 同级 | typetree 一个实例（含子对象） |
| u0007 | LifebloodVinePustule 是否战斗内持久、是否无限再生 | e0036 | Regenerate 为协程；战斗状态属任务 C | 读 Regenerate MoveNext + Boss 控制器引用 |
| u0008 | 池化弹丸/敌人按实体同步还是只同步伤害事件 | e0016/e0019 | policy | 先定策略再做最小实机用例 |
| u0009 | 哪些平台组件是场景放置、哪些是打包 prefab 变体 | e0050 | 索引包含 bundle 内 prefab 依赖 | 用 GameObject 层级/pathId 区分 |
| u0010 | CrossSceneWalker（Pilgrim Fisher NPC）是否需要联机状态 | e0050 | NPC/剧情归任务 G | 移交 10g |

待决策问题（不自行拍板）：见 result.json `policy_questions` q0001–q0006，覆盖普通敌人 HP 权威、池化弹丸同步方式、长椅重生语义、盐水状态是否共享、移动平台/升降台迟入同步、被动生物是否同步。

## 待实机的最小场景

全部 `not_run`（只作后续功能开发入口）：

1. `10e:r0001` Bay_Fort_02：主客双端进房，客机先手打 `Bay Pirate Cannon`，观察双端 HP、炮击池弹数量/命中与死亡尸体唯一性。
2. `10e:r0002` Bay_Cave_11：`bay_bubble_plant` 气泡生成/回收、`kelp_jelly_egg` 触摸破坏、离开再进场景的状态。
3. `10e:r0003` Dust_03 / Cog_05：`Grab Collider` 的 FSM 事件与 `Shield Collider` 的伤害冷却是否双端一致。

## 可复现命令与原始输出

私有脚本（均在 raw `scripts/` 下，最多 2 worker）：`identity.py`、`read_playerset_version.py`、`get-mvid.ps1`、`census.py`、`scope.py`、`dlc-inventory.py`、`hm-fsm-join.py`、`query-types.py`、`scene_probe.py`、`fsm_summary.py`、`fsm_decode.py`、`find_cab.py`、`dump-type-signatures.ps1`、`dump-method-il.ps1`、`dump-fields.ps1`、`il_summary.py`、`build_tables.py`、`build_result.py`。PowerShell 脚本均先用 `scripts/Test-ScriptSyntax.ps1` 检查。

代表性命令（完整列表见 result.json `commands`）：

```text
python -I artifacts/game-scans/10e-world-objects/20261212T041708Z-10e/scripts/census.py
python -I .../scripts/query-types.py Pool Spawn CreateObject Projectile ...
python scripts/silksong_assets.py Bay_Fort_02 --game-path "E:/SteamLibrary/steamapps/common/Hollow Knight Silksong" --typetree --object-id 9882 --object-id 11165 --object-id 11029
powershell -NoProfile -ExecutionPolicy Bypass -File .../scripts/get-mvid.ps1 -GamePath "E:/projects/SilkConnect/test-runtime/Host" -OutFile .../mvid-old.json
powershell -NoProfile -ExecutionPolicy Bypass -File .../scripts/dump-method-il.ps1 -GamePath "E:/SteamLibrary/steamapps/common/Hollow Knight Silksong" -OutDir .../new-il
python -I .../scripts/build_tables.py
python -I .../scripts/build_result.py
```

关键 raw 文件：`identity.json`、`playerset-version.json`、`mvid-{old,new}.json`、`script-census-diff.csv`、`fsm-census-diff.csv`、`scene-category-census.csv`、`dlc-enemy-inventory.csv`、`healthmanager-fsm-join.csv`、`tt-*.json`（11 个 typetree 批）、`fsm-bayfort02-cannon-{control-summary,spawn-decoded}.json`、`new-il/*.json`、`new-fields/*.json`、`old-fields/*.json`、`typesig-{new,old}-*.json`、`build-tables-summary.json`。各文件 SHA-256/字节数见 result.json `raw_manifest`。

## 未完成/限制

- 56 个暂缓组件脚本候选仅保留脚本名与计数，未做 typetree/CIL 取证（逐条见 `deferred-types.csv`）。
- 外部 prefab 名称与 bundle 归属未解析（u0002）。
- 池 owner、盐水伤害归属、跨房行为、Boss 场地支援物持久化未静态闭环（u0003–u0007、u0009）。
- 无运行时验证；全部 runtime_cases 为 `not_run`。
