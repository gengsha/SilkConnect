# 增强型灵活索敌实施与实机验收记录（2026-12-02）

## 1. 概述、设计增强与来源声明

本次实现了《丝之歌》1.0.30000 的**多人灵活索敌系统（默认开启）**，在完整继承 `E:/projects/hollowConnect` `v0.3.3`（提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，`GPL-3.0-only`；来源 `BossTargeting.cs`、`BossTargetCommitment.cs`、`SharedEnemyTargeting.cs`、`CoopMod.cs`）全部安全边界的前提下，针对《丝之歌》更快节奏的多人战斗做了**更灵活的响应增强**：

| 维度 | HC `v0.3.3` 基线 | SilkConnect 增强灵活索敌（默认开启） |
|---|---|---|
| 默认模式与房主设置 | 默认「灵活」，房主开房前切换「灵活 / 原版」，联机中锁定 | **默认「灵活」**，接入 Mod 配置与「开房前模组配置」弹窗，开房即刻生效免重启，经独立 SSMP 通道 `"SilkConnectTargeting"` 同步给全员、迟入与重连者 |
| Boss 常规保持时间 | `4.0s` 固定 | **`2.2s` 常规保持 + `1.0s` 防抽搐硬保底**（连招/攻击状态中途仍严格保持当前目标不瞬转；目标倒地/观战/离场/过期立即重选） |
| 距离换靶门槛 | 新目标近 `25%+`（`≤ 75%` 距离） | **新目标近 `15%+`（`≤ 85%` 距离）**即可在决策点切换；**近身突袭（Close-Range Snap）**：队友压进 `≤ 5.5` 单位且比当前目标近 `35%+`（`≤ 65%`）时，满 `1.0s` 硬保底即刻转火 |
| **受击拉仇恨（Hit-Aggro Pull）** | 无 | **新增**：玩家对 Boss 造成有效权威伤害后 `2.5s` 内，只要处于合理交战距离（`≤ 1.35×` 最近玩家距离）且已过 `1.0s` 硬保底，Boss 在下一个主 AI 决策点优先回头反击攻击者 |
| 普通敌人索敌 | 仅白名单 7 种水晶峰怪 | **全部受管权威普通敌人**默认开启敏捷就近索敌（`0.45s` 防抖 + `15%` 距离门槛）+**受击即时转火**，并接入 `AlertRange` / `LineOfSightDetector` / `Walker` / `WalkerV2` 多玩家感知 |
| 决策状态与攻击子体继承 | 7 个 HK1 状态 + Grimm 特判 | 覆盖《丝之歌》实测 Boss/精英主 AI 决策状态族（`Idle*`、`Chase*`、`Choice*`、`Move Choice`、`Attack Choice`、`Distance Check`、`Alert*`、`Patrol*`、`Walk`、`Run`、`Hover*`、`Recover`、`Back To Idle` 等），严格排除 `Antic`/`Slash`/`Dash`/`Dive`/`Stab`/`Throw`/`Fire`/`Roar`/`Stun`/`Death`；权威 Boss 生成的投射物/攻击子体自动继承父级本次目标承诺 |
| 原版模式安全回退 | 权威倒地时转找存活队友 | 完整保留：切回「原版」时平时保持原生权威目标，仅当本机权威倒地/观战/死亡时自动转交同场最近存活队友，避免 Boss 发呆 |

## 2. 核心实现文件

| 模块 | 文件 | 职责 |
|---|---|---|
| 纯逻辑规则 | `src/SilkConnect/Targeting/TargetingRules.cs` | 候选人有效性筛选（2 秒新鲜度、排除倒地/观战/离场/重置/返回/非激活形象）、Boss 增强决策算法（`2.2s` 保持 / `1.0s` 保底 / `15%` 距离 / `CloseSnap` / `HitAggro` / `Inherited` / `RemoteSync` / `VanillaFallback`）、普通敌人就近与受击转火、主 AI 决策状态与非战斗对象排除 |
| 独立同步通道 | `src/SilkConnect/Targeting/TargetingNetwork.cs` | 独立 SSMP 通道 `"SilkConnectTargeting"`（协议 v1，零修改 `RoomPacket.Protocol`），同步房主模式（带客户端建连拉取防竞态重试）及 Boss 目标承诺（场景、实体路径、轮次、目标 ID、剩余保持毫秒）以支持迟入与权威交接无缝继承 |
| 运行时挂钩 | `src/SilkConnect/Targeting/TargetingRuntime.cs` | Harmony Transpiler 挂接 **75 项**《丝之歌》实测 AI 入口（不修改 FSM `Hero` 变量、不挪动本机主角/镜头/救援锚点、绝不作用于副本或非战斗对象）、`Fsm.EnterState` 主 AI 决策点监听、`AlertRange.IsHeroInRange` 与 `LineOfSightDetector.Update` 远程玩家感知、`Walker`/`WalkerV2` 地面寻路目标替换 |
| 插件与命令 | `src/SilkConnect/Targeting/TargetingPlugin.cs` | `[BepInPlugin("org.silkconnect.targeting", "SilkConnect Targeting", "0.1.0")]`，配置 `[Targeting] FlexibleTargeting = true`，提供 `/sctargeting` 聊天状态与测试探针 `/sctargetingprobe` |
| 战斗/房间/UI 桥接 | `src/SilkConnect/Combat/CombatRuntime.cs`、`WorldCombat.cs`、`Room/RoomPlugin.cs`、`Ux/SettingsModel.cs`、`SettingsOverlay.cs`、`UxPlugin.cs`、`UxLocalization.cs` | `AfterDamage` 上报受击攻击者、`AfterSpawn` 传递子体继承目标、只读暴露权威判定与 `SessionId`/`CurrentVisit`；Mod 配置与开房前弹窗新增 `Boss 与敌人索敌模式（房主）`（`灵活 / 原版`）及中英日三语 |
| 自动化验证 | `tests/TargetingRules/`、`tests/UxRules/Program.cs`、`scripts/Test-Targeting.ps1` | 90 项索敌纯规则单测、244 项 UX 规则断言与 4 组双端实机验收脚本 |

## 3. 已挂接的《丝之歌》1.0.30000 原生 AI 入口清单（75 / 75，零跳过）

实机启动 `probe.coverage` 实测 **`hooked=75 skipped=0`**：
- **位置、距离与坐标判定（12 项）**：`GetPosition`、`GetPosition2d`、`GetPosition2D`、`RigidBody2DGetPosition`、`CheckXPosition`、`CheckYPosition`、`GetDistance`、`GetDistanceV2`、`GetDistanceXYZ`、`GetXDistance`、`GetYDistance`、`GetClosestTargetDistanceX`
- **朝向、视线与瞄准射击（20 项）**：`CheckTargetDirection`、`CheckFacingTarget`、`CheckPassedTarget`、`MovedPastTargetEvent`、`CheckLineOfSight`、`FaceObject`、`FaceObjectV2`、`FaceObjectV3`、`FaceObjectV4`、`FaceObjectV5`、`FaceObjectAnim`、`FaceObjectTk2dSpriteScale`、`GetAngleToTarget`、`GetAngleToTarget2D`、`LookAt`、`LookAt2dGameObject`、`LookAt2dGameObjectSmooth`、`SmoothLookAt`、`SmoothLookAt2d`、`FireAtTarget`
- **追逐、飞行、行走、逃逸与盘旋（29 项）**：`ChaseObject`、`ChaseObjectV2`、`ChaseObjectV3`、`ChaseObjectGround`、`ChaseObjectVertical`、`ChaseObjectSpread`、`ChaseObjectWisp`、`DistanceFly`、`DistanceFlyV2`、`DistanceFlyV3`、`DistanceFlyHorizontal`、`DistanceFlySmooth`、`DistanceWalk`、`DistanceWalkVertical`、`DistanceWalkServitor`、`DistanceWalkServitorV`、`RunAway`、`SmoothFlyTo`、`FollowTargetPosition`、`FollowTargetPositionV2`、`SmoothFollowTarget2D`、`IdleBuzz`（`OnEnter`/`DoBuzz`）、`IdleBuzzV2`（`OnEnter`/`DoBuzz`）、`IdleBuzzV3`（`OnEnter`/`DoBuzz`）、`IdleBuzzV4`（`OnEnter`/`DoBuzz`）
- **以目标为基准的攻击生成与定位（10 项）**：`SpawnObjectFromGlobalPool`、`SpawnObjectFromGlobalPoolV2`、`SpawnObjectFromGlobalPoolDelay`、`SpawnObjectFromGlobalPoolOverTime`、`SpawnObjectFromGlobalPoolOverTimeV2`、`CreateObject`、`CreateObjectV2`、`CreateObjectsRandom`、`SetPositionToObject`、`SetPositionToObject2D`
- **C# 原生感知与地面 AI（4 项）**：`AlertRange.IsHeroInRange`、`LineOfSightDetector.Update`、`Walker.UpdateWalking`、`WalkerV2.Walking`
- **明确保留原生不改写对象**：`GetHero`、所有战斗副本、故事/剧情/任务/长椅/商店/NPC/门控/镜头/UI FSM。

## 4. 构建身份与验证结果

- **目标游戏**：Hollow Knight: Silksong `1.0.30000`（Steam build `22479045`）
- **严格编译（`TreatWarningsAsErrors=true`）**：
  - 无 SSMP Release：`0` 警告，`0` 错误
  - `WITH_SSMP` Release：`0` 警告，`0` 错误
  - **实测插件 SHA-256**：`98C4EF3D3F0BB58BAE20E88228D741FCC3744826BC23A7B9E70CBC9ADA4E998E`
  - **TestHarness SHA-256**：`ABD4BF6B0769DFB4FA04B633ED52711466D88F477CC20E4D6B3D885116EBC365`
- **全仓 8 组单元测试（共 1,581 项全部通过，0 失败）**：
  - `TargetingRules` **90/90**、`UxRules` **244/244**、`ScalingRules` **71/71**、`SkinRules` **37/37**、`VisualRules` **141/141**、`ProgressRules` **340/340**、`RescueRules` **70/70**、`RoomRules (WITH_SSMP)` **588/588**
- **隔离双端实机验收**（[`scripts/Test-Targeting.ps1`](../scripts/Test-Targeting.ps1)，隐藏静音窗口 `ux-a` / `ux-b`，端口 `57272`，报告 [`artifacts/targeting/20261202-105152-493-9e2da876/report.json`](../artifacts/targeting/20261202-105152-493-9e2da876/report.json)）：

| 用例 | 实机观测与验证结果 | 状态 |
|---|---|---|
| **Case 1：默认开启与 75 项 AI 挂接** | 冷启动自动生成 `FlexibleTargeting = true`；实机挂接 **`hooked=75 skipped=0`**，零异常 | PASS |
| **Case 2：房间同步、在线锁定与开房前切换** | 双端连接后同步 `flexible=True`；联机常规 `F8` 修改被锁（`err=locked-while-connected label=灵活（已锁定）`）；开房前配置弹窗可在 `原版` / `灵活` 间正常切换 | PASS |
| **Case 3：`Tut_02` 普通怪受击拉仇恨与原版切回** | 客机 `P1` 原生针击 `MossBone Crawler (5)` 后，房主权威立即切靶为 **`target=1 reason=HitAggro`**（`aggro=1 candidates=2`）；切回 `vanilla` 后双端同步 `flexible=False` 且返回 `-1`（纯原生） | PASS |
| **Case 4：`Tut_03` 苔骨母原生进场、实机动态切靶与权威交接** | 双方经原生 `Tut_01 → Tut_03 (right1)` 入口开战 `Mossbone Mother`；实时 AI 累计触发 **`redirects=647`**、`switches=4`（实测触发 `HitAggro`、`CloseSnap`、`Distance` 三类切换，以及 **`alertRemote=2`** 远程玩家 `AlertRange` 感知），在 `P0` 与 `P1` 间流畅切换目标；房主离场后客机 `P1` 无缝接管权威（`redirects=132`，`Mossbone Mother(B)->P1`） | PASS |

## 5. 剩余回归边界

- 本轮实机已完成 `Tut_02` 普通怪与 `Tut_03` 苔骨母双人战斗、受击拉仇恨、近身转火、远程警戒与权威交接验收；3 人以上同场拉扯、Boss 投射物空中目标继承实景观察、`Cog_Dancers`/`Belltown_Shrine`/`Song_04` 多目标表现与倒地/死亡观战实机回退待纳入后续统一全套可见窗口回归。
