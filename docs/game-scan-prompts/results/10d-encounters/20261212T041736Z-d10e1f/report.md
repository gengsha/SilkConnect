# 10d-encounters · 单房波次与跨房连战扫描报告

- run-id：`20261212T041736Z-d10e1f`
- 扫描时间（UTC）：2026-12-12T04:17:36Z – 2026-12-12T04:51:44Z
- 范围：静态扫描；运行时未执行。未启动游戏，未调用 `Start-Debug`/`Test-RoomSuite`/MCP 运行时入口，未修改游戏、存档、插件、生产源码或共享脚本，未执行 git add/commit。
- result.json：`docs/game-scan-prompts/results/10d-encounters/20261212T041736Z-d10e1f/result.json`
- 派生表：同目录 `encounters.csv`（70 行）、`encounter-waves.csv`（308 行）、`encounter-links.csv`（331 行）、`encounter-candidates.csv`（14 行）
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/10d-encounters/20261212T041736Z-d10e1f/raw/`

## 目标与输入身份

本轮实测与分派身份一致。旧版为 `baseline_target`，新版为 `target`。

| 项目 | 旧版（baseline_target） | 新版（target） |
| --- | --- | --- |
| 游戏路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000`（release-1） | `33339`（release-1） |
| PlayerSettings.bundleVersion（raw 实测） | `1.0.30000` | `1.1.33339` |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| scenes bundle 数 | 590 | 662（71 个 bay_* + cinematic_submarine_travel；移除 0） |
| Steam build | `22479045`（game-target 基线） | `27278562`（appmanifest_1030300.acf） |
| baseline_match | `true` | `false` |

证据：`10d:e0001`、`10d:e0002`、`10d:e0030`。旧索引 `7b02b759…e5e68e3`（Unity 6000.0.50f1-uum-100966-branch1/590），新索引 `d845e8d0…303d95`（Unity 6000.0.61f1/662），均只读复用并先核对 meta/哈希（`10d:e0003`、`10d:e0004`）。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 新版 BattleScene 控制器 | 70 | 70 | 0 | 0 | 序列化枚举完整；触发/动态生成/多控制器路由见 unknown |
| 旧版控制器对账 | 59 | 59 | 0 | 0 | 与 05 逐项对账一致 |
| BattleSceneEnemy-only 历史候选 | 14 | 14 | 0 | 0 | 逐场景有结论；运行时未验证 |
| DLC Bay_* 控制器 | 11 | 11 | 0 | 0 | 10 个场景；Bay_* 无 BattleSceneEnemy |
| 跨房/同场链接行 | 331 | 331 | 0 | 0 | 331 条均已生成；动态落点/多控制器入口仍 unknown |
| **主口径合计** | **84** | **84** | **0** | **0** | `complete=false`（列出的限制与 unknown） |

`candidates_discovered = 84`（70 个新版控制器 + 14 个历史候选）；`records_emitted = 723` = 70 + 308 + 331 + 14。`complete=false` 的原因不是枚举截断，而是运行时触发、动态生成与多控制器入口未实机确认。

## 与 05 基线的逐项对账

05 基线为 59 个序列化 `BattleScene` 控制器、49 个场景、255 个波次、466 个敌人槽位。本轮重跑 `scripts/silksong_encounters.py`：

| 指标 | 旧版实测 | 05 基线 | 新版实测 | 差异 |
| --- | --- | --- | --- | --- |
| 控制器 | 59 | 59 | 70 | +11（全部 Bay_*） |
| 场景 | 49 | 49 | 59 | +10（全部 Bay_*） |
| 波次 | 255 | 255 | 308 | +53（全部 Bay_*） |
| HealthManager 波次后代（wave-metrics，含嵌套容器；05 的“敌人槽位”口径） | 466 | 466 | 558 | +92 |
| HealthManager 波次直接子物体（detail；`tables.json` stats `new_hm`） | 466 | 466 | 554 | +88 |
| 波次 Transform 直接子物体 | 579 | — | 670 | +91 |
| 波次分布 | 1:14、2:5、3:9、4:9、5:8、6:5、7:4、8:1、11:1、14:2、23:1 | 同左 | 1:15、2:5、3:10、4:13、5:8、6:8、7:5、8:2、11:1、14:2、23:1 | 新增单波 1、三波 1、四波 4、六波 3、七波 1、八波 1 |

对账结论：**59 个旧控制器全部仍存在，波次数、阈值、完成布尔、事件注册、门指针、敌人直接子物体名称与 HP 未变**；27 个控制器的 pathId 因重打包变化（pathId 不能跨构建复用），但按“场景 + 对象路径”匹配后无控制器移除。05 的 466 槽位口径等于“波次后代中带 HealthManager 的对象数”（wave-metrics），不是直接子物体数；新版同口径为 558。`tables.json` 的 stats `new_hm=554` 是“波次直接子物体中带 HealthManager”的另一口径；两个口径分别列出，差值为 4 个嵌套 HealthManager。

证据：`10d:e0005`、`10d:e0006`、`10d:e0007`、`10d:e0008`、`10d:e0009`、`10d:e0010`、`10d:e0022`、`10d:e0023`。

## 14 个历史候选的结论

两版索引 `scripts` 表中“`BattleSceneEnemy` > 0 且同场景 `BattleScene` = 0”的完整集合均为 14 个场景，与 05 相同；**新版没有出现新的同类候选**，DLC Bay_* 场景也没有任何 `BattleSceneEnemy`。14 个场景共 48 个 BSE，旧/新数量一致。

| 场景 | BSE 旧→新 | 控制 FSM / 用途 | 结论 |
| --- | --- | --- | --- |
| `Hang_02` | 1→1 | Song Knight Resting NPC/Control；Song Pilgrim Maestro/call_handmaiden + Control | 排除：BSE 在 Song Knight Absent/Song Pilgrim Maestro；无 BattleScene/BattleWave |
| `Hang_13` | 1→1 | Song Pilgrim Maestro/Control + call_handmaiden | 排除：环境 Maestro + Handmaiden 召唤 |
| `Hang_14` | 12→12 | Handmaiden Scene/Control | 排除：脚本化 Handmaiden 场景破坏/掉落（HANDMAIDEN DIE） |
| `Library_09` | 3→3 | Kill Enemies/Kill；Garmond Fighter/Gnat Battle End | 排除：Garmond 小战斗后的清理 FSM 写 BSE 敌人持久布尔 |
| `Slab_01` | 1→1 | Song Pilgrim 03/Attack | 排除：普通敌人 AI |
| `Song_01` | 3→3 | Garmond Fighter/Gnat Battle End | 排除：Garmond 小战斗；BSE 为行进队列 |
| `Song_02` | 4→4 | Song Knight BattleEncounter/Control；Garmond Fighter/Gnat Battle End | 排除出波次模型；Song Knight 遭遇见 09/剧情任务，BSE 是 March Group/Absent 变体 |
| `Song_03` | 2→2 | Song Pilgrim 01/03 Attack | 排除：普通敌人 AI |
| `Song_05` | 4→4 | Lace NPC Citadel Meet/Control | 排除：Lace 对话过场（Wake Threads/IMPACT、laceMeetCitadel、citadelWoken） |
| `Song_13` | 2→2 | Garmond Fighter/Gnat Battle End | 排除：Garmond 小战斗 |
| `Song_17` | 6→6 | March Group Control/Control；Garmond Fighter/Gnat Battle End | 排除：`song_17_clearedOut` 控制 March Group/Handmaiden Meet 存在性 |
| `Song_20` | 5→5 | Lace NPC Citadel Meet/Control | 排除：Lace 对话过场；BSE 在 Enemy Group Return/Lace Scene Wake Enemies/Art |
| `Song_24` | 1→1 | Song Knight Resting NPC/Control | 排除：Song Knight NPC 对话；BSE 在 Enemy Control/Song Fencer |
| `Song_27` | 3→3 | Song Knight BattleEncounter/Control；March Groups/Control | 排除出波次模型；Song Knight 遭遇见 09/剧情任务 |

共同事实：

- 14 个场景均无 `BattleScene`、无 `BattleWave`；所有 BSE 的 `HealthManager.battleScene` 均为 `null`（`10d:e0007`、`10d:e0008`）。
- CIL 中只有 `BattleWave::SetActive` 调用 `BattleSceneEnemy::SetActive`（`10d:e0013`）；没有同房 BattleWave 时，BSE 只是缓存 FSM/AlertRange 的惰性标记。
- 相邻房间/支线 FSM 没有把候选场景注册为战斗目标；候选场景自身名称只出现在 `SetPersistentBoolSaveData` 等持久化参数中（`10d:e0019`）。没有 additive loader 以候选场景为目标。
- 与控制器场景相邻的候选仅 `Slab_01↔Song_04`、`Song_03↔Song_04`、`Song_05↔Song_07`；这些只是普通房间转场，没有跨房控制器注册。
- BSE pathId 变化仅 3 个：`Hang_02` 4311→4317、`Hang_13` 5451→5457、`Slab_01` 4667→4669；其余 45 个不变。`Song_04` 另有 2 个 BSE 位于波次之外（不在 14 候选中），使全量 orphan BSE 为 50 个（`10d:u0011`）。

导出表：`encounter-candidates.csv`；证据 `10d:e-cand-01` … `10d:e-cand-14`、`10d:e0016`、`10d:e0018`、`10d:e0019`。

## 新版 DLC Bay_* 覆盖

Bay_* 共 71 个场景，10 个场景含 11 个 BattleScene 控制器、53 个波次、**0 个 BattleSceneEnemy**。所有敌人来源都是波次 Transform 直接子物体。

| 场景 | 控制器 | 波次 | 完成字段 | 门 | 10c boss_ref |
| --- | --- | --- | --- | --- | --- |
| `Bay_01_boss` | Battle Scene | 4 | none（波 4 含 Bay Pirate Boss hp 400） | Gates 容器 0 子物体 | `boss:Bay_01_boss:BayPirateBossAssault` |
| `Bay_Armada` | Battle Scene A / B | 1 / 4 | none（两控制器均无 PD/PB） | 各 1 个 `Pirate_Cannon_Mounted`，无 BG Control | `boss:Bay_Armada:KelpPiratePair`（A/B 同 ID） |
| `Bay_Cave_11` | Battle Scene | 4 | `defeatedKelpPirateCrew` | 1 个 `Battle Gate Kelp`（BG Control） | `boss:Bay_Cave_11:KelpPirateCrew` |
| `Bay_Fort_04` | Battle Scene | 4 | `Bay_Fort_04_completedBattle` | 2 个 `Battle Gate Bay`（BG Control） | — |
| `Bay_Fort_08` | Battle Scene | 3 | `bayFort08_battleCompleted` | 1 个 `Battle Gate Bay`（BG Control） | `boss:Bay_Fort_08:KelpPirate` |
| `Bay_Fort_12` | Bay Smeebug Scene/Alive/Battle Scene | 6 | none（有 PB 但无 PD） | 2 个 `Battle Gate Bay`（BG Control） | — |
| `Bay_Island_Test` | airship states/present/Battle Scene | 8 | `bayCrashedAirshipBattleCompleted` | Gates 容器 0 子物体 | — |
| `Bay_Raft` | Quest Folder/Battle Scene | 7 | PB(scene=Bay_Raft, id=Battle Scene) | Gates 容器 0 子物体 | — |
| `Bay_Ship_06` | Battle Scene | 6 | PB(scene=Bay_Ship_06, id=Battle Scene) | 2 个 `Battle Gate Bay`（BG Control） | — |
| `Bay_Ship_08` | Scene Control/Initial/Battle Scene | 6 | PB(scene=Bay_Ship_08, id=Battle Scene) | 4 个 `Battle Gate Bay`（BG Control） | — |

DLC 入口引用 B：

- `Bay_01/invasion loader -> Bay_01_boss`（additive；`defeatedBayTownAssault=0`、`UnlockedBaySubmersible=1`、`completedMemory_seafarer=1`）。
- `Bay_01/Bay Boatbug Shop/Reef -> Bay_Island_Test`（`DiscoveredLocation_Reef=1`）；`/Raft -> Bay_Raft`（`DiscoveredLocation_Raft=1`）。
- 其余为 `TransitionPoint`：`Bay_Cave_02/right1 -> Bay_Cave_11/left1`、`Bay_Fort_03/right1 -> Bay_Fort_04/left1`、`Bay_Fort_06/right1 -> Bay_Fort_12/left1`、`Bay_Fort_12/right1 -> Bay_Fort_08/left1`、`Bay_Ship_02/right2 -> Bay_Ship_06/left1`、`Bay_Ship_07/top1 -> Bay_Ship_08/bot1` 等。
- 动态/船坞/潜水器落点仍 unknown（`10d:u0006`；对应 10b:u0013 等跨任务未知项放在 `cross_unknown_ids`）。

`enableActiveAfterBattleAtEnd` 是新版新增字段：70 个控制器全部序列化（默认 0），只有 `Bay_Armada` 的 A/B 两个控制器为 1，activeAfterBattle 分别为 `Post Battle Scene Group A/B`；旧版 `EndBattle` 没有该分支（`10d:e0027`、`10d:e0031`、`10d:e0032`）。

## 控制器行为与完成/重试路径

CIL 证据（新版 MVID `d09c5986…`）：

- `BattleScene.OnTriggerEnter2D` 只接受 `Player` 标签且 `HeroController.isHeroInPosition`，且 `currentWave==0`、`completed==false`、`loopsUntilDeactivate==0` 时调用 `StartBattle`（`10d:e0012`）。
- `StartWave` 激活 Wave、向 Wave FSM 发 `WAVE QUEUED`/`WAVE START`、调用 `WaveStarted(activateEnemiesOnStart, ref currentEnemies)`、把 `enemiesToNext = wave.remainingEnemyToEnd`、设置 `currentWave`，再 `DoCheckEnemies`；`DoCheckEnemiesNew` 按 `sum(waves[0..currentWave].transform.childCount) <= enemiesToNext` 判定进入下一波（`10d:e0012`、`10d:e0029`）。
- `EndBattle` 置 `completed=true`，发送 `finalEnemyKillEventRegister`，在 `battleEndPause` 后写 `setPDBoolOnEnd`/`setExtraPDBoolOnEnd`（若 `skipSaveIfPlayerIsDead=1` 且英雄已死则跳过），关 CamLocks、发 `BG OPEN`、向 endScene 发 `BATTLE END`、发 `battleEndEventRegister`（`10d:e0012`）。
- `BattleCompleted`（Start/Awake 读到已完成后）发 `BATTLE COMPLETED`，`openGatesOnEnd` 时发 `BG QUICK OPEN`，禁用触发碰撞并停止波次（`10d:e0012`）。
- `BattleWave.WaveStarted`：遍历 Wave 直接子物体；`ChildInfo.hasHM` 时清掉落（`clearDeathDrops`），`activateEnemiesOnStart` 时 `SetActive(true)`，`hasFSM` 时向子物体发 `BATTLE START`；BSE 的 `SetActive` 只切换缓存的 FSM/AlertRange/LineOfSightDetector（`10d:e0028`）。
- `PersistentBoolItem`：空 `ID` 默认 GameObject 名，空 `SceneName` 默认基础场景名；`BattleScene` 只注册 get/set 回调，**不调用 `SaveValue`**（`10d:e0014`）。因此有 PD 布尔的控制器由 `EndBattle` 持久化；只有 PB 的控制器必须有外部写入者，否则重进会重新武装。

字段统计（新版 70 个控制器）：`setPDBoolOnEnd` 26 个、PB 28 个、无完成字段 16 个；`skipSaveIfPlayerIsDead` 默认 0。旧版同字段集合与新版逐项一致（除新增的 `enableActiveAfterBattleAtEnd`）。

触发与门：

- 61 个控制器在自身 GameObject 上有 `BoxCollider2D`（2 个用 `PolygonCollider2D`）；其中 23 个的碰撞体序列化为 disabled，需外部 FSM 重新启用（`10d:u0001`）。
- 7 个控制器无碰撞体，但已定位外部 `StartBattle` FSM：`Ant_08`（BattleStart Inspect Region）、`Bone_East_LavaChallenge`（Battle Scene/Start Sequence）、`Greymoor_20c`（Detector）、`Memory_Ant_Queen`（Hunter Queen Boss）、`Room_CrowCourt_02`（Battle Start）、`Bay_Cave_11`（Inspect Region）、`Bay_Island_Test`（Inspect Region Battle Start）。`Bay_Fort_08`、`Bone_East_25` 既无有效碰撞体也无 StartBattle 调用者。
- 门本体为 `Gates` 子物体上的 `BG Control` FSM；14 个控制器的 `Gates` 容器为 0 子物体（无 BG 门）。`LockInBattle` 发 `BG CLOSE`，`EndBattle` 发 `BG OPEN`，`BattleCompleted` 发 `BG QUICK OPEN`（`10d:e0012`）。门碰撞体/接收者未逐一绑定（`10d:u0012`）。

## 与现有实现的差异

- `src/SilkConnect/Combat/EncounterCatalog.Generated.cs` 现有 53 条扫描定义（ID 100–152），加 `EncounterCatalog.cs` 的 4 条特殊定义（Song_04、Wanderer、Library Entry/Acolyte）和 Tut_03 专用适配，共覆盖旧版 59 个控制器中的 58 个；**`Under_07c` 未登记**（空壳竞技场，05 已记录）。**新版 11 个 Bay_* 控制器全部未登记**。
- 现有 `BattleEncounter.cs` 直接反射 `activeAfterBattle`/`inactiveAfterBattle`，但没有引用新版 `enableActiveAfterBattleAtEnd`；新版 `EndBattle` 只有在 flag=1 时才激活 `activeAfterBattle`。当前登记表也无法表达 `enableActiveAfterBattleAtEnd` 的默认 0/仅 Bay_Armada=1。
- 9 个旧控制器的敌人子物体在新版新增了 `SeafarerHookCondition` / `SeafarerHookSkipBoxSnap` / `HookByTransform`（Pilgrim 02、Slab Fly Large、Mossbone Mother、Crawfather）；现有目录的敌人布局/组件假设来自旧版，未记录这些组件。
- 14 个候选不应加入通用 BattleScene 波次模型：当前目录本来也未登记它们，本轮证据支持保持排除；若要接入，应按各自 FSM（Song Knight、Lace、March Group、Garmond）单独建模。
- 跨房链接已用 10b 的 `10b:new:*` 边；10d 本地字段只引用本 run 的 evidence/unknown，跨任务 ID 放在 `cross_refs`/`cross_unknown_ids`。

## 静态推导与假设

- **derived**：05 的 466 槽位 = 波次后代 HealthManager 数；依据 `10d:e0009` 的 466 与 05 报告一致，直接子物体口径为 579。
- **derived**：`remainingEnemyToEnd` 是“当前及之前波次剩余敌人 ≤ N 时进入下一波”的阈值；依据 `DoCheckEnemiesNew` 的 `sum(childCount) <= enemiesToNext` 和 `StartWave` 赋值（`10d:e0012`、`10d:e0029`）。
- **derived**：PB-only 控制器不能仅靠 `BattleScene` 持久化完成；`EndBattle` 只写 PD 布尔，PB 只被读取（`10d:e0012`、`10d:e0014`）。
- **inferred**：14 个候选的 BSE 在当前构建中不产生波次行为；依据 CIL 只有 `BattleWave` 调用 `BattleSceneEnemy.SetActive`，且这些场景没有 BattleWave（`10d:e0013`）。未做运行时观察。
- **assumption**：无碰撞体控制器的外部 `StartBattle` FSM 就是其正常入口；已按 FSM `functionCall`/`CallMethodProper` 参数定位，但未证明触发前置条件（剧情/区域）。
- 明确无法静态确定：23 个 disabled 碰撞体的启用者、动态子生成、PB-only 写入者、同场多控制器入口映射、BG 门碰撞接收者。

## 未知项与待决策规则

完整 15 项见 `result.json` 的 `unknowns`。重点：

| ID | 问题 | 已有证据 | 下一步最小调查 |
| --- | --- | --- | --- |
| `10d:u0001` | disabled 碰撞体/无 StartBattle 的启动路径（Bay_Fort_08、Bone_East_25） | `10d:e0008`、`10d:e0012`、`10d:e0018` | 读各场景 start FSM 的 ActivateGameObject/SetCollider；实机触发 |
| `10d:u0002` | Under_07c 4 个空波、Dust_03 第 1 空波 | `10d:e0007`、`10d:e0008`、`10d:e0012` | 实机观察空波是否立即推进 |
| `10d:u0003` | 波次子 FSM 的动态生成（CreateObject/SpawnObjectFromGlobalPool/PersonalObjectPool） | `10d:e0008`、`10d:e0028` | 逐控制器展开 child FSM spawn action |
| `10d:u0004` | 11 个同场多控制器入口路由 | `10d:e0008`、`10d:e0020` | Library_02/Ant_21/Bay_Armada 逐门实测 |
| `10d:u0005` | `enableActiveAfterBattleAtEnd` 的运行时/联机语义 | `10d:e0027`、`10d:e0031`、`10d:e0032` | Bay_Armada 清场后观察 Post Battle Scene Group |
| `10d:u0006` | DLC 船坞/潜水器/记忆动态落点 | `10d:e0020`、`10d:e0021` | 读 `BayBoatbugTargetScene`/`BaySubmersibleLocation` |
| `10d:u0007` | PB-only 完成写入者 | `10d:e0014`、`10d:e0008` | 完成一个 PB-only 场地后存档/重载，定位写入 FSM |
| `10d:u0008` | Boss 终局/阶段细节由 10c 的 stable ID 提供；D 只记录波次与 boss_ref，Hang_04_boss 仍引用 10c | `10d:e-boss-map`、`10d:e0025` | 用 10c 的 4 个 DLC stable ID 对账波次门/完成字段；Hang_04_boss 按 10c 引用 |
| `10d:u0009` | 候选 BSE 是否可能被反射调用 SetActive | `10d:e0013`、`10d:e0016` | 实机进入 Song_17/Song_02 观察 |
| `10d:u0010` | 新增 SeafarerHook* 组件对敌人行为的影响 | `10d:e0008` | 由 A/E 任务读 CIL 并实测 |
| `10d:u0011` | Song_04 两个波次外 BSE 的含义 | `10d:e0007`、`10d:e0008` | 读 Song_04 Song Knight Control FSM |
| `10d:u0012` | BG 门碰撞体/接收者 | `10d:e0007`、`10d:e0022` | 读 Battle Gate typetree 与 BG Control 目标 |
| `10d:u0013` | Under_07c 空壳作者意图 | `10d:e0007`、`10d:e0008` | 实机对比 Under_07 |
| `10d:u0014` | Bay_Fort_04 第 1 波 barnacle hp=0 | `10d:e0008` | 实机读运行时 HP |
| `10d:u0015` | Dust_03 第 1 波立即推进 | `10d:e0008`、`10d:e0012` | 实机观察波 1 时长 |

待决策（`policy_questions`）：是否把 14 个 BSE-only 场景纳入遭遇模型（建议排除）；跨构建稳定 ID 采用场景+对象路径（建议）而非 pathId；PB-only/可重打控制器如何上报完成；`enableActiveAfterBattleAtEnd` 是否作为场景状态同步；与 10c 的 Boss 终局边界如何共享。

## 待实机的最小场景

全部 `not_run`；完整回归留到功能完成后。

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| `10d:rt0001` | Song_17/Song_02 对应剧情到达 | Song_17 March Group / Song_02 Song Knight 遭遇 | 无 BattleScene 波次/门；BSE 仅惰性标记 |
| `10d:rt0002` | 双端、Bay DLC 已解锁 | `Bay_Ship_01/top1 -> Bay_Armada/bot2` | A/B 两控制器独立；只有 Bay_Armada 的 Post Battle Scene Group 在结束时激活 |
| `10d:rt0003` | Library_02 两控制器未完成 | Library_02 Battle Start Range | 两个 PD 布尔各自写入、切换、重载不串场 |
| `10d:rt0004` | 隔离存档；Under_07c、Dust_03 可达 | 各自 Battle Scene | Under_07c 空波、Dust_03 第 1 空波是否立即推进 |

## 可复现命令与原始输出

完整命令、退出码、raw 路径与 SHA-256 见 `result.json` 的 `commands`/`raw_manifest`。关键命令：

```text
python identity.py
python scripts/silksong_encounters.py --game-path E:/projects/SilkConnect/test-runtime/Host --output <raw>/encounters-old.json
python scripts/silksong_encounters.py --game-path "E:/SteamLibrary/steamapps/common/Hollow Knight Silksong" --output <raw>/encounters-new.json
python scan_encounter_detail.py --game-path <old|new> --index <10b scene-index-*.sqlite> --scenes <detail-scenes-*.json> --output <raw>/detail-*.json --workers 2
python wave_metrics.py <game> <index> <scenes> <raw>/wave-metrics-*.json
python scan_fsm_states.py --game-path <old> --index <old index> --scenes <candidate/start scenes> --fsm-ids <ids> --output <raw>/fsm-*.json
python find_startbattle.py <new game> <new index> <ctrl-scenes-new.json> <raw>/startbattle-ctrl-new.json
python scan_cross_refs.py --game-path <old> --index <old index> --scenes <cross-ref-scenes.json> --output <raw>/cross-refs-old.json
powershell -File scripts/Read-GameIL.ps1 -Type BattleScene -Fields -SignaturesOnly -Json -GamePath <old|new>
powershell -File scripts/Read-GameIL.ps1 -Callers "BattleSceneEnemy::" -Limit 500 -Json -GamePath <new>
python build_tables.py
python build_result.py
```

关键 raw：`identity.json`、`encounters-{old,new}.json/.log`、`detail-{old,new}.json`、`wave-metrics-{old,new}.json`、`fsm-candidates-old.json`、`fsm-start-old.json`、`startbattle-ctrl-new.json`、`startbattle-{old,new}.json`、`cross-refs-old.json`、`il-*.json/jsonl`、`tables.json`。派生交付：四个 CSV、`report.md`、`result.json`。

## 本轮解决的 TODO 与剩余阻塞

- 解决：05 的 14 个 BSE-only 候选已逐场景给出结论并排除出波次模型；59 个旧控制器与新 70 个控制器逐项对账；DLC Bay_* 的 11 个控制器/53 波全部录入；跨房/入口链接引用 10b；Boss 终局引用 10c 的 4 个 DLC stable ID。
- 剩余阻塞：运行时触发/空波/多控制器入口/PB-only 写入者/动态生成未实机确认（`coverage.complete=false`）；10c 的 Boss 阶段与终局不在本报告重复展开。
