# 10c-bosses · Boss 遭遇、阶段与终局静态扫描报告

- **run-id**：`20261212T041705Z-10c`
- **扫描时间（UTC）**：`2026-12-12T04:17:05Z` 起
- **范围**：纯静态扫描；运行时未执行（`runtime_status=not_run`）。未启动游戏，未调用 `Start-Debug`/`Test-RoomSuite`/MCP 运行时入口，未修改游戏、存档、插件、生产源码或共享脚本，未执行 git add/commit。
- **本轮仓库资料/脚本身份**：见 `result.json` 的 `repository_inputs`；`AGENTS.md`、`00-COMMON.md`、`10-DLC-COVERAGE-SCAN.md`、报告/JSON 模板、`docs/TODO.md`、`docs/DEVELOPMENT.md`、`scripts/game-target.json`、09/05/10b/10a 基线表与脚本的 SHA-256 均已记录。
- **result.json**：`docs/game-scan-prompts/results/10c-bosses/20261212T041705Z-10c/result.json`
- **派生表**：`bosses.csv`（55 数据行）、`boss-phases.csv`（75 数据行）
- **raw 目录（本地、Git 忽略）**：`artifacts/game-scans/10c-bosses/20261212T041705Z-10c/`

## 目标与输入身份

本轮实测身份与分派提示一致。旧版用于 47 场基线，新版是 `target`。

| 项目 | 旧版（baseline_target） | 新版（target） |
| --- | --- | --- |
| 游戏路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000`（branch `release-1`） | `33339`（branch `release-1`） |
| PlayerSettings 版本字符串（实测） | `1.0.30000` | `1.1.33339` |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| Unity | `6000.0.50f1-uum-100966-branch1` | `6000.0.61f1` |
| scene bundle 数 | `590` | `662` |
| Steam build | `22479045`（`scripts/game-target.json` 基线，未重读旧 appmanifest） | `27278562`（`appmanifest_1030300.acf`） |
| `baseline_match` | `true` | `false` |

身份证据：`10c:e0001`、`10c:e0002`；索引复用证据 `10c:e0003`、`10c:e0004`。两版 Unity 版本与 sceneCount 由 10b 的只读 SQLite 索引 `meta` 核对，索引 SHA-256 与任务给定值一致；pathId 不跨版本稳定，本报告所有新版定位均按 1.1.33339 的 bundle typetree 重新取得。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | ---: | ---: | ---: | ---: | --- |
| 旧版 47 场正式 Boss（按 `boss_key` 稳定基线） | 47 | 47 | 0 | 0 | `complete=false`：45 场确认未变，2 场仅任务锚点未复解（`10c:u0007`）；47/47 场景存在且核心控制器匹配 |
| 旧版 47 场展开的 53 个场景签名 | 53 | 53 | 0 | 0 | 索引级 scripts/fsms/flags 签名 100% 相同（`10c:e0005`） |
| 新版 DLC Boss 候选（正式 8 + 波次竞技场 6） | 14 | 13 | 0 | 1 | `complete=false`：`Bay_Armada` 完成锚点缺失暂缓（`10c:u0001`） |
| 新版 DLC 正式 Boss 记录 | 8 | 7 | 0 | 1 | 7 条追到终局；Blue Whale 仅追到 journal（`10c:u0002`） |
| 复用外部 corpsePrefab / patch bundle | 9 | 9 | 0 | 0 | 全部读到目标 FSM 与布尔写入 |

覆盖口径：`candidates = processed + failed + deferred`；新版主口径 14 = 13 + 0 + 1。`records_emitted=130` 为 `bosses.csv` 55 数据行 + `boss-phases.csv` 75 数据行，不等于候选数，已在 `result.json` 说明。历史 590/47 数量只作基线，不用于本轮计数。

候选枚举方法：
1. 用 09 `bosses.csv` 的 47 个 `boss_key`，展开 53 个主场景/附加场景；在 10b 新版索引中按 `(game_object, fsm_name, states)`、脚本组件多重集和持久 flag 集与旧版比较（`10c:e0005`），再逐场景用新版 bundle typetree 复核 HealthManager、EDE、BattleScene 和完成 flag。
2. 新版 DLC：在 662 场景索引中取 71 个 `Bay_*` 场景，按 `BattleScene`、`Boss Scene` FSM、`DisplayBossTitle` action、高 HP/`hasSpecialDeath` HealthManager、`EnemyDeathEffectsRegular.setPlayerDataBool`、外部 `corpsePrefab` 六路召回；再对 15 个候选场景与 53 个基线场景做私有 typetree 抽取（`extract_scenes.py`，2 worker，0 解析错误）。

## 新版 DLC Boss 结论（新增）

| stable_id | 场景 | 标题键 | HP / 阶段阈值 | 真实终局锚点 | 出口 / 复战 |
| --- | --- | --- | --- | --- | --- |
| `boss:Bay_01_boss:BayPirateBossAssault` | `Bay_01_boss`（additive `Bay_01`） | `BAY_PIRATE_BOSS` | 400；P2 80%、P3 50%；Final `SetHP 1600` | `defeatedBayTownAssault=1`（Bay Defeat NPC `Control:End`，`10c:e0008`） | additive 卸载回 `Bay_01`；Final/首次分支未判定 |
| `boss:Bay_Treasure_Island:BayPirateBossAssaultVariant` | `Bay_Treasure_Island` | `BAY_PIRATE_BOSS` | 400；P2 80%、P3 50%；Final `SetHP 1600` | 同一 `defeatedBayTownAssault=1`（`10c:e0011`） | `bot_sub -> Bay_Submersible/top1`、fast travel |
| `boss:Bay_Cave_10:BlueAngel` | `Bay_Cave_10` | `BAY_BLUE_ANGEL` | 1750；P2 75%、P3 50%、P4 30%、Final Floor 20% | 外部 `Corpse Blue Angel` `Death:Achievement -> defeatedBlueAngel=1`（`10c:e0013`） | `right1 -> Bay_Cave_12/left2`；无 refight FSM |
| `boss:Bay_Island_Basement_boss:BlueWhale` | `Bay_Island_Basement_boss`（additive `Bay_Island_Basement`） | `BAY_BLUE_WHALE` / `_BC` | 950；P2 50% | 仅 `RecordJournalKillV2`（`Death Explode`，`10c:e0017`）；未找到 `defeated*` 布尔 | additive；`START ESCAPE` 后卸载（断点） |
| `boss:Bay_Island_Pillars:BayGullBoss` | `Bay_Island_Pillars` | `BAY_GULL_BOSS` | 1000；P2 80%、P3 55%、P4 30% | 外部 `Corpse Bay Gull Huge` `New Death:Blow -> defeatedBayGull=1`（`10c:e0021`） | `bot_sub -> Bay_Submersible/top1`、fast travel；无 refight |
| `boss:Bay_Cave_11:KelpPirateCrew` | `Bay_Cave_11` | `BAY_PIRATE_KELP` | 1100；P2 96.5%、P3 50% | `BattleScene(259).setPDBoolOnEnd = defeatedKelpPirateCrew`（`10c:e0024`） | `left1 -> Bay_Cave_02/right1` |
| `boss:Bay_Fort_08:KelpPirate` | `Bay_Fort_08` | `BAY_PIRATE_KELP` | 170；P2 96.5%、P3 50% | `BattleScene(187).setPDBoolOnEnd = bayFort08_battleCompleted`（`10c:e0026`） | `top1/left1/bot1` 三向出口 |
| `boss:Bay_Armada:KelpPiratePair` | `Bay_Armada` | `BAY_PIRATE_KELP` ×2 | 170 ×2；P2 96.5%、P3 50% | **未找到**：两个 `BattleScene` 的 `setPDBoolOnEnd` 为空，场景无 `defeated*` 写入（`10c:e0028`，暂缓） | `bot2 -> Bay_Ship_01/top1`、`bot_sub`、fast travel |

关键新发现：

1. **Bay Pirate Boss 的终局不是 BattleScene 旗标。** `Bay_01_boss` 的 `BattleScene(7412)` 的 `setPDBoolOnEnd` 为空；真正终局由 `Bay Defeat NPC` FSM `Control:End` 写 `defeatedBayTownAssault`，同时写 `BayTownAssaultIsActive=0`。`Bay_Treasure_Island` 有一份同模板副本（`10c:e0011`），两条记录共享完成布尔，需在实现层决定世界变体去重（`10c:u0003`、`10c:u0009`）。
2. **Blue Angel 的终局在外部 corpsePrefab。** `Bay_Cave_10` 场景内只写 `encounteredBlueAngel`；`localpoolprefabs_assets_areabay.bundle` 的 `Corpse Blue Angel` `Death:Achievement` 写 `defeatedBlueAngel=1` 并 `RecordJournalKillV2`。这与 09 的 `corpse_prefab_fsm` 高危盲区同类，且场景加载会读 `defeatedBlueAngel` 关闭盐水位竞技场（`10c:e0013`）。
3. **Blue Whale 只有 journal 终局。** `Bay_Island_Basement_boss` 的 `Control(2070)` 在 `Death Explode` 调 `RecordJournalKillV2`，EDE 的 `setPlayerDataBool` 为空、`corpsePrefab` 为 0；additive 场景无 TransitionPoint，`Death Explode` 仅发 `START ESCAPE`。loader 条件 `BaySubmersibleDidFirstTravel=false` 表明它是一次性首航遭遇，不是可复战 Boss（`10c:e0019`、`10c:u0002`）。
4. **Bay Gull Boss 的终局也在外部 corpsePrefab。** `enemycorpsespatch_assets_areabay.bundle` 的 `Corpse Bay Gull Huge` `New Death:Blow` 写 `defeatedBayGull=1`；场景控制器不读该布尔，复战/再出现条件未判定（`10c:e0021`、`10c:u0004`）。
5. **Kelp Pirate 是同模板多场景变体。** `Bay_Cave_11`、`Bay_Fort_08`、`Bay_Armada` 共用 `BAY_PIRATE_KELP` 标题与 `Control` 模板，阶段阈值都是 96.5%/50%，但完成旗标分别为 `defeatedKelpPirateCrew`、`bayFort08_battleCompleted`、无。`Bay_Armada` 有两个控制器（650/657）与两个空 BattleScene 旗标，暂列为完成锚点断点（`10c:e0028`、`10c:u0001`）。
6. **DLC 加载入口。** `Bay_01` 的 `invasion loader`（pathId 17632）在 `defeatedBayTownAssault=false & UnlockedBaySubmersible=true & completedMemory_seafarer=true` 时加载 `Bay_01_boss`；`Bay_Island_Basement` 的 `Boss Scene Loader`（pathId 17642）在 `BaySubmersibleDidFirstTravel=false` 时加载 `Bay_Island_Basement_boss`（引用 `10b:e0021`）。

## 旧版 47 场逐项匹配

`bosses.csv` 的 47 条基线行保留 09 的 `boss_key` 作为稳定 ID，并追加新版复核：

- **45/47 确认未变**：53 个场景的索引级 FSM 状态集、脚本组件多重集、持久 flag 集与旧版完全相同（`10c:e0005`）；新版 HealthManager HP 与 09 `boss_hp` 对得上；完成锚点在下列位置重新定位：
  - 场景 FSM/EDE/外部 corpsePrefab 三类，逐条见 `bosses.csv` 的 `evidence_ids` 与 `result.json` 的 `10c:e0030`–`10c:e0076`。
  - 本轮逐包复核了 8 个外部 corpse/patch bundle；09 标注的外部 `corpsePrefab`/EDE 依赖在新版对应场景或预制体中仍可见，典型：`skullKingDefeated`（`10c:e0006`）、`defeatedCloverDancers`、`defeatedSeth`、`defeatedAntQueen`、`defeatedSongChevalierBoss`、`defeatedGreyWarrior`、`defeatedFlowerQueen`。
  - “确认未变”指 Boss 遭遇核心（场景存在、控制器/FSM 签名、HP、完成锚点）；新版给部分旧 Boss 增加了非 Boss 组件（例如 `bone_05_boss` 的 `SeafarerHookSkipBoxSnap`），未逐字段纳入本结论。
- **2/47 未判定（仅完成任务锚点，不表示 Boss 变更）**：
  - `boss:peak_07:Pinstress`：09 锚点为 `quest:peak_07`，新版以 Quest 对象引用而非字面量保存，本轮未解析新版 Quest 资产。
  - `boss:bone_steel_servant:AbyssMass`：同上，`quest:bone_steel_servant`。
- **0 场移除**：47 个 `boss_key` 的主场景与 additive 场景在 662 场景索引中全部存在。
- **0 场结构变更**：索引签名全部相同；但这只是结构级证据，不代表 590 个同名 bundle 字节未变（10b 已记录全部 bundle 哈希变化）。

基线完成机制对照：`completion_mechanisms.csv` 的 6 类（`fsm_flag_write`、`corpse_prefab_fsm`、`ede_set_pd_bool`、`battlescene_end_flag`、`ending_cutscene`、`quest_or_unlock`）在新版 47 场中均仍可找到对应写入点；`completion_mechanisms.csv` 的 47 行与 `bosses.csv` 的 `completion_flags` 逐行一致，唯一未复解的是两个 Quest 锚点（`10c:u0007`）。

## 阶段与终局细节

`boss-phases.csv` 对新 DLC Boss 给出逐阶段行；旧版 47 场给出每场 1 行汇总行（`phase_count` 来自 09 `phase_transitions` 的显式 Phase/P2/P3/Rage/Final 标记），并明确标注“本轮未重新提取 HP 阈值”。新 DLC 的阈值全部来自新版 typetree 的 `MultiplyIntByFloat`/`CompareHPBool`/`SetHP`：

- Blue Angel：`Max HP=GetHP(1750)`；`P2=0.75*Max`、`P3=0.5*Max`、`P4=0.3*Max`、`Final Floor=0.2*Max`；`Phase Check` 用 `CompareHPBool` 读四个阈值。
- Bay Pirate Boss：`HP=400`；`P2 HP=0.8*HP`、`P3 HP=0.5*HP`；`P2 Roar` 写 `Phase=2`，`P3 Roar` 写 `Phase=3`；`Final Idle` 写 `SetHP=1600`。
- Blue Whale：`HP=950`；`P2 HP=0.5*HP`。
- Bay Gull Boss：`HP=1000`；`P2=0.8*HP`、`P3=0.55*HP`、`P4=0.3*HP`。
- Kelp Pirate：`HP=1100`（Cave_11）/`170`（Fort_08、Armada）；`P2=0.965*HP`、`P3=0.5*HP`。

**只用于当前演出的事件**（不应在迟入/交接时重放）：`BOSS DEFEATED`、`BOSS ROAR`、`PIRATES DEPART`、`START ESCAPE`、`SALT WATER START/STOP`、`GULL SMASH START/END`、`BOSS CHAMBER ENTERED`、`ARMADA ENTRY`。这些是 `SendEventToRegister`/`SendEventByName` 的瞬时事件；持久状态应只取 `defeated*`/`encountered*` 布尔、journal 记录、`bayPirateBossDefeated_posX` 变量和 `BayTownAssaultIsActive`。

### Boss 舞台附属物 → 10e 稳定对象类型（只读交叉引用）

E 表：`E:/projects/SilkConnect/docs/game-scan-prompts/results/10e-world-objects/20261212T041708Z-10e/object-types.csv`（E-T01…E-T55）及同目录 `object-instances.csv`。下表只把 C 已确认 Boss 场景中、10e 实例表明确登记的舞台对象/附着物接上；不展开 E 的行为、伤害或生命周期。普通杂兵不因“出现在 Boss 场景”而自动算作 Boss 附属物。

| C Boss stable_id | C 场景 | E stable_id | 对应对象/舞台物 | 依据 |
| --- | --- | --- | --- | --- |
| `boss:Bay_01_boss:BayPirateBossAssault` | `Bay_01_boss` | `E-T01`、`E-T02` | Bay Pirate Cannon、Bay Pirate Hookshot | 10e:i0001、10e:i0018；C `10c:e0007` |
| `boss:Bay_Treasure_Island:BayPirateBossAssaultVariant` | `Bay_Treasure_Island` | 未在 C 证据中定位 | C 场景索引有 Bay Pirate Cannon A/B 名称，但 10e `object-instances` 未把该场景归入 E-T01；E-T23/E-T31 只是水域/飞艇部件，未证明为 Boss 专属附属物 | C `10c:e0011`；10e 实例表无匹配 |
| `boss:Bay_Cave_10:BlueAngel` | `Bay_Cave_10` | `E-T15`、`E-T23` | Blue Angel + Blue Angel Bubble；SaltWater/SurfaceWaterRegion | 10e:i0116、10e:i0167；C `10c:e0012` |
| `boss:Bay_Island_Basement_boss:BlueWhale` | `Bay_Island_Basement_boss` | `E-T20`、`E-T27` | LifebloodVinePustule；ParticleCollisionDamageHero | 10e:i0140、10e:i0227；C `10c:e0016` |
| `boss:Bay_Island_Pillars:BayGullBoss` | `Bay_Island_Pillars` | 未在 C 证据中定位 | 10e `E-T06` 是 Bay Gull Small/Large 普通敌人，未证明为 Boss 专属附属物；E-T23/E-T24 是环境水域 | C `10c:e0020` |
| `boss:Bay_Cave_11:KelpPirateCrew` | `Bay_Cave_11` | `E-T18`、`E-T19`、`E-T23` | BounceBubble（bay_bubble_plant）、TouchBreak 海藻、SaltWater | 10e:i0130、10e:i0138、10e:i0168；C `10c:e0024` |
| `boss:Bay_Fort_08:KelpPirate` | `Bay_Fort_08` | `E-T01`、`E-T02`、`E-T05` | Bay Pirate Cannon、Hookshot、Hulk | 10e:i0008、10e:i0025、10e:i0056；C `10c:e0026` |
| `boss:Bay_Armada:KelpPiratePair` | `Bay_Armada` | `E-T01`、`E-T02`、`E-T03`、`E-T04`、`E-T05`、`E-T30`、`E-T31` | Pirate Cannon/Hookshot/Bomber/Crab/Hulk；AirshipControl/HazardRespawnRestore | 10e:i0002、i0019、i0036、i0044、i0055、i0240、i0242；C `10c:e0028` |

映射统计：6 个 Boss 记录共 19 个 E-T 映射（去重后 E-T01–E-T05、E-T15、E-T18–E-T20、E-T23、E-T27、E-T30、E-T31 共 13 个类型）；2 个 Boss 项（Bay_Treasure_Island 变体、Bay_Island_Pillars 的 Bay Gull Boss）无法在 C 证据中确认 Boss 专属 E 类型，已明确写“未在 C 证据中定位”。

## 与现有实现的差异

本轮只做静态对照，不修改功能。可直接用于实现的结论：

- **终局写入点不能只依赖场景 FSM**：Blue Angel、Bay Gull Boss 的 `defeated*` 都在外部 corpsePrefab；Blue Whale 只有 journal。现有 `NativeDeathPresentation` 若压制副本端 corpse FSM，会同时漏写 `defeatedBlueAngel`/`defeatedBayGull`（与 09 的 `corpse_prefab_fsm` 高危盲区同类）。
- **新增 DLC Boss 目录需要 8 个记录/7 个可确认终局**：`Bay_01_boss`、`Bay_Treasure_Island`、`Bay_Cave_10`、`Bay_Island_Basement_boss`、`Bay_Island_Pillars`、`Bay_Cave_11`、`Bay_Fort_08`、`Bay_Armada`；其中 `Bay_Armada` 只确认了控制器与波次，完成锚点缺失。
- **additive 入口不可忽略**：`Bay_01_boss` 与 `Bay_Island_Basement_boss` 没有 TransitionPoint，只有 `SceneAdditiveLoadConditional` 的 loader 条件；按房间/入口建目录时需把 additive 子场景算作独立遭遇，但房间图仍引用父场景。
- **复战路径**：旧版 47 场中 09 已标注的 refight 状态仍存在；新 DLC 仅 Bay Pirate Boss 有 `Final` 分支，其余 7 条未发现 refight/refight setup FSM（见 `10c:u0004`）。

## 静态推导与假设

- `10c:e0005` 是 `derived`：索引签名相同只能说明 FSM 状态名/脚本组件/持久 flag 集一致，不能证明对象字段、碰撞体、动画或本地化文本一致。
- `10c:e0010`/`10c:e0019` 中的 additive loader 条件来自 10b 的 1.1.33339 证据（`10b:e0021`），本轮未重复打开父场景的 `SceneAdditiveLoadConditional`；引用已标注跨任务。
- `boss-phases.csv` 旧版行的 `phase_count` 是启发式计数（显式 Phase/P2/P3/Rage/Final 状态），不是完整阶段机；阈值列明确为“未重新提取”。
- Blue Whale 的 `BAY_BLUE_WHALE_BC` 可能是 Backer/变体标题键；未读本地化表，不能确定最终显示名。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| `10c:u0001` | Bay_Armada 两个 Kelp Pirate 的持久完成锚点 | `10c:e0028` | 两个 BattleScene 旗标为空，场景 FSM/EDE 无 `defeated*` | 查 `Bay_Ship_01`/`Bay_Submersible` 的 Armada FSM 或实机打完对比存档 |
| `10c:u0002` | Blue Whale 是否有 journal 之外的持久布尔/明确出口 | `10c:e0017`、`10c:e0019` | 只有 `RecordJournalKillV2`；additive 无 TransitionPoint | 查 `Bay_Island_Basement_03` 与 `BaySubmersibleDidFirstTravel` 写入 |
| `10c:u0003` | Bay Pirate Boss 首次击败与 Final/Refight 分支 | `10c:e0007`、`10c:e0009` | 同一 Control 有 Bay/Final 两套死亡；Final Idle `SetHP=1600` | 读 `Control(7603)` 与 Bay Defeat NPC 的完整状态转移 |
| `10c:u0004` | Bay Gull Boss 复战路径与 `defeatedBayGull` 读取 | `10c:e0021`、`10c:e0023` | 场景控制器不读该布尔，只有外部 corpse 写 | 查 gull spawn/DeactivateIfPlayerdata 组件 |
| `10c:u0005` | 新增 Boss 标题本地化文本 | `10c:e0007`、`10c:e0012`、`10c:e0016`、`10c:e0020` | 仅取得标题键 | 读本地化资产 |
| `10c:u0006` | Bay_Fort_04/12、Bay_Island_Test、Bay_Raft、Bay_Ship_06/08 是否 Boss | `10c:e0005` | 只有 BattleScene，无标题/Boss Scene | 交 10d-encounters 按波次表处理 |
| `10c:u0007` | Pinstress / Abyss Mass 新版 Quest 锚点 | `10c:e0005` | Quest 对象引用未解析 | 读新版 Quest 资产 |
| `10c:u0008` | Hunter Queen `defeatedAntQueenAfterRedMemory` 写入点 | `10c:e0006` | 新版场景/预制体未找到字面量 | 查 Red Memory 变体 |
| `10c:u0009` | Kelp Pirate 多场景是否共享同步 ID | `10c:e0024`、`10c:e0026`、`10c:e0028` | 同模板不同完成旗标 | 实现层按场景或按 boss 身份决策 |
| `10c:u0010` | 新 Boss 物理门/触发盒/相机锁几何 | `10c:e0007` 等 | 只记录引用，未读碰撞体 | 按 gate 条目读 BoxCollider2D/CameraLockArea |

待决策问题：`10c:q0001`（Kelp Pirate 同步 ID 粒度）、`10c:q0002`（Blue Whale 是否补写进度布尔），见 `result.json`。

## 待实机的最小场景

`10c:rt0001`（`not_run`）：Host 读档到 `Bay_Cave_12`，Guest 同房间；Host 走 `Bay_Cave_12/left2 -> Bay_Cave_10/right1` 原生入口；确认 `BAY_BLUE_ANGEL` 标题、75%/50%/30%/20% 阶段切换、Host 击杀后 `defeatedBlueAngel` 写入、Guest 迟到时竞技场已关闭、从 `right1 -> Bay_Cave_12/left2` 正常离开。预期通过标准：两端 Boss 阶段一致、终局只写一次、迟入端不重刷 Boss。完整全套回归留到功能完成后。

## 可复现命令与原始输出

私有脚本位于 `artifacts/game-scans/10c-bosses/20261212T041705Z-10c/scripts/`：

- `Get-AssemblyIdentity.ps1`：用旧版 `BepInEx/core/Mono.Cecil.dll` 读两版 Assembly-CSharp 的 SHA-256/MVID；输出 `raw/assembly-identity.jsonl`。
- `extract_scenes.py <scene-list> <game-path> <out-dir> 2`：读场景 typetree，抽取 HealthManager/EDE/BattleScene/FSM（含 action 参数与变量）；输出 `raw/new-bay/*.json`、`raw/new-47/*.json`。
- `resolve_corpse.py <game-path> <out.json> <CAB|pathId>...`：在 AA bundle 中定位外部 corpsePrefab 并抽 FSM；输出 `raw/corpse-resolve.json`、`raw/gull-corpse.json`。
- `build_outputs.py`：生成 `bosses.csv`、`boss-phases.csv`。
- `build_result.py`：生成 `result.json`。

关键 raw 文件与哈希见 `result.json.raw_manifest`；命令参数、退出码与输出路径见 `commands`。所有命令均为只读；未启动游戏。
