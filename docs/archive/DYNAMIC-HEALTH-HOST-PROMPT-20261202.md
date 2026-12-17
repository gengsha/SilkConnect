# 动态血量与房主开房前配置提示实施与验收记录（2026-12-02）

## 1. 概述与来源声明

本次交付包含两项紧密衔接的功能：

1. **房主选档前模组配置提示（SilkConnect 原创 UX）**
   - 当玩家通过 SSMP 发起开房（`SSMP.Ui.UiManager.OnStartHostRequested` → 进入存档选择界面）并点击某个已有存档（`UIManager.UIContinueGame`）或新建存档（`UIManager.StartNewGame`）时，在真正建服与加载存档之前自动弹出一次丝之歌原生风格的「**开房前模组配置**」面板。
   - 房主联机规则置顶展示且全部可编辑；底部提供醒目的大黄蜂绯红丝绸按钮「**确认配置并进入游戏**」与「**返回选档**」。确认后立即保存全部配置并继续原生读档/建服，所改房主规则（含动态血量、救援等）**本局即刻生效**，无需重启（仅 Boss 伤害占比榜仍保持重启生效提示）。
   - 与客机加入警告 `SaveJoinConfirmation` 完全互斥（仅在 `OnStartHostRequested` 触发且 `!NetClient.IsConnected` 时挂起），绝不影响单人选档与客机入房。
2. **动态 Boss 血量（默认关）+ 普通敌人动态血量（默认关，手动二级开启）**
   - 移植自 `E:/projects/hollowConnect` 基线 `v0.3.3`（提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`），复用/改编算法与规则保留 `Copyright (c) 2026 HollowConnect contributors` 与 `GPL-3.0-only` 许可声明，来源文件包括 `BossHealthScale.cs`、`BossDamageScaling.cs`、`HealthManagerComponent.cs`、`CoopRuntime.cs`、`BossHealthParameterRow.cs`。
   - **严格父子开关约束**：
     - `DynamicBossHealth`（动态 Boss 血量）：默认 `false`。
     - `ExtraHealthPerPlayer`（每名额外队友增血比例）：默认 `0.6`（`60%`），合法区间 `0–400%`，界面支持 `‹ [输入]% ›` 与预设步进，非法数值直接拒绝。
     - `DynamicOrdinaryEnemyHealth`（普通敌人动态血量）：默认 `false`；**打开「动态 Boss 血量」时它仍保持 `false`，必须由房主手动单独打开**；关闭「动态 Boss 血量」时自动复位为 `false`，且任何配置加载/写入路径均强制守恒该不变量。

## 2. 核心实现文件

| 模块 | 文件 | 职责 |
|---|---|---|
| 纯逻辑规则 | `src/SilkConnect/Scaling/HealthScalingRules.cs` | HC `v0.3.3` 几何级数倍率 `M(N, p) = min(10, 1 + p + … + p^(N-1))`、2 秒在线新鲜度与生命状态筛选（倒地/死亡观战计入，离场/过期/返回/重置/主动观战排除）、小数余量预算 `DamageScalingBudget`、Boss vs 普通敌人分类规则、配置解析与不变量 |
| 房间同步 | `src/SilkConnect/Scaling/HealthScalingNetwork.cs` | 独立 SSMP 插件通道 `"SilkConnectScaling"`（协议 v1），开房瞬间读取最新房主配置并广播给全员、迟入与重连者 |
| 权威扣血挂钩 | `src/SilkConnect/Scaling/DynamicHealthRuntime.cs` | 每实体（遵循 `sendDamageTo` 合并多部位）维护独立余量预算；挂钩 `HealthManager.ApplyExtraDamage(int / HitInstance)` 与 `NativeDamageCapture.WriteHp`；仅在有效战斗权威执行，副本绝不二次缩放；脚本秒杀（`Generic` / `>= 9999`）与 1 HP 易碎物件自动放行 |
| 插件入口 | `src/SilkConnect/Scaling/HealthScalingPlugin.cs` | `[BepInPlugin("org.silkconnect.scaling", "SilkConnect Scaling", "0.1.0")]`，维护父子配置不变量、注册 `/scscaling` 状态命令与房间测试探针 `/scscalingprobe` |
| 战斗/房间桥接 | `src/SilkConnect/Combat/NativeDamageCapture.cs`、`CombatRuntime.cs`、`WorldCombat.cs`、`Room/RoomPlugin.cs` | 只读暴露 `IsManagedReplica` / `IsDedicatedBoss` / `IsInNativeBossScope` 与 `RoomClient.SnapshotPresenceSamples()`（零协议变更，`RoomPacket.Protocol` 仍为 `"44"`）；`NativeDamageCapture.WriteHp` 在原生 `SilkGain` 之后、权威写入 `health.hp` 与记录伤害账本之前执行缩放 |
| 房主选档提示 | `src/SilkConnect/Ux/HostLaunchPrompt.cs` | Postfix 监听 `SSMP.Ui.UiManager.OnStartHostRequested`、Prefix 拦截 `UIContinueGame` / `StartNewGame` / `UIGoBack` / `OnSaveMenuBackPressed`，清理 SSMP 残留 `isFadingMenu`，确认后无感恢复原生读档与建服 |
| HC 风格局域网联机菜单 | `src/SilkConnect/Ux/LanMenuRules.cs`、`LanMultiplayerMenu.cs` | 改编自 HC `v0.3.3` `ConnectInterface.cs` / `NativeConnectionMenu.cs` / `UiManager.cs`（`GPL-3.0-only`）；将主菜单 SSMP 按钮中文化为「**局域网联机**」（ZH/EN/JA），以丝之歌原生风格单列竖排（玩家名、未聚焦自动掩码的服务器地址、端口、加入游戏、主持游戏、提示语、返回）默认替代 SSMP 英文三标签页；默认彻底隐藏 Steam/大厅入口 |
| 模组配置 UI 与房间锁定 | `src/SilkConnect/Ux/SettingsModel.cs`、`SettingsOverlay.cs`、`UxPlugin.cs`、`UxLocalization.cs` | 新增开房前提示模式、绯红丝绸「确认配置并进入游戏」大按钮、缩进子行 `↳ `、百分比输入、中/英/日三语词条；`IsConnectedOrHosting()` 补全 `NetServer.IsStarted` 服务端运行态检查；`RoomServer` 改为开房时热读取 `BossDamageRanking`（全部 9 项房主项均免重启）；配置最底部新增 `实验性联机（风险自担）` 开关控制是否显示 Steam/大厅入口 |
| 自动化测试 | `tests/ScalingRules/`、`tests/UxRules/Program.cs`、`scripts/Test-DynamicHealth.ps1` | 71 项缩放纯规则单测、234 项 UX/LAN 规则断言与 7 组隔离双端实机验收脚本 |

## 3. 构建身份与测试环境

- **目标游戏**：Hollow Knight: Silksong `1.0.30000`（Steam build `22479045`）
- **编译验证**：
  - 无 SSMP Release（`TreatWarningsAsErrors=true`）：`0` 警告，`0` 错误
  - `WITH_SSMP` Release（`TreatWarningsAsErrors=true`）：`0` 警告，`0` 错误
  - **测试插件 SHA-256**：`44CD5DFA8F327995364FB032D8AFF519ADA0CFAF3A0F5EB33DEE228CED9ED7DC`
  - **TestHarness SHA-256**：`ABD4BF6B0769DFB4FA04B633ED52711466D88F477CC20E4D6B3D885116EBC365`
- **规则单元测试**：
  - `ScalingRules`：**71 / 71** 通过（公式 `1.6x / 1.96x / 2.44x / 10x` 上限、2 秒新鲜度、倒地/死亡观战/主动观战/重置筛选、小数余量累计与零整数扣血、父子开关不变量、Boss/普通怪/召唤物分类）
  - `UxRules`：**234 / 234** 通过（含 LAN 表单校验、地址掩码、失败原因映射、`room.bossRanking` 免重启、以及 `ux.ssmpSteamEntry` 位于配置表最底部的断言）
  - `SkinRules`：**37 / 37** 通过
  - `VisualRules`：**141 / 141** 通过
  - `ProgressRules`：**340 / 340** 通过；`RescueRules`：**70 / 70** 通过
  - `RoomRules` 战斗/原生扣血/Boss 生命周期/伤害占比榜子项全部通过

## 4. 隔离双端实机验收结果

- **验收脚本**：`scripts/Test-DynamicHealth.ps1`（隔离档案 `ux-a` / `ux-b`，隐藏静音窗口，UDP 端口 `53551`，重开房端口 `54446`）
- **归档报告**：[`artifacts/scaling/20261202-011124-996-9b6c9d46/report.json`](../artifacts/scaling/20261202-011124-996-9b6c9d46/report.json)（前次 6 组报告 [`20261202-004830-872-afb6356b/report.json`](../artifacts/scaling/20261202-004830-872-afb6356b/report.json) 亦全绿保留）

| 用例 | 实机观测与验证结果 | 状态 |
|---|---|---|
| **Case 1：默认配置与挂钩安装** | 清理配置后冷启动：`[scaling] client.ready`、`[ux] host-prompt.installed`、`[ux] lan-menu.installed` 均就绪；双端自动生成 `DynamicBossHealth=false`、`DynamicOrdinaryEnemyHealth=false`、`ExtraHealthPerPlayer=0.6`、`ShowSsmpSteamLobbyEntry=false` | PASS |
| **Case 2：联机默认态与在线锁定** | 双方在 `Tut_02` 联机后均同步为 `boss=False ordinary=False multBoss=1 multOrd=1`；常规 `F8` 设置页尝试修改 `scaling.dynamicBossHealth` 返回 `ok=False err=locked-while-connected` | PASS |
| **Case 3：开房前提示与严格父子约束** | 打开 `host-prompt` 后：① 母开关关闭时试图开启普通敌人返回 `err=parent-disabled`；② 开启母开关 `DynamicBossHealth=true` 后，磁盘配置确认 `DynamicOrdinaryEnemyHealth` **仍为 `false`**；③ 参数接收 `80%` 并拒绝越界 `999%`（`err=invalid-percent`）；④ 手动开启普通敌人成功；⑤ 关闭母开关后普通敌人自动复位 `false`；⑥ `cancel` 与 `confirm` 回调及配置落盘均正确触发 | PASS |
| **Case 4：仅开 Boss 时普通怪不缩放** | 房主开启 `boss=True, ordinary=False, 60%`，双端同步 `multBoss=1.6, multOrd=1`；客机原生针击（5 伤害）`Tut_02` 的 `MossBone Crawler (4)` 扣满 **5 HP**（`10 → 5`），双端一致且 `scaledHits=0` | PASS |
| **Case 5：手动开启普通怪 + 远端权威 + 回丝 + 离场归 1.0x** | 房主开启 `boss=True, ordinary=True, 60%`，双端同步 `multOrd=1.6`；客机远端针击 `MossBone Crawler (3)` 经房主权威结算 `5 / 1.6 = 3.125 → 扣 3 HP`（`10 → 7`，余量 `0.125`），双端血量一致（无副本二次缩放），攻击者（客机）独占获得 `+1` 原生灵丝、房主 `+0`；房主再击一针 `7 → 4`（余量 `0.25`）；客机切回 `Tut_01` 后房主立即回到 `players=1, multBoss=1, multOrd=1` | PASS |
| **Case 6：原生 Boss 战（`Tut_03` 苔骨母）** | 双方经原生 `Tut_01 → Tut_03 (right1)` 入口入场触发 `Mossbone Mother`（`120 HP`，`boss=True, ordinary=False, 60% → 1.6x`）；客机与房主交替进行 8 次 5 伤原生针击，血量轨迹实测为 **`120 → 117 → 114 → 111 → 108 → 105 → 102 → 99 → 95`**（前 7 击各扣 3、第 8 击累计 `8 × 0.125 = 1.0` 进位扣 **4**，总计 `40 / 1.6 = 25`），双端最终血量一致为 `95`，遥测 `lastKind=Boss lastRem=0` | PASS |
| **Case 7：HC 风格局域网入口、默认隐藏 Steam、服务端锁与免重启伤害榜** | ① 实机主菜单按钮文本确认已本地化为 **`局域网联机`**；② 默认 `steamVisible=False`，尝试进入 Steam/大厅返回 `ok=False`；③ 房间运行中 `serverRunning=True locked=True`，修改 `ux.ssmpSteamEntry` 与 `room.bossRanking` 均返回 `err=locked-while-connected`；④ 打开配置最底部实验性开关后可正常切入 SSMP 原生 Steam/大厅（`ok=True nativeMenu=True`），关回后重新隐藏；⑤ 在开房前提示里开启 `room.bossRanking=true` 后停服并在端口 `54446` 重新开房（**未重启游戏**），`RoomServer` 立即热生效 `rankingActive=True` | PASS |

## 5. 已知边界与后续回归项

- 本轮实机验证使用隐藏静音客户端与探针命令覆盖了 `HostLaunchPrompt` 回调、配置落盘、普通怪开关隔离与 `Tut_03` 真实 Boss 战；可见窗口下的实际鼠标点击 SSMP「开房 → 选档 → 弹出配置 → 确认进入」完整图形路径、3 人以上并发倍率、Boss 阶段切换/权威交接中跨权威续接余量，以及倒地/死亡观战实机人数口径可在后续整套可见窗口联机回归中一并补验。
