# 05-encounters-bosses · 遭遇战、阶段 Boss、战斗门与特殊事件扫描报告

- run-id：`20261130T160429Z-3c2ed91d`
- 扫描时间（UTC）：2026-11-30T16:04Z – 16:35Z
- 范围：静态扫描；运行时未执行（未启动游戏、未跑 Boss 测试）
- 仓库资料/脚本身份：见 `result.json` 的 `input_manifest`
- result.json：`docs/game-scan-prompts/results/05-encounters-bosses/20261130T160429Z-3c2ed91d/result.json`
- 派生表：同目录 `encounters.csv`（79 行）、`gates.csv`（223 行）
- raw：`artifacts/game-scans/05-encounters-bosses/20261130T160429Z-3c2ed91d/raw/`

## 目标与输入身份

| 项 | 值 |
| --- | --- |
| 安装路径 | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| gameVersion / Steam build | `1.0.30000` / `22479045`（version 由本机 `globalgamemanagers` 偏移 1828 实测，`e-version`；build 来自 appmanifest_1030300.acf） |
| Unity | `6000.0.50f1-uum-100966-branch1` |
| Assembly-CSharp | SHA-256 `70713bb2…d1de7114bb`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee` |
| baseline_match | `true` |

复用 `artifacts/game-scans/_shared-index/`（同一安装、同一 build/MVID 构建完成，只读），按 `00-COMMON.md` 对已有索引先核对身份再使用。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 序列化 BattleScene 控制器 | 59 | 59 | 0 | 0 | 完整：590 个场景包全量枚举，49 个场景，255 个波次，466 个敌人槽位；唯一无法解析敌人的是 `Under_07c` |
| 非 BattleScene 的 Boss 场景 FSM | 19 场景（27 个 `Boss Scene` FSM） | 19 | 0 | 0 | 部分：只解码 4 个关键场（Cog_Dancers、Ward_02_boss、Belltown_Shrine、Coral_Judge_Arena）；其余只记录状态名、完成布尔与门事件 |
| 跨房连战链 | 14 | 0 | 0 | 14 | 暂缓：只识别到 14 个「有 BattleSceneEnemy 但无 BattleScene」的场景，未建立上下房间链 |
| 场景内触发对象（Alert Range / Entry） | 78 | 68 | 0 | 10 | 部分：只列出对象名（多为敌人 Alert Range），未证明它就是竞技场入场盒；入口可达路线仍只记录 TransitionPoint 目标门 |
| **合计** | **170** | **146** | **0** | **24** | `complete=false`（14 跨房连战 + 10 触发对象暂缓；19 Boss 场景未逐阶段展开） |

`candidates_discovered = 146 + 0 + 24 = 170`。`records_emitted=79` 只包含 59 个 BattleScene 控制器、19 个 Boss 场景和 1 条对照摘要；跨房连战链与触发对象未逐条生成 item。

证据粒度：79 条 item 主要共用 `e-detail`（`raw/encounters-detail.json`，含 49 场景/59 控制器的逐行结果）和 `e-stock`（`raw/encounters-stock.log`）；逐条 item 的 scene/controller 定位在 `facts` 与 `encounters.csv` 中，未为每条 item 复制一份 raw 证据。关键门/阶段另有 `e-bg-gate`、`e-cog`、`e-ward`、`e-shrine`、`e-judge` 等对象级证据。

候选枚举方式：先重跑 `scripts/silksong_encounters.py`（结果与历史一致：59 控制器、45 个多波，波数分布 1:14、2:5、3:9、4:9、5:8、6:5、7:4、8:1、11:1、14:2、23:1）；再用共享索引按 `game_object like 'Boss Scene%' or fsm_name like '%Boss%'` 独立枚举 Boss 场景（51 个 FSM / 23 场景，其中 27 个 `Boss Scene` 控制器 / 19 场景）。**两类互相补充，不是同一批对象。**

## 已确认事实与证据

### 1. 波次与敌人必须按 Transform 子物体读，不能读序列化列表

`BattleWave.Init` 用 `GetComponentsInChildren<BattleSceneEnemy>()` 填 `enemies`，再用 `UpdateChildInfo()` 遍历 `transform` 子物体重建 `children`（`e-battlewave-il`，`IL_002E-IL_005E`）。序列化里 `children` 因此是空的：本轮逐控制器遍历波次对象的 Transform 子孙（含嵌套容器）才得到 466 个敌人槽位（`e-detail`）。

- 波次推进阈值是 `remainingEnemyToEnd`，不恒为 0：`Library_02` 的 Acolyte 控制器第 2–5 波为 `3`，`Song_04` 第 4 波为 `1`（`e-detail`）。
- `Under_07c`（pathId 7384）的 4 波**不是动态生成，而是空壳**：四波 Wave 的 Transform `childCount` 全为 0，Battle Scene 下只有 CamLocks/Gates/Wave 1–4/No_clamber_collider，且 Gates、CamLocks 本身也没有子物体（`e-under07c`）。场景里确有 6 个普通敌人（Citadel Bat ×4、Pilgrim 03 Understore、Mite Heavy (2)，hp 25/27/25 等），但 `battleScene` 字段全为 `null`，场景也**没有任何 `BattleSceneEnemy` 组件**（`e-under07c-2`）。全场景 FSM 没有 `CreateObject`，`SpawnObjectFromGlobalPool` 只用于受击特效与破墙，没有敌人生成路径；场景里也没有 `under07_battleCompleted` 一类完成布尔，只有 3 个门通向 `Under_02/Under_07/Under_07b`。结论：这是一个**作者留下的空壳竞技场**（4 波 Waker + 阈值 1/0/1/0 + `openGatesOnEnd=1`，但没有敌人与完成标记），不是运行期刷怪场地；对照 `Under_07` 同样 4 波却有 4 个真实敌人与 `under07_battleCompleted`。

### 2. 门的真实控制者是 `Battle Gate …` + `BG Control` FSM

`BattleScene` 只保存 `gates` 指针、`gateFsms`（序列化为空）和 `openGatesOnEnd`，并发送 `BG CLOSE / BG OPEN / BG QUICK OPEN / BG QUICK CLOSE / BG OPEN PRE` 一类事件（`e-battlescene-fields`、`e-bg-gate`）。

门本体是名为 `Battle Gate <区域>` 的对象，挂 `BG Control` FSM，状态为 `Opened / Close 1 / Close 2 / Open / Quick Close / Quick Open / Destroy / Double Close / Finish Open`（`e-bg-gate`，Cog_Dancers 8 个、Belltown_Shrine 3 个）。`Gate` 脚本只是动画门（`startState/openAnim/closeAnim/onOpen/onClose`，`e-gate-fields`），在竞技场里多数时候不是战斗门。

结论：**联机过滤不能按「CLOSE/OPEN」这种通用事件名判定**，必须按对象（BG Control）与本机入场状态区分；同一个 `BG OPEN` 在 Cog_Dancers 里既用于开场也用于`GATE OPENED` 后的收尾。

### 3. 同场多控制器 8 个场景，不能按场景名合并

| 场景 | 控制器数 | 说明 |
| --- | --- | --- |
| `Memory_Coral_Tower` | 4 | Chamber 1/2/3/4，分别 8/14/14/23 波，另有 `Boss Scene` 的 `BATTLE START REFIGHT` |
| `Ant_04_mid` | 2 | 普通世界 5 波 + 黑丝世界 3 波，各有完成布尔 |
| `Ant_21` | 2 | `Battle Scene Init`（`ant21_InitBattleCompleted`）+ `Battle Scene Extra` |
| `Bone_18` | 2 | `Final Encounter` + `Black Thread World` 两套 3 波 |
| `Dust_11` | 2 | `silkFarmBattle1_complete` + `silkFarmAbyssCoresCleared` |
| `Greymoor_04` | 2 | `greymoor_04_battleCompleted` + 黑丝战斗（无布尔） |
| `Library_02` | 2 | Acolyte（6 波，`completedLibraryAcolyteBattle`）+ 主战（5 波，`completedLibraryEntryBattle`） |
| `Slab_16` | 2 | 无披风（`Battle Cloakless Scene`）与有披风（`slab_cloak_battle_completed`）两套 |

证据：`e-detail`、`e-stock`；逐场景的门与波次见 `encounters.csv`。

### 4. Boss 竞技场走 `Boss Scene` FSM，不经过 BattleScene

19 个场景存在 `Boss Scene` 控制器（27 个 FSM），典型结构：

- **Ward_02_boss**（`e-ward`）：`Init→Arena Start→First Slasher→P2 Pause→P2（Twin Slammers）→P3 Shake→Headpiece→Boss Phase 1/2/3→Death Steam→Death Explode→Silk Heart（SILK HEART APPEAR）→Battle End（`wardBossDefeated=1`）→Open Gate（`WARD TRAPDOOR OPEN`）`。**P2/P3 只切阶段，不写完成标记，也不开门。**
- **Cog_Dancers**（`e-cog`）：`Check` 读 `defeatedCogworkDancers`；未击败时 `BATTLE START→Gates Close`；`BATTLE END→Wait` 才置 `defeatedCogworkDancers=1` 并发成就 `DEFEATED_COGWORK_DANCERS`；胜利后进入升降机/捷径段（`Raise Shortcut`、`Lift`）。
- **Belltown_Shrine**（`e-shrine`）：`Sequence End` 写 `spinnerDefeated=1` + 成就 `DEFEATED_WIDOW`，随后 `Has Needolin?`：无针琴 → `Start Needolin Quest`，有 → `Already Has Needolin`。这就是 TODO 里「钟镇神殿首胜与针琴」的原生分支。
- **Coral_Judge_Arena**（`e-judge`）：靠 `CheckAlertRangeByName` + `CheckHeroPerformanceRegion` 区分 `NEEDOLIN / DO NEEDOLIN SCENE`，`Needolin Scene` 与 `Needolin Lock` 是独立流程，另发 `START GATE / BLACK THREAD GATE OPEN`，并有 `REFIGHT` 事件重战。
- **Memory_Coral_Tower**：4 个 Chamber 控制器 + `BATTLE START REFIGHT`；`defeatedCoralKing` 在 `Memory_Coral_Tower` 写。

其余竞技场（Coral_11、Dock_09、Organ_01、Shellwood_18、Shellwood_11b_Memory、Bone_East_08、Bone_East_18b、Bone_05_boss、Ant_19、Hang_17b、Slab_10b、Clover_10、Cradle_03、Bellway_Centipede_Arena）状态数与门事件已入 `encounters.csv`，阶段细节未逐个解码。

### 5. 完成布尔是「一场一标记」的主要锚点

`BattleScene.setPDBoolOnEnd` 已确认的样本：`song_04_battleCompleted`、`completedLibraryEntryBattle`、`completedLibraryAcolyteBattle`、`defeatedCoralDrillerSolo`、`defeatedRoachkeeperChef`、`DefeatedSwampShaman`、`defeatedBroodMother`、`savedPlinney`、`ant04_battleCompleted`、`completedCog10_abyssBattle`、`silkFarmBattle1_complete`、`silkFarmAbyssCoresCleared`、`hang04Battle`、`slab_cloak_battle_completed`、`greymoor_04_battleCompleted`、`under07_battleCompleted`、`aspid06_battleComplete`、`dust03_battleCompleted`、`defeatedCrowCourt` 等（`e-detail`）。无布尔的场地（如 Dock_08、Cog_05、Under_10）只能靠控制器自身 `completed` 状态判断，重进后会重打。

## 与现有实现的差异

| 项 | 原生 | 现有实现 | 判断 |
| --- | --- | --- | --- |
| 目录规模 | 59 控制器 / 49 场景 + 19 个 Boss 场景 | 4 定义 / 3 场景（Song_04、Chapel_Wanderer、Library_02 两个） | 46 个 BattleScene 场景未登记；Boss 场景完全未建模 |
| 门 | `Battle Gate …` 的 `BG Control`，控制器只发 BG 事件 | `EntityRegistry.IsLocalOnlyBarrier` 按对象类别过滤 | 过滤粒度需按「对象 + 本机入场」而非事件名 |
| 多控制器 | 8 个场景，各自有独立完成布尔 | 只有 Library_02 登记两组 | 其余 7 个场景需按控制器拆 ID |
| 阶段 Boss | 阶段切换不写标记；终局才写布尔 + 开门 | 未覆盖 | 排行榜与结算应绑最终胜利 |
| 跨房连战 | 14 个场景有 `BattleSceneEnemy` 但无控制器 | 未覆盖 | 归入暂缓，需单独一轮 |

对应 `docs/TODO.md` 第 117–139 行的遭遇战条目：本条只提供静态目录与门/终局证据，不改变任何验收勾选，也不把静态路径当成可通行验收。

## 静态推导与假设

- `derived`：`remainingEnemyToEnd` 是「剩余敌人 ≤ N 时进入下一波」的阈值，依据是字段名与 `BattleScene.enemiesToNext` 的用法（`e-battlescene-fields`）；具体比较方向未逐场实机确认。
- `derived`：`BG Control` 的 `Close 1/Close 2` 对应左右门或两段关闭，未见代码级区分。
- `inferred`：14 个只有 `BattleSceneEnemy` 的场景属于跨房连战或供其他房间控制器调用的敌人池；未见写它们的控制器。
- 明确无法静态确定的：门的 Collider2D 归属、触发盒实际范围、阶段 Spawn 的具体敌人。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查 |
| --- | --- | --- | --- | --- |
| u-under07c | Under_07c 的空壳 BattleScene 是遗留还是为某个变体预留 | `e-under07c`、`e-under07c-2` | 静态已确认四波无子物体、无 BattleSceneEnemy、无生成动作、无完成布尔；作者意图无法从数据判定 | 实机进入观察 Waker 触发后 Battle Scene 是否自禁用，并对比 `Under_07` |
| u-gate-scope | BG 门的碰撞与接收者 | `e-bg-gate` | 只到 FSM 状态层，未绑定 Collider2D | 读 Battle Gate 对象 typetree 的碰撞体与 SendEventTarget |
| u-entry-range | 各场触发盒权威身份 | `e-detail` | 只确认 Library_02 的 `Battle Start Range` | 逐场读 boxCollider2D/AlertRange |
| u-multicontroller-route | 同场双控制器是否互斥 | `e-detail` | 未见互斥条件字段 | Library_02 / Ant_21 实机分别触发 |
| u-boss-reward | Boss 奖励与永久地形变化全表 | `e-cog`、`e-ward` | 只记录可见成就/布尔/开门 | 交给 08 逐 Boss 核对 |

待决策：

- `q-boss-ledger`：阶段 Boss 的伤害榜边界（整场一榜 / 每阶段一榜 / 只在最终胜利结算）。
- `q-arena-model`：非 BattleScene 的 Boss 是否纳入通用战斗模型，还是只同步门与终局信号。
- `q-gate-filter`：BG 门重放事件的过滤粒度（本机是否入场 / 发送者+接收者 / 全部放行）。

## 待实机的最小场景

全部标记「未运行」；完整回归等功能完成后统一安排。

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| r-library02-two | Library_02 两控制器均未完成 | `Battle Start Range` | 两场各自结算、门不串场 |
| r-ward-phase | Ward_02_boss 未击败 | Arena Start | P2/P3 不写标记、不提前开门；只最终胜利开 WARD TRAPDOOR |
| r-cog-gates | Cog_Dancers 未击败 | BATTLE START | BG CLOSE 只关本机；胜利后升降机可用 |
| r-shrine-needolin | 首胜前无针琴 | Spinner 对话后 BATTLE START | `spinnerDefeated` 只写一次；针琴任务可继续 |
| r-hang04-waves | Hang_04_boss 未完成 | 原生入口 | 14 波续接与迟到入场 |

## 可复现命令与原始输出

- `scripts/silksong_encounters.py`（仓库共享，只读复用）：59 控制器基线，输出 `raw/encounters-stock.json`、`encounters-stock.log`。
- `raw/Inventory-Combat.py`：从共享索引汇总 80 个候选场景的战斗脚本、Boss FSM、门与转场。
- `raw/Extract-Encounters.py`：49 场景逐控制器解析波次子物体、HP、Gates、gateFsms、完成布尔（2 worker，12 s）。
- `raw/Inventory-BossArenas.py`：从共享索引导出 51 个 Boss FSM / 23 场景。
- `raw/Decode-Fsm.py`：按 `actionStartIndex`/`paramDataType` 解码 4 个 Boss FSM。
- `raw/Build-Results.py`：生成 `result.json`、`encounters.csv`、`gates.csv` 与哈希清单。

全部命令退出码 0；`fsm` 解码无截断；`encounters-stock` 与历史计数一致（59/45）。限制：`Read-GameIL.ps1` 不输出 metadata token，代码定位用「类型/方法/IL offset + MVID」；`ilspycmd` 未安装。
