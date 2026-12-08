# 09 · 全量 Boss 同步原语、迟入表现、交接与终局静态扫描

> 本提示词面向自动化/低成本模型设计：全程只读静态扫描，所有重型遍历、统计与校验均通过 Python 脚本完成并直接写盘，严禁向终端输出大段 typetree 或凭记忆编造结论。

---

## 0. 角色、先读资料与硬性红线

你在 `E:/projects/SilkConnect` 工作。本次任务的 `job-id` 为 `09-all-bosses-sync-primitives`。

### 必读前置资料（只读，按顺序阅读）
1. `AGENTS.md`
2. `docs/game-scan-prompts/00-COMMON.md`
3. `scripts/game-target.json`
4. `docs/game-scan-prompts/templates/RESULT.template.json` 与 `docs/game-scan-prompts/templates/REPORT.template.md`
5. 已有扫描基线（只读对照，禁止修改或覆盖）：
   - `docs/game-scan-prompts/results/05-encounters-bosses/20261130T160429Z-3c2ed91d/encounters.csv`
   - `docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/report.md`
   - `docs/game-scan-prompts/results/08-rewards-shops-crafting/20261130T161311Z-2e8d5f40/report.md`
6. 当前 SilkConnect 同步实现（只读，仅用于标注现有能力与缺口）：
   - `src/SilkConnect/Combat/WorldCombat.cs`
   - `src/SilkConnect/Combat/ReplicaPresentation.cs`
   - `src/SilkConnect/Combat/WorldAuxRuntime.cs`
   - `src/SilkConnect/Combat/VisualAssetIdentity.cs`
   - `src/SilkConnect/Combat/NativeChildOwnership.cs`
   - `src/SilkConnect/Combat/NativeBodyLease.cs`
   - `src/SilkConnect/Combat/NativeBossCatalog.cs`
   - `src/SilkConnect/Combat/NativeBossEncounter.cs`
   - `src/SilkConnect/Combat/NativeOutcomeCatalog.cs`
   - `src/SilkConnect/Combat/NativeDeathPresentation.cs`
   - `src/SilkConnect/Combat/NativeFsmCheckpoint.cs`
   - `src/SilkConnect/Combat/NativeComponentCheckpoint.cs`

### 硬性红线（违反任意一条即视为失败）
- **严禁启动或关闭游戏**，严禁调用 `Start-Debug`、`Test-*`、MCP 运行时接口或任何双端测试。
- **严禁修改** `src/`、`scripts/`、存档、插件、游戏安装目录或任何历史 `results/`。
- **严禁在终端打印整份 typetree 或大段 JSON**；脚本必须直接落盘，终端只输出进度计数、报错和校验摘要。
- **严禁凭记忆或社区百科补齐任何字段**；所有结论必须来自本机 Steam 安装实际读取结果。静态无法解析的参数、外部 `PPtr` 或运行期分支一律标为 `unknown`，并写明可复定位坐标（`bundle`、`pathId`、`object_path`、`fsm`、`state`、`action_index`）。
- **严禁在 Bash 双引号内联含 `$` 的 PowerShell 代码**；多步逻辑一律保存为 `.py` 或 `.ps1` 文件再调用。
- **严禁自行 `git commit` 或 `git add -f`**。

---

## 1. 任务目标与问题边界

《丝之歌》全游戏存在约 44–48 场 Boss 战（涵盖 `BattleScene` 包装型、独立 `Boss Scene` 控制器型、本体自驱动/野外遭遇型三类），远不止此前 05 号扫描按对象名筛选出的 19 个 `Boss Scene` 场景。

我们不仅要解决**后进房间（迟入）玩家漏视觉效果与剧情过场**的问题，还要系统性排除联机 Boss 战在**判定碰撞、权威交接、动态血量/硬直、索敌抓投、音频/BGM、世界版本错位、图鉴与奖励归属**上的隐性盲区。

本次扫描要交付三件核心资产：
1. **全量 Boss 逐场事实表（`bosses.csv`）**：穷尽发现本机所有 Boss 战，按 10 个同步维度提取静态事实。
2. **跨全部 Boss 的同步原语并集表（`primitives_union.csv`）**：自动统计每种生成、视觉、碰撞、交接、血量、音频、门控、终局原语的覆盖率与 SilkConnect 现状缺口，找出“补齐少量通用原语即可覆盖 80%+ Boss”的高杠杆点。
3. **原型模板聚类表（`archetypes.csv`）与高危风险矩阵（`high_risk_matrix.csv`）**：将全部 Boss 收敛为 5–8 个可配置原型模板，并单独标出必须谨慎处理的高危 Boss。

---

## 2. 本机环境、目录与防踩坑规范

- Steam 安装路径默认 `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong`；若环境变量 `SILKSONG_PATH` 非空则优先使用，记录实际绝对路径。
- 创建唯一 UTC `run-id`（格式 `YYYYMMDDTHHMMSSZ-<8位小写十六进制>`）：
  - 私有脚本与原始产物目录：`artifacts/game-scans/09-all-bosses-sync-primitives/<run-id>/`
  - 可入库最终交付目录：`docs/game-scan-prompts/results/09-all-bosses-sync-primitives/<run-id>/`
- 查询 Python 路径：`scripts/Get-OptionalTool.ps1 -Name 'python'`（`Available` 为真才调用其 `Path`）。
- 读取场景 bundle **必须**复用仓库 helper，禁止手写硬编码 Unity 版本：
  ```python
  import sys
  sys.path.insert(0, "scripts")
  from silksong_assets import open_scene_bundle, read_unity_version
  # 打开场景时使用 open_scene_bundle(scene_stem, game_path, load_monoscripts=True)
  ```
- 扫描 `StreamingAssets/aa/StandaloneWindows64/scenes_scenes_scenes/*.bundle` 时，进程池最多开 **`max_workers=2`**。
- 所有 `pathId` 一律序列化为**字符串**（如 `"5979"`），避免 JSON 大整数精度丢失。
- 读取 `Assembly-CSharp.dll` 使用 `scripts/Read-GameIL.ps1`（注意参数集不可混用）。
- 若上下文长度受限，可按 Step 1 → Step 2 → Step 3 → Step 4 → Step 5 分轮执行；每一步中间产物均落盘在 `artifacts/.../<run-id>/raw/`，下一轮直接读取前一步输出继续，无需重跑已完成步骤。

---

## 3. 机械执行步骤（每步保存为独立脚本并运行）

所有私有脚本保存到 `artifacts/game-scans/09-all-bosses-sync-primitives/<run-id>/scripts/`，原始输出保存到同级的 `raw/`。

### Step 1：基线核对与 `PlayerData` / CIL 参考导出（`00_baseline_and_pd.py`）
1. 读取 `scripts/game-target.json`，实测本机：
   - `globalgamemanagers` 的实际 Unity 版本（调用 `read_unity_version`）及 SHA-256；
   - `appmanifest_1030300.acf` 的 `buildid`；
   - `Hollow Knight Silksong_Data/Managed/Assembly-CSharp.dll` 的 SHA-256 与 MVID（通过 `Read-GameIL.ps1`）；
   - 计算 `baseline_match`（`true`/`false`）。
2. 调用 `scripts/Read-GameIL.ps1 -Type @('PlayerData') -Fields -Limit 2000` 导出 `PlayerData` 全字段到 `raw/playerdata_fields.txt`（核对是否触及 `-Limit` 截断；若截断则记录并分页/写说明）。
3. 从 `raw/playerdata_fields.txt` 提取所有潜在 Boss 相关布尔/状态字段（包括但不限于 `encountered*`、`defeated*`、`*Defeated*`、`*Boss*`、`spinnerDefeated`、`skullKing*`、`wardBoss*`、`*Killed*`、`EncounteredLostLace`、`EncounteredSummonedSaviour`、`encounteredSilk`、`BlueAssistantEnemyEncountered`、`roofCrab*`、`garmond*` 等），写入 `raw/pd_boss_flags.json`。
4. 用 `Read-GameIL.ps1` 记录 `DisplayBossTitle`、`EnemyDeathEffects`、`HealthManager`、`RecordJournalKill`、`RecordJournalKillV2`、`SetIsInvincible`（若存在）等关键类型的方法/字段签名到 `raw/cil_signatures.txt`，供后续对照。

### Step 2：四路召回，穷尽全部 Boss 候选（`01_discover_bosses.py`）
遍历 `scenes_scenes_scenes/` 下**全部** `*.bundle`（记录实际扫描总数与失败数，不得套用历史 590 数字），对每个场景同时执行 **4 路召回**：
- **通道 A（Boss 标题卡强信号）**：所有 `PlayMakerFSM` 中任意 state 的 `actionData.actionNames` 包含 `DisplayBossTitle` 或子串 `BossTitle` 的对象与场景。
- **通道 B（场景与控制器命名信号）**：
  - 场景名含 `_boss`、`_arena`、`Memory_`、`Cradle_`、`Cog_Dancers`、`Belltown_Shrine`、`Organ_01`、`Dust_Chef`、`Room_CrowCourt`、`Tut_03`、`Weave_03` 等；
  - 场景中存在 GameObject 名含 `Boss Scene`、`Boss Control`、`Boss` 且挂有 `PlayMakerFSM` 或 `BattleScene` 的对象；
  - 场景中存在 `AdditiveSceneLoader`（或条件加载 `*_boss` 子场景的组件/FSM），将其与对应主场景建立父子关联（如 `Bone_05` ↔ `Bone_05_boss`、`Cog_Dancers` ↔ `Cog_Dancers_boss`、`Bone_East_08` ↔ `Bone_East_08_boss_golem`、`Ward_02` ↔ `Ward_02_boss` 等）。
- **通道 C（`PlayerData` 旗标反查信号）**：Step 1 的 `pd_boss_flags.json` 中每个旗标在哪些场景的 `PlayMakerFSM`（`stringParams`/`fsmStringParams`）、`BattleScene.setPDBoolOnEnd`/`setExtraPDBoolOnEnd`、`DeactivateIfPlayerdataTrue`/`False`、`PersistentBoolItem` 中被读写。
- **通道 D（历史扫描对照信号）**：读入 `05-encounters-bosses/.../encounters.csv` 中所有 Boss 场景与 `08-rewards-shops-crafting/.../report.md` 提到的 Boss 门控奖励场景（如 `Library_13`、`Belltown_08`、`Coral_29`、`Coral_Tower_01`），确保无任何已知条目漏掉。

**去噪与归并规范：**
- 过滤纯杂兵怪、仅做状态读取的城镇 NPC/商店/成就/对话节点（如 `Bonetown` 读 `defeatedBellBeast` 的 NPC）、以及无 Boss 实体的普通杂兵 `BattleScene`。
- **所有被排除的候选必须写入 `excluded.csv`**（列：`scene`, `path_id`, `game_object`, `recall_channels`, `exclude_reason`），禁止静默删除。
- 将同一场 Boss 战的主场景与 additive 子场景合并为一条规范候选（同场有二战/强化变体或双独立 Boss 控制器时拆成两条，例如 `Library_13` 的 `Trobbio` 与 `Tormented Trobbio`），写入 `raw/boss_candidates.json`。

### Step 3：对全部 Boss 逐场抽取 10 个同步维度（`02_extract_boss_details.py`）
对 `raw/boss_candidates.json` 中的**每一个 Boss（及其关联 additive 子场景）**，完整解析场景 Transform 树、`GameObject` 组件表、`HealthManager`、`BattleScene`、全部相关 `PlayMakerFSM`（控制器 FSM、Boss 本体 FSM、门/机关 FSM、音乐/镜头 FSM、掉落/收尾 FSM），输出 `raw/boss_details.json` 与 `bosses.csv`。

每个 Boss 必须提取以下 **10 组结构化字段**（无法静态解析的参数显式标 `unknown` 并记 `unknowns`）：

#### 维度 1 · 身份与结构分类
- `boss_key`（稳定唯一 ID，如 `boss:Belltown_Shrine:Spinner`）
- `title_key`（`DisplayBossTitle` 参数中的标题键/文本；若无标题卡写 `none`，未解出参数写 `unknown`）
- `scene`（主场景）与 `additive_scenes`（附加子场景列表）
- `arch_class`（四选一：`BattleScene包装` / `独立BossScene控制器` / `本体自驱动` / `混合`）
- `controller_objects`（控制器完整 Transform 路径、`pathId`、组件/FSM 名、状态数）
- `boss_actors`（Boss 本体列表，含多体/双人 Boss：完整 Transform 路径、`pathId`、`HealthManager.hp`、`hasSpecialDeath`）

#### 维度 2 · 世界版本与场景变体（防跨幕对象树错位）
- `world_variants`：Boss 或控制器是否嵌套在 `Black Thread States`（`Normal World` / `Black Thread World`）、`Steel Soul States`、`Memory` 或条件 `AdditiveSceneLoader` 下；列出决定加载分支的 `PlayerData` 旗标。

#### 维度 3 · 入场、开场过场与门控（迟入最易漏/卡门）
- `entry_transitions`：场景所有 `TransitionPoint`（门名 → 相邻场景/落点）。
- `entry_trigger`：开场触发方式（`AlertRange` / `CheckYPosition` / `CheckHeroPerformanceRegion`(针琴) / 对话 / 物体交互 / 进场即开 / `BattleScene` 触发盒），记录对象路径与 `pathId`。
- `intro_cutscene_primitives`：开场/入场链是否包含 `RelinquishControl`、`DisplayBossTitle`、`CameraLockArea`/镜头控制、对话、BGM 启动。
- `gates_and_barriers`：所有战斗门/阻挡物完整路径、`pathId`、控制类型（`BG Control` / `Gate` / 特殊机关）、`Start Closed` 初值、关门事件名、开门事件名（如 `BG CLOSE`/`BG OPEN`/`WARD TRAPDOOR OPEN`/`GATE SPIKES DESTROY` 等），以及**是否存在额外条件反向关门 FSM**（如黑寡妇 `Battle Gate (2)` 延迟关门）。

#### 维度 4 · 视觉表现、生成、脱父与外围舞台对象（视觉层“取并集”核心）
- `spawn_actions`：控制器与 Boss 本体 FSM 中用到的全部生成/激活类 Action（区分 `SpawnObjectFromGlobalPool`、`SpawnFromPool`、`CreateObject`、`ObjectPool`、`ActivateGameObject`、`ActivateAllChildren` 等）及所在 FSM/状态。
- `detach_and_stage_objects`：
  - FSM 是否调用 `SetParent` / `DetachChildren` 等层级脱离 Action；
  - 列出**独立于 Boss `HealthManager` 子树之外、但位于 Boss 控制器子树下或被其事件驱动的舞台/攻击/环境对象**（如预置铃铛、岩浆面、背景器官、可破坏地板/天花板、独立攻击发射器）。
- `visual_components`：统计 Boss 本体子树与外围舞台子树上出现的渲染/视觉组件（`tk2dSpriteAnimator`、`Animator`、`SpriteRenderer`、`MeshRenderer`、`LineRenderer`、`TrailRenderer`、`ParticleSystem`、`SpriteFlash`、`tk2dTiledSprite`、`Light`/`Light2D`）。
- `visual_fsm_actions`：统计修改材质、贴图、颜色、动画、显隐的 PlayMaker Action（如 `SetSpriteRendererSprite`、`SetMaterial`、`SetColor`、`Tk2dPlayAnimation`、`SetMeshRenderer` 等）。

#### 维度 5 · 攻击判定、受击物理与地形碰撞（避免“看得见却不受伤/穿墙”）
- `hazard_and_attack_colliders`：Boss 子树、外围舞台对象及动态攻击物上是否挂有 `DamageHero`、`Hazard`、`Collider2D`；FSM 是否在战斗状态中动态开关 `Collider2D` / `DamageHero` / 修改 `layer` 或 `isTrigger`。
- `hurtbox_and_defense_mechanics`：是否有多部位 `HealthManager`、护盾/无敌开关（`SetIsInvincible`、`InvincibleFromDirection`、`isInvincible`）、格挡反击状态（如 `Parry`/`Counter`/`Block`）、`NonBouncer` 等特殊受击物理。
- `dynamic_terrain_colliders`：战斗中是否动态激活/关闭/移动**可站立或阻挡地形**（可破坏地板、升降平台、移动墙、陷阱门、岩浆池），记录对应对象路径与触发状态。

#### 维度 6 · 多阶段、血量缩放与硬直陷阱（防动态血量与阶段错乱）
- `phase_transitions`：列出阶段切换机制（HP 阈值、假死 `FAKE DEATH` / `Death Stagger F`、换体、召唤第二只 Boss 或杂兵波次），明确区分**中间阶段事件**与**真正终局事件**。
- `hp_scaling_hazards`：明确标记 Boss/控制器 FSM 中是否出现：
  - `SetHP` / 直接覆盖 `HealthManager.hp`（记录所在状态与是否含硬编码数值）；
  - 按**绝对血量值**（`IntCompare`/`FloatCompare` 对比固定 HP）还是按**比例**（读取初始 HP 乘系数）切阶段。
- `stun_mechanics`：是否挂有 `Stun Control` FSM 或自定义硬直/倒地控制脚本。

#### 维度 7 · 权威交接与 AI 可恢复性风险（防房主死亡后 Boss 假死/重置）
- `custom_ai_behaviours`：列出 Boss 根节点及子树上，**除** `PlayMakerFSM`、`HealthManager`、`DamageHero`、标准 Unity 物理/渲染/音频组件、`tk2d*` 之外，挂载的全部 `Assembly-CSharp` 自定义 `MonoBehaviour` 脚本名（重点识别 C#/协程驱动 AI 或自定义攻击控制器）。
- `critical_fsm_vars`：列出控制器与 Boss 本体 FSM 中影响交接续战的关键变量（阶段/次数类 `intVariables`/`boolVariables` 如 `Phase`/`Binds`/`Fake Dead`，以及引用场景/池中对象的 `gameObjectVariables`）。

#### 维度 8 · 索敌（仇恨）与战斗中抓投/控人风险
- `targeting_primitives`：列出 FSM/组件中指向主角的索敌 Action 或脚本（如 `GetHero`、`FaceObject`、`ChaseObject`、`CheckYPosition`、`FindGameObject` 等）。
- `midfight_control_locks`：标记**战斗进行中**（非开场、非终局过场）是否出现 `RelinquishControl`、强制束缚/抓取/推拉主角或 `ApplyCaptured` 一类动作及所在状态。

#### 维度 9 · 音频预警、全局特效与 BGM 生命周期
- `audio_and_bgm_primitives`：列出音效与 BGM 相关 Action/独立 FSM（`PlayAudioEvent`、`AudioPlayRandomVoiceFromTable`、`AudioPlayerOneShot`、`TransitionToAudioSnapshot`、`Music` 控制、独立 `Music End` FSM 等）。
- `global_fx_primitives`：列出相机震动（`BigShake`/`CameraShake`）、时间缩放（`SetTimeScale`/`HitFreeze`/`FreezeMoment`）、屏幕淡入淡出（`Fade`/`ScreenFader`）等全局表现 Action。

#### 维度 10 · 终局、战后过场、图鉴、奖励与重访/重开
- `completion_anchor`：真正终结的唯一判定点（场景、对象路径、FSM、状态名、写入的 `PlayerData` 完成布尔；若是 `HealthManager.Die` 尸体自结算或仅触发结局无 `defeated*` 布尔则显式说明）。
- `death_and_outro_flow`：是否走标准 `EnemyDeathEffects`、是否生成独立尸体对象、是否广播终局事件（如 `BATTLE END`/`Death Broadcast`）、是否含战后过场动画。
- `journal_anchor`：图鉴击杀记录点（标准 `HealthManager`/`EnemyDeathEffects` 自动记，还是在 FSM 特定状态显式调用 `RecordJournalKill`/`RecordJournalKillV2`/`CompleteJournalRecord*`）。
- `rewards_and_drops`：丝之心（`SILK HEART APPEAR`）、世界拾取物（`CollectableItemPickup`）、原生 `PD Bool + COLLECT` 拾取物、能力授予、成就、或战后永久地形/交通/附加场景切换（如 `AdditiveSceneLoader` 切换、升降机/捷径）。
- `per_player_aftermath`：战后是否要求**每位玩家本机单独交互**（如多次 Bind、弹针琴、对话、捡取核心/工具）才能拿到完整进度。
- `post_battle_transition`：战后是否调用 `BeginSceneTransition` / `ChangeToScene`（如进/出 `Memory_*`、自动切场景、进入结局/第三幕 `StartBlackThreadWorld`）。
- `revisit_and_refight`：已击败重访分支（如 `Defeated` 状态）或重战分支（如 `REFIGHT`）。
- `silkconnect_gaps`：对照第 0 节读到的 SilkConnect 当前代码，列出该 Boss **已有通用机制覆盖项** vs **当前缺失项**。

### Step 4：自动聚合“原语并集”、“原型模板”与“高危矩阵”（`03_aggregate_union.py`）
由脚本直接基于 `raw/boss_details.json` 计算生成，禁止手工估数：
1. **`primitives_union.csv`（全量原语并集与覆盖率表）**
   - 列：`category`, `primitive`, `boss_count`, `total_bosses`, `coverage_pct`, `silkconnect_status` (`supported`/`partial`/`missing`), `affects_late_join` (`yes`/`no`), `affects_handoff` (`yes`/`no`), `sample_bosses`
   - `category` 覆盖：`spawn_action`、`detach_and_stage`、`visual_component`、`visual_fsm_action`、`collision_and_defense`、`terrain_change`、`hp_and_phase`、`custom_ai_script`、`targeting_and_grab`、`audio_and_global_fx`、`entry_trigger`、`gate_signal`、`outcome_and_reward`、`journal_and_transition`。
   - 按 `category` 内 `boss_count` 降序排列。
2. **`archetypes.csv`（Boss 原型模板聚类表）**
   - 按「架构类 × 门控模式 × 终局/过场模式」将全部 Boss 归并成 **5–8 个可复用原型**。
   - 列：`archetype_id`, `name`, `boss_count`, `members`, `shared_sync_pattern`, `required_config_fields`, `main_risks`, `recommended_test_samples`（每组推选 1–2 个最具代表性的 Boss）。
3. **`high_risk_matrix.csv`（高危 Boss 专项清单）**
   - 自动筛选并标记触发以下任一高危标签的 Boss：
     - `H1_SetHP_Or_AbsThreshold`（含 `SetHP` 或绝对血量阈值）
     - `H2_CustomCSharpAI`（挂有自定义 C# AI/协程脚本）
     - `H3_MidfightControlLock`（战斗中途抓投/锁操作）
     - `H4_WorldVariantTree`（`Black Thread` / `Steel Soul` / 条件附加场景双树）
     - `H5_PerPlayerAftermath`（需每名玩家本机单独 Bind/交互/转场）
     - `H6_NonStandardGateOrTerrain`（非 `BG Control` 门、反向关门或动态地形碰撞）
     - `H7_ExplicitJournalOrTransition`（非标准图鉴写入点或战后强制 `BeginSceneTransition`）
     - `H8_StageObjectsOutsideHealthRoot`（控制器驱动了脱离 Boss `HealthManager` 子树的攻击/舞台对象）

### Step 5：自检与合规校验（`04_validate.py`）
在输出最终结果前必须运行校验脚本并全部通过（退出码 0）：
1. `result.json` 可合法解析，符合 `templates/RESULT.template.json` 顶级结构。
2. `bosses.csv`、`primitives_union.csv`、`archetypes.csv`、`high_risk_matrix.csv`、`excluded.csv` 均非空、编码 UTF-8、无列错位。
3. 覆盖率闭环：`coverage.candidates_discovered == processed + failed + deferred`；若存在解析失败、截断或未解出动作参数，`coverage.complete` 必须设为 `false` 并在 `failures`/`limits`/`unknowns` 明示。
4. `bosses.csv` 每条记录均有非空 `scene` 与 `evidence_ids`，且每个 `evidence_id` 都能在 `result.json.evidence` 中命中真实对象坐标与输入文件 SHA-256。
5. `docs/game-scan-prompts/results/09-all-bosses-sync-primitives/<run-id>/` 中不包含任何大段 raw typetree、DLL 或二进制资产。
6. 执行 `git status --short` 确认未修改任何 `src/`、`scripts/` 或其他扫描任务目录。

---

## 4. 最终交付物与报告必答内容

全部交付至 `docs/game-scan-prompts/results/09-all-bosses-sync-primitives/<run-id>/`：
1. `bosses.csv`
2. `primitives_union.csv`
3. `archetypes.csv`
4. `high_risk_matrix.csv`
5. `excluded.csv`
6. `result.json`
7. `report.md`

`report.md` 必须按 `templates/REPORT.template.md` 组织，并明确回答以下 5 个问题：
1. **本机实测全景**：一共扫描了多少个场景 bundle，发现多少场 Boss 战，按 4 种架构分类各自多少场；与 `PlayerData` Boss 旗标清单逐项对账，有无“有旗标无场景”或“有场景无旗标”的差异项。
2. **通用底座取并集的最高收益清单（Top Missing Primitives）**：分「视觉/生成/外围舞台」「判定/物理/地形」「交接/C# AI」「血量/硬直」「音频/BGM」「终局/图鉴/奖励」6 组，列出排名前列的缺失原语，并给出数据支撑（补齐这几项通用原语后可覆盖多少场 / 百分之多少的 Boss）。
3. **原型模板收敛方案**：全游戏 Boss 可归为哪 5–8 个模板，每个模板最少需要配置哪些数据字段即可接入，不再写单 Boss C# 特判。
4. **高危 Boss 预警**：哪些 Boss 触发了 `H1–H8` 多项高危标记，迟入或交接时最容易踩什么坑，哪些不能自动套用通用广播逻辑。
5. **未知项与下一步最小实机抽样**：列出静态无法确定的问题（动态运行时生成物、外部 `PPtr`、具体触发盒几何范围、C# 脚本内部状态流转等），按原型给出 6–8 个优先级最高的待实机观察样本（全部标记 `status=not_run`，不跑实机）。

### 最终回复格式
完成后仅需向用户汇报：
- 交付目录与 `report.md` / `result.json` 的绝对路径；
- 本机基线是否匹配、实测 Boss 总数与按架构分类计数；
- Top 5 最高覆盖率的缺失通用原语（附占比）；
- 原型聚类数量与高危 Boss 数量；
- 扫描失败项、截断项与主要未知项。
