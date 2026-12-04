# 07-death-rescue-primitives · 死亡、丝茧、地形恢复与复活原生接口扫描报告

- job-id：`07-death-rescue-primitives`
- run-id：`20261130T161311Z-9c4b7e28`
- 扫描时间（UTC）：2026-11-30T16:13:11Z – 2026-11-30T16:44Z（仅静态；运行时未执行）
- 范围：静态扫描；未启动游戏、未调用 Start-Debug/Test-*/MCP 运行时、未运行死亡测试、未修改存档或生产代码
- result.json：`docs/game-scan-prompts/results/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/result.json`
- 派生表：同目录 `native-primitives.csv`（36 行）、`hc-to-silksong.csv`（19 行）
- raw 目录（Git 忽略）：`artifacts/game-scans/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/`

## 目标与输入身份

| 项 | 值 |
| --- | --- |
| 安装路径 | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| gameVersion / Steam build | `1.0.30000` / `22479045`（appmanifest_1030300.acf） |
| Unity | `6000.0.50f1-uum-100966-branch1` |
| Assembly-CSharp | SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`；MVID `d16b7df8-836a-4f56-9471-1c32983a4eee` |
| baseline_match | `true`（与 `scripts/game-target.json` 一致，证据 `07-death-rescue-primitives:e01`） |

其他输入的 SHA-256 见 `result.json` 的 `input_manifest`。参考结果只读引用：03（复活点/长椅）、01（任务物品清理）、02（临时纹章）、05（Boss 终局信号）。HC 基线核对为 tag `v0.3.3`、提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`；工作树 HEAD（`808f990`）与 tag 仅差 README/UPDATE 文档，本轮引用的源码文件一致。HC 自有代码为 GPL-3.0-only（`THIRD-PARTY.md`、`LICENSE`）；本轮只作设计参考，未复制代码。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 原生类型/方法关键词发现池 | 883 类型（1071 方法） | 883 类型已导出 | 0 | 0 | 完成导出；未逐方法做语义确认，仅作候选发现 |
| 本任务原语候选集合 | 36 | 36 | 0 | 0 | 每个原语有 CIL/字段/索引证据；运行时语义未验证 |
| 场景 marker / FSM 计数 | 8 组查询 | 8 | 0 | 0 | 完整（只读共享索引） |
| HC 职责对照 | 19 | 19 | 0 | 0 | 完整；HC 行为未当作原生事实 |

`coverage.complete=false`：关键词池没有逐方法三分类，且运行时空间可达、prefab 内容、HUD/相机时序无法静态完成。原语集合本身 36/36 已处理，`records_emitted=36`。`Read-GameIL` 的截断项已用私有 `Dump-Methods.ps1` 全量导出；`AffectedByGravity` 调用者用 2000 重跑，`truncated=false`。

计数（`scenes-22479045.sqlite`）：`HeroCorpseMarker` 4591 个/455 场景；`HazardRespawnMarker` 3948 个/549 场景；`RespawnMarker` 174 个/143 场景；`Bench Control` 99 个/89 场景；`TransitionPoint` 1506 个/549 场景；`BattleScene` 59 个/49 场景；`CameraLockArea` 4909 个/552 场景。移动平台：`DustyPlatform` 193、`LiftPlatform` 116、`ActivatorPlatform` 71、`HitSlidePlatformNode` 59、`HeroPlatformStick` 56、`HitSlidePlatform` 20、`FloatingPlatform` 9、`MovePlatform` 1、`VinePlatform` 1。证据 `e26`、`e27`。

## 已确认事实与证据

### 1. 正式死亡与地形危险复活是两条不同的原生路径

- 普通伤害进入 `HeroController.TakeDamage`（token `0x06000E07`）。它先按 `HazardType` 覆盖伤害值，随后 `PlayerData.TakeHealth` 扣血；扣血后 **health==0 走 `Die`**（即使来源是尖刺/酸液），**health>0 且属于 SPIKES/ACID/LAVA/PIT/COAL/ZAP/SINK/STEAM/COAL_SPIKES 才走 `DieFromHazard`**（`e03`）。
- `Die`（token `0x06000EE1`，实体 `<Die>d__1101`）才是正式死亡：生成死亡表现、写 `HeroCorpse*`、把 geo 移入 `HeroCorpseMoneyPool`、清 silk、`IsSilkSpoolBroken=true`，最后 `GameManager.PlayerDead` 保存并回长椅（`e04`、`e06`）。
- `DieFromHazard`（token `0x06000EE4`）不写 `HeroCorpse*`、不扣 geo、不调用 `SaveGame`；它只 `SaveLevelState`，随后 `GameManager.PlayerDeadFromHazard → HazardRespawn` 回到 `hazardRespawnLocation`（`e05`、`e07`、`e10`）。0.5s 内的重复地形命中由 `TakeDamage` 的冷却分支直接 `GameManager.HazardRespawn`。
- 因此，丝之歌原生的尖刺/酸液/坠落**在未致死时**是“危险点复活”，不是“倒地救援 + 丝茧”；若该次伤害恰好把最后一格血打到 0，则仍走正式死亡/丝茧。HC 把地形死亡一律纳入救援的模型在此不能直接照搬。

### 2. 丝茧不是死亡当帧生成的“Shade”，而是下一次进场生成的 CollectableItem

- 正式死亡当帧只 `Spawn(heroDeathPrefab)` 生成死亡表现；真正的丝茧由 `CustomSceneManager.Start` 在再次进入 `HeroCorpseScene` 时 `Instantiate(heroCorpsePrefab)`，位置取 `HeroCorpseMarkerGuid` 对应 marker，否则取 `HeroDeathScenePos`（`e13`、`e15`）。
- 丝茧的拾回由 `CollectableItem` 的 `UseResponse = ReturnCocoon(3)` 触发；仅当 `PlayerData.HeroCorpseScene` 非空时调用 `HeroController.CocoonBroken(true,true)`，再发 `BreakHeroCorpse` 事件（`e12`）。
- `CocoonBroken` 会返还全部 `HeroCorpseMoneyPool`、清空尸体字段、`silkMax>9` 时解除 `IsSilkSpoolBroken`、`AddSilk(9,...)`，并可能启动 `CocoonFloatRoutine`（`e11`）。
- 结论：正式丝茧是“资源回收物”，带明确的加钱/加丝/清尸体状态副作用。不能在没有设计决定的情况下把它当临时救援对象复用；否则会误返还资源并清掉真实尸体状态（`u03`）。

### 3. 原生没有可复用的 Shade AI/FSM

- 类型枚举中与“Shade”有关的只有 `ShadeMarkerArrow`（地图箭头）等；正式死亡的可拾回物是 `CollectableItem` + `HeroCorpseMarker`，不是一代的 Shade 角色（`e02`、`e12`、`e37`）。
- 全类型/方法导出与 `il-string-literals` 未发现 `Hollow Shade` 一类原生角色控制类型。HC 的 `ShadeService` 只复制 `tk2dSpriteAnimation` 视觉，并自建 `ShadeView/IHitResponder`，这一分层仍适用；但视觉资源要改用丝之歌的 `heroCorpsePrefab` 或自定义对象，不能假定有原生 Shade。

### 4. 丝茧身份与放置是“最近 marker + Guid”，不是精确死亡点

- `HeroCorpseMarker.GetClosest` 遍历 active markers 取最近，没有距离上限；`GetByGuid` 用于再次进场精确恢复；`HeroCorpseMarkerProxy` 只在 `Bellway_Centipede_Arena` 一个场景；`MazeCorpseSpawner` 在 13 个 Dust 迷宫场景特判（`e15`、`e34`、`e26`）。
- `HeroDeathScenePos/Size` 在无 marker 时作为回退；`HeroDeathSceneSize` 取 tilemap width/height。地图标记由 `GameMap.PositionCompassAndCorpse` 刷新（`e04`、`e14`）。
- 因此“死亡点附近安全落点”不能直接等同于原生丝茧位置；HC 的精确锚点必须另建身份，不能写 `HeroCorpseMarkerGuid` 或 `HeroCorpseScene`。

### 5. 钢魂：原生在 Die 内把 permadeathMode 改为 Dead，保存后跳过正常复活

- `Die` 在 `nonLethal=false` 且 `permadeathMode==On` 时写 `permadeathMode=Dead`；`GameManager.PlayerDead` 仍会 `SaveGame`（Dead 写入存档），但跳过 `GetRespawnInfo/SpawnPreloader` 与 `ReadyForRespawn(false)`，直接 `LoadScene("PermaDeath")`（`e04`、`e06`、`e29`）。
- `EnablePermadeathMode` / `SteelSoulUnlockSequence` 只写共享记录 `RecPermadeathMode`；本档 Dead 通过 SaveGame 落盘，但 `PermaDeath` 场景如何标记存档槽/UI 未定位（`u07`）。实现救援时必须继续走这条原生路径，不能在钢魂档拦截为救援。

### 6. 恢复接口是成对的，且原生已有版本化控制锁

- 隐藏：`renderer.enabled=false`、`layer=2`（IGNORE_RAYCAST）、`HeroBoxOff`、`HeroBox.Inactive=true`、`rb2d.isKinematic=true`、`AffectedByGravity(false)`；恢复：`layer=9`（PLAYER）、`renderer.enabled=true`、`HeroBoxNormal`、`isKinematic=false`（`e04`、`e09`、`e10`、`e20`、`e25`）。
- 控制：`RelinquishControl`/`RegainControl` 通过 `ControlVersion` 防止旧协程覆盖；`CocoonFloatRoutine` 是原生短锁样例：`RelinquishControl + AffectedByGravity(false) + SetState(7)`，0.25s 后仅当 `ControlVersion` 未变才 `RegainControl`（`e19`、`e45`）。
- 输入：`IgnoreInput`/`AcceptInput`、`AddInputBlocker`/`RemoveInputBlocker`；`InputHandler.StopAcceptingInput/StartAcceptingInput` 是更全局的一层（`e19`）。
- 相机：`CameraController.FreezeInPlace(bool)`/`StopFreeze(bool)` 与 `CameraTarget.FreezeInPlace/EndFreeMode` 成对；死亡时 `PlayerDead` 先 `FreezeInPlace(true)`（`e06`、`e21`）。
- 无敌：`StartInvulnerable(INVUL_TIME)` 启动协程，`cState.Invulnerable = invulnerable || invulnerableCount>0`；`LeavingScene` 清空无敌源（`e23`、`e32`）。
- 一血：`HeroController.AddHealth(1)` 先 `PlayerData.AddHealth`（夹到 `CurrentMaxHealth`）再发 `HeroHealed`；原生复活用 `MaxHealth()` 回满，不能用它做“一血”（`e22`）。

### 7. HUD 刷新有明确事件，但死亡时是否隐藏 HUD 未在 C# 死亡路径确认

- `AddHealth` 发 `HeroHealed`；`MaxHealth` 发 `HeroHealedToMax`；`ToolHudIcon.Awake`/`BindOrbHudFrame.Awake` 订阅 `HEALTH UPDATE`、`HERO HEALED`、`HERO HEALED TO MAX`；`Respawn` 调 `MaxHealth` 和 `GameCameras.HUDIn`（`e22`、`e46`）。
- `GameCameras.HUDOut` 的原生调用者都是菜单/UI（CollectionViewBoard、BossDoorChallengeUI、FastTravelMap 等），没有死亡路径调用。死亡时 HUD 的隐藏可能由 `heroDeathPrefab` 的 FSM 完成，静态未展开（`u14`）。

### 8. 保存与退出

- 正式死亡：`GameManager.PlayerDead` 调 `SaveGame(profileID, callback, false, AutoSaveName.NONE)`，等待回调后 `ReadyForRespawn(false)`；`ReadyForRespawn→BeginSceneTransition→OnNextLevelReady→EnterHero→HeroController.Respawn`（`e06`、`e08`、`e09`、`e30`）。
- 地形危险命中：只 `SaveLevelState`，不 `SaveGame`（`e07`）。
- 退出/读档：`UIManager.ReturnToMainMenu` 读 `disablePause/disableSaveQuit`；`HeroRespawned` 把 `disableSaveQuit=false`；`PlayerData.ResetCutsceneBools` 把 `disablePause=false`；死亡中 `Die` 把 `disablePause=true`。未观察到死亡期把 `disableSaveQuit` 置 true 的写入，死亡中退出的实际行为待实机（`u08`）。
- 死亡清理：`ResetSemiPersistentItems`、`MazeController.ResetSaveData`、`HeroController.LeavingScene`（清 inputBlockers、无敌源、攻击列表）；`DeliveryQuestItem.BreakAll()` 在 Die 前段打断递送任务（`e30`、`e32`、`e33`）。

### 9. 长椅/危险点字段

- 长椅：`PlayerData.SetBenchRespawn` 写 `respawnMarkerName/respawnScene/respawnType` 并 `SetCurrentMapZoneAsRespawn`；`RespawnTrigger` 也从 marker 写。Bench Control 有 `Save Game` 状态（99 个/89 场景），03 结果记录 Rest Burst 写复活点（`e17`、`e27`、`e41`）。
- 危险点：`HazardRespawnTrigger` 写 `hazardRespawnLocation/facing`；`TakeDamage` 在入口门/RespawnMarker 处更新；`FinishedEnteringScene` 也会写。549/3948 个 HazardRespawnMarker（`e17`、`e18`、`e26`）。
- **重要差异**：`PlayerData` 没有 `respawnFacingRight` 字段（字段表与 `types.jsonl` 均无）；朝向在 `RespawnMarker.respawnFacingRight` 上。FSM 字符串里出现 128 次 `respawnFacingRight` 参数名/值，不能据此断定写 PlayerData；03 报告第 91 行的表述需要以本轮 CIL 修正（`u04`、`e17`、`e27`）。

## HC 职责 → 丝之歌候选接口（摘要）

完整表见 `hc-to-silksong.csv`。每项的原生副作用/前置/清理配对与未知项见 CSV。

| HC 职责 | 丝之歌候选 | 关键副作用 / 差异 |
| --- | --- | --- |
| `PersonalDeath` 保存复活点并调用原生 Die | `PlayerData.respawn*`、`RespawnMarker`、`HeroController.Die` | 正式死亡会写丝茧+扣 geo；不要重复调用 |
| 地形死亡回溯安全脚印 | `DieFromHazard` + `HazardRespawn` + `hazardRespawnLocation` | 未致死：回危险点、无丝茧；最后一格血被打到 0：仍走 `Die`（丝茧/扣 geo） |
| 丝茧/Shade 视觉 | `CustomSceneManager.heroCorpsePrefab`、`HeroController.heroDeath*Prefab` | 原生没有 Shade AI；正式丝茧会返还资源 |
| 救援命中 | `CollectableItem` ReturnCocoon → `CocoonBroken` | 会加钱+9 silk+清尸体字段；救援对象应另建 |
| 隐藏角色/停物理 | `HeroBoxOff`、layer 2、renderer off、`AffectedByGravity(false)`、`isKinematic` | 恢复必须成对：layer 9、HeroBoxNormal、isKinematic=false |
| 控制/输入锁 | `RelinquishControl`/`RegainControl` + `ControlVersion` | 原生版本化恢复，优于 HC 布尔 |
| 死亡相机 | `FreezeInPlace`/`StopFreeze`、`CameraTarget.EndFreeMode` | StopFreeze 原生只由 FSM 调用；不切场景时需验证 |
| 一血复活 | `HeroController.AddHealth(1)` + `StartInvulnerable(INVUL_TIME)` | 不要用 `MaxHealth`（回满） |
| 灵丝奖励 | `AddSilk`/`AddSilkParts` | HC 的 `AddMPCharge` 是灵魂，需换算 |
| 个人返回/长椅 | `GameManager.ReadyForRespawn(false)`/`Respawn` | 保存+切场景+回满血；不能只改坐标 |
| 钢魂 | `permadeathMode=On→Dead`、`SaveGame`、`LoadScene("PermaDeath")` | 保存 Dead 状态；不复活；救援必须让行 |
| Boss 胜利救起 | 05 的 `BattleScene.setPDBoolOnEnd`/`BattleCompleted`/`BG OPEN` | 本扫描不实现，交接 05 |
| 战斗门隔离 | `BattleScene.gates`/`BG Control` | 锁区不是物理门；需按对象识别 |
| 临时装备/任务 | `PlayerData.OnBeforeSave`、`DeliveryQuestItem.BreakAll` | 保存时还原临时纹章；死亡打断递送 |

## 与现有实现的差异

| 项 | 现有 SilkConnect | 原生/参考 | 判断 |
| --- | --- | --- | --- |
| 死亡/救援 | `src/SilkConnect` 未实现（`Find-Source` 只命中 bench/facility/combat） | `HeroController.Die/DieFromHazard` | 目录缺项；TODO 标为待实现 |
| 长椅进度 | `FacilityProgress` 处理 BellBench/收费/永久开通 | Bench Control 写复活点并 Save Game | 已接入设施进度，未接入个人复活点写读 |
| 敌人死亡 | `CombatRuntime` 调 `HealthManager.Die` | `HealthManager.Die` 与英雄死亡无关 | 不冲突 |
| 地形危险命中 | 无 | 未致死时原生 `HazardRespawn`（不是尸体）；最后一格血走 `Die` | 后续不要按 HC 一律接管 |
| 丝茧 | 无 | 正式丝茧 = CollectableItem + HeroCorpseMarker | 不能直接复用；需独立救援对象 |
| Shade | 无 | 无原生 Shade 控制类型 | 视觉需自定义/复用 death prefab |
| 朝向字段 | 无 | `RespawnMarker.respawnFacingRight` | 与 03 报告表述不同；以本轮 CIL 为准 |
| Boss 终局 | 无 | 05 已列 `setPDBoolOnEnd`/`BattleCompleted` | 交接 05，不重复实现 |

## 静态推导与假设

- **derived（e03/e04/e05/e07）**：只有 `Die` 路径写 `HeroCorpse*`/geo；`DieFromHazard` 没有对应 CIL 写入。若 death prefab 的 FSM 再写，则属于未展开的 prefab 行为（`u02`）。
- **derived（e11/e12/e13）**：原生丝茧是可回收资源物，不是中性救援标记；任何复用都必须显式移除/替换 `CollectableItem` 的 ReturnCocoon 响应（`u03`）。
- **derived（e19/e45）**：`ControlVersion` 是原生防旧协程覆盖的机制；救援恢复应复用，而不是仅保存布尔。
- **inferred（e21/u05）**：不切场景的救援若只 `FreezeInPlace` 不 `StopFreeze`，相机可能保持 FROZEN；需要实机验证 `StopFreeze(false)+PositionToHero` 的时序。
- **inferred（e15/e26/u12）**：`GetClosest` 无距离上限，原生丝茧可能落在离死亡点很远的 marker；不能把原生丝茧位置当安全落点证明。
- **inferred（e24/e26/e38/u09）**：支撑、平台、门、危险区都是运行时 Collider2D/FSM 对象；静态只能给数据源和算法，不能证明空间可达。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查/决策 |
| --- | --- | --- | --- | --- |
| u01 | 各场景 DamageHero 的 hazardType/damageAmount | e03、e26 | 未逐组件解析场景/预制体 | 读代表场景尖刺/酸液组件的 DamageHero 字段 |
| u02 | DieFromHazard 是否经 prefab/FSM 间接写资源 | e05、e07 | death prefab 未展开 | 读 hazard death prefab 组件/FSM，或隔离档触发一次 |
| u03 | 原生丝茧能否作中立救援对象 | e11、e12、e13 | 预制作物内容未展开；CocoonBroken 有资源副作用 | 读 heroCorpsePrefab 组件树；比较自制对象 |
| u04 | respawnFacingRight 写在哪个对象 | e17、e27、e41 | PlayerData 无该字段；FSM 参数名来源未解析 | 对 RestBench FSM state 3 做 typetree |
| u05 | 不切场景的相机恢复时序 | e21 | StopFreeze 原生只由 FSM 调用 | 隔离档冻结后调 StopFreeze/PositionToHero |
| u06 | 控制锁与 Bench/对话/动画的冲突 | e19、e45 | 多调用者，ControlVersion 只防旧协程 | 各状态触发一次锁，比较版本/输入/动画 |
| u07 | 钢魂 Dead 状态与 PermaDeath 场景如何标记存档槽 | e06、e29 | SaveGame 仍调用；槽/UI 标记路径未定位 | disposable 钢魂档死亡重启检查 |
| u08 | 死亡保存窗口退出/掉电 | e06、e30 | 未观察到死亡期 disableSaveQuit=true | 在 SaveGame 回调前退出/断线重进 |
| u09 | 静态候选落点是否可达 | e24、e26、e38 | 支撑/平台/门为运行时对象 | 按 HC 用例逐项 BoxCast/OverlapBox |
| u10 | 战斗门双端是否同对象/同状态 | e28、e44 | BG Control 是场景 FSM，05 未覆盖联机 | 双端进 BattleScene 记录门对象/状态 |
| u11 | 死亡瞬间临时纹章/递送物是否丢失 | e31、e33、e42、e43 | 01/02 未逐条覆盖 | 隔离档带 Cursed/Cloakless/递送物死亡读档 |
| u12 | GetClosest 距离上限/跨房风险 | e15、e26 | CIL 无阈值 | 大场景边缘死亡读实际距离 |
| u13 | IsMemoryScene 的 MapZone 集合 | e47、e04 | IsMemoryScene 实现未展开 | 枚举 MapZone 与场景前缀比较 |
| u14 | AddHealth(1) 后 HUD 是否立即刷新 | e22、e46 | HUD 事件分散，未实机 | health=0 后 AddHealth(1) 截图比对 |

待决策（不重设 TODO 默认值，只列实现选择）：

| ID | 问题 | 选项 |
| --- | --- | --- |
| q01 | 地形危险命中是否进入救援 | 保持原生 HazardRespawn / 接入救援 / 场景开关 |
| q02 | 临时救援茧用什么对象 | 复制视觉去 CollectableItem / 独立 IHitResponder / 直接复用原生 CollectableItem（会返还资源） |
| q03 | 救起生命恢复接口 | `AddHealth(1)` / 直接写 PlayerData.health + 事件 / MaxHealth 满血 |

## 待实机的最小场景

全部 `status=not_run`；用于后续功能开发，不是本轮验收。

| case | 前置 | 原生入口 | 步骤 | 观察点 |
| --- | --- | --- | --- | --- |
| r01 正式死亡 | 隔离普通档、有长椅、health=1 | `TakeDamage(ENEMY, lethal)` | 击杀→记录 HeroCorpse*/geo/silk→回长椅→进原场景→击破丝茧 | 丝茧位置、geo 回收、silk 9、IsSilkSpoolBroken |
| r02 地形死亡 | 隔离档、满血站尖刺/酸液/坑；另测 1 血 | `DieFromHazard(SPIKES/ACID/PIT)` 或 `Die` | 满血触发→读 hazardRespawnLocation→看丝茧/geo→0.5s 内重复触发；1 血再触发一次 | 未致死：回点、无丝茧、无额外 geo；1 血：正式死亡/丝茧 |
| r03 击破丝茧 | 已制造正式死亡并回场景 | `CollectableItem` ReturnCocoon | 靠近、针击/交互、读 PlayerData | HeroCorpseScene 清空、geo 增加、silk +9 |
| r04 救援候选 | 实现临时救援对象后 | 自定 IHitResponder + `AddHealth(1)` + `StopFreeze` | 倒地锁定→队友命中→恢复控制/相机/一血 | 无资源误返还、控制/相机/HUD 恢复 |
| r05 钢魂 | 隔离钢魂档 | `Die` with permadeathMode=On | 死亡→看是否保存/复活→重启检查档 | LoadScene PermaDeath、无 ReadyForRespawn |
| r06 死亡中退出 | 隔离档、死亡动画/SaveGame 窗口 | `PlayerDead`/`ReturnToMainMenu` | 死亡瞬间退出/断线→重启读档 | 存档一致性、disablePause/disableSaveQuit |

## 可复现命令与原始输出

私有脚本（均在 `artifacts/game-scans/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/scripts/`）：

- `Dump-Types.ps1` → `raw/types.jsonl`（7290 类型；Cecil 全类型/方法/字段/属性）
- `enumerate_candidates.py` → `raw/candidates.csv|json`（883 类型/1071 方法关键词池）
- `Dump-Methods.ps1` + `Run-Dumps-Core.ps1|Run-Dumps-GM.ps1|Run-Dumps-Cocoon.ps1` + `specs-*.txt` → `raw/*-il.txt`
- `Dump-Enums.ps1` + `Run-Enums.ps1` → `raw/enums.txt`
- `Query-Indexes.py` → `raw/index-counts.txt`
- `Run-FindSource.ps1` → `raw/silkconnect-death-grep.txt`
- `Build-Result.py` → 本报告目录的 `result.json`、`native-primitives.csv`、`hc-to-silksong.csv`

命令的完整参数、UTC、退出码和 raw 输出路径见 `result.json.commands`；raw/脚本的 SHA-256 与字节数见 `result.json.raw_manifest`。所有命令退出码 0。`Read-GameIL` 的字段引用/调用者查询另保存为 `raw/fieldrefs-*.json`、`raw/callers-*.json`。

复跑示例：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File artifacts/game-scans/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/scripts/Dump-Types.ps1 -Out <raw>\types.jsonl
python -I artifacts/game-scans/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/scripts/Query-Indexes.py
python -I artifacts/game-scans/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/scripts/Build-Result.py
```

## 结论边界

- 本报告只列“可定位接口”和有 IL/场景索引证据的副作用；所有运行时 case 均 `not_run`。
- 正式死亡 vs 地形危险复活、原生丝茧的资源回收副作用、无原生 Shade、钢魂保存 Dead 后跳过正常复活，是后续实现最需要先对齐的四点。
- 任何静态候选落点都未标记为“已安全”；空间可达、平台移动、封门两侧、HUD 时序必须由后续最小实机验证确认。
