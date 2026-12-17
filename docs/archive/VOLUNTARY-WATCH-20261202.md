# 主动观战（`/watch <玩家名>` & `/unwatch`）实施与双端验收记录

## 摘要

已完成独立插件模块 `org.silkconnect.spectate`（`src/SilkConnect/Spectate/*`），支持玩家通过聊天命令 **`/watch <玩家名>`**（别名 `/spectate`、`/obs`）随时主动进入对指定在线队友的观战（**同场景即刻切入 + 跨场景自动入场 + 跨场景自动跟随目标切房 + 观战中 `/watch <另一队友>` 无缝切换目标**），并通过 **`/unwatch`**（别名 `/unspectate`、`/stopwatch`）安全退出观战并经《丝之歌》原生 `GameManager.ReadyForRespawn(false)` 回到**自己最后的重生点**（绝不调用 `Die`、不扣念珠、不生成/影响原生丝茧，且不污染个人存档复活点）。

## 设计来源与许可

- 参考基线：`E:/projects/hollowConnect` `v0.3.3`（commit `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，`GPL-3.0-only`）中的 `VoluntaryObservation.cs` 与 `TeammateTeleportCommand.cs`。
- 针对《空洞骑士：丝之歌》（`1.0.30000` / Steam build `22479045`）原生接口重写并大幅扩展：
  - 放弃 HC 写死回 `"Town"` 的做法，改为在进入观战前捕获本档个人重生锚点（`PlayerData.respawnScene`、`respawnMarkerName`、`respawnType`、`tempRespawnScene`、`tempRespawnMarker`、`tempRespawnType`），观战期间强制保护不被目标场景改写，`/unwatch` 时精确还原并通过 `GameManager.GetRespawnInfo` + `GameManager.ReadyForRespawn(false)` 原生回点；
  - 将单场景快捷键观战扩展为支持精确/引号/唯一前缀匹配、Tab 补全、跨场景传送入场与跨场景自动跟随的 `/watch <玩家名>`；
  - 独立注册轻量级 SSMP Addon `SilkConnectSpectate` v1，零修改 `RoomPacket.Protocol`（仍为 `"45"`）。

## 交付清单

| 文件 | 职责 |
| --- | --- |
| [SpectateRules.cs](../src/SilkConnect/Spectate/SpectateRules.cs) | 纯 C# 状态机与规则：`SpectatePhase`、`SavedRespawnAnchor`（含 `Tut_01` / `Death Respawn Marker Init` 原生兜底）、`WatchCommandParser`（精确/引号/唯一前缀/拒绝自己）、`WatchGuard`（入场/切换/跨场景自动跟随防抖/原生重生到达判定） |
| [SpectateNetwork.cs](../src/SilkConnect/Spectate/SpectateNetwork.cs) | 独立 SSMP `ServerAddon` / `ClientAddon`（`SilkConnectSpectate` v1）：可靠同步全房观察者状态（含入房拉取同步，显式使用 `FlagSnapshotAck` 位而支持 SSMP 0-based `PlayerId=0` 房主）及服务端权威目标场景查询（`IServerPlayer.CurrentScene`） |
| [SpectateRuntime.cs](../src/SilkConnect/Spectate/SpectateRuntime.cs) | 观战运行时：`HoldObserverBody` / `ReleaseObserverBody`、`CameraController.LateUpdate` 镜头平滑追踪与 `KeepWithinSceneBounds` 钳制、`TakeDamage`/`Die`/`RegainControl`/`CanInput` 隔离、远端观察者角色隐藏（`RescueVisualHide`）、跨场景自动跟随与目标离房自动返回、丝之歌风格底部观战横幅 |
| [SpectatePlugin.cs](../src/SilkConnect/Spectate/SpectatePlugin.cs) | BepInEx 入口 `org.silkconnect.spectate`，注册 `/watch`（`/spectate`、`/obs`）、`/unwatch`（`/unspectate`、`/stopwatch`）及隔离测试探针 `/scwatchprobe` |
| [DynamicHealthRuntime.cs](../src/SilkConnect/Scaling/DynamicHealthRuntime.cs) | 接入 `SpectateRuntime.IsObservingOrTransitioning` 与 `SpectateRuntime.IsPeerObserving`，主动观战者标记为 `ParticipantLife.Observing`，**不计入动态 Boss / 普通敌人血量倍率** |
| [TargetingRuntime.cs](../src/SilkConnect/Targeting/TargetingRuntime.cs) | 主动观战的本机与远端玩家标记为 `ParticipantLife.Observing`，**Boss、普通敌人与 `AlertRange` / 视线感知均不会索敌观战者** |
| [CombatRuntime.cs](../src/SilkConnect/Combat/CombatRuntime.cs) | `BeforeHit` 拦截处于观战态的本机攻击来源，观战者无法造成伤害或提交 `HitRequest` |
| [ChatCompletionRules.cs](../src/SilkConnect/Ux/ChatCompletionRules.cs) | `/watch`、`/spectate`、`/obs` 接入与 `/tp` 相同的在线队友名 Tab 补全与内联阴影预览 |
| [TeammateLocatorOverlay.cs](../src/SilkConnect/Ux/TeammateLocatorOverlay.cs) | 远端主动观战者映射为 `PeerLocatorState.Spectating`（隐藏屏外箭头并在跨房列表显示 `[观战]`） |
| [DiagnosticsAndRecovery.cs](../src/SilkConnect/Ux/DiagnosticsAndRecovery.cs) & [UxPlugin.cs](../src/SilkConnect/Ux/UxPlugin.cs) & [UxLocalization.cs](../src/SilkConnect/Ux/UxLocalization.cs) | 紧急回椅 `Ctrl+Alt+F12` 前自动中止观战、`IsConnectedOrHosting` 纳入 `SpectateServer`、中/英/日三语全量词条 |
| [tests/SpectateRules](../tests/SpectateRules/Program.cs) | 56 项纯规则单元测试（解析/解析歧义/自观战/重生锚点/入退守卫/跨场景跟随/到达判定） |
| [scripts/Test-Watch.ps1](../scripts/Test-Watch.ps1) | 6 组隔离双开实机自动化验收脚本 |

## 构建与验证记录

- **目标游戏版本**：Hollow Knight: Silksong `1.0.30000`（Steam build `22479045`）
- **验证构建（非 SSMP + `WITH_SSMP` 均 0 警告 0 错误，`TreatWarningsAsErrors=true`）**：
  - `SilkConnect.dll` (`WITH_SSMP` Release) SHA-256：`4540A2CE7C4C4F2F98B1397EA88D8B85809945AF1FC96BBCC545B1361B380848`
  - `TestHarness` SHA-256：`DE8E225943FE9146AF73841808F00FEC71AFD0174D79B1D502301C26CAC7925C`
- **全仓 9 组单元测试（1,643 / 1,643 全部通过）**：
  - `SpectateRules`: **56 / 56**
  - `UxRules`: **250 / 250**（含新增 `/watch` 与 `/unwatch` Tab 补全测试）
  - `TargetingRules`: 90 / 90
  - `ScalingRules`: 71 / 71
  - `SkinRules`: 37 / 37
  - `VisualRules`: 141 / 141
  - `ProgressRules`: 340 / 340
  - `RescueRules`: 70 / 70
  - `RoomRules` (`WITH_SSMP`): 588 / 588
- **隔离双端实机验收（`scripts/Test-Watch.ps1`，6 / 6 全部通过）**：
  - 实测报告：[report.json](../artifacts/spectate/20261202-115258-996-395d64dc/report.json)（UDP 端口 `56151`，双端静默无窗隔离档案 `ux-a` / `ux-b`）
  1. **Case 1（参数校验 & 聊天 Tab 补全）**：空闲 `/unwatch`（`unwatch:NotWatching`）、缺参 `/watch`（`parse:MissingTarget`）、自观战 `/watch SilkGuest`（`resolve:SelfTarget`）、未知玩家 `/watch NobodyExists`（`resolve:NotFound`），以及聊天输入 `/watch SilkH` 内联预览 `ghost='ost'` + 按 Tab 补全为 `/watch SilkHost` 全部通过。
  2. **Case 2（同场景前缀 `/watch SilkH` + 隔离 + 动态血量与灵活索敌排除）**：客机进入 `Observing`（`targetName="SilkHost"`、`hiddenLocal=True`、`boxInactive=True`、`bodySim=False`、`canInput=False`、`camMode=FROZEN`、`anchorScene=Tut_01`）；非无敌态客机执行真实 `HeroController.TakeDamage` 探针确认 `beforeHp=7 afterHp=7 blocked=True`；重复 `/watch SilkHost` 返回 `target:AlreadyWatchingTarget` 且保持观战；房主立即隐藏客机模型（`hiddenRemoteCount=1`、`observingPeers="1"`）、Boss 与普通怪动态血量倍率从 `1.60x (2人)` 降至 `1.00x (1人)`，且灵活索敌排除观战客机只选中房主（`target=0`）。
  3. **Case 3（`/unwatch` 原生回到个人最后重生点）**：客机从 `Tut_02` 执行 `/unwatch` 经原生 `ReadyForRespawn(false)` 回到个人最后重生点 `Tut_01`（`phase=Inactive`、`canInput=True`、`heroInPos=True`、`hiddenLocal=False`、`boxInactive=False`、`bodySim=True`、`camMode=LOCKED`、`rosaries=200` 零损失），房主清除观战状态并恢复显示。
  4. **Case 4（跨场景 `/watch SilkHost`）**：客机在 `Tut_01` 观战 `Tut_02` 的房主，自动载入 `Tut_02` 进入隐藏/隔离观战态且个人 `respawnScene` 保持 `Tut_01` 不变；房主同步隐藏客机模型并将动态血量保持 `1.00x`。
  5. **Case 5（跨场景自动跟随进 Boss 房 + `/unwatch` 仍回原重生点）**：房主从 `Tut_02` 切换进入 `Tut_03`，客机自动跟随进入 `Tut_03` 保持观战（镜头越过 85+ 世界单位紧盯房主 `camPos=111.40,8.30`，本机身体隐藏停留在入口 `28.00,26.42`，个人 `anchorScene=Tut_01` 不变）；随后执行 `/unwatch` 直接从 `Tut_03` 回到个人重生点 `Tut_01` 且念珠完整保留。
  6. **Case 6（SSMP 0-based `PlayerId=0` 双向回归）**：房主（`PlayerId=0`）在 `Tut_03` 执行 `/watch SilkGuest` 跨场景观战 `Tut_01` 的客机，镜头跨 115 世界单位紧盯客机（`camPos=47.94,8.30`），客机正确收到 `observingPeers="0"` 并隐藏房主角色（`hiddenRemoteCount=1`）；随后房主 `/unwatch` 同场景重载回到 `Tut_01` 重生点（`canInput=True`、`hiddenLocal=False`、`camMode=LOCKED`），双方动态血量恢复 `2人 / 1.60x`。

## 首轮实测中发现并即时修复的问题

1. **SSMP 0-based `PlayerId=0` 边界**：首轮实测立即暴露 SSMP 0.3.1 的房主 ID 为 `0`，原初稿以 `0` 作为未选中哨兵会导致“观战房主时跳过位置/换房追踪”及“房主主动观战时客机过滤掉 `PlayerId=0` 状态包”。已彻底改为 `ushort? targetPlayerId` 与独立 `FlagSnapshotAck` 标志位，并新增 Case 6 实测双向通过。
2. **同场景 `/unwatch` 后镜头模式竞态**：`FinalizeLocalHeroAfterReturn()` 改为仅在 `cam.mode == FROZEN` 时调用 `StopFreeze` + `SetMode(FOLLOWING)` + `PositionToHero(false)`，避免在原生 `ReadyForRespawn` 已切入 `LOCKED`/`FOLLOWING` 后多余重启 `DoPositionToHero` 协程；复测 Case 6 立即返回 `camMode=LOCKED`。

## 已知边界

- 3 人及以上观战中 `/watch <第三位队友>` 切换目标、目标中途断线自动返回与坐过长椅（`respawnType=1`）后的 `/unwatch` 坐椅实景留待后续统一全套可见窗口回归时补充覆盖。

---

## 补充交付：救援次数联动、跑图耗尽观战、队友坐椅原地复活与 Boss 死亡事件拉起（过场保护）

### 改动要点

1. **复活次数 ↔ 耗尽观战默认联动**（[RescueModels.cs](../src/SilkConnect/Rescue/RescueModels.cs)、[RescuePlugin.cs](../src/SilkConnect/Rescue/RescuePlugin.cs)、[SettingsOverlay.cs](../src/SilkConnect/Ux/SettingsOverlay.cs)）：
   - `每人救援次数上限（房主）` 默认保持 `0`（不限），此时 `救援耗尽后死亡观战` 默认为 `false`；
   - 房主将次数从 `不限 (0)` 改为有限次数（`1/2/3/5/10`）时，通过 `RescueSettings.ComputeLinkedDeathSpectate` 自动把 `DeathSpectate` 设为默认开（`true`）；房主仍可随时手动关闭，且后续在有限档位间切换时保留其手动选择。
2. **跑图同房有存活队友亦可触发死亡观战**（[RescueParty.cs](../src/SilkConnect/Rescue/RescueParty.cs)、[RescueClient.cs](../src/SilkConnect/Rescue/RescueClient.cs)）：
   - 开启 `SpectateAfterExhaustion` 时，无论 Boss 战还是普通跑图，只要同房存在存活队友，救援次数耗尽（或主动放弃）即转入死亡观战；若独自跑图耗尽次数则直接按原版死亡返回，不会卡死在空房。
   - 非 Boss 房观战者不受 `FailBossRooms` 误驱逐，允许队友临时切房去坐长椅。
3. **`/unwatch` 统一退出两种观战**（[SpectateRuntime.cs](../src/SilkConnect/Spectate/SpectateRuntime.cs)）：
   - `/unwatch` 优先退出主动观战（`/watch`）；若当前处于 `RescueClient` 的死亡观战状态，则直接委托 `RescueClient.RequestPersonalReturn`，同步完成房间结算与返回个人复活点。
4. **次数耗尽观战时队友坐长椅可直接原地复活**（[RescueParty.cs](../src/SilkConnect/Rescue/RescueParty.cs)、[RescuePacket.cs](../src/SilkConnect/Rescue/RescuePacket.cs) `RescueKind.BenchRevived`、[RescueServer.cs](../src/SilkConnect/Rescue/RescueServer.cs)、[RescueClient.cs](../src/SilkConnect/Rescue/RescueClient.cs)）：
   - `RescueMember.SpectatingDueToExhaustion` 精确区分「次数耗尽进入观战」与「仍有次数时手动放弃观战」；
   - 任意存活队友坐下长椅上报 `BenchRest`（同房或跨房均可）时，服务端广播 `BenchRevived`，将所有因复活次数耗尽而观战的队友**原地复活**在当前场景安全落点（1 血 + 原生 `INVUL_TIME` 无敌帧 + 破茧特效）。
5. **Boss 死亡事件即拉起场内成茧/观战队友 + 过场流程保护**（[RescueClient.cs](../src/SilkConnect/Rescue/RescueClient.cs)、[RescuePlacement.cs](../src/SilkConnect/Rescue/RescuePlacement.cs)、[RescueModels.cs](../src/SilkConnect/Rescue/RescueModels.cs) `RescueCutsceneRules`）：
   - 除既有 `BattleScene.completed` 外，新增对《丝之歌》`HealthManager.SendDeathEvent()` 与 `EnemyDeathEffects.ReceiveDeathEvent(...)` 的 Harmony 监听（经 `CombatRuntime.IsDedicatedBoss` / `IsInNativeBossScope` / `HealthScalingRules.ClassifyEnemy` 判定 Boss，并检查同场无其余存活 Boss，避免双子 Boss 提前触发）；
   - 放行 `GameState.CUTSCENE` 下的 Boss 死亡上报与复活结算，复活落点经 `RescuePlacement.FindSafeNearPosition` 在存活队友附近寻找安全地面；
   - 通过独立标记追踪外部原生 `HeroController.RelinquishControl` / `RegainControl`，并结合 `GameState.CUTSCENE`、`hero.cState.isInCutsceneMovement`、`QuestProgress.IsInteractiveBusy()`（`DialogueBox` / `YesNoBox`）执行 `RescueCutsceneRules.EvaluateBossReviveRestore`：若正处于 Boss 死亡过场/对话，立即恢复队友可见性、物理碰撞与 1 血状态但不抢夺过场控制权和过场相机，并挂载 0.6s 过场结束看门狗确保绝不软锁。

### 补充构建与验证记录

- **构建**：非 SSMP 与 `WITH_SSMP` Release 均 0 警告 0 错误；验证构建 `SilkConnect.dll` SHA-256：`9080FC2C456058920270E728E579A3FB6D59762CD38351EDC2479F58A318A249`。
- **单元测试（全仓 9 组共 1,658 / 1,658 全部通过）**：其中 `RescueRules` 由 70 项扩充至 **85 / 85**（新增次数联动、跑图同房/独行耗尽、跨房坐椅原地复活、手动放弃不误拉、过场保护决策规则）。
- **双开隔离实机验收（[Test-RescueWatchLink.ps1](../scripts/Test-RescueWatchLink.ps1)，4 / 4 全部通过）**：
  - 实测报告：[report.json](../artifacts/rescue-watch/20261202-125116-608-077565bb/report.json)（《丝之歌》`1.0.30000` / Steam `22479045`，UDP 端口 `64057`）
  1. **Case 1（次数↔观战默认联动 & 重启房间热加载）**：初始 `0/false` → 改 `1` 自动 `1/true` → 手动关 `false` 后改 `2` 保持 `2/false` → 切回 `0` 再改 `1` 再次自动 `1/true` → 重启房间客机热同步 `limit=1 spectate=True`。
  2. **Case 2（跑图 `Tut_02` 耗尽观战 + 队友切房坐长椅跨房原地复活）**：客机在非 Boss 房 `Tut_02` 首次倒地被房主针击救起（`used=1/1`），再次致死进入死亡观战（`down=True spectating=True cocoons=0`）；房主切回 `Tut_01` 期间客机保持观战未被误踢，房主在 `Tut_01` 坐长椅（`BenchRest`）后客机在 `Tut_02` 原地复活（`kind=bench pos=(147.70,32.62) hp=1 canInput=True`）。
  3. **Case 3（`/unwatch` 退出救援死亡观战）**：客机再次耗尽进观战后输入 `/unwatch`，日志确认 `unwatch.delegatedToRescueDeathSpectate`，客机沿正常 `Returning -> Returned` 流程回到个人复活点 `Tut_01`（`down=False spectating=False canInput=True`）。
  4. **Case 4（真实苔骨母 Boss 死亡事件拉起成茧队友 + 过场保护）**：客机在 `Tut_03` 成茧（`cocoons=1 used=0/1`）并模拟 Boss 死亡过场锁定 `RelinquishControl`（`externalHeld=True`）；房主原生针击击杀苔骨母触发 `BossDeath:HealthManager.SendDeathEvent:Mossbone Mother`，客机在 84ms 内于房主身旁安全地面免费复活（`kind=boss pos=(45.94,17.62) hp=1 used=0/1 restoreControl=False restoreCam=False deferWatch=True`），完整保留过场控制权并在过场结束后恢复可操控（`canInput=True`）。

