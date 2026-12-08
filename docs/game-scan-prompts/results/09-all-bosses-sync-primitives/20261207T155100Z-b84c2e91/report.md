# 09-all-bosses-sync-primitives · 全量 Boss 同步原语、迟入表现、交接与终局静态扫描报告（精修完整版）

- **run-id**：`20261207T155100Z-b84c2e91`（在基线运行 `20261207T151646Z-acc52732` 的 590 场景四路召回基础上完成全量 10 维重抽、外部 `corpsePrefab` 解析、启发式纠偏与 SilkConnect 源码对账；未覆盖历史 run）
- **扫描时间（UTC）**：`2026-12-07T15:51:00Z` – `2026-12-07T16:03:36Z`
- **范围**：静态扫描；运行时未执行（`runtime_status=not_run`）
- **本轮仓库资料/脚本身份**：见 `result.json.repository_inputs`（`AGENTS.md`、`00-COMMON.md`、`09-ALL-BOSSES-SYNC-PRIMITIVES.md`、模板、05/06/08 基线、上一轮报告、15 个 `Combat`/`Targeting`/`Scaling` 源文件）
- **result.json**：`docs/game-scan-prompts/results/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/result.json`
- **交付 CSV（6 张）**：`bosses.csv`、`primitives_union.csv`、`archetypes.csv`、`high_risk_matrix.csv`、`completion_mechanisms.csv`、`excluded.csv`
- **raw 目录（本地、Git 忽略）**：`artifacts/game-scans/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/`
- **校验**：`_validation.json`，**10/10 项全部通过（0 失败）**；未改动任何 `src/`、`scripts/`、`tests/` 或历史扫描结果

---

## 目标与输入身份

| 项 | 值 | 来源 |
| --- | --- | --- |
| 安装路径 | `E:\SteamLibrary\steamapps\common\Hollow Knight Silksong` | 本地 Steam 默认选中 |
| Unity 版本 | `6000.0.50f1-uum-100966-branch1` | `globalgamemanagers`（`read_unity_version`） |
| Steam Build | `22479045` | `appmanifest_1030300.acf` |
| GameVersion | `1.0.30000` | `scripts/game-target.json` 基线标签 |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | 实测 |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `Read-GameIL.ps1 -Json` |
| globalgamemanagers SHA-256 | `6B68A9CAFD0856EFC8357AF92F939E80564C361F77FB2C61AB067BB59356DA49` | 实测 |
| baseline_match | **true** | 与 `scripts/game-target.json` 哈希/MVID/buildid 完全一致 |
| 本轮解析资产 | 53 个 Boss 场景 bundle + **24 个外部 `corpsePrefab` Addressables bundle** + `Assembly-CSharp.dll`（共 78 条 `input_manifest`） | `result.json.input_manifest` |

---

## 与上一轮（`20261207T151646Z-acc52732`）的纠偏与补全对比

本轮针对上一轮初版扫描评审发现的 7 项结构性缺陷完成了全量脚本化修复（所有数据均由脚本直接从 UnityPy 资产树重新计算，无手工估数）：

| 纠偏维度 | 上一轮（`acc52732`） | 本轮精修（`b84c2e91`） | 根因与修复手段 |
| --- | --- | --- | --- |
| **终局完成锚点解析率** | `23/47`（24 场为 `unknown`） | **`47/47`（100% 定位，0 遗漏）** | 新增 `EnemyDeathEffectsRegular.setPlayerDataBool`、外部 `corpsePrefab` bundle（按 `Transform.m_Father` 精确追踪 `rootGoPid == corpsePrefab.m_PathID` 防跨 Boss 串台）、`SetEndingCompleted`、`stringParams`（`paramDataType=1`）与任务/图鉴锚点四路联合解析 |
| **未解 unknowns 数量** | 28 条（含 24 条终局锚点缺失） | **4 条**（仅 3 场空标题键 + 1 场纯机关无血量 Boss） | 24 条终局锚点全部清零并附完整 `bundle/pathId/FSM/state` 证据链 |
| **同场景双 Boss 隔离** | `Beastfly rematch` 串入 `Song Golem` 控制器与 `defeatedSongGolem`；`Tormented Trobbio` 串入 `defeatedTrobbio` | **严格隔离**：`Beastfly rematch` → `defeatedBoneFlyerGiantGolemScene`；`Tormented Trobbio` → `defeatedTormentedTrobbio` | 为 `bone_east_08` 与 `library_13` 增加路径与控制器作用域白/黑名单，彻底消除同场串台 |
| **SilkConnect 能力表准确度** | 误将 `FaceObjectV2`/`CheckYPosition`/`CreateObject` 标为 `missing`；把单次音效全部标为 `missing`；把 `Tk2dWatchAnimationEvents` 标为“迟入缺失” | 对照 `TargetingRuntime.cs` / `NativeCombatActions.cs` / `ReplicaPresentation.cs` / `NativeFsmCheckpoint.cs` 精确区分 `supported` / `partial` / `missing` / `local_only` | 识别出真正高优缺口：**`Tk2dWatchAnimationEvents` 是 `NativeFsmCheckpoint.RebindCallbacks` 的权威交接缺口（40/47 = 85.1%）**，而非迟入视觉缺口 |
| **高危启发式降噪（`H2`/`H3`/`H4`/`H5`/`H6`）** | `H2=11`, `H3=11`, `H4=32`, `H5=3`, `H6=40` | **`H2=3`, `H3=5`, `H4=17`, `H5=12`, `H6=24`** | 拆分无状态工具脚本与有状态 C# AI（`H2`: 11→3）；剔除 `Constrain Y`/`deprecated`/`Death Sequence`（`H3`: 11→5）；仅统计真世界变体树/附加场景（`H4`: 32→17）；剔除护身铃受击状态 `Bell Bind Hit` 并补齐 `Silk Heart`/`Heart Death`（`H5`: 3→12）；读 `transitions` 识别真实 `BG Control` 门并从动态地形剔除 `Battle Gate`/`TransitionPoint`（`H6`: 40→24） |
| **`Counter` 误报修复** | `33/47 (70.2%)`（把 `Reset Counter` 计数器状态当格挡反击） | **`2/47 (4.3%)`**（仅 `Phantom`、`Lace (Grotto)`） | 排除 `Reset/Add/Check/Init Counter` 等循环计数器状态，拆分 `Parry`（22/47）、`Block`（9/47）、`Counter`（2/47） |
| **舞台外围对象精准分层** | 含静态背景/遮罩/灯光/镜头锁（如 Coral King 计 10,082 个） | 区分 `dynamic_stage_object`（仅含 Harm/FSM/FSM引用，Coral King 降至 1,028、Clover Dancers 1,035→130）与 `raw_stage_object` | 确认 **41/47 (87.2%)** 的 Boss 确实存在 `HealthManager` 子树外的动态舞台攻击/机关物件，但真实需追踪实体规模缩小 60%–90% |

---

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | ---: | ---: | ---: | ---: | --- |
| 全部场景 bundle（四路召回，复用同哈希/MVID 基线） | 590 | 590 | 0 | 0 | 完整枚举 590/590，0 失败 |
| 标准 Boss 遭遇（主场景 + additive 合并，同场双 Boss 拆条） | 47 | 47 | 0 | 0 | **47/47 终局锚点全定位**；`complete=false` 仅因 4 条静态不可解限制（见下文） |
| 外部 `corpsePrefab` Addressables bundle | 24 | 24 | 0 | 0 | 100% 按 `Transform.m_Father` 精确归属至目标 `corpsePrefab` 根 `pathId` |
| 被排除候选（含普通精英、过场与 3 个边缘小 Boss/切磋） | 134 | 134 | 0 | 0 | 全部落表 `excluded.csv`，无静默删除 |

> `coverage.complete=false` 的具体静态边界：
> 1. 除 `corpsePrefab` 外的外部 `PlayMaker FsmTemplate` 资产未全量展开；
> 2. 3 场 Boss（`Seth`、`Hunter Queen`、`Coral King`）的 `DisplayBossTitle.bossTitle` 字段为空，需运行时/本地化表确认；
> 3. `Wisp Pyre Effigy`（`belltown_08`）无独立 `HealthManager`，为纯机关点灯型 Boss；
> 4. 触发盒几何、C# 协程内部状态、音频实际播放生命周期需隔离实机验证。

---

## 一、本机实测全景与 PlayerData 对账（问题 1）

### 1.1 47 场正式 Boss 战架构分布

在 590 个场景 bundle 中确认 **47 场正式 Boss 战**（合并 8 组主场景 + additive `_boss` 子场景，拆条 2 组同场景双 Boss：`bone_east_08` 的 Song Golem / Beastfly rematch 与 `library_13` 的 Trobbio / Tormented Trobbio）：

| 架构分类 | 场数 | 占比 | 代表 Boss |
| --- | ---: | ---: | --- |
| **独立 BossScene 控制器** | **21** | 44.7% | Bell Beast、Giant Centipede、Song Golem、Ward Conductor、Cog Dancers、Spinner、Bone Flyer Giant (Ant 19)、Clover Dancers、Coral Drillers、Last Judge、Dock Foremen、Trobbio、Tormented Trobbio、Splinter Queen、Flower Queen、First Weaver、Phantom、Lost Lace、Song Knight (Hang 17b)、Lace (Grotto)、Bone Hunter Trapper |
| **本体自驱动（无外层控制器）** | **16** | 34.0% | Skull King×2、Bone Flyer Giant (Beastfly rematch)、Vampire Gnat×2、Pinstress、White Cloverstag、Zap Core、Garmond Black Threaded、Coral Warrior Grey、Seth、Blue Assistant、Silk Boss、Song Knight (Hang 07)、Lace (Tower)、Wisp Pyre Effigy |
| **BattleScene 包装** | **7** | 14.9% | Coral Driller Solo、Swamp Shaman、Slab Fly Broodmother、Mossbone Mother (Tut 03)、Crawfather、Roachkeeper Chef、Abyss Mass |
| **混合（BattleScene + BossScene）** | **3** | 6.4% | Mossbone Mother (Weave 03)、Hunter Queen、Coral King |
| **合计** | **47** | **100.0%** | **47/47 终局完成锚点全部定位** |

### 1.2 全游戏 6 种终局结算机制统计（关键架构新发现）

详见 `completion_mechanisms.csv`（部分 Boss 具备双冗余写入点，如 `BattleScene.setPDBoolOnEnd` + `EnemyDeathEffectsRegular.setPlayerDataBool`，合计 54 次锚点命中覆盖全部 47 场）：

| 终局结算机制 | 命中场数 | 占比 | 代表 Boss | 对 SilkConnect 副本端的直接影响 |
| --- | ---: | ---: | --- | --- |
| `fsm_flag_write`（场景内 FSM 写 PD 旗标/变量） | **21** | 44.7% | Bell Beast、Song Golem、Ward Conductor、Cog Dancers、Spinner、Trobbio、Tormented Trobbio、Coral King、Phantom、First Weaver、Giant Centipede、Blue Assistant、Wisp Pyre Effigy 等 | 仅目录内少数 Boss 同步，其余需通用 Outcome 广播 |
| `corpse_prefab_fsm`（外部 `corpsePrefab` 预制体 FSM 写旗标 / 播 Heart Death） | **13** | 27.7% | Skull King×2、Clover Dancers、Coral Warrior Grey、Last Judge、Tormented Trobbio、Seth、Flower Queen、Hunter Queen、Song Knight×2、Bone Hunter Trapper、Lace (Tower) | **高危盲区**：`NativeDeathPresentation.Play` 调用 `EmitEffects(null)` 压制了副本端原生尸体 FSM，导致副本端**既不写 `defeated*` 也不播 Silk Heart / Memory Heart 终局序列** |
| `ede_set_pd_bool`（`EnemyDeathEffectsRegular.setPlayerDataBool` 字段直写） | **11** | 23.4% | Beastfly rematch、Vampire Gnat×2、Bone Flyer Giant (Ant 19)、Coral Driller Solo、Garmond Black Threaded、Splinter Queen、Slab Fly Broodmother、Roachkeeper Chef、Song Knight (Hang 07)、Lace (Grotto) | **高危盲区**：副本端不走权威 `HealthManager.Die` / `EnemyDeathEffectsRegular.ReceiveDeathEvent`，字段直写被跳过 |
| `battlescene_end_flag`（`BattleScene.setPDBoolOnEnd`） | **5** | 10.6% | Coral Driller Solo、Swamp Shaman、Slab Fly Broodmother、Crawfather、Roachkeeper Chef | 复用 `BattleEncounter` 可覆盖，但需防单波提前结算 |
| `ending_cutscene`（`SetEndingCompleted` + 结局转场） | **2** | 4.3% | Lost Lace (`Cinematic_Ending_E`)、Silk Boss (`ENDING_A`/`C`/`D` + `StartBlackThreadWorld`) | 无 `defeated*` 布尔；终局直接进过场与世界线推进 |
| `quest_or_unlock`（任务系统结算） | **2** | 4.3% | Pinstress (`peak_07` `EndQuest`/`GetQuestReward`)、Abyss Mass (`bone_steel_servant` Steel Soul 任务) | 依赖任务状态机而非单一 `defeated*` 布尔 |

> **关键发现**：`corpse_prefab_fsm`（13 场）与 `ede_set_pd_bool`（11 场）去重后合计覆盖 **22/47（46.8%）** 的 Boss！这解释了为什么当前 SilkConnect 仅依赖场景内 FSM 观察和 `NativeDeathPresentation` 替换死亡效果时，几乎一半 Boss 在访客端会漏写 `defeated*`、漏图鉴或卡住战后过场。

### 1.3 PlayerData Boss 旗标全量对账

- 本轮在 47 场 Boss 中静态定位了 **48 个去重终局旗标/事件锚点**（含 39 个 `PlayerData` `defeated*`/`skullKing*`/`wardBoss*`/`spinner*` 击杀布尔、4 个结局 `ENDING_*`/`Cinematic_Ending_E`、1 个传送解锁 `UnlockedFastTravelTeleport`、1 个血量计数 `BlueAssistantBloodCount`、1 个成就转场 `DEFEATED_FIRST_SINNER->Memory_First_Sinner` 与 2 个任务锚点 `quest:peak_07`/`quest:bone_steel_servant`）。
- **与基线 05/06/08 的 31 个 Boss 旗标逐项对账**：
  - 上一轮未定位的 3 个真 Boss 击杀旗标（`defeatedAntQueen`、`defeatedFlowerQueen`、`defeatedSplinterQueen`）**本轮全部定位**（前两者在外部 `corpsePrefab` 的 `Heart Death`/`Get Item` 写入，后者在 `Splinter Queen` 的 `EnemyDeathEffectsRegular.setPlayerDataBool` 写入）→ **20/31 全部映射到正式 Boss 终局写入点**。
  - 剩余 11/31 全部为非击杀类遭遇/门/能力/竞技场旗标：`encounteredBellBeast`、`encounteredSpinner`、`encounteredLastJudge`、`encounteredLaceBlastedBridge`、`hasNeedolin`、`UnlockedMelodyLift`、`SeenLastJudgeGateOpen`、`soulSnareReady`、`slab_cloak_battle_encountered`、`slab_cloak_battle_completed`、`hang04Battle`。
- **与全量 `PlayerData`（222 个 Boss 候选字段中 68 个 `defeated`/`skullKing`/`roofCrab` 字段）对账**：
  - 39 个直接命中本轮 47 场正式 Boss 写入点；
  - `defeatedFirstWeaver` 在 `slab_10b` 战后 `BeginSceneTransition('Memory_First_Sinner')` 进入的记忆场景中写入；
  - `roofCrabDefeated` / `roofCrabEncountered` 对应 `crawl_04` 边缘小 Boss（见 1.4 节）；
  - `garmondLibraryDefeatedHornet` 对应 `library_09` Garmond 切磋（见 1.4 节）；
  - `DefeatedBonetownBoss`、`SpinnerDefeatedTimePassed`、`VampireGnatDefeatedBeforeCaravanArrived`、`skullKingAwake`/`WillInvade`/`Invaded`/`BenchMended`/`PlatMended`/`Shortcut`、`nuu*_skullKing` 为已定位 Boss 的次级剧情/时间推进旗标；
  - 其余 14 个（`ant02GuardDefeated`、`rockRollerDefeated_bone01/06/07`、`defeatedCoralBridgeGuard1/2`、`defeatedGuardBoneEast25`、`defeatedMossEvolver`、`defeatedZapGuard1`、`cog7_automaton_defeated`、`bonegraveRosaryPilgrimDefeated`、`defeatedShellwoodRosaryPilgrim`、`dicePilgrimDefeated`、`shellwoodSlabflyDefeated`）为普通精英怪/守卫，已归档 `excluded.csv`。

### 1.4 3 个边缘小 Boss / NPC 切磋场景说明（静态实查，未混入 47 场主表）

针对可能引发“是否漏扫”疑问的 3 个特殊无标题卡战斗场景，本轮额外静态核验并明确归类：

| 场景 | 对象 | HP / `hasSpecialDeath` | 终局与图鉴机制 | 未并入 47 场正式 Boss 主表原因 |
| --- | --- | --- | --- | --- |
| `crawl_04` | **Roof Crab（Craggler）** | `200` / `False` | `EnemyDeathEffectsRegular.setPlayerDataBool = roofCrabDefeated` | 无 `DisplayBossTitle`、无战斗门与 BossScene 控制器，属野外精英/小 Boss；联机时可复用 `ede_set_pd_bool` 通用补丁覆盖 |
| `greymoor_08_mapper` | **Mapper Spar NPC（Shakra 切磋）** | `600` / `True` | 外部模板 `fsmtemplates_assets_mapper.bundle` (`mapper_battle:Attack Enemies:Defeat Start -> RecordJournalKill`) | 可选 NPC 切磋，无 `DisplayBossTitle` 与 `defeated*` 旗标；若需联机支持需额外处理 NPC 模板 FSM |
| `library_09` | **Garmond Fighter（Garmond 切磋）** | `460` / `True` | 外部模板 `fsmtemplates_assets_garmond.bundle`，输掉写 `garmondLibraryDefeatedHornet` | 可选 NPC 切磋，无 `DisplayBossTitle`；归类同 Shakra 切磋 |

---

## 二、通用底座取并集的最高收益清单（问题 2）

`primitives_union.csv` 共汇总 **219 条原语、14 个 category**，严格对照 `TargetingRuntime.cs`、`NativeCombatActions.cs`、`ReplicaPresentation.cs`、`NativeFsmCheckpoint.cs`、`WorldCombat.cs` 标注 `supported` / `partial` / `missing` / `local_only`。

以下按 6 组列出**真正缺失（`missing`）**的原语与精准累计并集覆盖率（同时说明关键 `partial` 瓶颈）：

### 1) 视觉 / 生成 / 外围舞台
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `detach_and_stage` | `dynamic_stage_object` | **41** | **87.2%** | `missing` | 迟入 + 交接 | **41/47 (87.2%)** |
| 2 | `visual_fsm_action` | `Tk2dWatchAnimationEvents` | **40** | **85.1%** | `missing` | **交接**（回调重绑缺失） | **46/47 (97.9%)** |
| 3 | `visual_fsm_action` | `FadeNestedFadeGroup` | **15** | **31.9%** | `missing` | 迟入 | **46/47 (97.9%)** |
| 4 | `visual_fsm_action` | `GetDefaultTk2dClipName` | **9** | **19.1%** | `missing` | 迟入 | **46/47 (97.9%)** |
| 5 | `visual_fsm_action` | `Tk2dWatchAnimationEventsV3` | **5** | **10.6%** | `missing` | **交接** | **46/47 (97.9%)** |

> **关键补充（`partial` 项）**：`ActivateGameObject`（47/47，100%）、`Tk2dPlayAnimation*`（47/47，100%）、`SetMeshRenderer`（42/47，89.4%）、`Tk2dPlayFrame`（35/47，74.5%）在已绑定 Boss Actor 子树内已由 `ReplicaPresentation` 按状态快照同步；**真正漏表现的原因是 41/47 场 Boss 的攻击/舞台机关位于 `HealthManager` 子树外（`dynamic_stage_object`），且 `ReplicaPresentation` 跳过 inactive 子树且存在 256 节点上限**。只要扩展「控制器作用域内动态舞台对象（Harm/FSM/FSM引用）」的状态快照与激活同步，即可一口气解决 **87.2%** Boss 的迟入视觉/攻击缺损。

### 2) 判定 / 物理 / 动态地形
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `collision_and_defense` | `Parry`（招架/弹反状态） | **22** | **46.8%** | `missing` | 迟入 + 交接 | **22/47 (46.8%)** |
| 2 | `terrain_change` | `dynamic_terrain`（真实动态地形） | **20** | **42.6%** | `missing` | 迟入 + 交接 | **33/47 (70.2%)** |
| 3 | `collision_and_defense` | `Block`（格挡/防御姿态） | **9** | **19.1%** | `missing` | 迟入 + 交接 | **34/47 (72.3%)** |
| 4 | `collision_and_defense` | `Counter`（真实防反） | **2** | **4.3%** | `missing` | 迟入 + 交接 | **34/47 (72.3%)** |

> **纠偏说明**：`SetCollider`（41/47，87.2%）、`SetLayer`（29/47，61.7%）、`SetDamageHero`（25/47，53.2%）在已绑定 Actor 上已由组件状态同步覆盖（`partial`），仅在子树外舞台对象上缺失。真实动态地形（排除 `Battle Gate` 与 `TransitionPoint` 后）为 **20/47（42.6%）**，典型包括 `Song Golem`/`Beastfly` 岩浆浮台、`Ward Conductor` 蜘蛛网地板、`Vampire Gnat` 可破坏平台、`Pinstress` 碎裂平台、`Dock Foremen` 滑动地板、`Trobbio` 舞台机关地板。

### 3) 权威交接 / C# AI / 索敌与抓投
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `visual_fsm_action` | `Tk2dWatchAnimationEvents` | **40** | **85.1%** | `missing` | **交接** | **40/47 (85.1%)** |
| 2 | `targeting_and_grab` | `GetHeroCState` | **25** | **53.2%** | `missing` | 交接 / 仇恨 | **43/47 (91.5%)** |
| 3 | `targeting_and_grab` | `FindClosest` | **11** | **23.4%** | `missing` | 交接 / 仇恨 | **45/47 (95.7%)** |
| 4 | `targeting_and_grab` | `FindGameObject` | **9** | **19.1%** | `missing` | 交接 / 仇恨 | **46/47 (97.9%)** |
| 5 | `targeting_and_grab` | `GetHero` | **7** | **14.9%** | `missing` | 交接 / 仇恨 | **46/47 (97.9%)** |
| 6 | `targeting_and_grab` | `CheckYPositionV2` | **6** | **12.8%** | `missing` | 交接 / 仇恨 | **46/47 (97.9%)** |
| 7 | `targeting_and_grab` | `midfight_control_lock` | **5** | **10.6%** | `missing` | 交接 / 抓投 | **46/47 (97.9%)** |

> **重大好消息与精准定位**：
> - `TargetingRuntime.cs` **已覆盖** `FaceObject/V2/V3/V4/V5`（40/47 = 85.1%）、`CheckYPosition`（33/47 = 70.2%）、`ChaseObject*`（含 Ground/Vertical/V2/V3/Spread）与 `AlertRange`（45/47 = 95.7%）；`CheckHeroPerformanceRegion/V2` 为针琴本地互动（`local_only`），无需跨端重定向。
> - **真正影响权威交接的头号缺口是 `NativeFsmCheckpoint.RebindCallbacks` 遗漏 `Tk2dWatchAnimationEvents/V2/V3`（40/47 = 85.1% 覆盖率！）**：当前只重绑了 `Tk2dPlayAnimationWait/V2` 和 `Tk2dPlayAnimationWithEvents/V2/V3`，房主切手时处于 `Tk2dWatchAnimationEvents*` 状态的 Boss 会永久丢动画完成/触发事件而假死！补齐这 3 个 Action 的重绑成本极低、收益高达 **85.1%**。
> - **有状态自定义 C# 脚本仅 3 场 Boss（`H2=3/47 = 6.4%`）**：全游戏 93.6% 的 Boss 纯由 PlayMakerFSM 驱动，不需要大规模 C# 状态序列化基础设施！

### 4) 血量缩放 / 阶段 / 硬直
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `hp_and_phase` | `SetHP` | **9** | **19.1%** | `missing` | 交接 / 缩放 | **9/47 (19.1%)** |

> `ratio_hp_threshold`（14/47，29.8%，`partial`）、`phase_state`（43/47，91.5%，`partial`）、`stun_control`（33/47，70.2%，`partial`）均可通过「权威拦截 `SetHP` 乘以联机倍率 + 在检查点中同步 `Phase`/`P2 HP`/`P3 HP`/`Stun Control` 关键 FSM 变量」统一解决；全游戏未检出纯硬编码无比例换算的 `absolute_hp_threshold`（0/47）。

### 5) 音频预警 / 全局特效 / BGM 生命周期
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `audio_and_global_fx` | `DoCameraShake` | **45** | **95.7%** | `missing` | 迟入 / 表现 | **45/47 (95.7%)** |
| 2 | `audio_and_global_fx` | `TransitionToAudioSnapshot` | **45** | **95.7%** | `missing` | 迟入 / 音频 | **46/47 (97.9%)** |
| 3 | `audio_and_global_fx` | `AudioStop` | **44** | **93.6%** | `missing` | 迟入 / 音频 | **47/47 (100.0%)** |
| 4 | `audio_and_global_fx` | `ApplyMusicCue` | **42** | **89.4%** | `missing` | 迟入 / BGM | **47/47 (100.0%)** |
| 5 | `audio_and_global_fx` | `AudioStopV2` | **37** | **78.7%** | `missing` | 迟入 / 音频 | **47/47 (100.0%)** |
| 6 | `audio_and_global_fx` | `FadeAudio` | **32** | **68.1%** | `missing` | 迟入 / 音频 | **47/47 (100.0%)** |

> **关键发现（`partial` 音效过滤问题）**：`NativeCombatActions.cs` 已经 Hook 了 `PlayAudioEvent`（97.9%）、`AudioPlayerOneShotSingle`（93.6%）、`AudioPlayInState`（80.9%）、`AudioPlaySimple`（80.9%）、`PlayRandomAudioClipTable`（72.3%）等单次音效，但 `WorldCombat.ObserveAudio` **仅转发 `scopeId != 0`（已注册 Boss/波次）且非循环的音效**。因此：
> 1. 未注册 `NativeBossCatalog` 的 Boss（当前 44/47）走 `scopeId=0` 时大量音效被丢弃；
> 2. 音频层真正的通用底座缺口是 **BGM 生命周期（`ApplyMusicCue` + `TransitionToAudioSnapshot` + `AudioStop/V2` + `FadeAudio`）** 与 **全局表现（`DoCameraShake*`、`ScreenFlash`、`ScreenFader`）**——补齐这 4 项即可覆盖 **47/47（100%）** 的 Boss！

### 6) 终局 / 门控 / 图鉴 / 战后转场
| 排名 | category | primitive | boss_count | 覆盖率 | SilkConnect | 影响维度 | 累计覆盖（补前 N 项） |
| --- | --- | --- | ---: | ---: | --- | --- | ---: |
| 1 | `journal_and_transition` | `BeginSceneTransition` | **13** | **27.7%** | `missing` | 迟入 + 交接 | **13/47 (27.7%)** |
| 2 | `journal_and_transition` | `RecordJournalKill` | **12** | **25.5%** | `missing` | 终局 | **20/47 (42.6%)** |
| 3 | `outcome_and_reward` | `outcome:ede_set_pd_bool` | **11** | **23.4%** | `missing` | 终局 | **31/47 (66.0%)** |
| 4 | `journal_and_transition` | `RecordJournalKillV2` | **6** | **12.8%** | `missing` | 终局 | **34/47 (72.3%)** |
| 5 | `gate_signal` | `GATE CLOSE` / `GATE OPEN` | **5** | **10.6%** | `missing` | 迟入 + 交接 | **36/47 (76.6%)** |
| 6 | `gate_signal` | `non_bg_gate` | **4** | **8.5%** | `missing` | 迟入 + 交接 | **36/47 (76.6%)** |

> **重大好消息（门控纠偏）**：上一轮因漏读 `transitions` 字段把 33 场 Boss 误标为 `non_bg_gate`；本轮实测证实，**24/47 场 Boss 使用标准 `BG Control` 战斗门（`BG CLOSE`/`BG OPEN`/`BG QUICK CLOSE`）**，真正的非 `BG Control` 物理门只有 **4 场**（`Ward Conductor` 管道活门、`Last Judge` 宏伟大门、`Seth` 花门、`First Weaver` 门群），加上 `Spinner` 的 **1 场**反向关门！其余 19 场为无门/地形或记忆单房封场。门控并不是碎片化噩梦，而是高度标准化的。

---

## 三、原型模板收敛方案（问题 3）

按「架构类 × 门控模式 × 多体/记忆形态」将全游戏 47 场 Boss 收敛为 **7 个数据驱动原型**（详见 `archetypes.csv`），彻底摆脱“按 Boss 写 C# 特判”：

| 原型 ID | 名称 | 场数 | 成员概览 | 最少必需配置字段 | 代表实机样本 |
| --- | --- | ---: | --- | --- | --- |
| **A1** | BattleScene 波次包装型 | **7** | Coral Driller Solo、Swamp Shaman、Slab Fly Broodmother、Mossbone Mother (Tut 03)、Crawfather、Roachkeeper Chef、Abyss Mass | `scene`, `battle_scene_pathId`, `boss_actor_path`, `completion_flag`, `gate_root`, `wave_count` | `Swamp Shaman(shadow_18)`; `Crawfather(room_crowcourt_02)` |
| **A2** | 独立 BossScene 控制器 + 战斗门型 | **13** | Bell Beast、Ward Conductor、Spinner、Bone Flyer Giant (Ant 19)、Last Judge、Trobbio、Tormented Trobbio、Splinter Queen、First Weaver、Phantom、Song Knight (Hang 17b)、Lace (Grotto)、Bone Hunter Trapper | `scene`, `additive_scene`, `controller_path`, `controller_fsm`, `actor_path`, `gate_root`, `gate_signal`, `outcome_mode`, `completion_flag` | `Spinner(belltown_shrine)`; `Ward Conductor(ward_02)` |
| **A3** | 独立 BossScene 无门/单房型 | **3** | Song Golem、Flower Queen、Lost Lace | `scene`, `additive_scene`, `controller_path`, `controller_fsm`, `actor_path`, `outcome_mode`, `completion_flag` | `Lost Lace(abyss_cocoon)`; `Song Golem(bone_east_08)` |
| **A4** | 本体自驱动型（无外层控制器） | **15** | Skull King×2、Beastfly rematch、Vampire Gnat×2、Pinstress、White Cloverstag、Zap Core、Garmond Black Threaded、Coral Warrior Grey、Seth、Blue Assistant、Silk Boss、Song Knight (Hang 07)、Lace (Tower) | `scene`, `additive_scene`, `actor_path`, `actor_fsm`, `outcome_mode(ede/corpse/fsm)`, `completion_flag` | `Silk Boss(cradle_03)`; `Lace (Tower)(song_tower_01)` |
| **A5** | 多体 / 双人 Boss 型 | **6** | Giant Centipede、Cog Dancers、Clover Dancers、Coral Drillers、Dock Foremen、Mossbone Mother (Weave 03) | `scene`, `additive_scene`, `controller_path`, `actor_paths[]`, `shared_phase_vars`, `outcome_mode`, `completion_flag` | `Giant Centipede(bellway_centipede_arena)`; `Dock Foremen(dock_09)` |
| **A6** | 记忆 / 混合多腔型 | **2** | Hunter Queen、Coral King | `scene`, `battle_scene_paths[]`, `controller_path`, `actor_path`, `outcome_mode`, `exit_memory_event` | `Coral King(memory_coral_tower)`; `Hunter Queen(memory_ant_queen)` |
| **A7** | 纯机关无 HealthManager 型 | **1** | Wisp Pyre Effigy | `scene`, `mechanism_paths[]`, `trigger_states`, `completion_flag` | `Wisp Pyre Effigy(belltown_08)` |

> **收敛收益**：47 场 Boss 中有 **46 场（A1–A6，97.9%）** 可用一套统一的声明式配置（场景作用域 + Actor 列表 + 门信号 + 终局结算模式 `fsm` / `ede` / `corpse` / `battlescene` / `ending` / `quest`）接入，无需再为每个 Boss 单独编写特判类；仅有 `A7`（`Wisp Pyre Effigy`）属于纯点灯机关特例。

---

## 四、高危 Boss 预警（问题 4）

精修后 8 项高危标签的真实命中分布（详见 `high_risk_matrix.csv`；45/47 触发至少 1 项，`Coral Warrior Grey` 与 `Song Knight (Hang 07)` 为 0 高危项）：

| 高危标签 | 命中场数 | 占比 | 精准定义与真实风险点 |
| --- | ---: | ---: | --- |
| **H1 · `SetHP` / 绝对阈值** | **9** | 19.1% | `Cog Dancers`, `Spinner`, `Clover Dancers`, `Mossbone Mother×2`, `Hunter Queen`, `Phantom`, `Blue Assistant`, `Silk Boss` —— 阶段切换直接调用 `SetHP` 重置血量，联机动态血量缩放必须拦截 `SetHP` 并按倍率重算 |
| **H2 · 有状态自定义 C# 脚本** | **3** | 6.4% | 仅 3 场真正存在有状态 C# 组件：`Clover Dancers` (`PlaymakerFSMVariableOverrides`)、`Last Judge` (`RigidBody2DGroupResetter`)、`Blue Assistant` (`LifebloodState` + `ResetDynamicHierarchy`) —— 其余 44 场纯 FSM 驱动（已剥离 `KeepWorldPosition` 等无状态视觉工具脚本） |
| **H3 · 战斗中抓投 / 控人** | **5** | 10.6% | `Swamp Shaman` (`Suck Capture Collider`), `Slab Fly Broodmother` (`Grab Launch`/`Grab Air`), `Coral King` (`Grab Idle`), `Lace (Grotto)` (`Capture Hero`), `Bone Hunter Trapper` (`TrapBench/Cage:Capture`) —— **严禁全局广播 `RelinquishControl`**，必须仅锁定被抓目标客户端 |
| **H4 · 世界变体树 / 附加场景** | **17** | 36.2% | 8 场 Additive 子场景（`Bell Beast`, `Skull King (Bonetown)`, `Song Golem`, `Beastfly rematch`, `Ward Conductor`, `Cog Dancers`, `Vampire Gnat×2`）+ 5 场 Black Thread 世界树/旗标门控（`Spinner`, `Coral Drillers`, `Garmond Black Threaded`, `Mossbone Mother (Tut 03)`, `Last Judge`）+ 3 场 Memory 场景（`Flower Queen`, `Hunter Queen`, `Coral King`）+ 1 场 Steel Soul 场景（`Abyss Mass`） |
| **H5 · 每玩家独立战后交互** | **12** | 25.5% | 4 场 Silk Heart（`Bell Beast`, `Song Golem`, `Ward Conductor`, `Lace (Tower)`）+ 4 场 Memory Heart Death（`Clover Dancers`, `Flower Queen`, `Hunter Queen`, `Coral King`）+ 3 场战后个人 Bind（`Spinner`, `First Weaver`, `Silk Boss`）+ 1 场个人抽取（`Blue Assistant`）—— 不可仅由房主触发一次就跳过访客端交互 |
| **H6 · 非 BG 门 / 反向关门 / 动态地形** | **24** | 51.1% | 4 场真实非 BG 物理门（`Ward Conductor`, `Last Judge`, `Seth`, `First Weaver`）+ 1 场反向关门（`Spinner`）+ 20 场真实动态地形碰撞（岩浆浮台、可破坏/碎裂平台、网地板、移动壁障、机关地板） |
| **H7 · 显式图鉴或战后强制转场** | **24** | 51.1% | 12 场 `RecordJournalKill` + 6 场 `RecordJournalKillV2` + 1 场 `CompleteJournalRecord` + 13 场战后 `BeginSceneTransition`（含记忆场景进出与结局切场）；副本端若不显式补记图鉴或同步转场，会漏图鉴或留滞空房间 |
| **H8 · 子树外动态舞台物件** | **41** | 87.2% | 41/47 场 Boss 的控制器在 `HealthManager` 子树外驱动独立攻击/舞台物件（含 Harm/FSM/FSM 引用），如落钟、岩浆弹、丝矛、器官、机关地板；是迟入者“听见动静看不见攻击物”的首要原因 |

### 最高危 Boss Top 9（触发 5–6 项标签，严禁直接盲套通用广播）

| Boss | 架构 | 标签数 | 触发标签 | 终局机制 | 关键避坑点 |
| --- | --- | ---: | --- | --- | --- |
| **Coral King** | 混合 | **6** | H3, H4, H5, H6, H7, H8 | `fsm_flag_write` (`defeatedCoralKing`) | 多腔 BattleScene + `Grab Idle` 抓投 + Heart Death + 1,028 个动态舞台节点 |
| **Hunter Queen** | 混合 | **6** | H1, H4, H5, H6, H7, H8 | `corpse_prefab_fsm` (`defeatedAntQueen`) | 波次 + `SetHP` + 外部尸体 `Heart Death` + Memory 退场转场 |
| **Spinner** | 独立 BossScene | **6** | H1, H4, H5, H6, H7, H8 | `fsm_flag_write` (`spinnerDefeated`) | `Rage Start` `SetHP` + 反向关门 + 3 次个人 Bind + Needolin 授予 + Memory 转场 |
| **Bell Beast** | 独立 BossScene | **5** | H4, H5, H6, H7, H8 | `fsm_flag_write` (`defeatedBellBeast`) | Additive 子场景 + Silk Heart 记忆转场 + 113 个外围落钟/丝藤物件 |
| **Clover Dancers** | 独立 BossScene | **5** | H1, H2, H5, H7, H8 | `corpse_prefab_fsm` (`defeatedCloverDancers`) | 双体 `SetHP` + `PlaymakerFSMVariableOverrides` + 外部尸体 `Heart Death` |
| **Flower Queen** | 独立 BossScene | **5** | H4, H5, H6, H7, H8 | `corpse_prefab_fsm` (`defeatedFlowerQueen`) | Memory 场景 + 尖刺地形 + 外部尸体 `Heart Death` + 退场转场 |
| **Last Judge** | 独立 BossScene | **5** | H2, H4, H6, H7, H8 | `corpse_prefab_fsm` + `fsm_flag_write` (`defeatedLastJudge`) | `RigidBody2DGroupResetter` 锁链物理 + 非 BG 大门 + Black Thread 旗标联动 |
| **Song Golem** | 独立 BossScene | **5** | H4, H5, H6, H7, H8 | `fsm_flag_write` (`defeatedSongGolem`) | Additive 子场景 + 岩浆动态平台 + Silk Heart + 168 个外围落石/炸弹物件 |
| **Ward Conductor** | 独立 BossScene | **5** | H4, H5, H6, H7, H8 | `fsm_flag_write` (`wardBossDefeated`) | Additive 子场景 + 管道活门非 BG 门 + 蜘蛛网地板 + Silk Heart + 显式图鉴 |

---

## 五、已确认事实与关键源码对账（与现有实现差异）

| 能力域 | SilkConnect 现有实现（源码核验） | 47 场 Boss 实测原语 | 差距评级与行动项 |
| --- | --- | --- | --- |
| **Boss/Outcome 目录** | `NativeBossCatalog` 仅 3 条（Cog Dancers / Spinner / Lace Grotto）；`NativeOutcomeCatalog` 仅 1 条（Bell Beast） | 47 场正式 Boss，7 个原型 | **P0**：按原型 A1–A6 数据化收敛注册，解除 `scopeId=0` 丢音效与目录盲区 |
| **交接回调重绑** | `NativeFsmCheckpoint.RebindCallbacks` 仅重绑 `Tk2dPlayAnimationWait/V2`、`Tk2dPlayAnimationWithEvents/V2/V3` | **40/47 (85.1%)** 使用 `Tk2dWatchAnimationEvents/V2/V3` | **P0（最小改动最大收益）**：补齐 `Tk2dWatchAnimationEvents/V2/V3` 回调重绑 |
| **终局结算与图鉴** | `NativeDeathPresentation.Play` 以 `EmitEffects(null)` 压制副本死亡；仅 Lace1 走 `CompletesThroughActorDeath` | **22/47 (46.8%)** 依赖 `corpsePrefab` FSM（13）或 `EDE.setPlayerDataBool`（11）；**19 场**显式调 `RecordJournalKill*/CompleteJournalRecord` | **P0**：统一终局广播（写 `completion_flags` + 显式图鉴补偿），对 12 场 `H5`（Silk Heart / Memory Heart / 个人 Bind）保留副本端原生终局交互或尸体续接 |
| **迟入视觉与外围舞台** | `ReplicaPresentation` 覆盖已绑定 Actor 的 tk2d/Sprite/Particle/Animator/Collider 状态，上限 256 节点且跳过 inactive 子树 | **41/47 (87.2%)** 在 `HealthManager` 子树外驱动动态舞台物件（Harm/FSM/FSM引用）；**20/47 (42.6%)** 含真实动态地形 | **P0**：扩展控制器作用域下动态舞台物件的激活/位置/视觉/碰撞同步，并补齐 `FadeNestedFadeGroup`（15/47） |
| **BGM / 音频 / 全球表现** | `NativeCombatActions.cs` 已 Hook 单次音效，但 `WorldCombat.ObserveAudio` 过滤 `scopeId==0` 与循环音效；BGM/CameraShake/ScreenFlash 缺失 | `ApplyMusicCue`（42）、`TransitionToAudioSnapshot`（45）、`AudioStop`（44）、`DoCameraShake`（45）、`ScreenFlash`（17） | **P1**：新增轻量 BGM 状态机同步（最近一次 `MusicCue` + `Snapshot`，迟入端直接重放）+ `AudioStop` + 相机震动/闪屏广播 |
| **索敌与仇恨** | `TargetingRuntime.cs` 已支持 `FaceObject*`、`CheckYPosition`、`ChaseObject*`、`AlertRange` | 仍缺 `GetHeroCState`（25/47）、`FindClosest`（11/47）、`FindGameObject`（9/47）、`GetHero`（7/47）、`CheckYPositionV2`（6/47） | **P1**：在 `TargetingRuntime.cs` 补齐上述 5 个 Action 的目标重定向 |
| **动态血量缩放** | `DynamicHealthRuntime` 侧重伤害/血量同步，未拦截 FSM `SetHP` | **9/47 (19.1%)** 在阶段切换调用 `SetHP` | **P1**：权威端 Hook `SetHP` 按联机倍率重算 |
| **门控与抓投隔离** | `BeforeGateEvent` 支持 `BG CLOSE/OPEN/QUICK/DESTROY`；无抓投隔离 | **24/47** 为标准 BG 门；仅 **4 场**非 BG 物理门 + **1 场**反向关门；仅 **5 场**真实战斗中抓投 | **P2**：解除 BG 门目录硬编码白名单，单独配置 4 场非 BG 门与 5 场抓投目标隔离 |

---

## 六、未知项与待决策规则（问题 5）

### 6.1 仅余 4 条静态未知项（24 条终局锚点已全部清零）

| unknown_id | Boss | 问题 | 不能静态确定的原因 | 下一步最小调查 |
| --- | --- | --- | --- | --- |
| `09:u0001` | Seth (`shellwood_22`) | Boss 标题键未能静态解出 | `DisplayBossTitle.bossTitle` 为空或由外部资产注入 | 检查该 state `unityObjectParams` 或本地化表 |
| `09:u0002` | Hunter Queen (`memory_ant_queen`) | Boss 标题键未能静态解出 | `DisplayBossTitle.bossTitle` 为空或由外部资产注入 | 检查该 state `unityObjectParams` 或本地化表 |
| `09:u0003` | Coral King (`memory_coral_tower`) | Boss 标题键未能静态解出 | `DisplayBossTitle.bossTitle` 为空或由外部资产注入 | 检查该 state `unityObjectParams` 或本地化表 |
| `09:u0004` | Wisp Pyre Effigy (`belltown_08`) | 无独立 `HealthManager`（机制型 Boss） | 通过场景灯柱/机关 FSM 推进而非传统血条 | 按机关子对象 FSM 逐节点设计轻量机关同步 |

### 6.2 待架构决策规则（本轮不预设结论）

| ID | 待决策问题 | 备选方案 |
| --- | --- | --- |
| `p0001` | Boss BGM / 音乐快照与 `AudioStop` 是否由权威端广播并在迟入端收敛？ | 仅本地播放 / 权威广播 MusicCue+Snapshot+Stop 状态并在迟入端重放最新状态 / 仅开场与终局同步 |
| `p0002` | 13 场 `corpsePrefab` FSM 写旗标/播 Heart Death 与 11 场 `EDE.setPlayerDataBool` Boss 如何统一收尾？ | 扩展 `CompletesThroughActorDeath` / 权威广播 Outcome 由副本无副作用续接 / 纯旗标型走 Outcome 广播、带个人 Heart/Bind 交互走本地尸体续接 |
| `p0003` | 9 场含 `SetHP` 的 Boss 在动态血量缩放开启时如何处理阶段重置血量？ | 拦截权威 `SetHP` 乘以当前联机倍率 / 仅在总伤害层缩放 / 按 Boss 原型表配置各阶段基线 |
| `p0004` | 5 场含战斗中抓投/控人（Grab/Capture）的 Boss 命中单名玩家时如何隔离？ | 仅命中者本地播放被抓动画不广播 `RelinquishControl` / 权威同步目标玩家 ID 仅锁定目标客户端 / 联机模式改为直接扣血 |
| `p0005` | 17 场含世界变体树/附加场景（Additive / Black Thread / Memory / Steel Soul）的 Boss 遭遇双端进度不一致时如何处理？ | 各自运行本树并禁用战斗实体同步 / 以房主世界树强制对齐 / 提示进度差异并隔离该房间战斗权威 |

---

## 七、待实机的最小抽样场景（全部未运行 `status=not_run`）

按 7 个原型覆盖全部关键风险（`H1–H8` + 6 种终局机制），后续开发完成后只需优先验证这 8 个原生入口样本：

| Case | Boss / 场景 | 覆盖原型与风险 | 原生入口 | 证据 ID | 状态 |
| --- | --- | --- | --- | --- | --- |
| `rc01` | **Bell Beast** (`bone_05` + `bone_05_boss`) | A2 / Additive + Silk Heart + BG 门 + 外围落钟 | `bone_05` 原生转场 | `09:e0001..0004` | `not_run` |
| `rc02` | **Spinner** (`belltown_shrine`) | A2 / `SetHP` 假死 + 反向关门 + 3 次个人 Bind + Memory 转场 | `belltown_shrine` 原生转场 | `09:e0070..0073` | `not_run` |
| `rc03` | **Cog Dancers** (`cog_dancers` + `cog_dancers_boss`) | A5 / 双体 `SetHP` + Additive + 标准 BG 门 + 战后升降机 | `cog_dancers` 原生转场 | `09:e0052..0055` | `not_run` |
| `rc04` | **Ward Conductor** (`ward_02` + `ward_02_boss`) | A2 / 非 BG 活门 + 动态网地板 + Silk Heart + 显式图鉴 | `ward_02` 原生转场 | `09:e0045..0048` | `not_run` |
| `rc05` | **Tormented Trobbio** (`library_13`) | A2 / 同场二战隔离 + 舞台机关地板 + `ScreenFlashTrobbio` | `library_13` 原生转场 | `09:e0151..0154` | `not_run` |
| `rc06` | **Swamp Shaman** (`shadow_18`) | A1 / BattleScene 包装 + 战斗中 `Suck Capture` 抓投 | `shadow_18` 原生转场 | `09:e0158..0161` | `not_run` |
| `rc07` | **Hunter Queen** (`memory_ant_queen`) | A6 / 混合多波 + `corpsePrefab` 写 `defeatedAntQueen` / Heart Death | `memory_ant_queen` 原生转场 | `09:e0211..0214` | `not_run` |
| `rc08` | **Wisp Pyre Effigy** (`belltown_08`) | A7 / 无 `HealthManager` 纯机关点灯型 Boss | `belltown_08` 原生转场 | `09:e0292..0295` | `not_run` |

---

## 八、可复现命令与原始输出清单

本轮全部脚本与原始输出存放于 Git 忽略目录 `artifacts/game-scans/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/`，复用同安装哈希/MVID 的 590 场景召回底表：

| 步骤 | 脚本与参数 | 退出码 | 关键产出与 SHA-256 |
| --- | --- | ---: | --- |
| 1. 精修 10 维抽取 + 外部 `corpsePrefab` 解析 | `scripts/01_extract_refined.py --prev-raw <acc52732/raw> --raw <b84c2e91/raw>` | 0 | `raw/boss_details.json` (`22CAEE7A…73432`, 1,047,478 B)<br>`raw/bosses.csv` (`9F8D04B8…43446`, 282,550 B)<br>`raw/external_corpse_bundles.json` (`018C28BD…DAD4`, 9,377 B)<br>脚本 SHA-256: `55B78A49…6F452E` |
| 2. 精准并集 / 原型 / 高危 / 终局聚合 | `scripts/02_aggregate_refined.py --raw <b84c2e91/raw> --out <results/b84c2e91>` | 0 | `raw/aggregate_summary.json` (`720754EC…69B97`, 5,553 B)<br>`primitives_union.csv`、`archetypes.csv`、`high_risk_matrix.csv`、`completion_mechanisms.csv`<br>脚本 SHA-256: `B8643C83…49D9A1` |
| 3. 组装 `result.json` 与严格自检 | `scripts/03_build_and_validate.py --prev-raw <acc52732/raw> --raw <b84c2e91/raw> --out <results/b84c2e91> --run-id 20261207T155100Z-b84c2e91 --started 2026-12-07T15:51:00Z` | 0 | `result.json`、`_validation.json`（10/10 passed）<br>脚本 SHA-256: `4E59DEBA…E02774` |

**工作区隔离声明**：本轮静态扫描仅写入 `artifacts/game-scans/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/`（Git 忽略）与 `docs/game-scan-prompts/results/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/`，未修改任何 `src/`、`scripts/`、`tests/` 或上一轮 `20261207T151646Z-acc52732/` 文件。
