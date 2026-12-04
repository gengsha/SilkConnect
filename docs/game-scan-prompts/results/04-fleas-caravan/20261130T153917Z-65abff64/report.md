# 04-fleas-caravan · 跳蚤个体、特殊救援与商队迁营扫描报告

- run-id：`20261130T153917Z-65abff64`
- 扫描时间（UTC）：2026-11-30T15:39Z – 16:05Z
- 范围：静态扫描；运行时未执行（未启动游戏、未跑双端）
- 本轮仓库资料/脚本身份：见 `result.json` 的 `input_manifest`（`AGENTS.md`、`docs/TODO.md`、`ProgressCatalog.cs`、`FleaProgress.cs` 等逐项 SHA-256）
- result.json：`docs/game-scan-prompts/results/04-fleas-caravan/20261130T153917Z-65abff64/result.json`
- 派生表：同目录 `fleas.csv`（31 行）、`caravan-transitions.csv`（6 行）
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/04-fleas-caravan/20261130T153917Z-65abff64/raw/`

## 目标与输入身份

| 项 | 值 | 来源 |
| --- | --- | --- |
| 安装路径 | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` | 实际读取 |
| gameVersion | `1.0.30000` | 本机 `Hollow Knight Silksong_Data/globalgamemanagers` 实测：SHA-256 `6B68A9CA…DA49`，偏移 1828 命中 `1.0.30000`（`e-version`）；`scripts/game-target.json` 只作基线对照 |
| Steam build | `22479045` | `E:/SteamLibrary/steamapps/appmanifest_1030300.acf` 的 `buildid` |
| Unity | `6000.0.50f1-uum-100966-branch1` | `silksong_assets.py` 从 `globalgamemanagers` 读取 |
| Assembly-CSharp SHA-256 | `70713bb2b1f1b0c4c6b7007fa6a8446cf79818cb5e308c48c094c4d1de7114bb` | 实测，与 `game-target.json` 期望值一致 |
| Assembly MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `Read-GameIL.ps1` 输出 |

`baseline_match=true`：程序集哈希、buildid 与基线完全一致，因此本轮 pathId 与 FSM 名称可按当前构建引用。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 普通场景跳蚤（`SavedFlea_*`） | 27 | 27 | 0 | 0 | 完整：590 个场景包逐对象字节扫描，0 错误，27 个字段与 27 个含 `Flea Rescue*` 的场景一一对应，无第二场景共用同一字段 |
| 特殊个体（计入跳蚤计数） | 3 | 3 | 0 | 0 | 完整：计数资产 `pdBools` 只有 3 项，各自路由到唯一场景/唯一写入动作 |
| 商队位置与迁营 | 5（4 个位置 + Fleatopia 终态） | 5 | 0 | 0 | 部分：Bone 阈值只由 `CanEndQuest`（目标 5）推导；`Next Location` 变量赋值点未定位 |
| 非计数商队成员（Seth / 商队蜘蛛） | 2 | 0 | 0 | 2 | 暂缓：Seth 属剧情 NPC，`FreedCaravanSpider` 等字段在 CIL 与 590 场景字符串扫描中 0 命中 |
| **合计** | **37** | **35** | **0** | **2** | `complete=false`（Seth/商队蜘蛛暂缓；迁营 `Next Location` 赋值点未定位） |

`candidates_discovered = 35 + 0 + 2 = 37`。`records_emitted=37` 比已处理候选多 2 条，是 1 条计数结构摘要和 1 条对照摘要；2 个 deferred 成员未生成 item。

候选集合的枚举方式：先用只读脚本 `Scan-SceneStrings.py` 对全部 590 个 `scenes_scenes_scenes/*.bundle` 逐对象读原始负载，按 `(?i)\bflea` / `(?i)caravan` 正则匹配（74 个场景、2905 个对象命中）；再用 `FleaRescue` 命名筛出 27 个救援场景，用 typetree/FSM 解码核对写入动作。历史「27 个来源」只作对照，本轮重新计数仍为 27。

## 已确认事实与证据

### 1. 跳蚤计数的原生结构（30 个来源，不是 27）

- `PlayerData` 恰有 27 个 `SavedFlea_*` 布尔字段（`e-cnt-01`），`CacheSavedFleas` 用反射筛选「类型 bool 且名字以 `SavedFlea_` 开头」的字段（`e-cnt-02`，`IL_001D` 的 `ldstr "SavedFlea_"`），`SavedFleasCount` 就是这些字段为真的数量（`e-cnt-03`）。
- 任务计数资产 `FleasCollected Target`（`questsystem/proxies.bundle`，pathId `-8213901960135131587`）字段为：`pdFieldTemplate="SavedFlea_"`、`getAppendsSceneName=1`、`orderListPd="FleasCollectedTargetOrder"`、`linkedAchievementHalf="FLEAS_HALF"`，`pdBools` 三项分别是 `CaravanLechSaved`、`MetTroupeHunterWild`、`tamedGiantFlea`（`e-cnt-06`）。**所以计数上限是 27+3=30，成就半数线为 15。**
- `QuestTargetPlayerDataBools.GetCounts` 把模板匹配到的布尔与 `pdBools` 相加；`RecordOrder` 只按 `pdBools` 索引填 `FleasCollectedTargetOrder`，场景来源统一记为 `-1`（`e-cnt-05`）。这与协议 13 实测到的顺序 `[-1]` 一致。

### 2. 单只跳蚤的写入链（27 个场景同构）

`Flea Rescue*` 控制 FSM 的 `Init` 先执行 `CheckQuestPdSceneBool(QuestTarget=任务计数资产, ExpectedValue=1)`：已救则直接走 Idle/End，不再出现救援流程。救援组在 `Rescue 1`/`End` 调用 `SavedItemGetV2(Item=计数资产或 Quest Tracker, Amount=1, ShowPopup=0/1)`（`e-asset-bone06`、逐场景 `e-fl-01…e-fl-27`）。

`SavedItemGetV2` 落到 `QuestTargetPlayerDataBools.Get(bool showPopup)`（`e-cnt-04`）：

1. 字段名 = `pdFieldTemplate + GameManager.GetSceneNameString()`；
2. `VariableExists` 后 `SetVariable(true)`（不存在只打 warning，不抛错）；
3. `showPopup` 时 `MaybeShowQuestUpdated(...)`；
4. `CheckAchievements()` → 成就进度 + `RecordOrder()`。

`GetSceneNameString()` 返回 `GameManager.sceneName`，它已由 `GetBaseSceneName` 去掉 `_boss/_pre/_caravan/_festival/_mapper/_bellway/_additive/...` 后缀（`e-var-01`）。**因此 `Greymoor_08_caravan`、`Aqueduct_05_festival` 这类变体与主场景共享同一个字段，同一只跳蚤不会因变体重复计数。**

### 3. 三个不占场景槽的特殊来源

| 个体 | 场景/对象 | 写入 | 证据 |
| --- | --- | --- | --- |
| Lech | `Greymoor_24`，`Caravan Lech Strung Up`；FSM `Custom Dialogue - Act3 Rescue`（pathId 3726） | 割断吊绳落地后对话 `Meet`：`CaravanLechSaved=1`，同时 `CaravanLechAct3Convo=1` | `e-sp-lech` |
| 商队猎手（Troupe Hunter Wild） | `Bellway_Aqueduct`（pathId 4565） | 对话 `TROUPE_HUNTER_WILD_MEET` / `_NOCARAVAN` 后 `MetTroupeHunterWild=1`，另置静态变量 `JustMetTroupeHunterWild` | `e-sp-hunter` |
| 巨型跳蚤 | `Arborium_08`（4992 Flea Control / 5067 Control） | `BREAK`→`Break Out` 写 `uncagedGiantFlea=1` 并开战；`Stun` 状态第 13 个动作写 `tamedGiantFlea=1` | `e-sp-giantflea` |

三者都通过 `pdBools` 计入同一计数，但都不写 `SavedFlea_*`。`IsFleaPinMapKeyVisible` 把 `CaravanLechSaved` 与 `tamedGiantFlea` 当作「地图钉全部收齐」的额外条件（`e-cnt-03`）。

### 4. 任务与奖励边界

- `Save the Fleas`（`3824512085445262789`）：目标 `FleasCollected Target` 计数 5，奖励 `Flea Brew ×1`，`canTurnInAtBoard=1`；前置 `Save the Fleas Pre`（要求 `CaravanTroupeLocation==0`）。
- `Bone_10` 商队首领 FSM（pathId 8796）：`CanEndQuest(Save the Fleas)` 通过 → 对话接受后 `BeginQuest(3824512085445262789)`，并 `EndQuest(Save the Fleas Pre)`（`e-car-05`）。即「接取主任务时把前置任务收尾」，两者不是同一件事。
- 救出跳蚤本身只改计数与成就，不直接发奖；`Flea Brew` 由愿望交付（愿望板或首领对话）结算。计数 +1 不能推出愿望已完成，更不能推出商队已迁营。

### 5. 商队位置与迁营

位置枚举 `Bone=0 / Greymoor=1 / CoralJudge=2 / Aqueduct=3`（`e-car-01`），`CaravanLocationScenes` 映射到 `Bone_10 / Greymoor_08 / Coral_Judge_Arena / Aqueduct_05`（`e-car-02`）。各主场景用场景加载器按位置加载商队子场景（例：`Greymoor_08` obj 8025，`sceneNameToLoad=Greymoor_08_caravan`，测试 `CaravanTroupeLocation==1`，`e-car-03`）。

迁营写入者是各站的 `Quest End Sequence`（模板 `caravan_troupe_travel_handler`）：
`Wait` 收到 `QUEST END TRAVEL` → `Fade Down`（停音乐、禁用存档退出与背包、淡出）→ **`Set Location` 把变量 `Next Location` 写入 `CaravanTroupeLocation`** → 转场 `Room_Caravan_Interior_Travel` → 到达后播放结束段（`e-car-09`）。

`QUEST END TRAVEL` 的来源是首领对话里的 `Travel Prompt`（模板 `caravan_troupe_leader_travel_prompt`，`e-car-10`）；模板本身只做「是/否」并发送事件，**数量门槛在各地首领 FSM 内**：

| 站 | 门槛 | 其他前置 | 证据 |
| --- | --- | --- | --- |
| Bone (0)→1 | `CanEndQuest(Save the Fleas)`，即 5 只 | 已见首领、对话确认 | `e-car-05` |
| Greymoor (1)→2 | `Fleas Saved ≥ 12` | `MetCaravanTroupeLeaderGreymoor` + `CaravanTroupeLeaderCanLeaveGreymoor` + `SeenLastJudgeGateOpen` | `e-car-06` |
| CoralJudge (2)→3 | `Fleas Saved ≥ 22` | `MetCaravanTroupeLeaderJudge` + `CaravanTroupeLeaderCanLeaveJudge` | `e-car-07` |
| Aqueduct (3) | 终态，无迁营 | 位置==3 才加载 Fleatopia 组，否则 `Pre_Fleatopia` | `e-car-08` |

`CaravanTroupeLeaderCanLeave*` 不是对话里给的，而是 `GameManager.TimePasses()` 在「已见该站首领 + 玩家已离开商队场景」时补写（`e-car-04`）。同一处还推进：`CaravanLechSaved`→`CaravanLechReturnedToCaravan`、`SavedFlea_Shadow_28`→`thievesReturnedToShadow28`、`SethJoinedFleatopia`、以及 `FleaGamesCanStart`（第三幕 + 位置 3 + 已解锁 Flea Charm + 当前不在水渠）。

迁营后可见变化（静态）：目的地主场景出现商队子场景；商队旁按 `SavedFleasCount` 显示 0/1/2/多只小跳蚤（`e-car-11`，`IntSwitch 0/1/2`）；`Aqueduct_05` 的 Fleatopia 区域标题写 `visitedFleatopia`（`e-car-08`）；`Coral_Judge_Arena` 首领另发线轴碎片。**没有发现「迁营时把玩家传送到别处」的代码；转场只发生在玩家自己在商队里选择出发之后。**

## 与现有实现的差异

| 项 | 原生 | 现有实现 | 判断 |
| --- | --- | --- | --- |
| 来源数量 | 27 场景 + 3 特殊 = 30 | 27（`ProgressCatalog.Fleas`） | **目录缺 3 个来源**：`CaravanLechSaved`、`MetTroupeHunterWild`、`tamedGiantFlea` |
| 写入方式 | `QuestTargetPlayerDataBools.Get()`：模板+场景名 `SetVariable`，再 `MaybeShowQuestUpdated`、`CheckAchievements` | `player.SetBool("SavedFlea_"+Scene,true)` + `counter.CheckAchievements()` | 持久效果等价；少了原生「愿望更新」提示调用，`FleaProgress` 只回滚顺序列表 |
| 当前场景守卫 | 无（`Get` 幂等，重复写不报错） | 本档在该场景时不写，等原生救援或离场 | 现有实现更保守，需确认为产品规则（`q-local-scene-write`） |
| 计数顺序 | `RecordOrder` 只为 `pdBools` 填索引，场景来源记 `-1` | 备份/恢复 `FleasCollectedTargetOrder` | 语义一致 |
| 商队位置 | 本档条件推进，`TimePasses` 补写 CanLeave | 未接入 | 保持不共享（`q-caravan-location`） |
| 任务 | `Save the Fleas` 目标 5，奖励 Flea Brew | 未接任务同步 | 归 `01-quests` |

对应 `docs/TODO.md`：本条覆盖第 105 行「跳蚤商队迁营……特殊个体与迁营路线继续验收」中的静态部分，以及第 165 行「接入跳蚤救援」的来源清单；不改变任何验收勾选。

## 静态推导与假设

- `derived`：Bone 站的 5 只门槛由 `CanEndQuest(Save the Fleas)` 与任务目标 `count=5` 推得，场景里没有 `int == 5` 的比较。
- `derived`：`Next Location` 的实例初值在 Bone/Greymoor/Coral 分别为 1/2/3，与「当前位置 +1」一致；赋值动作本身未定位（`u-next-location`）。
- `derived`：`SavedFlea_<Scene>` 的具体字段名由模板 + 场景名拼接得到，场景包里不出现完整字面量；字段存在性由 `VariableExists` 兜底，拼错只打 warning。
- `inferred`：变体场景（`*_caravan`/`*_festival`/`*_pre`）与主场景共享同一字段，是依据 `SubSceneNameSuffixes` 与 `GetBaseSceneName` 的行为推断，未逐个实机验证。
- 明确无法从静态扫描得出的：救援动画期间的存档时机、异地写入时的提示次数、`FleasCollectedTargetOrder` 的消费方。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| u-peak-guard | `Peak_05c` 为何没有 `CheckQuestPdSceneBool` 守卫 | `e-fl-18` | 该场景只有 `SavedItemGetV2`，守卫可能在 Flea Dummy 自身 FSM | 解码 Peak_05c 全部 FSM；实机重复进入看是否重播救援 |
| u-next-location | `Next Location` 由谁赋值 | `e-car-09` | 只见模板实例的初值，赋值点不在已解码状态 | 读 FSM `enumVariables` 或模板 override |
| u-popup-dup | 异地写 `SavedFlea_*` 是否弹「愿望更新」、会不会重复 | `e-cnt-04` | 提示由 `MaybeShowQuestUpdated` 触发，需运行时观察 | 双端：一方异地收到回执，数提示次数 |
| u-order-semantics | `FleasCollectedTargetOrder` 中 `-1` 的用途 | `e-cnt-05` | 未找到读取方 | 搜索 `FleasCollectedTargetOrder` 的消费代码/UI |
| u-spider | `FreedCaravanSpider` 等 5 个字段谁读写 | `e-scan-01` | CIL 与 590 场景字符串均 0 命中 | 审阅 `CaravanSpider` 方法级 IL；交通留给 03 |
| u-dynamic-activator | `SavedFleaActivator` 把第 N 只跳蚤放到哪个父节点 | `e-cnt-03` | 取决于场景子物体顺序与 `fleaParents` | 解码各商队场景的 `fleaParents` |

待决策（不预填答案）：

- `q-special-sources`：Lech / 猎手 / 巨型跳蚤是否作为独立来源 ID 纳入同步，还是随本档商队流程本地推进。
- `q-local-scene-write`：本档正站在该跳蚤场景时，是继续「等原生救援」还是照原生 `Get()` 立即写。
- `q-caravan-location`：商队位置是否进入共享范围（当前建议不共享）。

## 待实机的最小场景

全部标记「未运行」。完整全套回归等功能完成后统一安排。

| case | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| `r-flea-remote` | 双端隔离档；客机未救 Bone_06 | `Bone_06` `Flea Rescue Branches` → `BREAK` | 字段只写一次、计数只 +1、提示至多一次 |
| `r-lech-rescue` | 第三幕；Lech 仍吊挂 | `Greymoor_24` 割绳 → 对话 | `CaravanLechSaved`、离场后 `CaravanLechReturnedToCaravan`、计数 +1 |
| `r-giant-flea` | `Arborium_08` 未开笼 | 破笼 → 战斗 → 击昏 | `uncagedGiantFlea` 先于 `tamedGiantFlea`，只计 1 次 |
| `r-caravan-travel` | 位置 1、≥12 只、已见首领并离场一次 | `Greymoor_08_caravan` 首领对话 | 位置变 2、转场期间禁存档/背包、重进加载对应子场景 |
| `r-fleatopia-final` | 位置 3、第三幕 | `Aqueduct_05` `Conditions` | `Pre_Fleatopia`→Fleatopia、`visitedFleatopia`、Flea Games 解锁 |

## 可复现命令与原始输出

本轮私有脚本（均在 raw 目录，可复跑）：

- `Scan-SceneStrings.py`：590 场景逐对象原始字节正则扫描（默认 2 worker），`--pattern` 可叠加。
- `Decode-Fsm.py`：按 `actionStartIndex`/`paramDataType` 解码 PlayMaker 参数，输出状态/转移/动作与变量值。
- `Summarize-FleaRescue.py`：27 个场景的救援对象、守卫与写入动作汇总。
- `Dump-Constants.ps1`、`Enum-GameTypes.ps1`、`Search-ILStrings.ps1`：枚举常量、类型成员、IL 字符串。
- `Build-Results.py`：由上述 raw 结果生成 `result.json`、`fleas.csv`、`caravan-transitions.csv`，并写入哈希清单。

关键 raw 文件与 SHA-256 见 `result.json` 的 `raw_manifest`；`commands` 记录每条命令的 UTC、参数、退出码与输出文件。全部命令退出码为 0，590 场景扫描 `errors=0`，无截断（`truncated` 均未触发；`Read-GameIL -Limit 2000` 的 FieldRefs 查询命中数远低于上限）。

限制：`Read-GameIL.ps1` 的 `-Json` 输出不含 metadata token，本轮代码定位用「类型/方法/IL offset + 程序集 MVID」表达；`ilspycmd` 未安装，未做源码级反编译。
