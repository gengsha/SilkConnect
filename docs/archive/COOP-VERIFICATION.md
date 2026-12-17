# 联机移植验收

当前候选（2026-12-04）为协议 56。房主和客机需要同时更新。默认只共享房主本机确认的进度。房主在可信私局可用 `Cooperation.TrustGuestProgress` 接受客机上报。漂泊者披风与针技只共享资格，由各存档的原生流程发放能力。

## 2026-12-04 · 战斗同步重构

`Bone_03` 的三只 Goomba 和五只 Circler 使用专用副本。权威端运行原生 AI，副本使用 Kinematic 刚体并停用原生 AI。位置、动画与接触伤害分别更新。接任端继承 HP 和死亡终态，活体从审核过的 FSM 入口继续，进行中的招式可能重走准备动作。缺恢复状态时保持冻结。其他实体仍依赖原有完整快照。`Bone_03` 的子级粒子和循环音频还需逐项检查。

远端玩家单根动画改用 `anim/1`，直接应用到根动画组件。遭遇战把原生恢复快照和表现树捕获分开调度，客机每帧最多应用一份遭遇表现。专用单敌人在无同场队友时也停止发送无人接收的姿态。原生物理订阅恢复通过枚举已注册的 responder 筛选当前 actor 的订阅，仍调用游戏的 `Remove(FsmStateAction)` 执行移除。协议 56 需要两端同时升级。

本机 Steam `1.0.30000`，Steam build `22479045`，Unity `6000.0.50f1`。Release 插件 SHA-256 `E0B9F354662360D0A527881544C4A9605BE5F8B2E0C391F65D796FF7CF75A091`，Harness SHA-256 `DA6F3B670D07B284ED6FCBB394FD25D9FACB4C581DE0E79D8E28F3C5E7C7465F`。构建零警告零错误，九套规则通过 1817 项，其中 RoomRules 711 项。机器报告 `artifacts/compact1204-all-rules.json`。使用隔离存档并通过原生场景入口运行下列探针。

| 场景 | 实机结果 | 主线程同步峰值 |
| --- | --- | --- |
| `Bone_03` 双端首击 | 入场后 91 ms 首次接触，双端 30 → 25 HP。权威未运行完整 FSM 和表现树捕获 | 主机 26.020 ms，客机 15.218 ms。权威单次 `HealthManager.Hit` 21.118 ms |
| `Mosstown_02` 双端首击 | 入场后 146 ms 首次接触，双端 15 → 10 HP | 主机 97.544 ms，客机 17.520 ms。主机完整 FSM 捕获峰值 79.271 ms |
| `Song_04` 投掷铃与活体交接 | 双端收到投掷铃，原权威离场后回收，继任通关，双端通过原生出口 | 主机测量窗口 P99 2.7 ms、峰值 121.384 ms，客机窗口 P99 3.0 ms、峰值 5.394 ms。主机恢复回调单次最高 43.1 ms |
| `Song_04` 单人第一波 | 583 个战斗窗口帧均低于 10 ms，无完整 FSM 或表现树捕获 | 战斗窗口最高 5.263 ms，包含入场的完整 visit 最高 22.468 ms。窗口内整帧间隔 P99 35.507 ms、最高 68.852 ms |

`syncFrames` 按 Unity 帧累加最外层战斗采样、Tick 和房间战斗收包，嵌套计时只用于定位。P99 向上取至 0.1 ms。首击报告 `artifacts/profiles/compact1204-verified-a/runs/20261204-212538-128-b3a59028/first-combat-64709-fc2a162d/report.json`。单人报告 `artifacts/solofight-p56-final/trace.json` 与 `combat.json`。投掷铃交接双端追踪存于 `artifacts/profiles/compact1204-verified-a/runs/20261204-212143-172-f50e80a5/song04-28323-318dfafc/song-finished-motion.json` 与 `artifacts/profiles/compact1204-verified-b/runs/20261204-212208-705-52ea3698/song04-28323-41e01dcd/song-finished-motion.json`。

`Bone_03` 迟入继承损血和死亡、离场交接、场景重开与原权威异常退出均通过。报告 `artifacts/profiles/compact1204-verified-a/runs/20261204-212659-616-1d897355/world-recovery-53315-f811f767/world-recovery.json`。同协议的前序构建还通过了 `-MissingCheckpoint` 和 `Song_04 -QueuedHandoff`，分别见 `artifacts/profiles/compact1204-verified-a/runs/20261204-211506-671-cf805352/world-recovery-50654-3003a506/world-recovery.json` 与 `artifacts/profiles/compact1204-verified-a/runs/20261204-210548-787-870d5810/song04-28323-c69f34b0`。

设计参考本机 hollowConnect `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`。本轮实现未引入参考仓库的源码，现有文件的 GPL 来源声明保留。当前同步峰值仍受冷路径原生命中、未迁移敌人的完整 checkpoint 和活体交接恢复影响。三个路径仍需分别通过 10 ms 峰值验收。

### 2026-12-04 · 空房 WorldPublish 重负载修复

本轮在本机 Steam 游戏 `1.0.30000`、Steam build `22479045` 上验证。空房修复构建的 Release 插件 SHA-256 为 `CF14E1069FC6ACC6E36A8605D8B843FAA381B633150C5C57A8228F393C992C2F`，测试 Harness SHA-256 为 `A75DDE63B1E9A26CEBF8CD666262137EEBF3A2B814E0659B9565E847221EB5B7`。`Build.ps1 -WithSSMP -Configuration Release` 零警告、零错误，RoomRules 为 512/512。

- 普通世界的空房 `WorldPublish` 只保留生命周期、HP、生命状态和位姿。`ReplicaPresentation.Capture` 与普通敌人的 `NativeFsmCheckpoint.Capture` 延后到同场景出现队友后，表现和 checkpoint 共用每帧一个重工作预算。Boss 和 BattleEncounter scope 保留完整发布。普通敌人的首击继续通过权威结算，并用轻量发布保留 HP 以及死亡状态。
- 冷进程空房从 `right1` 进入 `Bone_03`，完整场景访问 10.12 秒。`WorldCombat.Tick` 均值 `0.040 ms`、峰值 `4.616 ms`，相对 `audit1204-empty-final` 的 `113.734 ms` 峰值下降。7 个 `WorldPublish` 共 `1512` 字节，`nativeBytes=0`、`presentationBytes=0`。`ObserveNative` 8 次，均值 `0.004 ms`、峰值 `0.022 ms`。证据见 `artifacts/audit1204-empty-fix-final2/combat.json`、`artifacts/audit1204-empty-fix-final2/trace.json` 和 `artifacts/audit1204-empty-fix-final2/manifest.json`。
- `Test-FirstCombatHit.ps1` 通过。`Bone_03` 首击延迟 `77 ms`，双端 `30 → 25 HP`。`Mosstown_02` 首击延迟 `132 ms`，双端 `15 → 10 HP`。证据目录为 `artifacts/profiles/first-combat-a/runs/20261204-175942-878-a77a5f9a/first-combat-49869-2c8937b5` 和 `artifacts/profiles/first-combat-b/runs/20261204-180007-460-bc0172bd/first-combat-49869-b8242811`。
- `Test-WorldRecovery.ps1` 通过。覆盖空房先击杀后的迟入终态、缓存 checkpoint 后交接、场景重开、救援流程和非正常断线接管。证据目录为 `artifacts/profiles/cadence-world-a/runs/20261204-180123-788-8de0959e/world-recovery-60566-945cf7a3` 和 `artifacts/profiles/cadence-world-b/runs/20261204-180148-317-7b58a499/world-recovery-60566-09d32815`。
- 原生 Boss 入口的 `Test-NativeBoss.ps1 -MidPhaseHandoff` 在该空房修复构建验证通过，证据目录为 `artifacts/profiles/native-cog-a/runs/20261204-181000-195-f147a1b5/native-cog-28369-b73a7beb` 和 `artifacts/profiles/native-cog-b/runs/20261204-181025-170-ec2e00a0/native-cog-28369-3e0f6c15`。原版 Boss 自然触发路线仍是既有覆盖缺口。本轮双端 `Player.log` 仍能看到 SSMP 退出阶段的 `InvalidOperationException: Cannot send data when client addon has no ID`，没有观察到新的 `NullReferenceException` 或 `world-combat` 错误。日志保留在各运行目录的 `Player.log` 与 `BepInEx.log`。

当前门控的边界是空房普通敌人不保留周期性原生 checkpoint。队友出现后按帧采集。原权威离场且服务端缺少已确认活体的 checkpoint 时，接任者保持冻结、未就绪，后续需等有效的恢复状态或重开场景实例。

### 能力门禁加固后的复测

Visit 的 `CombatCapable` 直接取战斗运行时的初始化结果，沿用协议 54 的封包和服务端门禁。本次 Release 插件 SHA-256 为 `99B584DC6B0711B893FBE2D04E290EA038380C81BA833CFC9C2C8648F8D5D36A`，测试 Harness SHA-256 为 `3117D17C4B4FC6544035FE3BECE353FF98670D253A0F8E95026A0D3353565BB2`。Steam 游戏仍为 `1.0.30000` / `22479045`。Release 零警告零错误，RoomRules 702/702、ProgressRules 362/362，报告为 `artifacts/audit1204-cadence-rules.json`。

- 冷进程空房进入 `Bone_03/right1` 的 10.08 秒完整 visit 中，`WorldCombat.Tick` 均值 0.041 ms、峰值 3.786 ms，`ObserveNative` 8 次、峰值 0.018 ms。7 个轻量 `WorldPublish` 共 1512 字节，`nativeBytes=0`、`presentationBytes=0`。证据为 `artifacts/audit1204-empty-cadence-check/combat.json`、`manifest.json` 和 `bepinex.log`。这些是场景 visit 内的方法耗时。
- `Test-WorldRecovery.ps1 -MissingCheckpoint` 在迟入前拦截原权威的所有 `WorldCheckpoint`。迟入者拿到 30 HP 活体状态。探针累计拦截 9 次发送，其中 7 次发生在 `Bone_03`。原权威离场后，接任者进入新 epoch，原有 P1-6 守卫保持 `ready=false` 和 `frozen=true`，一秒后复核仍然如此。证据为 `artifacts/profiles/audit1204-nocp-a2/runs/20261204-183049-334-9930c177/world-recovery-52530-da3b7133/world-recovery.json` 及两端运行日志。首次尝试在 SSMP DTLS 握手失败后退出，日志在 `audit1204-nocp-a` 与 `audit1204-nocp-b` 的运行目录。专项注入覆盖普通场景，遭遇路径复用相同的 WorldCombat 守卫。
- `Test-FirstCombatHit.ps1` 在该构建通过。`Bone_03` 和 `Mosstown_02` 的入场至首击接触分别为 70 ms、128 ms，双方 HP 分别收敛到 25、10。双端单次动态补丁安装峰值最高 7.996 ms。出现队友后，`Bone_03` 权威端仍记录到 27.838 ms 的单次原生 checkpoint 捕获和 40.864 ms 的 `WorldCombat.Tick` 峰值。证据为 `artifacts/profiles/audit1204-cadence-hit-a/runs/20261204-183704-097-f2c6081b/first-combat-52523-4d7373fd/report.json`。
- `Test-Fragments.ps1` 在该构建通过。9 份原生拾取完成两次合成，验证保存后弹窗、重连和重启去重。日志在 profile `audit1204-cadence-frag-a` 的 `20261204-183859-994-976247c4` 和 `audit1204-cadence-frag-b` 的 `20261204-184115-366-9851f84a`、`20261204-184226-214-9cd94077`。
- `Test-ItemFragmentSpotCheck.ps1 -LegacyBellhartPouch` 在该构建复测通过。覆盖来源不明的面具碎片拒发、补入确切原生回执后重试、退役工具袋来源对账、23 项共享来源与重载去重。证据为 `artifacts/profiles/audit1204-item-b2/runs/20261204-183502-405-be67f7b4/item-fragment-spotcheck-50364-4e023b53/`。

## 2026-12-04 · 协议 54 审计收尾（空房重负载修复前）

本轮使用本机 Steam `1.0.30000`、build `22479045`，`Assembly-CSharp` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。双端均使用隔离 profile 和可丢弃存档。Release 插件 SHA-256 `E9253C33DC17E2FBA45F967342EE6B033484F3A7B3ADB8A5CB21A34C6696680B`，测试 Harness SHA-256 `21519CB4FED4AC580DBF4F3B2F1AFD3C1844E3C88D424BD1A3EAE8603FCCBF14`。`Build.ps1 -WithSSMP -Configuration Release` 零警告、零错误。九套规则通过 1808 项，含历史工具袋凭据去重和对账状态断言。机器报告 `artifacts/audit1204-final-rules.json`。

### 场景首绑及权威恢复

- `ObserveNative` 只登记待观察对象。独处权威仍建账并跟踪生命、死亡和交接快照。出现同场景队友或成为副本后，每帧最多扫描一个对象层级、安装一个原生方法补丁。按类型和方法去重。数量限制涵盖首击和战斗波次入口，单次 Harmony 安装费用仍随方法变化。
- 冷进程空房，从 `right1` 进入 `Bone_03`。协议 53 与最终 54 的同次场景访问均登记 8 次。`ObserveNative` 平均 **13.522 → 0.004 ms**，峰值 **105.364 → 0.020 ms**。54 的访问内没有动态补丁安装。54 的帧采样从发起切场前开始，覆盖首绑和入场后约 8.7 秒。跨切场的帧间隔仍有 292.5 ms，首绑日志附近还有 125.0 ms 帧间隔。最终构建 `WorldCombat.Tick` 峰值仍为 113.7 ms。用于比较的是同一方法的整次 visit 计时。旧版帧窗口从场景到达后开始，且本次旧版 `Tick` 样本含 8.8 秒离群值。日志、清单、逐帧间隔及方法统计见 `artifacts/audit1204-empty-baseline/` 与 `artifacts/audit1204-empty-final/`。
- `Test-FirstCombatHit.ps1` 最终构建双端通过。`Bone_03` 入场后 82 ms 命中，双端 30 → 25 HP。`Mosstown_02` 入场后 132 ms 命中，双端 15 → 10 HP。权威端结算两次命中。两边整次访问的单次动态补丁安装峰值分别为 `Bone_03` 4.564/4.793 ms、`Mosstown_02` 7.394/12.006 ms。报告 `artifacts/profiles/audit1204-final-entry-a/runs/20261204-154622-733-c450e306/first-combat-52059-d3ee7c0c/report.json`。
- `Test-WorldRecovery.ps1` 最终构建通过独处阶段的伤害和击杀、迟入继承 HP 和终态、离场后副本从快照接管，以及断线接管。新场景实例允许旧副本按精确 authored identity 用当前活体快照重绑本地原生死亡对象。报告 `artifacts/profiles/audit1204-world-a/runs/20261204-154251-125-6352c6a2/world-recovery-50143-6d0ea7bf/world-recovery.json`。
- `Test-NativeBellBeast.ps1 -VerifyCombat -VerifyHandoff` 从隔离档经 `Bone_05/left1` 后步行触发原生 Return Battle。客机针击后 Bell Beast 从 150 到 115 HP，退出再加入时看到飞行中的铃铛，房主退出后客机接管并完成就绪。双端探针与 BepInEx 日志目录分别为 `artifacts/profiles/audit1204-bell-a/runs/20261204-154950-843-a5377728/` 和 `artifacts/profiles/audit1204-bell-b/runs/20261204-155031-459-ec19caa4/`。原版 BattleScene Boss 自然触发假死和回血的路线仍待覆盖。
- `Test-LibraryEncounters.ps1 -ApproachFixture -ReadyTimeout` 通过。双方从 `Library_02/left2` 步行触发入场。探针丢弃首次 `EncounterReady` 后，第二个进入战斗的成员以新 epoch 接管同一 attempt，完成原生针击清场，两端均通过右侧战斗门。双端 BepInEx 日志与探针目录为 `artifacts/profiles/audit1204-library-a/runs/20261204-160528-236-c890d4c0/` 与 `artifacts/profiles/audit1204-library-b/runs/20261204-160605-234-4f9ecf40/`。
- P1-6 复核确认普通世界 `WorldReady` 与通用遭遇的 `ScopePrepared` 均调用现有 `PrepareNativePromotion`。已确认活体缺原生 checkpoint 时继续等待。该构建实机验证了正常接管。普通场景的缺失 checkpoint 故障注入见上方复测。

### 存档来源对账

- 历史 Bellhart 工具袋只在本机已有 `PurchasedBelltownToolPouch` 或 `SilkConnect/Upgrade/ToolPouchBellhart` 回执时记为已用的一档，两条同存只计一次。该 ID 继续退役。支持构建的 `PlayerDataFixer.FixSilkSpools` 校正逻辑与目录中的 18 项可核对源一致。`Hang_09`、`Wisp_06` 的制作逻辑存在共用工具袋奖励分支，尚无证据可据持久回执区分来源。原生 CIL 记录为 `artifacts/audit1204-native-spool-il.txt` 和 `artifacts/audit1204-quest-end-il.txt`。
- 其他缺凭据、多凭据、非法原生状态以及到上限的情况继续安全拒发。疑难项可在 BepInEx 中搜索 `[progress] union-blocked`，按 `slot`、`kind`、`pending`、`reason`、原生等级或余数及 `receipts` 核对存档。对账状态变化后会重新记录。找回明确的原生领取凭据后，仍在队列中的奖励会重试，并走原保存门禁。无法确认时请保留原档及日志。
- `Test-ItemFragmentSpotCheck.ps1 -LegacyBellhartPouch` 最终构建通过。隔离客档预置旧购入标记和一档工具袋，继续接收合法工具袋来源。另预置一片无凭据的面具碎片，确认拒发及 `MissingReceipts` 日志。给夹具补入相符的原生 `Peak_06/Heart Piece` 回执后，待发面具碎片补发，并在存档重载后去重。证据 `artifacts/profiles/audit1204-item-b/runs/20261204-154412-784-05582b50/`。
- 同协议早期构建 `2B98F4D84462B27D44C58EBE12A2CFEDDF0195265FA6BD696F35B720CC288EB2` 通过 `Test-Fragments.ps1` 的 9 个原生 FSM 拾取、两次完整合成、保存后弹窗、重连和重启去重。三份运行清单和日志在 profile `audit1204-frag-a`、`audit1204-frag-b` 下。

### 房间版本与能力

协议 54 为可靠的房间成员封包增加 `CombatCapable` 布尔位。协议 53 的旧封包没有该位，因此需要改变 SSMP 的 SilkConnect addon 版本。战斗初始化成功的客户端才发布 Visit。服务端先检查该位，再登记 visit、候选权威及延迟提交队列。不支持的游戏构建或战斗初始化失败时，连接和 `/scroom` 提示具体原因。基础 SSMP 连接仍可成功，房间账本以通过能力检查的 visit 为准。

隔离探针连接实际协议 53 客户端和最终 54 房主，SSMP 握手拒绝并报告双方模组不兼容。在同一受支持的 Steam 安装上，两个测试副本分别模拟构建判定失败和发送 `CombatCapable=false`。两者都建立基础 SSMP 连接，服务端均未登记其 visit。模拟构建判定失败的客机在连接时和执行 `/scroom` 时都收到兼容提示。探针只改隔离启动所用的测试 DLL，实际旧游戏与 hook 初始化失败尚未实测。包含两种测试 DLL 的 SHA-256、日志及清单的报告位于 `artifacts/audit1204-compatibility/report.json`。

## 2026-12-04 · 协议 53 基线

游戏 `1.0.30000`，Steam build `22479045`。该版 Release 插件 SHA-256 `66DE8ED6108F15AAEB22C23900C6B5FE15845FC2243BE2D77D6484588C0843F9`，测试 Harness SHA-256 `FE595A4ADFA14CCAA50901FB7C76A6A73E218D68B067CBDC1237297724E55AAC`。Release 构建零警告、零错误，九套规则共 1806 个断言通过。规则报告 `artifacts/rules/p53-imbuement/report.json`。

- `Test-NativeHealthActions.ps1` 使用该版构建。从隔离档经原生入口进入 `Abyss_02`，由房主触发原生孵化。PlayMaker `SetHP` 将 Gloomfly 从 50 改到 44 HP。客机用原版毒附魔针击后，权威端结算针击至 32 HP，再由原生毒伤分别扣到 31、30 HP，客机逐笔接收相同血量且没有添加自己的伤害标签。原版 `DamageEnemies` 在 `HealthManager.Hit` 后处理附魔。普通世界、单敌和通用遭遇战的远端回放共享这个入口，副本的本地附魔和标签扣血经过权威检查。
- 同次运行从 `left2` 进入 `Library_02`，双方步行触发第一场原生战斗。测试夹具在同一 attempt 对实际战斗槽执行 `SetSpecialDeath`、`SetHP` 和 `AddHP`。权威端与副本从 30/30 HP 变为 0/1 HP，再恢复为 19/19 HP，两端保留各自原有实例且波次与剩余敌数不变。客机随后用原生针击结算到 0 HP 并移除副本槽。终态收到回填的拒绝由 `RoomRules` 覆盖。两端正常退出，实机报告 `artifacts/profiles/p53-entry-close-a/runs/20261204-144646-097-114cb469/native-health-60701-d5c4052d/report.json`。
- `Test-CollectorExtraDamage.ps1` 在该版构建复验两种额外伤害入口。客机调用保持 15 HP，房主分别触发 `DamageEffectTicker.Update` 和 `ApplyExtraDamage(HitInstance)` 后双端同步到 13、11 HP，原生 ticker 最终结算到 0 HP 和 `Dead`。实机报告 `artifacts/profiles/p53-current-extra-a/runs/20261204-144921-574-b11bb85c/collector-extra-49932-2bcb8d11/report.json`。
- `Test-GuestProgressIsolation.ps1` 在该版构建验证默认 `TrustGuestProgress=false`。珊瑚钟殿双方起初均为 0 把钥匙且原生拾取点可用。仅客机调用原生拾取后持有 1 把钥匙并提交本机回执。双方继续联机 3 秒，覆盖定时上报窗口。房主仍为 0 把钥匙，原生持久标记与房间账本均未写入。房主保存、重载并回到拾取场景后结果一致。实机报告 `artifacts/profiles/p53-entry-close-a/runs/20261204-145443-688-bda30e20/guest-progress-64243-4381d1ec/report.json`。
- `Test-FirstCombatHit.ps1` 在该版构建复验客机首击。`Bone_03` 入场后 73 毫秒命中，双端 30 → 25 HP。`Mosstown_02` 入场后 125 毫秒命中，双端 15 → 10 HP。两次均由权威端扣血。普通世界的场景基线已到、目标快照待确认时，入场命中最多等待两秒，并受 visit、epoch 和目标生命周期约束。实机报告 `artifacts/profiles/p53-entry-close-a/runs/20261204-145159-660-cb666742/first-combat-52845-43275dec/report.json`。

仍待实机覆盖的是原版 BattleScene Boss 自然触发假死和回血的完整路线、独立电击和 Mother 特殊阶段、连续 8–10 次附魔针击的日志计数与击杀归属。

同协议构建 `0EE81CEBDA1D361782293D517703FF877FC6689AC0D755EEB82776B694FBE5FA` 的 Collector 用例用原生 `DamageEffectTicker.Update` 和 `ApplyExtraDamage(HitInstance)` 跑通两种额外伤害入口。两者在客机副本上保持 15 HP，在权威端结算后双端依次同步到 13、11，最终由 ticker 降到 0 并同步 `Dead`。`Bone_03` 丢弃首次 `WorldReady` 后，约 20 秒触发轮换。双方留在场景，第二位玩家在新 epoch 就绪，首位玩家收到新权威状态。Collector 丢弃首次 `Ready` 后也完成了轮换，新权威继续结算了两种额外伤害并在两端同步死亡。运行脚本为 `Test-CollectorExtraDamage.ps1`（可加 `-ReadyTimeout`）和 `Test-WorldRecovery.ps1 -ReadyTimeout`。

同协议构建 `6CFF514783AF386CF1A5FC63AEA4713CDA2C877CA37E12EB310D0576C8F4F85E` 上，低语书库首场也触发了就绪超时。首位玩家原生入场后，测试丢弃其 `EncounterReady`。另一位玩家独立进入后在 epoch 2 接管原尝试，随后由客机原生针击清场，两端通过右侧战斗门。运行脚本为 `Test-LibraryEncounters.ps1 -ApproachFixture -ReadyTimeout`。

同一构建的 `Test-Rescue.ps1 -ReconnectBudget` 验证了客机用尽一次救援机会后重连，在玩家 ID 改变的情况下，房主和客机仍记录已使用 `1/1`。

同协议较早构建 `6AB62C2C79A0A34F2722F4AC20C878A0336F327C1870F7CEA280C8C51E2A1532` 通过双端选档、五组进度门禁、皮肤隔离和 `/tp`。Cog 经原生入场、换权威及终局续接，两端均走原生出口进入 `Cog_04`。低语书库首场 `BattleScene` 经双端独立入场、原生针击结算和开门，两端均通过右侧原生战斗门。强制结束房主进程后，倒地客机触发原生死亡，尸体留在 `Tut_02`，并在个人复活点 `Tut_01` 恢复控制。

2026-12-02 的协议 45 候选、专项验证和接续顺序保留在 [历史收尾交接](PRE-INTEGRATION-20261202.md) 和 [机器记录](pre-integration-verification-20261202.json)。下文记录分别对应各自日期的构建。

2026-12-01 晚：协议 37 已补原生碰撞代理/回调、物理守卫与交接帧恢复。协议 38 的 Song_04 投射物交接已通过后续原生针击清场、波次重叠、双端终局续接、战斗门通行及 Song_10 原生跨房出口；此前探针提前跳过入场与动态代理缺失的失败记录保留。Library 双控制器玩法及三模块总验收仍未完成。详见 [战斗实施记录](COMBAT-IMPLEMENTATION-20261201.md#protocol-3637-checkpoint-and-projectile-handoff-follow-up)。

2026-12-01 下午：协议 32 已补控制器独立伤害榜、原生扣血写入记账、显式附加场景与 Cog 本机入场/终局续接。p30 双端已见原生终局、迟入续接、战斗门释放及补充西侧原生退出；任意阶段交接和全游戏覆盖仍未验收。构建哈希、失败记录与范围见 [战斗实施记录](COMBAT-IMPLEMENTATION-20261201.md#protocol-3032-development-evidence-afternoon)。

实现参考 HollowConnect `v0.3.3`（`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`）中的迁移表和测试设计。实际复用或改编的文件按各阶段来源记录保留版权与许可；不能再将当前工作区概括为未使用 HC/HKMP 代码。

2026-12-01 战斗开发的代码范围、构建身份、原生双端回丝与普通敌人结果见
[实施与证据记录](COMBAT-IMPLEMENTATION-20261201.md)。53 个新增静态布局尚不等于双端验收，
Library 双控制器、纯 FSM Boss 与跨房链不能用 Song04 的通过结果代替。
本轮只执行战斗相关最小检查，未执行无关地图、任务或全道具回归。

## 阶段 0 · 目标版本与隔离档

Windows Steam build `22479045`，游戏 `1.0.30000`，Unity Mono `6000.0.50f1`，BepInEx `5.4.22.0`。`Assembly-CSharp.dll` SHA-256 为 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID 为 `d16b7df8-836a-4f56-9471-1c32983a4eee`（REA `ev_45d9e4b52caae8c11924293777d196d9d764d3ee907910c3c6566b60303e7eca`）。

| 隔离档 | 运行目录位于 `artifacts/profiles/<档名>/runs/` | 观测 |
| --- | --- | --- |
| `smoke-a` | `20261128-162945-366-37f4aa6f` | 槽位 1，新建并保存，从 `Tut_01` 原生进 `Tut_02/right1`，截图并退出。 |
| `smoke-b` | `20261128-163114-897-b5d34ab0` | 槽位 2，新建并保存，从 `Tut_01` 原生进 `Tut_02/right2`，截图并退出。 |

两次 `run.json` 中的 `storage` 不同，Release 插件 SHA-256 均为 `99DB87E283A77AE2394E3AD2B72AB12E7843B40364D6B3C336C00CFAFABAD2FB`。双端房间回归又分别从槽位 1 和 2 读档。每个运行目录包含 `run.json`、`BepInEx.log`、`Player.log` 和当次截图。

## 阶段 1 · 房间、队友与聊天

锁定 [SSMP v0.3.1](https://github.com/Extremelyd1/SSMP/tree/5c544abeef73911dbf50871fc07a51e21b44bea0)（LGPL-2.1-or-later）以及发行包附带的 Bouncy Castle 2.6.2（Bouncy Castle License）。构建时引用上游程序集，保留其二进制及许可归属。`Get-SSMP.ps1` 校验发行包和两个依赖文件，缓存和安装均位于 Git 忽略的目录。`fullSynchronisation` 保持关闭。SSMP 提供连接、角色姿态、同场角色动画、聊天和可靠扩展集合。SilkConnect 使用服务端分配的连接代数、单调访问编号和修订号筛选状态，并用接收方连接令牌隔开重连前后的消息。队友显示同时要求 SSMP 已生成对应角色和 SilkConnect 已确认同场景。聊天命令 `/scroom` 显示连接人数和本场队友人数。

```powershell
& E:/projects/SilkConnect/scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project E:/projects/SilkConnect/tests/RoomRules -c Release
& E:/projects/SilkConnect/scripts/Test-Room.ps1
```

`Test-Room.ps1` 使用 `smoke-a` 槽位 1 和 `smoke-b` 槽位 2。空档位首次执行时加 `-NewGame`。测试脚本在本机回环接口运行 SSMP，测试入口由隔离档和启动参数共同启用。常规联机从 SSMP 主菜单操作，两端安装相同的联机版 SilkConnect，选各自档位。

`smoke-a/20261128-165040-049-2fe327bf` 与 `smoke-b/20261128-165107-564-9d5c5255` 记录了双向聊天送达、双端角色显示、客机 `Tut_01 → Tut_02 → Tut_01`、旧连接离场和重连。客机重新连接后，本地连接代数从 1 到 2，房间分配代数从 2 到 3。Release SHA-256 为 `CC4240092B866FCE5EBD02D0B0211C541B43205B6E91694387B54DD4D81CF081`，MVID 为 `635b11d4-3f09-4c5a-9187-d10c1bbb635d`。独立规则测试覆盖 16 个判断，包括同场返回、乱序和断线后的旧消息。隔离环境移除了 Steam API，SSMP 启动日志会记录缺少该库。退出附近还记录了 SSMP 收到断线后数据。真实 Steam、弱网和菜单操作仍需独立验收。

协议 5 复测归档在 `smoke-a/20261128-174906-905-0536a374` 和 `smoke-b/20261128-174934-283-b8ea09ee`。双向聊天、双方角色可见、切房与重连再次通过。构建身份与阶段 2 的协议 5 回归一致。

## 阶段 2 · 共享普通敌人

`Invoke-DebugWarp.ps1 -CombatInventory -Slot 2` 列出活动场景内原生敌人、同名路径序号、血量和特殊死亡标志，并开始记录原生扣血。`smoke-b/20261128-165409-433-22368c6d` 使用 SHA-256 为 `C81B73905E54F03F0DE8B67651932CC95270D165948944FDA34F1F7011094ECA` 的 Release 游戏探针。`Tut_02` 内 `MossBone Crawler (1)[0]` 的初始 HP 是 10，特殊死亡关闭。该场景还含茧和未激活的剧情变体，首个白名单需按实体身份选择。目标程序集 `HealthManager.TakeDamage(HitInstance)` 的 IL 有 HP 写入及原生死亡调用，`HitInstance.Source` 提供攻击对象（REA `ev_55d1f6d4ee5fa0a2501ba610b03d580214bd935fcf7caa7b1454a17283cc6fe7`）。


```powershell
& E:/projects/SilkConnect/scripts/Test-Combat.ps1
& E:/projects/SilkConnect/scripts/Test-Combat.ps1 -GuestFirst -Handoff Disconnect
& E:/projects/SilkConnect/scripts/Test-Combat.ps1 -Gloomfly
```

针击在测试档内调用英雄原生攻击，测试会把英雄移到目标附近并在 QA 模式下启用无敌。协议 5 按场景保存权威代次，生命状态走可靠消息，姿态走可覆盖的非可靠消息。攻击请求和转发在各自接收端按攻击者访问与序号去重。规则测试共 54 项，覆盖乱序攻击、早到快照、旧代消息、退役以及死亡后拒绝复活。

| 用例 | `smoke-a` 运行目录 | `smoke-b` 运行目录 |
| --- | --- | --- |
| `Tut_02` 槽位 1 先入，针击 `10 → 5`，切房后接管者击杀，迟入方应用死亡状态 | `20261128-174624-650-819a030d` | `20261128-174652-130-f4a2fea2` |
| `Tut_02` 槽位 2 先入，断线后接管者击杀，重连方应用死亡状态 | `20261128-174745-872-f3c52cc5` | `20261128-174813-355-2a3da623` |
| `Abyss_02` 原生孵化，远端针击 `50 → 45`，副本迟入、切房接管及再结算 `45 → 35` | `20261128-174427-389-3d924ef3` | `20261128-174454-909-01df66ba` |
| `Abyss_02` 权威交接后原生击杀，迟入和靠近茧后仍为死亡状态 | `20261128-175203-418-ae7d439a` | `20261128-175231-227-f8bb9d81` |

上述协议 5 的 Release SHA-256 为 `798679CCCF5AE8AF1CA68683DD9C88ADC46277183A4AE82EB619DA3BB1575666`，MVID 为 `f8b7bc10-1795-4d0c-95df-64edec9c1127`。游戏 `1.0.30000`，Steam build `22479045`。各运行目录保存了 `run.json`、`BepInEx.log`、`Player.log` 和原生对象探针结果。

`Tut_02` 副本关闭了 `Crawler` 和 PlayMaker AI，原生碰撞组件保留。协议 4 的实机采样确认副本仍随权威姿态移动，目录为 `smoke-a/20261128-172157-807-2a1040b8` 和 `smoke-b/20261128-172225-315-a3e376a3`，Release SHA-256 `EF0CD265D39E3B09D8736B58C78E07772C870AEB3BDF707D453846937B5721F4`，MVID `96592f35-3dfd-496a-83c2-91fa24f1a036`。

`Abyss_02` 的 `Gloomfly Cocoon S (3)[0]` 由原生 FSM `CreateObject` 创建休眠对象，权威端原生距离判定触发孵化。副本用同一茧的 `Gloomfly` 引用按快照激活本地实例。`abyss_02.bundle` SHA-256 为 `E20393E307EAA6F7CCBC22A90585FE233230003F92C387166CDA470A4E2D2442`。动态白名单当前只覆盖此茧的单次生命周期。原生特殊死亡从 5 HP 的针击触发，权威发布 0 HP，迟入端的同源副本停用。池复用及丢包注入仍需实机覆盖。部分正常退出仍记录到上游 SSMP `DtlsClient.SocketReceiveLoop` 空引用，Gloomfly 通过的两端均返回退出码 0。

## 阶段 3 · 共享永久进度

协议 6 把共享进度限制在猎人日志和 `Bellshrine_Coral` 的简易钥匙。房主在 `BepInEx/config/org.silkconnect.room.cfg` 的 `[Cooperation]` 中设 `ShareProgress = true` 后重新启动游戏启用，默认关闭。房间账本在服务器停止时清空。本档已保存的解锁与回执在再次进房时可以重建账本。

- 日志按 `PlayerData.hasJournal` 单调合并，通过原生 `SetBool` 应用。测试通过隔离命令设置原生字段。
- 钥匙的来源为 `Collectable Item Pickup[0]`。原生拾取器使用场景 `Bellshrine_Coral` 和标识 `Collectable Item Pickup` 的非临时 `PersistentBoolItem`。原生拾取和补发共用该标记作为本档回执。补发通过 `CollectableItem.Get(false)` 发放一把，库存与标记进入同一原生存档。原生拾取、存档及消费后的回执由 `smoke-b/20261128-180033-745-e9f77cc1` 验证。程序集依据为 REA `ev_2bdcd2af4c240a6f4e12df7f5889d23a1982f1c36bf55988346d9134d871d4ff`，`bellshrine_coral.bundle` 的 SHA-256 为 `1ADCD1EE3D0F2C18E1DC2162912E7CF5B12421E83B6464918AA8995E36631FA5`。
- 补发等待档位与场景就绪、角色恢复控制及本地拾取结束。分场景领取、并发与回执测试均使用隔离档。消费测试通过原生库存调用 `Take`，未操作锁门。

| 用例 | 房主运行 | 客机运行 |
| --- | --- | --- |
| 跨场景补发，消费后保存，重连并返回拾取地点 | `progress-a/20261128-181035-211-109e332c` | `progress-b/20261128-181102-417-7601debd` |
| 同进程从档 2 切到档 3 独立领取，重启回档 2 后仍为零 | `progress-a/20261128-181231-204-4401f11a` | `progress-b/20261128-181258-764-b407aa78`、`progress-b/20261128-181409-903-659dac60` |
| 关闭共享后客机仍可原生拾取，日志保持锁定 | `progress-off-a/20261128-181510-727-983b770e` | `progress-off-b/20261128-181617-737-560807be` |
| 双方并行原生拾取，房间仅登记一次，本档各有一把 | `progress-race-a/20261128-181622-194-e2a9a88b` | `progress-race-b/20261128-181732-560-f4b396fc` |

第一行 Release SHA-256 为 `6E843EBF00265140D4276CD9F06E23FC6B5534C259826D797D0231712316DEFD`，该次运行的后续切档步骤因等待条件误读启动日志而提前结束。后三行用修复后的构建 `3F1D06F658D16F439C52B29D39B0C138F112E73DA82AF15AB5A4113BABE91AE7`，MVID 为 `ab741607-0e18-4746-a6dd-d79d1d8246f1`。游戏为 `1.0.30000`，Steam build `22479045`。运行目录包含清单、原生状态 JSON 及双方日志。纯规则测试额外覆盖 7 项进度判断。

```powershell
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -HostProfile fresh-a -GuestProfile fresh-b
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -HostProfile local-a -GuestProfile local-b -SharingDisabled
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -HostProfile race-a -GuestProfile race-b -ConcurrentNativeClaims
```

## 阶段 4 · Mossbone Mother、贡献榜和队友状态

- 两端从未触发 Boss 的隔离档，经 `Tut_01/left1 → Tut_03/right1` 进入，触发原生开场及两个战斗闸门。副本端发起原生针击，权威端从 120 HP 扣到 115 HP。原权威离场后，留在场内的一方接管 115 HP。原权威返回后再次以副本身份击中 Boss。两端各自完成原生死亡流程并记录 `defeatedMossMother`。退出探针从原生门附近起步，驱动角色走入交互范围并使用游戏选中的 `door1 firstExit`。双方的实际抵达点均为 `Bonetown/bot1 firstEntry`。
- 榜单用权威结算前后的 HP 差计分，以连接代数、场景访问和攻击序号去重，贡献不超过剩余 HP。双端在第 25 个伤害修订收到 `SilkGuest=115,SilkHost=5`。房主的 `[Cooperation] BossDamageRanking` 默认关闭。开启后可用 `F1` 切换。`[Interface] TeammateStatus` 是本机只读状态条开关，默认关闭。
- 静默 HUD 用例读取实际绘制所使用的显示条件和队友行。客机报告容量为 `5`，断开时显示 `Disconnected` 且清除血量，重连后恢复为单行有效状态。原生 SSMP 聊天输入框取得焦点与原生暂停期间都会隐藏 HUD，关闭聊天或恢复游戏后重新显示。输入法检查向同一显示条件传入模拟组合文本。这是早期 IMGUI 构建的逻辑层测试，Canvas 像素和新输入法链路见后续记录。

| 用例 | 房主或单人运行 | 客机运行 |
| --- | --- | --- |
| 原生开场、115 HP 接管、双端结算与原生门退出、贡献榜一致 | `smoke-a/20261128-190004-354-51438ddf` | `smoke-b/20261128-190031-703-4dd461fe` |
| 单人对照，Boss 结算、货币与原生门 | `mother-native-qa/20261128-191010-965-c488b5b2` | — |
| 单人对照，原生图鉴计数从 0 增至 1 | `mother-native-qa/20261128-192115-214-1fa26f0b` | — |
| 修复前对照，权威图鉴计数为 1，副本为 0 | `p8-mother-a/20261128-191822-287-2dcbe405` | `p8-mother-b/20261128-191927-790-3a006c2b` |
| 修复后，客机先入并移交给房主，双方各记 1 次原生图鉴击杀，通过原生门后保存 | `p8-mother-a/20261128-192344-704-f5a93ed8` | `p8-mother-b/20261128-192428-287-d31dabce` |
| 协议 8 房间回归及静默 HUD 检查 | `smoke-a/20261128-191355-742-31f9cea4` | `smoke-b/20261128-191422-987-b5bcff50` |
| 协议 8 Gloomfly 客机先到、切房接管与死亡迟入回归 | `smoke-a/20261128-191526-596-61cab3a1` | `smoke-b/20261128-191553-872-77921475` |
| 协议 8 Coral Simple Key 双端并发原生领取回归 | `p8-progress-a/20261128-191616-374-394d1382` | `p8-progress-b/20261128-191722-242-a172d7ef` |

前两行的 Release SHA-256 为 `4B3DDAF912BBDACF430CDC431FEBE9AB4F87FA754AAC2EECD830CBD9C457CB2C`，MVID 为 `a9040824-f441-445d-821b-9c23a0b6ee30`。房间、普通敌人和钥匙回归的 Release SHA-256 为 `59BEDAB8B9A6B01261F3E3B58039B7ADE8112D130CECB2FCAD0931717BDFB0C0`，MVID 为 `b3cd19e1-3d88-4593-aea3-2a4f54bfe0c6`。两条图鉴对照的 Release SHA-256 为 `21FE450BB46FAE89005831A909DEC80360A3EC7F399590606D739F811CCD5A65`，MVID 为 `0793660c-4b63-4b9d-a895-2b02610d0f1d`。修复后的 Release SHA-256 为 `5663431C89C9BED691D715847762248685AAB5021C6CF3D9F05332F12CA5C157`，MVID 为 `8f18e0c8-0102-4055-9e2c-84dc75a93d14`。该次反向接管的最终榜单在双端均为 `SilkHost=115,SilkGuest=5`（epoch 2，修订 25）。游戏为 `1.0.30000`，Steam build `22479045`。各运行目录含 `run.json`、`BepInEx.log` 和 `Player.log`。静默回归的清单也记录窗口隐藏与 Unity 音量静音检查。纯规则测试共通过 69 项，包含 8 项 Boss 榜单判断。

双端首胜和单人对照都观测到甲壳碎片与念珠维持为零，未生成甲壳碎片。两个战斗闸门的 FSM 都留在 `Closed`，首次原生出口均可使用。单人首胜还会给 `Mossbone Mother` 图鉴记 1 次击杀。修复前，副本跳过了原生针击设置的图鉴资格。现在在同步死亡前设置同一个原生资格标志。转发针击的来源是队友模型或中性对象，因此权威接收转发针击时也设置该标志。图鉴记录仍由游戏自己的死亡流程生成。Boss 双端运行的客机和房间回归的客机都在退出附近记录了 SSMP `DtlsClient.SocketReceiveLoop` 的 `NullReferenceException`。各条用例中的游戏结果出现在该异常之前。真实 Steam、弱网、实机池化对象重用和幽灵弹幕仍待专项验收。

```powershell
& E:/projects/SilkConnect/scripts/Test-MossboneMother.ps1 -HostProfile fresh-a -GuestProfile fresh-b -NewGame -Handoff -BossRanking
& E:/projects/SilkConnect/scripts/Test-Room.ps1 -Hud
```
## 阶段 0–4 · 协议 8 的八组双端回归

2026 年 11 月 28 日在 Windows 上使用游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1` 和 BepInEx `5.4.22.0`。本次 Release 构建零警告、零错误，69 项规则测试通过。构建 SHA-256 为 `CE41856EDC1B9C10D7A6B813C8AE4C08CDD7EF0D14FA5EDF8147823C7B620656`，MVID 为 `b2f312a1-d89a-4350-9809-53df13298626`。下表运行目录位于 `artifacts/profiles/<档名>/runs/`，每个目录保存构建哈希、隔离存档路径、窗口隐藏和 Unity 静音检查，以及 `BepInEx.log` 和 `Player.log`。

| 用例 | 房主运行 | 客机运行 | 结果 |
| --- | --- | --- | --- |
| `Test-Room.ps1 -NewGame -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28171` | `final-room7-a/20261128-213346-884-653dca9a` | `final-room7-b/20261128-213453-507-82c6b572` | 静默检查、聊天焦点、模拟组合文本、原生暂停、双向姿态、换场景、返回、断线重连和 `/scroom` 全部通过。重连后的队友状态容量为 5，生命值处于有效范围。 |
| `Test-Combat.ps1 -Gloomfly -GuestFirst -Handoff Disconnect -ReconnectAfterOfflineDeath -DynamicDeath -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28172` | `final-combat7-a/20261128-214149-766-a270f6e6` | `final-combat7-b/20261128-214217-429-2b2de596` | 客机先入取得权威，房主的原生针击使其降至 `45 HP`。客机断线后，房主接管，客机本地的苍蝇被原生尖刺杀死。原地重连创建并绑定新的原生实例并应用 `35 HP`。恢复后的客机针击将房主状态 `35 → 30 HP`，随后房主击杀，客机迟入为 `Dead / 0 HP`，靠近茧不复活。 |
| `Test-Progress.ps1 -ConcurrentNativeClaims -HostProfile final-progress7-a -GuestProfile final-progress7-b -Port 28173` | `final-progress7-a/20261128-214450-184-28b7188e` | `final-progress7-b/20261128-214555-350-0dc1a5d5` | 两端并行调用原生拾取。房主账本只结算一次 `CoralBellshrineKey`，双方各得一把钥匙并保留各自的来源回执。 |
| `Test-MossboneMother.ps1 -NewGame -Handoff -BossRanking -HostProfile final-mother7-a -GuestProfile final-mother7-b -Port 28174` | `final-mother7-a/20261128-214738-313-ee98bb13` | `final-mother7-b/20261128-214911-920-966455dc` | 双端从原生入口开场，完成 `115 HP` 接管和实际伤害。最终榜单为 `SilkGuest=115,SilkHost=5`，双方均记录一次原生图鉴击杀，步行通过 `Bonetown/bot1 firstEntry` 出口并保存。 |

同一构建还通过以下补充用例。

| 用例 | 房主运行 | 客机运行 | 结果 |
| --- | --- | --- | --- |
| `Test-Combat.ps1 -Handoff Scene` | `final-combat7-a/20261128-215533-512-f7f34705` | `final-combat7-b/20261128-215603-486-aafe8c53` | 房主先入，客机针击令爬虫降至 5 HP。房主换房后客机接管并击杀，房主返回时收到死亡状态。 |
| `Test-Combat.ps1 -GuestFirst -Handoff Disconnect` | `final-combat7-a/20261128-215659-174-503c9b5e` | `final-combat7-b/20261128-215726-662-7185d358` | 客机先入，房主针击令爬虫降至 5 HP。客机断线后房主接管并击杀，客机重连时收到死亡状态。 |
| `Test-Progress.ps1` | `final-progress-flow-a/20261128-215827-688-23be6975` | `final-progress-flow-b/20261128-215932-911-f3d31a3f`、`final-progress-flow-b/20261128-220118-043-1e90375e` | 跨场景补发后，槽位 2 通过原生库存接口消费钥匙。重连、返回原生拾取点及重启读档均保持回执和零库存。槽位 3 独立获得一把钥匙。 |
| `Test-Progress.ps1 -SharingDisabled` | `final-progress-off-a/20261128-220202-483-8e60313c` | `final-progress-off-b/20261128-220409-347-bca9ec26` | 客机未同步房主的日志或钥匙，自己的原生拾取点仍可用。 |

两张表共记录 17 次客户端运行。`run.json` 保存插件和 `Assembly-CSharp.dll` 的 SHA-256、隔离存档路径、`windowHiddenAtStartup=true` 和 `audioMutedAtStartup=true`。`BepInEx.log` 中的 `probe.start` 记录插件和游戏的 MVID、Unity 及 BepInEx 版本。17 次均有 `Player.log` 中的 Unity 关闭记录。

`Start-Debug.ps1` 现默认隐藏窗口并静音，显式传入 `-Visible` 才会使用可交互窗口。默认启动和退出已用 `final-room7-a/20261128-220543-639-bdb80a02` 验证，当次未传入 `-Silent` 或 `-RoomTest`。

之前为战斗组直接使用空档位的首次尝试在 `slotEmpty` 前置状态停止，随后先建立并保存两个新隔离槽位，再重跑完整命令并通过。该次前置错误没有计入验收结果。

本节记录当时的构建。输入法提交、退役和 HUD 像素的后续验证见下文。静默隔离环境缺少 Steam API。部分断线或退出时仍记录到上游 SSMP `DtlsClient.SocketReceiveLoop` 空引用，相关用例通过了后续断言或完成了正常退出。

## 输入法提交回归

Release SHA-256 为 `9895FA41613C1CC481B8F029EF34A5D93D433E21746142E08B423E911A18A368`，MVID 为 `071f30eb-99dd-4208-847a-4fa45ac00916`。游戏 `1.0.30000`，Steam build `22479045`。构建零警告、零错误。

```powershell
& E:/projects/SilkConnect/scripts/Test-Room.ps1 -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28191
```

隔离客户端将组字事件送入 Unity 队列。SSMP 实际聊天回调在组字期间和提交组字的边界帧保留草稿，后续 Enter 将 `room-smoke-ime-接收` 送达另一端。该组同时验证了双向姿态、原生暂停、换场景、重连和 `/scroom`。Windows 实体输入法与键盘尚待交互复验。运行目录为 `final-room7-a/20261128-221745-959-4093434f` 与 `final-room7-b/20261128-221813-700-d56d676d`，均保存隐藏、静音启动检查与双端日志。

## Gloomfly 退役与旧消息回归

Release SHA-256 为 `FD29133A4C23A23ECC9CAB348EBA7EE805C65E68EAE03AE9EA4CB60937B8FF57`，MVID 为 `017d9c47-9a4f-47dd-b1cb-09ff08ca4cd6`。游戏 `1.0.30000`，Steam build `22479045`。房主和客机运行目录分别为 `final-combat7-a/20261128-223101-947-c622a859` 与 `final-combat7-b/20261128-223129-582-804e36f4`。

```powershell
& E:/projects/SilkConnect/scripts/Test-Combat.ps1 -Gloomfly -Retirement -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28193
```

客机实际针击使 Gloomfly 从 50 降至 45 HP。测试停用茧中孵化的原生对象，生产代码发布退役快照。经实际 SSMP 连接向房主发送的后续存活快照、姿态和攻击请求均被拒绝，客机保持 0 HP 且无启用中的碰撞体。权威切换到代次 2 后，返回的原房主仍收到退役快照，靠近茧无法触发孵化。双方离开后再次进入，代次 3 孵化出不同 Unity 实例 ID 的 Gloomfly。这个茧通过 `CreateObject` 生成敌人。该用例验证了新场景访问的原生实例隔离和旧消息处理。池化弹丸见下文协议 9 专项。

## Canvas HUD 与整合回归

2026 年 11 月 28 日在 Windows 上验证 Release `830FD671B5D35A4C0B21FBDB95278D9155182F6289906B1A1BE36D629EE43FA6`，MVID `22807ad6-5c7e-4315-b4b6-a5c2731b16da`。游戏 `1.0.30000`，Steam build `22479045`，SSMP `v0.3.1`。构建零警告、零错误，79 项规则检查通过。各运行目录中的 `run.json`、`BepInEx.log` 和 `Player.log` 用于核对版本、构建、存档隔离、窗口隐藏、音量和退出。

| 命令与参数 | 房主运行 | 客机运行 | 结果 |
| --- | --- | --- | --- |
| `Test-MossboneMother.ps1 -NewGame -Handoff -BossRanking -HostProfile final-mother7-a -HostSlot 3 -GuestProfile final-mother7-b -GuestSlot 4 -Port 28194` | `final-mother7-a/20261128-223602-568-e09664ee` | `final-mother7-b/20261128-223648-756-4a30aeb5` | 两端走原生入口，115 HP 时交接，榜单一致为 `SilkGuest=115,SilkHost=5`，各得一次图鉴击杀，步行通过 `Bonetown/bot1 firstEntry` 并保存。 |
| `Test-Combat.ps1 -Gloomfly -Retirement -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28195` | `final-combat7-a/20261128-223944-077-08cf73ce` | `final-combat7-b/20261128-224013-748-14ad7836` | 后续快照、姿态和攻击请求未复活退役对象。接管和迟入保留退役状态，新遭遇孵化独立的原生实例。 |
| `Test-Combat.ps1 -Gloomfly -GuestFirst -Handoff Disconnect -ReconnectAfterOfflineDeath -DynamicDeath -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28196` | `final-combat7-a/20261128-224119-896-ac0e631c` | `final-combat7-b/20261128-224149-796-d3bc15f8` | 离线死亡后重连绑定新的本地原生对象，实际针击 `35 → 30 HP`，再次迟入时应用死亡。 |
| `Test-Combat.ps1 -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28197` | `final-combat7-a/20261128-224257-446-e3e0611d` | `final-combat7-b/20261128-224325-084-cc4f5c08` | 房主先入，原生针击 `10 → 5 HP`，换房交接，原房主返回时收到死亡。 |
| `Test-Combat.ps1 -GuestFirst -Handoff Disconnect -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28198` | `final-combat7-a/20261128-224418-473-9700d9ec` | `final-combat7-b/20261128-224446-002-ad03cee2` | 客机先入，原生针击 `10 → 5 HP`，断线交接，重连时收到死亡。 |
| `Test-Room.ps1 -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28199` | `final-room7-a/20261128-224539-720-9ae14cbe` | `final-room7-b/20261128-224609-425-17fe697e` | 原生暂停、聊天焦点、Unity 注入的输入法事件、双向聊天与姿态、换房、掉线状态、重连和 `/scroom`。 |
| `Test-Progress.ps1 -ConcurrentNativeClaims -HostProfile final-progress7-a -GuestProfile final-progress7-b -Port 28202` | `final-progress7-a/20261128-224913-731-f8681e31` | `final-progress7-b/20261128-224958-187-43545e94` | 两端并行从原生拾取点领取。房间只结算一次，双方各保存一把钥匙及各自回执。 |
| `Test-Progress.ps1 -HostProfile final-progress-flow-a -GuestProfile final-progress-flow-b -Port 28203` | `final-progress-flow-a/20261128-225058-124-bbfba83f` | `final-progress-flow-b/20261128-225142-548-69b3e86e`、`final-progress-flow-b/20261128-225318-528-acb70273` | 跨场景补发后消费，重连、回到原生来源和重启读档保持零钥匙及回执。独立槽位 3 另领一把钥匙。 |
| `Test-Progress.ps1 -SharingDisabled -HostProfile final-progress-off-a -GuestProfile final-progress-off-b -Port 28204` | `final-progress-off-a/20261128-225352-577-d687ed12` | `final-progress-off-b/20261128-225439-528-5a2dd599` | 关闭共享后，客机仍能从自己的原生来源拾取钥匙，猎人日志维持未解锁。 |

Boss 用例在两端通过与实体键共用的处理函数发送 Unity `KeyDown F1` 事件。可见状态截图、榜单关闭截图和恢复显示断言均通过。用 Pillow 在两端 `1280 × 720` 图像的 HUD 区域比对，关闭榜单时金色贡献条像素均归零，粉色队友生命条保持原像素计数。榜单开启时，房主和客机分别显示队友 `5/5` 和 `1/5`。

| 客户端 | 榜单显示 PNG | 榜单隐藏 PNG |
| --- | --- | --- |
| 房主 | `4d44d946225849c08fe627306c41244f.png` | `72b71d8e4c4b46c694e0e54d1c6c6cd0.png` |
| 客机 | `1e4baeaf9bbd4a20921c95596cd9b265.png` | `096b85033c1a4d81b8cbd93a5398d052.png` |

这 9 组回归共启动 19 个隔离客户端，所有运行均记录隐藏窗口、静音和正常退出。进度脚本需要空档位，两次 `slotOccupied` 前置失败已排除在验收表外。归档旧测试档后，同一构建通过全部进度用例。

| 阶段 | 验收门槛 | 实测证据 |
| --- | --- | --- |
| 0 | 隔离启动、档位、场景访问和退出可辨识 | 19 次启动的版本和隔离检查一致。房间日志区分连接代数、场景访问及槽位，进度用例实测切换槽位。 |
| 1 | 双向可见、发言、换房和重连 | 端口 28199 验证实际角色姿态、双向聊天及原生场景访问，断开后回收旧队友状态。 |
| 2 | 双方先入、原生扣血、迟入、接管和残留防护 | 端口 28195–28198 覆盖两种先入次序、切场与断线接管、迟入 HP 和死亡、退役后旧消息及碰撞体残留检查。79 项规则回归包含乱序、重复和终结状态。 |
| 3 | 同源并发、消费、重连、换房、切档和关闭共享 | 端口 28202–28204 验证账本唯一结算、原生消耗、持久回执和本地世界状态。 |
| 4 | 原生 Boss 开场、交战、接管、结算、奖励、原生离场及 HUD | 端口 28194 验证原生开场和出口、榜单去重与实际像素。端口 28199 验证暂停和聊天焦点、Unity 组字及掉线状态。 |

上述协议 8 的残留回归覆盖 Gloomfly 退役、接管、迟入和新遭遇。池化伤害弹丸由下文协议 9 专项覆盖。隐藏测试覆盖 Unity 组字事件、SSMP 提交回调及 HUD Canvas 像素。实体键盘、Windows 系统输入法和可见窗口仍缺少交互样本。部分运行记录了 SSMP 上游断线和退出异常，各组后续断言与正常退出均已核对。


## 协议 9 · 原生池化弹丸与残留回归

源码适配范围是 `Mosstown_02/Aspid Collector[0]` 和它在 `Spit` 状态从全局池借出的 `Glob Bullet`。原生 prefab 含 `EnemyBullet`、刚体、碰撞体和造成一格伤害的 `DamageHero`。取证使用本机游戏 `1.0.30000`。`mosstown_02.bundle` 的 SHA-256 为 `65EDD1C42B7FE2AFB5D14A2D4F1DDDDFAA05A064B19E41B729C0FB608AB4E7E3`，`localpoolprefabs_assets_areamoss.bundle` 的 SHA-256 为 `4681012276D4B28F0E7BFCBEE665025E107949E49D239747E5B22C5961BBFDAB`。池化和原生接触入口的程序集为 `Assembly-CSharp.dll`，其身份见阶段 0。

房间只接受当前场景访问中权威端发出的弹丸消息。每次借出分配新编号，接收端将先到的退役保留为终结记录。权威变化时清理旧代弹丸，迟入方从收到的实时发射开始。客户端各自在本地运行原生弹丸物理和受击流程。原生受击盒可能缓存伤害到物理帧末，缓存归属按弹丸的借出记录检查，已经归还的借出记录会使该缓存失效。同步范围限于这一个来源。

```powershell
& E:/projects/SilkConnect/scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project E:/projects/SilkConnect/tests/RoomRules -c Release
& E:/projects/SilkConnect/scripts/Test-Projectiles.ps1 -Port 28217
```

本次 Release 零警告、零错误，93 项规则检查通过。SHA-256 为 `E4C1F510831A6632AC9AEA740D2FD2AE03FE1FABE1817C73296748B92F74D77E`，MVID 为 `4fee63e0-5d1f-4674-93a2-aa209d364181`。Steam build `22479045`，SSMP `v0.3.1`。双端日志、构建与存档清单位于 `artifacts/profiles/<档名>/runs/`，端口 `28217` 的运行目录为 `final-combat7-a/20261128-233808-209-c17f768f` 和 `final-combat7-b/20261128-233835-839-c42111cf`。两端核验窗口隐藏和静音，均正常退出。

- 探针进入原生 `Spit` 状态。副本从原生对象池取出弹丸，放入实测重叠的 Hornet 受击盒并调用原生 `HeroBox.CheckForDamage`。原生 `HeroController.TakeDamage` 记录客机 `5 → 4`。后续真实物理回调见本节末尾的端口 `28229` 验证。
- 两端均回收序号 1，之后同一个 Unity 实例收到序号 3。实际 SSMP 通道拒绝了重复发射，以及序号 2 先退役后到达的发射。
- 探针暂时将序号 3 的弹丸固定在空中。房主开始原生转场时从有效碰撞体回收到停用。客机接管时将旧代副本的有效碰撞体回收到停用。原房主返回后，服务端分别拒绝旧访问和旧代次消息，两端无旧弹丸。接管端可以在代次 2 发射序号 1，原房主正常收到。

### 同一构建的双端回归

在 `E:/projects/SilkConnect/scripts` 中为下表的脚本名加上 `./` 即可运行。进度测试和带 `-NewGame` 的 Boss 测试使用各自的空隔离档位。普通敌人、弹丸和房间测试读取已准备好的教程隔离档。运行目录的格式为 `档名/运行 ID`，实际路径为 `artifacts/profiles/<档名>/runs/<运行 ID>`。

| 命令与参数 | 房主运行 | 客机运行 | 结果 |
| --- | --- | --- | --- |
| `Test-Projectiles.ps1 -Port 28217` | `final-combat7-a/20261128-233808-209-c17f768f` | `final-combat7-b/20261128-233835-839-c42111cf` | 原生扣血、同一 Unity 实例复用、重复和乱序拒绝、切场及接管后无旧碰撞体。 |
| `Test-Combat.ps1 -GuestFirst -Handoff Disconnect -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28218` | `final-combat7-a/20261128-234021-587-1a8a25d1` | `final-combat7-b/20261128-234051-398-490958bc` | 客机先入，房主原生针击使爬虫 `10 → 5 HP`。客机断线后房主接管并击杀，客机重连时应用死亡。 |
| `Test-Room.ps1 -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28219` | `final-room7-a/20261128-234142-763-5fdc1b95` | `final-room7-b/20261128-234212-462-4cf68f06` | 双向姿态和聊天，原生暂停、聊天焦点、Unity 组字与提交、换场、掉线状态、重连及 `/scroom`。 |
| `Test-MossboneMother.ps1 -NewGame -Handoff -BossRanking -HostProfile final-mother7-a -GuestProfile final-mother7-b -Port 28221` | `final-mother7-a/20261128-234621-395-b1fe0e20` | `final-mother7-b/20261128-234705-710-d74099c6` | 双方从原生入口开场，`115 HP` 时交接权威，榜单同为 `SilkGuest=115,SilkHost=5`。各收到一次原生图鉴击杀奖励，步行通过 `Bonetown/bot1 firstEntry` 并保存。 |
| `Test-Progress.ps1 -ConcurrentNativeClaims -HostProfile final-progress7-a -GuestProfile final-progress7-b -Port 28222` | `final-progress7-a/20261128-234955-152-ae4c41c2` | `final-progress7-b/20261128-235041-402-bab1c06d` | 两端并发调用原生拾取。房间账本只结算一次，双方各保存一把钥匙和各自的来源回执。 |
| `Test-Progress.ps1 -HostProfile final-progress-flow-a -GuestProfile final-progress-flow-b -Port 28223` | `final-progress-flow-a/20261128-235143-620-ae38000b` | `final-progress-flow-b/20261128-235229-868-58c70f42`、`final-progress-flow-b/20261128-235410-298-30b9f053` | 跨场景补发后消费钥匙。槽位 2 重连、返回原生拾取点和重启读档均保持零库存及回执。独立槽位 3 获得一把钥匙及自己的回执。 |
| `Test-Progress.ps1 -SharingDisabled -HostProfile final-progress-off-a -GuestProfile final-progress-off-b -Port 28224` | `final-progress-off-a/20261128-235444-630-cfe31b1f` | `final-progress-off-b/20261128-235531-510-a154e236` | 客机的猎人日志保持锁定，客机走到自己世界中的原生来源后可独立拾取并保存一把钥匙。 |
| `Test-Combat.ps1 -Handoff Scene -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28225` | `final-combat7-a/20261128-235759-961-918b672d` | `final-combat7-b/20261128-235831-695-314f9757` | 房主先入，客机原生针击使爬虫 `10 → 5 HP`。房主换场后客机接管并击杀，房主返回时应用死亡。 |
| `Test-Combat.ps1 -Gloomfly -Retirement -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28226` | `final-combat7-a/20261128-235927-984-fe803146` | `final-combat7-b/20261128-235955-961-479b933f` | 退役后拒绝存活快照、姿态和命中请求。接管及迟入均保持退役，新遭遇孵化不同的原生实例。 |
| `Test-Combat.ps1 -Gloomfly -GuestFirst -Handoff Disconnect -ReconnectAfterOfflineDeath -DynamicDeath -HostProfile final-combat7-a -GuestProfile final-combat7-b -Port 28227` | `final-combat7-a/20261129-000106-261-fe15ddae` | `final-combat7-b/20261129-000138-127-5f9ed8da` | 客机离线时副本被原生尖刺击杀。重连绑定新实例并还原 `35 HP`，随后客机针击至 `30 HP`。客机迟入时应用最终死亡状态。 |

2026 年 11 月 28 日至 29 日（北京时间）共完成十组双端回归。21 次运行的 `run.json` 均确认存档隔离、窗口隐藏和 Unity 静音。`BepInEx.log` 和 `Player.log` 中都有退出记录。两个 Boss 客户端分别用以下截图验证 F1 切换。每端比较 F1 切换前后的两张 `1280 × 720` 截图，在 HUD 区域内计数，贡献条的金色像素由 390 变为零，房主视角的粉色生命条保持 390 像素，客机视角保持 78 像素。

| 客户端 | 榜单显示 PNG | 榜单隐藏 PNG |
| --- | --- | --- |
| 房主 | `9b5ccd1f09054f1892b61c4762091dd6.png` | `d3812d90a77f4bcaa0d05bf2a63ba03c.png` |
| 客机 | `3ebb78977a424d06a7375af5b1b877ec.png` | `f12aee2edf4e40ceb7e6e14940aa8398.png` |

端口 `28220` 的预检发现旧隔离档已完成 Boss。归档旧测试档并用 `-NewGame` 重跑后，端口 `28221` 通过了原生开场与结算断言。

静默验收覆盖 Unity 组字事件、SSMP 提交回调、与实体按键共用的 F1 处理函数，以及 HUD Canvas 的实际像素。Windows 系统输入法和实体键盘的可见窗口交互仍缺实测样本。Steam 双账号邀请、互联网弱网部署和阶段 5 扩展见交接文档的后续范围。

### 弹丸原生物理回调

```powershell
& E:/projects/SilkConnect/scripts/Test-Projectiles.ps1 -Port 28229 -NativeTrajectory
```

2026 年 11 月 29 日（北京时间）在同一游戏版本、Steam build、Unity、BepInEx 和 SSMP 下验证。此协议 9 Release 构建增加了隔离测试用的弹道和物理回调探针。构建零警告、零错误，93 项规则通过。SHA-256 为 `B23DEA5470B80DEB8C157D7960B89CD541D5823AABB24DF6E0FBF3F2F69D5DEE`，MVID 为 `37dc4201-8ca2-46c0-b2b2-4cd1430061a9`。

测试把房主的 Aspid Collector 放到空旷处，调用原生 `Spit` 状态。客机的探针把 Hornet 放到发射方向前方 1.25 个场景单位，实测初始碰撞体未重叠。副本保留房主原生发射速度 `(20.00, 0.00)`。Unity 的物理步触发原生 `HeroBox` 回调，随后 `HeroController.TakeDamage` 记录同一弹丸使客机从 `5 → 4 HP`。测试既检查非重叠起点，也检查回调和原生扣血日志。后续断言再次核对池实例复用、有效碰撞体回收和旧消息拒绝。

房主运行目录为 `final-combat7-a/20261129-000906-279-33455377`，客机为 `final-combat7-b/20261129-000936-565-720906a3`。两端清单确认隔离存档、隐藏窗口和静音。两端通过退出码检查，`Player.log` 记录正常关闭。端口 `28228` 使用原场景站位时未触发所需的物理回调，未计入通过用例。

同一构建在端口 `28230` 复测 `Test-Room.ps1 -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28230`。两端显示队友的位置和朝向，Unity 组字后的 SSMP 聊天提交、暂停、换场、掉线和重连均通过。房主运行目录为 `final-room7-a/20261129-001246-597-85df2cf3`，客机为 `final-room7-b/20261129-001318-363-74802aed`。两端清单与退出日志均通过核对。

## 协议 10 · 来源账本与选档确认

2026 年 11 月 29 日（北京时间）在 Steam `appmanifest_1030300.acf` 核对 build `22479045`。游戏 `1.0.30000` 的 `Assembly-CSharp.dll` SHA-256 为 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID 为 `d16b7df8-836a-4f56-9471-1c32983a4eee`。运行日志记录 Unity `6000.0.50f1-uum-100966-branch1` 和 BepInEx `5.4.22.0`。SSMP `v0.3.1` 的 DLL SHA-256 为 `AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8`。双端使用本机 UDP。

| 用例 | 运行目录，位于 `artifacts/profiles/<配置名>/runs/` | 结果 |
| --- | --- | --- |
| 端口 `28231`，珊瑚钟殿钥匙和猎人日志 | 房主 `src10-a/20261129-161608-236-2d75a691`，客机 `src10-b/20261129-161742-439-1ed096c6`，客机重启 `src10-b/20261129-161925-827-aa694208` | 档 1 从 `Bellshrine_Coral` 原生拾取，档 2 在 `Tut_02` 补发。档 2 消费后在连接代数 2 重返 `Bellshrine_Coral`，库存保持 0，来源保持已领。独立档 3 收到一次。客机重启后档 2 仍为库存 0、来源已领。 |
| 端口 `28234`，两处制造金属 | 房主 `src10-a/20261129-162646-153-c19e68b2`，客机 `src10-b/20261129-162713-736-c3c40c17`，客机重启 `src10-b/20261129-162804-414-23ce7589` | 档 1 在 `Coral_32` 打开原生矿床并领取，档 2 在 `Under_19b` 走同类原生流程。双方库存各从 0 增至 2，房间账本各记一次，已保存的联机补发各显示一次原生提示。客机以连接代数 2 重返 `Coral_32` 时补发来源保持隐藏，重启后库存和两份回执均回读通过。 |

钥匙构建 SHA-256 为 `45EE09C1248F719EC9980FA90AF6283BE23285CF06B77231D5451FE264125800`，MVID 为 `777a7ce7-f155-46b3-a056-4c3c48c12fca`。制造金属构建 SHA-256 为 `015E3ADC483B93D5D70022859518D275632C9CBE9DB62BDAAA27CBB742CED678`，MVID 为 `b05c0af7-c8eb-401b-abe1-03b952f3d52b`。六次运行的 `run.json` 均记录 `storageVerified`、`windowHiddenAtStartup` 和 `audioMutedAtStartup` 为真。对应退出由 `Invoke-DebugWarp.ps1 -Quit` 等待并检查退出码，运行目录保留 `BepInEx.log`、`Player.log` 和断言使用的 JSON。

```powershell
# 使用两个尚无进度的隔离配置复现原始钥匙流程。
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -HostProfile src10-key-a -GuestProfile src10-key-b -Port 28231
# 原记录在已完成钥匙流程的 src10-a / src10-b 隔离档接着运行。
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -Craftmetal -ResumeFromSavedSource -ResumeAfterSpending -HostProfile src10-a -GuestProfile src10-b -Port 28234
```

这两组运行使用协议 10 的早期构建。当前构建的回归、原生保存失败和进程中断留在待办中，阶段 0–4 的历史证据见上文。

## 协议 10 · 选档及阶段 0–4 回归

选档用例 `28235` 的 Release 构建 SHA-256 为 `2457CC2688335E2EAE66C227555DBCCE8B8EFDD880679FD416E07516C8FF349B`，MVID 为 `9c403d6e-6977-45a5-b73a-4da1052cfe05`。房主档 1，运行 `src10-a/20261129-170545-632-936c3ef2`。客机已有档 2，运行 `src10-b/20261129-170618-670-0aa82c8f`。客机在同一房间重新启动，使用空档 4，运行 `src10-b/20261129-170711-860-9f3ed0e2`。

已有档通过原生选档按钮显示两段警告并默认选中取消。取消保留连接。确认前断线作废挂起回调，已占用档位哈希未变，空档文件未创建，客机进度日志和房间档位均未开始交换。原生返回联机菜单清理选档。确认已有档后，日志显示 `Tut_01 slot=2 ready=true`，随后开启共享。新档在原生普通模式选定后显示同样的警告，可取消重选。确认后进入 `Opening_Sequence`，调用原生跳过并到达 `Tut_01 slot=4 ready=true`，原生保存返回 `saved`。新档段采用独立进程复验。此前同进程运行从已有档返回再创建新档时，`Opening_Sequence` 后发生原生初始化错误，参见 `src10-b/20261129-170142-175-e2e49370/Player.log`。

| 端口 | 实测用例 | 房主与客机运行目录 | 构建 |
| --- | --- | --- | --- |
| `28236` | 房间、队友 HUD 与双向姿态、Unity IME 与聊天、原生暂停、换场、断线和重连 | `final-room7-a/20261129-165454-157-9f9eb8e8` 与 `final-room7-b/20261129-165538-331-a7aefd83` | SHA-256 `D25DE88E3C10586A047188527D152E7B11C54B8AB07F95C863EA225F153A2DE8`，MVID `77d401e2-3fab-4faa-bf66-6fa764006d1c` |
| `28237` | 普通战斗场景交接，房主先入，原生扣血和死亡快照同步 | `final-combat7-a/20261129-170207-917-7b2b0622` 与 `final-combat7-b/20261129-170256-258-9ea525eb`，档 1 与档 2 | SHA-256 `72E99D0CF215FB1CF59397809159663240FAA24C85DAE240223D83A67E59C3E1`，MVID `7fa63a43-1831-46bb-86fc-dba07f7bb88a` |
| `28238` | 同一普通敌人权威切换后回收弹丸，原生弹道通过物理碰撞扣血 | `final-combat7-a/20261129-170408-699-b28cb947` 与 `final-combat7-b/20261129-170440-502-5f98baa3`，档 1 与档 2 | 同 `28237` |
| `28239` | 双端从 `Tut_01` 进入 `Tut_03/right1` 触发 Mossbone Mother 原生开场。客机命中后从 120 降到 115 HP，交接保留 115 HP。双端均记录击败、一次日志击杀和原生出口进入 Bone Bottom，均收到 `epoch=2 rev=25 damage=SilkGuest=115,SilkHost=5` | `final-mother7-a/20261129-170402-552-0670996e` 与 `final-mother7-b/20261129-170502-788-32a5ee02`，新建档 2 与档 3 | 同 `28237` |

以上运行均可在 `artifacts/profiles/<配置名>/runs/<运行 ID>/` 核对。全部 `run.json` 均确认 `windowHiddenAtStartup`、`audioMutedAtStartup` 和 `storageVerified` 为真。脚本等待退出并检查退出码，全部 `Player.log` 均记录 Unity 输入模块关闭。房间连接代数、场景访问代数、原生提示和档位可在各自的 `BepInEx.log` 核对。游戏、程序集、Steam build 和 SSMP 身份见上一节。

```powershell
# src10-a 档 1 与 src10-b 档 2 有可读存档，src10-b 档 4 为空。
& E:/projects/SilkConnect/scripts/Test-SaveJoin.ps1 -HostProfile src10-a -GuestProfile src10-b -Port 28235 -ExistingSlot 2 -EmptySlot 4
& E:/projects/SilkConnect/scripts/Test-Room.ps1 -Hud -Pose -HostProfile final-room7-a -GuestProfile final-room7-b -Port 28236
& E:/projects/SilkConnect/scripts/Test-Combat.ps1 -HostProfile final-combat7-a -GuestProfile final-combat7-b -Handoff Scene -Port 28237
& E:/projects/SilkConnect/scripts/Test-Projectiles.ps1 -HostProfile final-combat7-a -GuestProfile final-combat7-b -NativeTrajectory -Port 28238
& E:/projects/SilkConnect/scripts/Test-MossboneMother.ps1 -HostProfile final-mother7-a -GuestProfile final-mother7-b -HostSlot 2 -GuestSlot 3 -NewGame -Handoff -BossRanking -Port 28239
```

## 协议 10 · 并发领取、失败恢复和固定苍白油

| 端口 | 双端证据 | 结果 |
| --- | --- | --- |
| `28240` | 房主档 1 `progress-race-a/20261129-171335-947-7c4df998`，客机档 2 `progress-race-b/20261129-171431-862-0ccee283` | 双端保留 `[Cooperation] ShareProgress = false` 旧配置，均在连接代数 1 启用共享。双方从 `Tut_01` 经 `Bellshrine_Coral/left1` 原生转场（访问代数 7）并行拾取。两份原生命令回执均有库存 1 和持久领取标记，房间只记账一次。旧配置及先前隔离存档归档在 `artifacts/race-slot-backup-20261129-091332/`。 |
| `28242` | 房主档 1 `progress-race-a/20261129-172743-901-4cc8cc27`，客机档 4 依次运行 `progress-race-b/20261129-172817-826-bc430418`、`progress-race-b/20261129-172908-692-083e0030`、`progress-race-b/20261129-172947-661-7ca9c4fd` | 两次用隔离档的 `user4.dat.new` 同名目录令 `DesktopPlatform.WriteSaveSlot` 实际写入失败。旧档 SHA-256 均保持 `B3228DF0DF4FD7364CCFB8049F9EC2B5594C5DDBF1E83F7949D3C8D669CC2EC3`。失败时已变更的内存库存及回执均未确认或提示。首次在错误界面强制退出，`interrupted.json` 记录退出码 `-1`。重启读档内库存 0、回执缺失。再次失败后移除阻挡并确认原生错误对话框，同一进程自动重试成功。保存后只出现一次原生提示，连接代数 2 重投以及第三次启动均保持库存 1、回执存在。 |
| `28243` | 房主档 1 `progress-race-a/20261129-173217-555-28a39c48`，客机档 2 `progress-race-b/20261129-173247-214-5edfede3`，客机重启 `progress-race-b/20261129-173328-457-94523665` | 房主在 `Library_03/left1`（访问代数 6）调用该处原生拾取，客机在 `Tut_02` 一次补发、原生保存后显示一次提示。客机随后由 `Library_03/left1` 进入原场景（访问代数 7），物品已按原生持久标记隐藏，油库存保持 1。重启回读库存与回执均通过。 |

`28240` 使用上一节的选档构建。`28242` 的 SHA-256 为 `76EF5A3FB7013687815997EC64807D0F3F7733F1B78E3220115CEB93E5D3599C`，MVID 为 `403e0f36-6743-4647-b0a6-961559052245`。`28243` 的 SHA-256 为 `ED6E6A503CDBFACC8E45E5A115EA02449D6B7E54FE9B1695D4FB107120502752`，MVID 为 `67dae9f6-47e8-48d4-ae4a-6ae8f0a17330`。全部运行的 `run.json` 确认隔离、隐藏和静音。除明确强制中断的一次启动外，运行退出码均按脚本检查且 `Player.log` 记录 Unity 正常关闭。游戏及程序集身份见上述协议 10 记录。

真实写入失败会先触发原生 `SAVE_FAILED` 对话框，点击确认后才返回 `SaveGame(false)`。已在进度层加入原生通用对话框活动时的处理门槛。首次故障试验 `28241` 的日志证实磁盘故障已发生，等待回调前缺少确认动作，故未计入通过。成功写入后的定点中断见后文 `28257`。

`Library_03` 用本机 `library_03.bundle` 的对象 `3358`、拾取组件 `11132` 和持久标记 `11459` 定位。资产 `Pale_Oil` 是本条固定拾取的物品，后续任务来源仍需独立登记。测试用原生转场和该拾取的原生即时结算方法，独立磨针及不同针级伤害未纳入这一用例。

```powershell
# 28240 要求房主档 1 和客机档 2 为空且旧配置已存在。
& E:/projects/SilkConnect/scripts/Test-Progress.ps1 -ConcurrentNativeClaims -HostProfile progress-race-a -GuestProfile progress-race-b -Port 28240
# 28242 要求房主档 1 已原生拾取珊瑚钟殿钥匙，客机档 4 为空。
& E:/projects/SilkConnect/scripts/Test-ProgressRecovery.ps1 -HostProfile progress-race-a -GuestProfile progress-race-b -GuestSlot 4 -Port 28242
# 28243 使用已有档 1 和 2，两者初始均未领固定油。
& E:/projects/SilkConnect/scripts/Test-PaleOil.ps1 -HostProfile progress-race-a -GuestProfile progress-race-b -HostSlot 1 -GuestSlot 2 -Port 28243
& dotnet run --project E:/projects/SilkConnect/tests/RoomRules -c Release
```

## 协议 10 · 送肉愿望与奖励台

`Great Gourmand` 的完成记录和苍白油各使用独立来源。`Song_09b` 的仆人 FSM（对象 `10405`）分别交付五种食材并调用 `EndQuest`。奖励台（对象 `9979`）单独调用 `SavedItem.TryGet`，成功后写入 `GotGourmandReward` 并通知仆人。旧档的原生领取标记仍可作为同一来源的证据。远端先收到油时保留本档未接取状态，接取并结算后持久化五个交付标记、完成记录和奖励台状态。

| 端口 | 证据 | 实测结果 |
| --- | --- | --- |
| `28246` | 房主档 1 `progress-race-a/20261129-180114-323-35d96ebd`，客机档 2 `progress-race-b/20261129-180142-067-4c95eb04`，客机重启 `progress-race-b/20261129-180226-806-f4bcf64b` | 房主加载先前用测试探针设置交付标记、调用原生完成方法和奖励台的隔离档。客机在 `Tut_02`（访问代数 6）先收到任务油，连同固定油共两份，原生物品提示出现一次。随后由探针调用本档原生接取方法，在原场景结算，油仍为两份。消耗一份并保存，连接代数 2 重连后从 `Song_09b/left1` 入场（访问代数 7），仆人为 `Idle`，原生交互已关闭。再次调用 `GenericPickup.DoPickupAction` 返回 `false`。重启回读库存一份，五项交付标记、任务状态和领取记录均保留。 |
| `28250` | 房主档 1 `progress-race-a/20261129-181455-351-4031fbe8`，客机档 2 `progress-race-b/20261129-181525-062-29e6a228`，客机重启 `progress-race-b/20261129-181724-051-9c3551e3` | 房主原生载入 `Song_09b/left1`（访问代数 6）。探针唤醒仆人、推进对话和确认，并给隔离档预置五种食材各一份。原生 FSM 将五份材料全部消耗并置交付标记，执行菜肴剧情和 `End Quest`。任务完成时油库存为 0，剧情结束后原生奖励台开放，调用领取入口得油一份。客机在 `Tut_02`（访问代数 6）补发一次，接取后在原场景完成任务。消费至库存 0，重连代数 2 后从 `Song_09b/left1` 进入（访问代数 7），仆人为 `Idle`，奖励台交互关闭，重复调用返回 `false`。重启回读库存 0，领取及完成记录均存在。 |

| `28251` | 房主档 1 `progress-race-a/20261129-182209-390-5864a94d`，客机档 2 `progress-race-b/20261129-182239-293-3ff710a7`，重启回读 `progress-race-b/20261129-182631-486-eadf220f` | 客机在 `Tut_02/right1`（访问代数 6）接取后保存，连接代数 1 离开。房主在 `Song_09b/left1`（访问代数 6）原生交付五份食材并在奖励台领取。客机离开期间保留已接取状态，油为 0。代数 2 重连后在 `Tut_02` 补发一份油、提示一次，任务与奖励同批保存。客机消耗并保存，代数 3 重连后在 `Song_09b/left1`（访问代数 7）再次调用奖励台，交互关闭且返回 `false`。单独重启后从档 2 回读，库存为 0，五个交付标记、完成状态和领取记录均保留。 |

`28246` 的 SHA-256 为 `BCE73B125F09C560BCE8BB57BBE2CE29C6542920C2F3EB108ACA9514B8119F4B`，MVID 为 `31067f9d-1b56-419e-9850-af1681a6df80`。Steam manifest build `22479045`，本机 `Assembly-CSharp.dll` SHA-256 为 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`。Release 零警告、零错误，95 项规则检查通过。三份 `run.json` 均确认窗口隐藏、音频静音、存档隔离，退出命令检查进程退出码。归档汇总见 `artifacts/progress-p10-28246-gourmand.log`。端口 `28245` 的探针误用组件启用状态判断奖励台可交互性，故只以 `28246` 的原生交互状态及领取回调作为此项通过依据。

`28250` 的 SHA-256 为 `13C7E8CECA9CE7328B5C24FD65B633C1FDB26D8B48EC93BF3CD8B57CFB28E244`，MVID 为 `9be00f3d-8ece-471f-a4c9-07ef262a3004`。三次启动均核对隔离、隐藏及静音，退出码为 0，`Player.log` 记录 Unity 正常关闭。汇总见 `artifacts/progress-p10-28250-gourmand.log`。`28247–28249` 用于校准原生唤醒和愿望接受提示收尾。

`28251` 双端采用与 `28250` 相同的构建。客机同脚本重启时首次构建失败，重启回读单独串行执行，使用 SHA-256 `9E7AB5D720068AED3A127CAF3F695D132A95D1029C20A9F0EED9D66B008662FD`、MVID `b80b32a8-432d-4d67-be57-fa5db075a2d8`。三个启动清单均确认隔离、隐藏和静音，三份 `Player.log` 均记录 Unity 正常关闭。双端日志汇总见 `artifacts/progress-p10-28251-gourmand.log`。

```powershell
# 房主档 1 已经通过奖励台原生入口领取任务油。客机档 2 载入未接取、未领取的隔离备份。
& E:/projects/SilkConnect/scripts/Test-Gourmand.ps1 -ResumeFromNativeHost -Port 28246
# 两个隔离档均未接取愿望。原生仆人剧情使用测试探针推进对话。
& E:/projects/SilkConnect/scripts/Test-Gourmand.ps1 -Port 28250
& E:/projects/SilkConnect/scripts/Test-Gourmand.ps1 -Port 28251 -GuestTiming AcceptedBeforeReconnect
```

## 协议 10 · 深码头制造金属与独立箱子状态

端口 `28255` 通过。房主档 1 `progress-race-a/20261129-183620-287-13d4361f` 从原生 `Dock_03/left1` 入口载入（访问代数 6）。隔离探针将角色移到箱边，向箱子发送 `NAIL HIT`，等待原生开箱与拾取冷却。制造金属离开箱体后仍按 `Dock_03`、原生标记 `Collectable Item Pickup` 和拾取路径识别为来源 `8`。来源组件是 `12594`，其存档标记是 `13332`，箱子的独立标记是 `13335`。

客机档 2 `progress-race-b/20261129-183647-352-5c17e114` 在 `Tut_02/right1`（访问代数 6）保存并收到一份制造金属与一次原生提示。连接代数 2 重连后从 `Dock_03/left1` 入场（访问代数 7），箱子仍为 `Idle`。客机用相同原生开箱流程打开并保存，原生金属拾取保持禁用，库存仍为一份。客机重启 `progress-race-b/20261129-183733-497-59f7458c` 后回读一份金属、来源回执和本档开箱标记。房间账本只接受一次该来源。

游戏 `1.0.30000`，Steam build `22479045`，游戏程序集 MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`，插件 SHA-256 `87E0E6EECD8A23B4E9FD50D0489802F7643B2E681EC369A524C1B6DDD1D60A03`，MVID `67646136-b398-4bd2-9ace-ac41683609dd`。三个运行清单确认隐藏、静音和存档隔离，退出命令检查退出码为 0。日志汇总 `artifacts/progress-p10-28255-docks.log`。

```powershell
# 房主档 1 和客机档 2 使用未打开深码头箱子的隔离备份。
& E:/projects/SilkConnect/scripts/Test-DeepDocksCraftmetal.ps1 -Port 28255
```

## 协议 10 · 原生写入与领取确认之间中断

端口 `28257` 通过。房主档 1 `progress-race-a/20261129-184548-492-1066c4ef` 在 `Tut_02/right1`（访问代数 6，连接代数 1）将已领取的珊瑚钟殿钥匙登记到房间。客机 `progress-race-b/20261129-184622-165-fecae8bc` 新建隔离档 3，从 `Tut_01` 到 `Tut_02/right1`（访问代数 7，连接代数 1）。探针等原生保存成功回调到达，记录 `probe.nativeWriteComplete` 并停在发放确认与提示之前。脚本核对实际存档字节已经改变，且三种确认和提示日志均未出现，随后只中断已校验的隐藏客机进程。`interrupted.json` 记录该次预期退出码 `-1` 和存档 SHA-256 `38DC7867C9DE385A35F44BF5CD87B9785AD1606763E522CC267C5A49167C5DA7`。

客机 `progress-race-b/20261129-184712-293-b8b34c0b` 重启后在 `Tut_01` 回读同一档位，钥匙和回执同时存在。重连后收到房间重复投递，在 `Tut_02/right1`（访问代数 6，新进程连接代数 1）仍为一把钥匙，无发放和提示，已保存进度正常参与同步。三份运行清单均确认隔离、隐藏和静音，房主和重启后的客机正常退出。三次运行使用相同插件 SHA-256 `6618D538ECD74972F851992AE9A8BA254F36F05629BA60A881D3A6512F01D110`、MVID `f595ef97-2e8f-44c3-8ecb-9d5144da0ace`。游戏 `1.0.30000`、Steam build `22479045`。Release 零警告、零错误，97 项规则检查通过。日志汇总 `artifacts/progress-p10-28257-interrupt.log`。

```powershell
# 房主档 1 有原生钥匙回执，客机档 3 为空。
& E:/projects/SilkConnect/scripts/Test-ProgressRecovery.ps1 -AfterNativeWrite -GuestSlot 3 -Port 28257
```

## 协议 11 · 固定面具与线轴碎片

本机目标为游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1-uum-100966-branch1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。以下运行使用各自隔离的游戏副本与存档，启动清单的 `storageVerified`、`windowHiddenAtStartup`、`audioMutedAtStartup` 均为真。所列运行均经退出命令归档日志并检查退出码为 0。

| 端口 | 档位与运行编号 | 实测 |
| --- | --- | --- |
| `28260` | 房主档 2 `progress-race-a/20261129-191836-006-218e01fc`，客机档 1 `progress-race-b/20261129-191922-044-5f4a9aad` | 房主经 `Crawl_02/left1` 进入（房间代数 1，访问 7）。隔离探针定位拾取物并向原生 FSM 发送 `GET`。FSM 到达 `End`，原生标记写入，一片面具碎片提交到房间。客机在 `Tut_02/right1`（房间代数 2，访问 7）保存一片碎片和同源回执。汇总 `artifacts/progress-p11-28260-fragment-probe.log`。 |
| `28261` | 房主档 2 `progress-race-a/20261129-192201-531-63f57fe2`，客机档 2 `progress-a/20261129-192506-782-b224ace9`，重启 `progress-a/20261129-192614-030-fe7e8403` | 房主读回 `MaskCrawl_02` 后，以同一原生拾取方式取得其余八个来源。第 4 片面具在 `Peak_04c/right1`，第 2 片线轴在 `Bone_11b/right1` 分别走原生合成。客机从零碎片补齐九条回执，回读最大血量 6、面具余 2、灵丝上限 10、线轴余 1。房间代数 2、3、4 分别为首次连接、重连、重启后加入，访问 7、7、6 均在 `Tut_02`。客机从 `Crawl_02/left1` 进入时已领来源不再可取。汇总 `artifacts/progress-p11-28261-fragment-union.log`。 |
| `28264` | 房主档 2 `progress-race-a/20261129-194521-083-5cf60237`，客机档 1 `progress-race-b/20261129-194550-525-2b437119` | 双方在 `Tut_02/right1`（房间代数 1、2，访问均为 6）。客机已有 `MaskCrawl_02`，其余八条原生提示都晚于对应保存确认。提示使用游戏自带的图标和中文本地化，分别显示碎片和两种完整升级。汇总 `artifacts/progress-p11-28264-fragment-popup.log`，以客机归档 `BepInEx.log` 和汇总中的 `savedLine`、`popupLine` 为顺序证据。 |
| `28265` | 房主档 2 `progress-race-a/20261129-194958-581-b4dbb1d1`，客机档 3 `p8-progress-b/20261129-195031-388-31d392f0`，重启 `p8-progress-b/20261129-195142-805-04460ae8` | `Test-Fragments.ps1` 复验零档补齐同一并集，九条提示各显示一次，均晚于对应保存确认。重连在 `Tut_02/right1`，房间代数 3、访问 7。客机从 `Crawl_02/left1` 进入（访问 8），原生拾取不再可用。重启在未加入前已回读九个来源和相同容量、余数。重新入房（房间代数 4、访问 6）未再补发或弹提示。汇总 `artifacts/progress-p11-28265-fragment-qa.log`。 |

`28260`、`28261` 的插件 SHA-256 为 `C89AC98D5F04FF35040BA90FF311797544D4FE96ED31B1FF0A8CAF8880A02023`，MVID `d642cbfc-4947-40bf-badb-aec92baf3258`。`28264`、`28265` 的插件 SHA-256 为 `BAA1D2AA15159294BF2822A2F8D7B76550302A04CF6D8AD0191BB0376E65BF9F`，MVID `ee303eb4-97f3-4c5b-99e8-8ee1037f1b04`。日志与清单位于 `artifacts/profiles/<配置>/runs/<运行编号>/`。图集查找的两次较早试跑 `28262`、`28263` 只完成了存档结算，原生提示由后续构建复验。

```powershell
& E:/projects/SilkConnect/scripts/Build.ps1 -Configuration Release -WithSSMP
Set-Location E:/projects/SilkConnect
dotnet run --project E:/projects/SilkConnect/tests/RoomRules -c Release
# 房主档 2 使用上表九处原生拾取都已存档的夹具，客机档 3 为空。
& E:/projects/SilkConnect/scripts/Test-Fragments.ps1 -ResumeHost -GuestProfile p8-progress-b -GuestSlot 3 -Port 28265
```

多个完整升级、补领期间并发原生拾取和非固定来源仍待补测。

## 协议 12 · 固定制造金属和忆境纪念盒

使用游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1-uum-100966-branch1`、BepInEx `5.4.22.0` 和开源 SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。正式复验 `28269` 的插件 SHA-256 为 `3F166F22BA7779C2008C91FC4A5762722BCC0EEC0458EDF52EA0184ACEC0A70F`，MVID `a2763e90-c69f-43d1-b7e9-b60077422fc3`。Release 无警告与错误，108 项规则检查通过。

| 来源 | 房主原生入口与访问代数 | 客机归档 BepInEx 日志保存／提示行 |
| --- | --- | --- |
| `AqueductCraftmetal` | `28267` 经 `Aqueduct_05/left1`（访问 6）打开矿床并原生拾取。`28269` 从已有档导入 | 153／169 |
| `BonebottomCraftmetal` | `Bone_07/left1`（访问 7）。隔离脚本向场景的露出矿床 FSM 发送 `ACTIVATE`，再向矿床发送 `BREAK`，等原生拾取冷却后拾取 | 186／188 |
| `WispThicketCraftmetal` | `Wisp_05/left1`（访问 8），原生矿床 `BREAK` 后拾取 | 194／195 |
| `MemoryLocketHalfway_01` | `Halfway_01/left1`（访问 9），原生拾取 | 201／202 |
| `MemoryLocketArborium_05` | `Arborium_05/right1`（访问 10），原生拾取 | 208／209 |

房主 `p8-progress-a` 档 1，`28267` 运行 `20261129-201800-073-a2bab1da`，`28269` 运行 `20261129-202556-969-d6e142a7`（房间代数 1）。客机 `p8-progress-b` 档 4 从空档开始，首次加入运行 `20261129-202627-975-7d319164`（房间代数 2，`Tut_02/right1`，访问 7），达到 3 份制造金属和 2 个纪念盒及 5 个独立回执。重连（房间代数 3）后，客机从上述原生入口走访五个场景（访问 8–12），各处拾取物均不可领。重启运行 `20261129-202801-701-f1170717` 已读回相同库存和回执，加入（房间代数 4，`Tut_01`，访问 5）收到五个来源重投，库存未增长且没有新增提示。各次运行清单中 `storageVerified`、`windowHiddenAtStartup`、`audioMutedAtStartup` 为真。正式复验的三个进程均用 `-Quit` 退出，退出码为 0。

运行清单与日志位于 `artifacts/profiles/<配置>/runs/<运行编号>/`。脚本汇总为 `artifacts/progress-p12-28269-fixed-pickups.log`，渠沟初次拾取为 `artifacts/progress-p12-28267-fixed-pickups.log`。初次试跑 `28266` 触发原生拾取冷却，`28267` 暴露了骨底矿床的激活前置，`28268` 确认已有档需要离开限制角色操作的教程场景才能导入存档进度。后续正式复验覆盖这三个条件。骨底测试从已匹配的原生 FSM 激活事件开始，完整爆破路线和剩余 14 个纪念盒的双端行为待验。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 使用含渠沟回执的房主隔离档及空客机隔离档。
& ./scripts/Test-FixedPickups.ps1 -Port 28269 -ResumeHost -NewGuest
```

## 协议 13 · 骨底跳蚤的异地救援记录

来自目标程序集 `PlayerData.SavedFlea_*` 的 27 个场景标记各有独立 ID。原生 `FleasCollected Target` 在救援时写入当前场景的标记，并通过 `CheckAchievements()` 更新愿望计数对应的收集顺序。异地同步写入来源场景的标记后调用该原生更新，再提交存档。救援现场有待同步同一只跳蚤时，等本档原生救援或离开该场景后结算。迁营和特殊跳蚤分别待验。

- `28270` 房主 `p8-progress-a` 档 1，运行 `20261129-203410-883-1d9a594c`（房间代数 1）。从 `Bone_06/left1` 进入（访问 6），测试探针向原生 `Flea Rescue Branches` 发送 `BREAK`，FSM 从 `Idle` 到 `Cut`，原生计数和愿望计数由 0 变 1，顺序为 `[-1]`。账本仅收录一次。客机档 4 在 `Tut_02` 保存同一来源。重连进入骨底时原生机关无活动状态。初版断言期待 `Activate` 状态，因此这一轮未继续重启检查。
- `28271` 房主使用上一次存下的原生回执，运行 `p8-progress-a/20261129-203548-319-fe886460`（房间代数 1，`Tut_02`，访问 6）。客机 `progress-race-b` 档 1，运行 `20261129-203615-596-089b61f0`（房间代数 2，`Tut_02`，访问 6）写入 1 个救援回执，原生计数、愿望计数和收集顺序为 `1 / 1 / [-1]`。重连（代数 3）后由 `Bone_06/left1` 进入（访问 7），实测救援机关存在且已禁用。重启 `20261129-203658-488-6ad96717` 已回读救援记录，重投（代数 4，`Tut_01` 访问 5 到 `Tut_02` 访问 6）后计数与顺序维持相同。

`28270` 插件 SHA-256 `8EC5BC74395E57A6D8C0E0AD2E2BC036DB559B3470BF91D8439DA112158E490D`，MVID `141ded6c-3496-4f9a-8c9c-010eb5d491ee`。`28271` 插件 SHA-256 `DA0585A1E43C37C62EE5645E2E0E5CE64C92121408EE1599FFA3DE028B2A2C52`，MVID `ba22f62b-d31b-4a71-bd93-f97ee329bee8`。游戏 `1.0.30000`、Steam build `22479045`、游戏程序集 MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。两轮各端清单均验证了隔离、隐藏和静音，进程退出码为 0。构建无警告与错误，110 项规则通过。脚本汇总为 `artifacts/progress-p13-28270-flea.log` 和 `artifacts/progress-p13-28271-flea.log`，每端归档位于 `artifacts/profiles/<配置>/runs/<运行编号>/`。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 复验时房主档 1 已有骨底跳蚤的原生标记，客机档 1 没有。
& ./scripts/Test-FleaRescue.ps1 -Port 28271 -ResumeHost -GuestProfile progress-race-b -GuestSlot 1
```

## 协议 14 · 丝技能和基础纹章

已登记六种丝技能和六个可取得的基础纹章。丝技能通过原生持久标记解锁，纹章通过 `ToolCrest.Unlock()` 解锁。两类来源都走按档保存确认和原生获得提示队列。游戏 `1.0.30000`、Steam build `22479045`，Unity `6000.0.50f1-uum-100966-branch1`、BepInEx `5.4.22.0`、开源 SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。正式复验 `28276` 插件 SHA-256 `F112C1CD1E18EB69EEF566243E46DF3EBF9F79322FED1AB83090878F2DB5F497`，MVID `a0299dfe-1a24-49f2-883a-11ca27261c16`，Release 无警告与错误，113 项规则检查通过。

- `28274` 房主 `p8-progress-a` 档 1 经 `Mosstown_02/left1`（访问 7）进入丝之矛神龛，探针从 `Inspection` 的 `End` 执行原生授予，经 `Set Finished` 收尾。`28275` 同房主档经 `Greymoor_20c/left1`（访问 7）进入收割者神龛，探针从 `Control` 的 `Crest Change` 执行原生授予。原生随后装备了收割者。两处夹具从授予状态开始，完整互动、绑定和纹章记忆流程待验。
- `28276` 房主 `p8-progress-a` 档 1（运行 `20261129-210649-997-5f95cd1f`，房间代数 1，`Tut_02` 访问 6）导入上述两个回执。客机 `p8-progress-b` 档 2（运行 `20261129-210719-958-09121351`，代数 2，`Tut_02` 访问 6）保存两项。丝之矛保存／提示为客机归档 BepInEx 日志第 184／208 行，收割者第 189／212 行。获得提示读取原生中文名称和图标 `S_needle_throw`、`Crest__0004_reaper`。客机的猎手纹章、已绑定的丝线风暴和直针弹药 1 均保留。
- 客机重连（代数 3）从 `Mosstown_02/left1`（访问 7）和 `Greymoor_20c/left1`（访问 8）进入。丝之矛神龛处于 `Ability Collected`，收割者神龛已停用。两处角色均可操作，装备未切换。重启运行 `20261129-210811-651-09e3ad5b`，在 `Tut_01`（访问 5）读回同一套解锁和配装，重新加入（代数 4）收到两项重投，没有新增发放和提示。正式复验三次启动均验证了隔离存档、窗口隐藏和静音，全部以退出码 0 结束。

汇总日志为 `artifacts/progress-p14-28274-unlocks.log`、`artifacts/progress-p14-28275-unlocks.log` 和 `artifacts/progress-p14-28276-unlocks.log`。各端运行清单及日志归档在 `artifacts/profiles/<配置>/runs/<运行编号>/`。其他已登记的丝技能和纹章仍需各自的原生流程验收。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 房主档 1 持有两项回执。此前客机档 2 不含这两项。
& ./scripts/Test-UnlockProgress.ps1 -Port 28276 -ResumeHost -GuestSlot 2
```

## 协议 15 · 潜水钟钥匙

`Dock_12` 巴洛的 `Dialogue/Give Key` 使用 `Dock Key` 资产和原生剧情标记 `BallowGivenKey`。异地补发把钥匙与 `Ballow/DivingBellKey` 按档回执一并保存。客机随后进入巴洛的原生授予状态时，原生对话完成并写入 `BallowGivenKey`，来源回执拦截重复道具。旧档可用原生 `BallowGivenKey` 贡献该来源。

- `28277` 房主 `p8-progress-a` 档 1（运行 `20261129-211927-200-7fd27a5f`，代数 1）从 `Dock_12/left1` 进入（访问 7）。夹具预设巴洛已移位，从原生 `Give Key` 状态执行奖励。钥匙由 0 变 1，对话回到 `Idle`，房间仅记录一次。客机 `p8-progress-b` 档 3（运行 `20261129-211956-919-8f3e82a3`，代数 2）通过异地保存和返回原生授予状态去重。初次脚本在调用保存命令时传了该参数集不支持的 `-Slot`，因此该轮未继续重启。
- `28278` 房主 `p8-progress-a` 档 1（运行 `20261129-212346-863-a5f64fc0`，代数 1，`Tut_02` 访问 6）导入已保存的原生回执。客机 `p8-progress-b` 档 4（运行 `20261129-212416-317-8bd23f18`，代数 2，`Tut_02` 访问 6）取得钥匙，`BallowGivenKey`、巴洛移位和高跳标记保持为假。客机 BepInEx 日志第 181 行保存，第 182 行弹出提示。客机预设本档巴洛已移位后经 `Dock_12/left1` 进入（访问 7），原生 `Give Key` 完成后库存仍为 1，`BallowGivenKey` 变真。保存后重连（代数 3），重启运行 `20261129-212500-758-e1bdc555` 已读回回执和本档剧情。重投（代数 4，访问 5 到 6）维持钥匙数为 1，无新增提示。

两轮使用 Steam build `22479045`，游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。插件 SHA-256 `E73DA3ABE15DDD8238302A4BE1C7BA140E28442B71DECA948A0D7F8CB6DBDDCA`，MVID `09f4492f-287d-45e9-b114-882ffa11de99`。Release 构建无警告与错误，114 项规则检查通过。各端运行清单记录存档隔离、窗口隐藏和静音，各进程经 `-Quit` 归档并正常退出。汇总日志为 `artifacts/progress-p15-28277-dive-key.log`、`artifacts/progress-p15-28278-dive-key.log`。桑拿与移位、首次乘钟和返回路线分别待验。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 使用已领取钥匙的房主档及从未领取钥匙的客机档。
& ./scripts/Test-DivingBellKey.ps1 -Port 28278 -ResumeHost -GuestSlot 4
```

`28279` 复验钥匙先消耗，再运行巴洛的原生授予状态。房主 `p8-progress-a` 档 1（运行 `20261129-212932-574-07179852`，代数 1），客机 `p8-progress-b` 档 3（运行 `20261129-213002-480-795a6f82`，代数 2）。客机使用 `28277` 存下的一把共享钥匙。预设巴洛移位后从 `Dock_12/left1` 进入（访问 7），由原生锁的 `AcceptedPrompt` 回调消费钥匙，锁的持久标记为真。随后原生 `Give Key` 写入 `BallowGivenKey`，库存仍为 0。重连（代数 3）和重启（运行 `20261129-213049-342-de93a0bf`，代数 4）继续维持库存 0，无新增提示。此次直接从确认回调开始，购买确认界面和舱门通行待验。三个运行均完成隔离、隐藏与静音检查并以退出码 0 结束。插件 SHA-256 `0D2D5CFD9063F9E32411E7795D90194E0791CCE2ED4EC82070B416A038F1B935`，MVID `b455d07e-286b-4fd0-902c-e7d7c0117fdc`。汇总日志 `artifacts/progress-p15-28279-dive-key-consumption.log`。

```powershell
& ./scripts/Test-DivingBellKey.ps1 -Port 28279 -ResumeHost -ResumeGuestKey -ConsumeBeforeDialogue
```

## 协议 16 · 高跳资格与首次下潜分支

`SilkSoar=153` 由原生 `hasSuperJump` 贡献。接收端保存 `Abyss/SilkSoarEligibility`，高跳与逃离仍由本档原生神龛推进。资格重投无额外提示。Release 构建无警告与错误，115 项规则检查通过。`28281` 插件 SHA-256 `37774DC38D6504CB1B7F654235B43A3F4CB17545142ED2649C2C38F57DEDDC5D`，MVID `84c029c6-a0f9-4d5d-b87f-7c90e1ee9577`。游戏 `1.0.30000`、Steam build `22479045`，Unity `6000.0.50f1-uum-100966-branch1`、BepInEx `5.4.22.0`、开源 SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。

- `28280` 房主 `p8-progress-a` 档 1（运行 `20261129-213542-084-78493599`，代数 1）从 `Abyss_08/left1` 进入，探针执行神龛 `Inspection/End` 的原生授予。客机 `p8-progress-b` 档 3（运行 `20261129-213609-335-c10372bb`，代数 2）在 `Tut_02` 保存高跳资格，BepInEx 日志第 126 行接收、第 146 行提交。重启 `20261129-213648-243-0e823a1a`（代数 3）读回资格，高跳和逃离标记仍为假。原生钟选择首次下潜分支，隐藏运行的 `Player.log` 第 94 行报告 `CutsceneScreen` 未激活，转场超时。
- `28281` 房主 `p8-progress-a` 档 1（运行 `20261129-214356-778-32fb1cc0`，代数 1，`Tut_02` 访问 7）贡献原生来源。客机 `p8-progress-b` 档 3（运行 `20261129-214424-102-162dc265`，代数 2，`Tut_02` 访问 6）用已有资格读档。重启运行 `20261129-214503-172-8767b872`（代数 3）在 `Tut_02` 访问 6 重投成功。
- 复验用调试转场进入 `Room_Diving_Bell/left1`（访问 7），向原生乘坐流程送出 `ACTIVATE TRAVEL` 和 `FAKE BENCH SIT`。观察到 `Cut To Cinematic` 且 `Is Fixed=false` 后，探针发送原生 `CINEMATIC SKIPPED`，原生转场到 `Room_Diving_Bell_Abyss`（访问 8，第 213 行 `hero.ready`）。随后调试转场到 `Abyss_08/left1`（访问 9），神龛从 `Idle` 执行原生 `Inspection/End`，仅此时 `hasSuperJump` 由假变真。`completedSuperJumpSequence` 仍为假，客机日志无同步高跳提示。
- `28281` 三份 `run.json` 均确认隔离存档、启动隐藏和静音。三次 `-Quit` 均通过脚本退出码 0 检查，进程已退出，日志已归档。试验覆盖资格保存、重启重投、首次下潜分支和神龛授予状态。完整步行路线、神龛互动、逃离与复活点、修钟往返，以及旧档跳段恢复仍待验收。

汇总日志为 `artifacts/progress-p16-28280-soar.log` 和 `artifacts/progress-p16-28281-soar.log`。各端运行清单及日志归档在 `artifacts/profiles/<配置>/runs/<运行编号>/`。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 房主档 1 已取得高跳，客机档 3 的备份只有资格。
& ./scripts/Test-SilkSoarEligibility.ps1 -Port 28281 -ResumeHost -ResumeGuestEligibility
```

## 协议 17 · 疾风步与蛛攀术

`SwiftStep=154` 和 `ClingGrip=155` 通过 `hasDash` 和 `hasWalljump` 保存。发放让开原生神龛所在房间、记忆场景和剧情临时纹章。同步后的提示使用本机库存图集与游戏本地化。Release 构建无警告与错误，117 项规则检查通过。`28282` 插件 SHA-256 `588DAEA6959697C3D385346B0AB524CF84D5049DDE4E0A8BC32B0C548C8BD59C`，MVID `1ff0c222-2182-43b0-a141-6c528d68a213`。游戏 `1.0.30000`、Steam build `22479045`，游戏程序集标识同协议 16。

- 房主 `p8-progress-a` 档 1（运行 `20261129-215854-775-f983da3d`，代数 1）通过 `Bone_East_05/left1`（访问 8）和 `Shellwood_10/left1`（访问 9）进入神龛。探针从 `Inspection/End` 执行原生授予。房主 BepInEx 日志第 244 和 280 行各记账一次。
- 客机 `p8-progress-b` 档 2（运行 `20261129-215924-704-8801041c`，代数 2，`Tut_02` 访问 6）保存两项能力。疾风步的保存与中文提示在客机 BepInEx 日志第 196、197 行，蛛攀术在第 204、205 行。原生图标分别为 `Inv_0029_spell_core_outer_icons_0000_1_sprint` 和 `Inv_0029_spell_core_outer_icons_0000_1_wall_jump`。客机保留猎手纹章、绑定的丝线风暴和直针弹药 1。
- 客机重连（代数 3）通过上述原生入口回访（访问 7 和 8）。两座神龛进入 `Ability Collected`，角色可操作。重启运行 `20261129-220020-889-81f8c22a`（代数 4，`Tut_01` 访问 5）读回能力与配装。重投无重复发放或提示。三次启动均核验隔离存档、窗口隐藏和静音，三次 `-Quit` 均归档并通过零退出码检查。完整神龛互动与实操移动仍待验。

汇总日志为 `artifacts/progress-p17-28282-movement.log`。各端运行清单及日志归档在 `artifacts/profiles/<配置>/runs/<运行编号>/`。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 使用客机尚未获得两项能力的档 2 备份。
& ./scripts/Test-UnlockProgress.ps1 -Movement -Port 28282 -HostSlot 1 -GuestSlot 2 -ResumeHost
```

## 协议 18 · 爪钩、二段跳与针琴资格

`Clawline=156`、`FaydownCloak=157` 和 `Needolin=158` 使用各自的按档资格，并保留协议 16 的高跳回执。共享进度保存资格，能力本身由本档原生授予。房间只导入已保存的原生授予。若档位先保存资格、之后取得能力，原生授予会再独立通过一次保存确认。

本机静态检查中，`GameManager.TimePasses` 将 `hasHarpoonDash` 用于剧情推进，其中 `IL_19f4` 分支可写 `antMerchantKilled`。`Peak_08b` 对象 `8413` 的 `Has DJ?` 以 `hasDoubleJump` 直接进入 `Completed`，正常路径在 `Break Tuning Fork` 启用二段跳并设置死亡复活点。针琴保留 `Belltown_Shrine` 的原生 Boss 与记忆流程。Release 构建无警告与错误，119 项规则检查通过。`28285` 插件 SHA-256 `ACB82B2DACAEF9C2039A1C959341809B973F2E564F488B2FC6AAB7ADF83B795F`，MVID `437208c0-5f40-4bb0-95bc-99008305fc17`。游戏 `1.0.30000`、Steam build `22479045`，游戏程序集标识同协议 16。

- `28283` 首轮探针定位到 `Under_18` 的非活动预留神龛（对象 `10757`）。脚本退出并归档。`28285` 改用同场活动的 `Shrine Weaver Ability/Inspection`（对象 `10299`）。
- `28285` 房主 `p8-progress-a` 档 1（运行 `20261129-220924-661-ba6e4022`，代数 1）在 `Under_18/right1`（访问 7）由探针进入原生 `End`，日志第 224 行向房间记账。客机 `p8-progress-b` 档 2（运行 `20261129-220955-034-22aa63b9`，代数 2，`Tut_02` 访问 6）于第 155、156 行接收并保存资格，移动能力标记为假。
- 客机重启运行 `20261129-221038-907-cc53467d`，在 `Tut_02` 访问 6 读回资格，加入独立空房 `28286`（代数 1）。资格保存后空房无爪钩记账。客机经 `Under_18/right1`（访问 7）进入，神龛仍是 `Idle`。执行本档原生 `End` 后进入 `Harpoon Dash Reminder` 并获得能力。客机 BepInEx 日志第 208 行确认原生授予保存，第 209 行才向新房记账。该轮无共享爪钩提示。
- `28285` 三次启动均核验隔离存档、窗口隐藏和静音，三次 `-Quit` 均归档并通过零退出码检查。完整爪钩互动、二段跳和针琴的双端原生流程仍待验。

汇总日志为 `artifacts/progress-p18-28283-clawline.log` 和 `artifacts/progress-p18-28285-clawline.log`。各端运行清单及日志归档在 `artifacts/profiles/<配置>/runs/<运行编号>/`。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 使用均未获得爪钩的隔离档。此脚本还会占用 Port + 1。
& ./scripts/Test-GatedAbilityProgress.ps1 -Port 28285
```


## 协议 19 · 莎克拉地图

`MapMossGrotto` 至 `MapBilewater` 共 14 条来源（ID `200–213`）。每条来源以 `Mapper Stock.asset` 的原生资产名和 `PlayerData` 地图所有权匹配。共享时刷新本机地图可用性，保留本档探索集合。所有权保存成功后才调用获得提示。在商店操作期间，后台进度补发等到商店关闭。已收到同源记录的购买确认走共享发放和原生完成回调，地图免付重复费用。

复核环境为游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1-uum-100966-branch1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`。游戏 `Assembly-CSharp.dll` SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。Release 构建无警告和错误，121 项规则检查通过。`28288`、`28289` 插件 SHA-256 `618327F1E872C98FD2F6BE99352DB165A221F82BC4E409A18241445D3F9CB588`，MVID `b80a35e7-bbc5-4738-9267-6e9f2abba61a`。`28291`、`28292` 插件 SHA-256 `F17A732D86572058AD244FE3A2E6C61F27231772AAF7E6CD22229096D89AB10C`，MVID `e4c35776-196f-4774-8d33-b48bc61a67d0`。

- `28288` 通过房主原生扣费检查。`progress-race-a` 档 1（运行 `20261129-230457-462-cb21818a`，代数 1）由 `Bone_04/bot2` 进入（访问 6）。夹具从莎克拉 `Shop Up` 开始，打开原生购买确认并进入原生 `Yes`。40 念珠扣至 0，地图标记写入，BepInEx 日志第 237 行向房间记账。本轮客机同时收到其他旧进度的提示，夹具中的购买确认提前关闭，竞态留待复验。
- `28289` 通过异地补发、保存后提示和重启重投。房主 `p8-progress-a` 档 1（`20261129-231017-875-1b222936`，代数 1）在 `Bone_04` 访问 6 导入旧回执。客机 `p8-progress-b` 档 2（`20261129-231050-098-03aaa937`，代数 2）在 `Tut_02/right1` 访问 6，于 BepInEx 日志第 145、147、148 行分别接收、保存、显示「苔藓之地地图」和图标 `Shop_map_icon__0003_moss`。念珠 0，探索 `[]`。重启（`20261129-231135-383-40981a22`，代数 3，`Under_18` 访问 5）读回所有权，重投无新提示。运行中还核验了 14 张地图各自的原生名称、图标和价格，包括腐汁泽的独立图标。
- `28291` 通过购买确认收到同源解锁。`p8-progress-b` 档 4（`20261129-231635-894-c8ca4ffe`，代数 1）由 `Bone_04/bot2` 进入（访问 6），原生确认达到 `Listen`，可见库存有 7 件。此时 `p8-progress-a` 档 1（`20261129-231604-370-95eb98e1`，代数 2，`Bone_04` 访问 6）加入并导入回执。客机 BepInEx 日志第 153 行接收，确认仍指向苔藓之地地图。注入原生 `Yes` 后，第 156、157 行排队并完成回调，第 159 行确认保存。念珠维持 40，探索 `[]`，原生库存重建为 6 件且移除该地图，商店从原生 `CLOSE` 到 `Idle`。夹具绕过初遇对话打开店铺，购买后店铺回到原生 `Post Shop Intro`。探针转场至 `Tut_02/right1`（访问 7），客机第 189 行显示一次地图提示。重启（`20261129-231728-281-5c6cda83`，代数 3，`Tut_01` 访问 5）读回 40 念珠及地图，重投无新提示。

- `28292` 在同一最终构建上复验异地补发。房主 `p8-progress-a` 档 1（`20261129-232421-255-d100486e`，代数 1，`Bone_04` 访问 6）导入回执。客机 `progress-race-b` 档 1（`20261129-232455-169-abcdb1fb`，代数 2，`Tut_02/right1` 访问 6）在 BepInEx 日志第 148、154、161 行依次接收、保存并显示一次原生提示。念珠 0，探索 `[]`。重启（`20261129-232557-168-ada1ef68`，代数 3，`Tut_01` 访问 5）第 121 行收到重投，地图仍在，无新增提示。

上述运行均校验 `storageVerified`、`windowHiddenAtStartup` 和 `audioMutedAtStartup`，均由 `-Quit` 完成归档和零退出码检查。各端归档目录为 `artifacts/profiles/<配置>/runs/<运行编号>/`，汇总为 `artifacts/progress-p19-28288-map-race.log`、`artifacts/progress-p19-28289-map-remote.log`、`artifacts/progress-p19-28291-map-race.log` 和 `artifacts/progress-p19-28292-map-remote.log`。当前确认日志为 `saveBusy=False`，保存正忙的实际竞态、莎克拉初遇和其余 13 张地图的逐张联机发放仍待验。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 复跑使用客机尚未购买的隔离档。指定 -ResumeHost 时，房主使用已购买的隔离档。
& ./scripts/Test-ShopMapProgress.ps1 -Port 28289 -HostSlot 1 -GuestSlot 2 -ResumeHost
& ./scripts/Test-ShopMapProgress.ps1 -Port 28291 -HostSlot 1 -GuestSlot 4 -ConfirmWhileShared -ResumeHost
& ./scripts/Test-ShopMapProgress.ps1 -Port 28292 -HostSlot 1 -GuestProfile progress-race-b -GuestSlot 1 -ResumeHost
```

## 协议 20 · 付费钟道站

| 来源 ID | 场景 | 原生永久开通标记 | 初次开通念珠 |
| --- | --- | --- | ---: |
| 220 | `Bellway_02` | `UnlockedDocksStation` | 40 |
| 221 | `Bellway_03` | `UnlockedBoneforestEastStation` | 40 |
| 222 | `Bellway_04` | `UnlockedGreymoorStation` | 60 |
| 223 | `Belltown_basement` | `UnlockedBelltownStation` | 60 |
| 224 | `Bellway_08` | `UnlockedCoralTowerStation` | 60 |
| 225 | `Bellway_City` | `UnlockedCityStation` | 80 |
| 226 | `Slab_06` | `UnlockedPeakStation` | 40 |
| 227 | `Shellwood_19` | `UnlockedShellwoodStation` | 40 |
| 228 | `Bellway_Shadow` | `UnlockedShadowStation` | 80 |
| 229 | `Bellway_Aqueduct` | `UnlockedAqueductStation` | 80 |

场景资产和本机程序集均使用协议 19 所列游戏版本。原生 `CheckBellwayAchievements` 读取相同的十个标记。`Bellway_City` 两台收费机共用一个标记。异地同步在本档写入标记后提交原生保存。在本场景可用时，收费机走已有所有权的 `Inert → Map Up` 分支。原生旅行地图下一次打开时从 `PlayerData` 读取目的地可用性。原生 `UnlockedFastTravel` 已开启时才向当前站点的钟兽发出 `BELLWAY UNLOCKED`。打开的同源确认按活动收费机、子 FSM 及原生确认回调匹配，允许继续确认并略过该次原生开通扣费。已测运行保留各自的 `UnlockedFastTravel`、`UnlockedFastTravelTeleport`、`defeatedBellBeast` 和 `travelling`。

2026 年 11 月 30 日的三组测试使用 Release 插件 SHA-256 `6CFA1163684301DD94D6918F4C26024A858B7231C67F8AD72A6EE52641938486`、MVID `705f118b-4d89-4d61-a729-1deb12d06b32`。Release 0 警告、0 错误，123 项规则通过。各次运行清单确认 `storageVerified`、`windowHiddenAtStartup` 和 `audioMutedAtStartup`。每次都经 `-Quit` 归档并检查零退出码。测试通过指定的 `left1` 入口转场，向收费机发送原生 `INTERACT` 并调用原生确认按钮处理。隔离夹具提供本档念珠与钟兽前置。该流程检验了收费机处理、原生确认和保存，天然步行进站及钟兽实乘另待验收。

- `28304`。`progress-race-b` 档 1（`20261130-000202-089-f2d50944`，代数 1，`Bellway_02/left1` 访问 6）以 0 念珠打开原生确认，最初无法接受。`p8-progress-a` 档 1（`20261130-000130-189-d57fb50f`，代数 2，相同入口和访问）导入旧记录。客机 BepInEx 第 189、192、193 行依次接收、略过 40 念珠和保存。原生确认恢复可接受，接受后念珠保持 0，收费机到达 `Allow Bellbeast Call`，角色可输入。重启 `20261130-000305-924-6f34a5a3`（代数 3，`Tut_01` 访问 5）读回所有权，第 158 行重投，进站访问 6 到达原生 `Map Up`。
- `28305`。`p8-progress-a` 档 1（`20261130-000913-804-468d34fa`，代数 1，`Bellway_02/left1` 访问 6）导入回执。已在站内的 `p8-progress-b` 档 3（`20261130-000943-601-8349eeeb`，代数 2，同入口和访问）从 `Inert` 切到 `Map Up`。客机第 190、191、192、196 行分别接收、应用、通知当前站点钟兽并保存。念珠维持 40。重启 `20261130-001022-733-9c2a3519`（代数 3，`Abyss_08` 访问 5）第 160 行重投，随后进站访问 6 仍为 `Map Up`。
- `28306`。`progress-race-a` 档 1（`20261130-001145-807-eda7495e`，代数 1，`Bellway_02/left1` 访问 6）原生扣 40 念珠到 0，并到达 `Allow Bellbeast Call`。房主第 242 行记账。`final-progress7-a` 档 1（`20261130-001216-666-b23f9e67`，代数 2，`Tut_02/right1` 访问 6）第 221、223、224 行收到、应用并保存，念珠维持 40，之后进站访问 7 到达 `Map Up`。重启 `20261130-001327-367-2366ccd2`（代数 3，`Tut_01` 访问 5）第 159 行重投，进站访问 6 仍为 `Map Up`。

- `28315` 在协议 21 构建上通过同源确认取消回归。`progress-off-b` 档 2（`20261130-114050-917-1f213265`，代数 1）以 0 念珠进入 `Bellway_02/left1` 访问 6 并打开原生确认。`p8-progress-a` 档 1（`20261130-114011-693-7c06bb51`，代数 2，同入口和访问）导入已拥有的站点。客机在原生确认仍打开时收到记录，取消后第 194、195、203 行记录应用、刷新和保存。收费机进入 `Map Up`，地板无阻挡，念珠和本档原生旅行条件保持。客机重启（`20261130-114141-850-870fd091`，代数 3，`Tut_01` 访问 5）读回所有权，第 158 行收到重投，进站访问 6 仍为 `Map Up`。三份运行清单均确认隔离存储、隐藏、静音并以 0 退出。这轮复用了房主的已付档。

各端归档在 `artifacts/profiles/<配置>/runs/<运行编号>/`。汇总日志含 `artifacts/progress-p20-28304-bellway.log`、`artifacts/progress-p20-28305-bellway.log`、`artifacts/progress-p20-28306-bellway.log` 和 `artifacts/progress-p21-28315-bellway.log`。其余九个钟道站已静态核对，逐站联测和已打开旅行地图刷新待验。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 复跑时客机使用尚未开通深坞站的隔离档。ResumeHost 使用已经开通的隔离档。
& ./scripts/Test-BellwayProgress.ps1 -Port 28304 -Mode Confirm -ResumeHost -GuestProfile progress-race-b -GuestSlot 1 -GuestCannotAfford
& ./scripts/Test-BellwayProgress.ps1 -Port 28305 -Mode Present -ResumeHost -GuestSlot 3 -GuestCanTravel
& ./scripts/Test-BellwayProgress.ps1 -Port 28306 -Mode Remote -HostProfile progress-race-a -HostSlot 1 -GuestProfile final-progress7-a -GuestSlot 1
& ./scripts/Test-BellwayProgress.ps1 -Port 28315 -Mode Cancel -ResumeHost -GuestProfile progress-off-b -GuestSlot 2 -GuestCannotAfford
```

## 协议 21 · 付费钟椅

扫描 Steam build `22479045` 的 590 个场景，登记下表的永久开通费用。原生记录键由对应场景名和 `bell_toll_machine` 组成。该布尔值也是本档回执，和本档原生进度一起保存。开通时不修改念珠、复活点或休息逻辑。钟椅旁的念珠串机有独立的购买 FSM 和物品产出，本轮仅处理永久开通收费机。

| ID | 原生场景 | 开通念珠 |
| --- | --- | ---: |
| 240 | `Bellway_03` | 30 |
| 241 | `Bellway_08` | 40 |
| 242 | `Bellway_Aqueduct` | 60 |
| 243 | `Bellway_Peak` | 60 |
| 244 | `Bellway_Shadow` | 60 |
| 245 | `Bone_01c` | 30 |
| 246 | `Bone_East_15` | 30 |
| 247 | `Coral_02` | 60 |
| 248 | `Dock_01` | 30 |
| 249 | `Dust_10` | 40 |
| 250 | `Shellwood_01b` | 40 |
| 251 | `Shellwood_08c` | 40 |

`Dust_10` 等待各档自己的 `FixedDustBellBench`。`Bellway_08` 原生付费序列还设置 `activatedStepsUpperBellbench`，该字段参与 `GameManager.TimePasses` 调度 Sherma。补发只应用钟椅的永久开通记录，剧情分支与修理分支都待专项联测。

目标程序集 `Assembly-CSharp.dll` SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。游戏 `1.0.30000`，Unity `6000.0.50f1-uum-100966-branch1`，BepInEx `5.4.22.0`，SSMP `v0.3.1`。协议 21 验收构建 SHA-256 `BA2E523C1DD32145557C8FB4C9C41E90C8BDFD68C75209137B87258E456260F4`，MVID `08c8ca78-6836-44b2-839b-128d5bdbd267`。Release 0 警告、0 错误，规则套件 125 项通过。每端确认隔离目录、隐藏和静音，运行清单记录退出码 0。

- `28310` 验证了原生首次购买。`p8-progress-a` 档 1（`20261130-004935-759-721bdf6f`，代数 1，`Bone_01c/left1` 访问 6）从 30 念珠扣到 0，`RestBench` 从未启用到 `Idle`，房主第 245 行记录来源。`p8-progress-b` 档 3（`20261130-005005-904-de7522f7`，代数 2，`Tut_02/right1` 访问 6）第 188–190 行接收、应用、保存，念珠及复活点维持原状，随后进入 `Bone_01c/left1` 访问 7。该轮使用 SHA-256 `8078A6A2E8049F76D1B894A964C319CDAC39CD950A0EB1B0EB733C643853A688`，末尾的探针要求持续处于 `Resting`，角色已起身，整轮脚本未通过。
- `28311` 通过异地补发和重启重投。`p8-progress-a` 档 1（`20261130-005217-070-591a4336`，代数 1，`Bone_01c/left1` 访问 6）导入已支付的回执。`p8-progress-b` 档 4（`20261130-005246-162-983adc94`，代数 2，`Tut_02/right1` 访问 6）第 188–190 行接收、应用、保存。客机保持 30 念珠及 `Tut_01` 复活点，进钟椅场景访问 7，休息后客机复活点变为 `Bone_01c/RestBench`，房主仍是 `Under_18`。客机重启 `20261130-005329-410-3715cb41`，代数 3，`Bone_01c` 访问 5，读回开通、30 念珠和新复活点，重投没有再次应用。
- `28312` 验证了打开确认时收到同源记录。`p8-progress-b` 档 2（`20261130-005540-691-b4ac347e`，代数 1）和 `p8-progress-a` 档 1（`20261130-005511-234-ee87a923`，代数 2）均在 `Bone_01c/left1` 访问 6。客机原先无法接受 30 念珠的确认，第 192、195、196 行接收、免重复扣费和保存。客机重启 `20261130-005632-735-6baab5e3` 后解锁仍在。探针在原生休息落盘前发出退出，复活点仍是旧值，整轮脚本未通过。之后的脚本等待原生休息收尾，并调用原生保存后才退出。
- `28313` 通过取消确认、同场刷新和重启重投。`progress-race-b` 档 1（`20261130-005906-021-3a97fa78`，代数 1）取消已收到同源记录的原生确认后，第 190、193–195 行依次接收、应用、停用收费机和保存。`p8-progress-a` 档 1（`20261130-005836-341-f20c248d`，代数 2）导入回执，两端同在 `Bone_01c/left1` 访问 6。客机原生休息更新自己的复活点，仍为 0 念珠。重启 `20261130-005950-125-b5213b15`，代数 3，`Bone_01c` 访问 5，记录保持，重投未再次应用。

- `28314` 通过房主首次付款、同源确认免付、客机独立休息、保存退出和重启重投。`progress-race-a` 档 1（`20261130-010114-966-cfc64c41`，代数 2）原生扣 30 念珠到 0，第 247 行记账。`final-progress7-a` 档 1（`20261130-010144-423-16689f1b`，代数 1）第 191、194、195 行接收、免重复扣费并保存。两端都在 `Bone_01c/left1` 访问 6。客机念珠保持 0，休息后复活点变为 `Bone_01c/RestBench`，房主仍为 `Tut_01`。客机重启 `20261130-010247-348-4450ff57`，代数 3，`Bone_01c` 访问 5，第 165 行重投，所有权和复活点保持。

测试使用原生场景入口、收费机交互事件、确认回调和长椅休息事件。步行接近、念珠串机实购以及其余十一处钟椅逐站联测待验。归档位置为 `artifacts/profiles/<配置>/runs/<运行编号>/`，汇总日志名为 `artifacts/progress-p21-<端口>-bench.log`。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Test-DevTools.ps1
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
# 复跑请换用尚未开通骨底钟椅的客机隔离档。
& ./scripts/Test-BenchProgress.ps1 -Port 28311 -Mode Remote -ResumeHost -GuestSlot 4
& ./scripts/Test-BenchProgress.ps1 -Port 28313 -Mode Cancel -ResumeHost -GuestProfile progress-race-b -GuestSlot 1
& ./scripts/Test-BenchProgress.ps1 -Port 28314 -Mode Confirm -HostProfile progress-race-a -HostSlot 1 -GuestProfile final-progress7-a -GuestSlot 1
```

## Song_04 · 原生波次静态核对

Steam build `22479045`、游戏 `1.0.30000`。`song_04.bundle` SHA-256 `4E47F879F93852434A687DDE7F0238FB846248A9C459F26EF0A6CB96C4522E65`，程序集身份见阶段 0。场景控制器为对象 `10803`，按 `10554`、`10452`、`10459`、`10492`、`10457` 顺序进入五波。Gates 对象 `2874` 有两个子门。第四波剩一只敌人时原生控制器即可换波，所以续接快照须保留仍有效的前一波敌人。

`BattleScene.OnTriggerEnter2D` 检查 Player 碰撞体和角色是否已就位后才调用原生开战。`DoStartBattle` 的 `LockInBattle` 向门发送 `BG CLOSE`。`StartWave` 先调用 `WaveStarting`，在本波延迟后调用 `WaveStarted` 并更新敌人数、换波阈值和波号。`EndBattle` 写入 `song_04_battleCompleted` 并发 `BG OPEN`。读到已有完成标记时，原生 `BattleCompleted` 发 `BG QUICK OPEN`。因此开战、已激活波次和完场收尾各有独立的观察点。联机实测见下方协议 22 记录。

单端观测运行 `p21-tools-smoke/20261130-121051-106-e0d6c741`，档 4，未连接房间。由调试指令调用原生转场进入 `Song_04/right1`，访问 7。进场坐标 `(140.695, 54.568)`，控制器已启用且未开战，原生完成标记为假。两扇门的 `BG Control` 均为 `Opened`，实体碰撞未启用，控制器本体的进入触发器当时也未启用。场景资产内 `Wake Scene/Control` 的 `Wake` 和 `Woken` 状态均通过 `CallMethodProper` 调用 `BattleScene.StartBattle`。后续入场测试需覆盖这个原生唤醒路径。快照文件 `8d16f6385ba84affa96f4b3434b1ac92.json` 记录五波、门和触发器。运行清单记录隔离存储、隐藏、静音及退出码 0。此探针构建 SHA-256 `BBF2B6501C4C3C890316008B01A621B50A250CFB6C253DCCC8CA2ECA5615966C`，MVID `e6fb11b8-28ed-4529-ac99-a4f16200fae7`。Release 0 警告、0 错误。

```powershell
$sceneArgs = @('./scripts/silksong_assets.py', 'Song_04', '--typetree', '--object-id', '10803', '--object-id', '10554', '--object-id', '10452', '--object-id', '10459', '--object-id', '10492', '--object-id', '10457')
& ./scripts/Invoke-DevTool.ps1 -Tool python -Arguments $sceneArgs | ConvertFrom-Json
& ./scripts/Read-GameIL.ps1 -Type BattleScene -Method OnTriggerEnter2D,LockInBattle,BattleCompleted -Verbose
& ./scripts/Read-GameIL.ps1 -Type 'BattleScene/<DoStartBattle>*','BattleScene/<StartWave>*','BattleScene/<EndBattle>*' -Method MoveNext
```

## 协议 22 · Song_04 五波联机

测试目标为游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`。`Assembly-CSharp.dll` SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。Release 构建 0 警告、0 错误，146 项房间规则通过，其中 21 项覆盖 `Song_04`。以下隔离运行清单均记录 `storageVerified=true`、`windowHiddenAtStartup=true`、`audioMutedAtStartup=true`、`exitCode=0` 和 `exitedUtc`。夹具来自隔离档，脚本复跑使用无敌，只在进攻时用调试指令触发原生针击。

- `28323` 整轮通过。客机 `p22-song04-b/20261130-130107-065-65b22958` 档 2 先步行跨入 `Wake Scene`，在本机连接代数 1、服务端连接代数 2、访问 6 取得 epoch 1、尝试 1。房主 `p22-song04-a/20261130-130037-742-3a15b7cc` 档 1 至第二波才经原生转场加载 `Song_04/bot1`。房主在访问 6 的走廊两扇门保持开启且无阻挡碰撞。跨过原生唤醒盒后两扇门才关闭，双方的剩敌 HP 一致，第一波死敌保持退役。客机断线后房主在 epoch 2 接管。客机以本机连接代数 2、服务端连接代数 3、访问 8 回到 `bot1` 走廊，在房主结算后才步行入场。本档原生完成标记在本机入场时写入。第五波保留一只第四波敌人，击败全部敌人后两端均步行通过右战斗门至 `x > 80`。
- `28324` 验到同场走廊晚入和波次排队。房主 `p22-song04-a/20261130-130406-216-81d4db0a` 先加载，客机 `p22-song04-b/20261130-130436-023-ee33f23a` 先步行进去，双方访问 6。客机发布 `active=2 queued=3`，房主取得 epoch 2。脚本在最后一只敌人的原生失活与排队发布之间多发了一次针击命令并退出。
- `28325` 实机日志确认同场走廊晚入、第二波血量续接和排队时交接。房主 `p22-song04-a/20261130-130728-397-b03673f4` 的服务端日志先收到客机档 2（`p22-song04-b/20261130-130758-215-cdd62c23`）发布的 epoch 1、尝试 1、修订 27，`active=2 queued=3`。房主应用快照后接管，在 epoch 2 发布修订 28，`active=3 queued=0`，HP 槽位为 `0,0,0,0,0,55,35,-1,-1,-1`。双方访问 6。脚本在本机波号更新后过早检查服务端日志并退出，整轮判定失败。已改为等待服务端发布后再断言。

- `28326` 整轮通过。房主 `p22-song04-a/20261130-131125-326-0162f43b` 档 1 与客机 `p22-song04-b/20261130-131154-608-8b16090c` 档 2 在访问 6 实测同场走廊晚入。客机在服务端代数 2、epoch 1、尝试 1 发布修订 24，排队第三波。房主在服务端代数 1、epoch 2 以修订 25 激活第三波。客机以服务端代数 3、访问 8 重连到走廊，房主通关后客机才入场。第五波余敌、晚入后的原生完成标记、双方步行越过右战斗门和退出清单均通过。

`28323` 至 `28326` 的插件 SHA-256 为 `BC168E8592576526736DFD237A35D26A24C50E942C2CCD5F3550772987173C87`，MVID `af1be691-9191-4f24-9424-2662dcf27e75`。较早的 `28322` 使用 SHA-256 `6BCFC245DEA48DBDDD039955751A0DDEE48D8A99F8B45614065D059BBB0F6C95`，MVID `c75aacfc-7911-4aab-930d-eca511b73c36`。该轮由客机先跨区开战，客机死亡后再次跨区把尝试 ID 从 1 推进到 2。房主中的第二波 HP 和客机一致（`17,17,36`）。运行目录分别为 `p22-song04-a/20261130-124123-542-d3f54a57` 和 `p22-song04-b/20261130-124123-544-2deeb7b5`。

`28330` 验过原生读档重试和重连后在活动战继续。客机 `p22-song04-b/20261130-132334-537-f72b92e4` 档 2 在服务端连接代数 2、访问 6 击杀第一波一只敌人，通过原生返回标题和读档，再以连接代数 3、访问 10 入场。房间开启尝试 2、epoch 3，两只第一波敌人各有 55 HP。房主 `p22-song04-a/20261130-132304-719-bcfe83ce` 档 1、访问 6 在第二波入场，随后在 epoch 4 接管。客机以连接代数 4、访问 12 回到走廊，再步行入场续接第三波，前两波死敌未出现。客机原生针击经房主结算，将第三波一只敌人从 55 HP 打到 25 HP。两端原生结算通过。该轮向 `Song_10/left1` 的平地跑步探针停在 `x=99.74`，整轮受出口路线限制。两端均正常退出。插件 SHA-256 `45264A9BD3A2250816723ACB2C8D535069966B9B531FDAE5ECC270066DC9769B`，MVID `8e14853d-c323-4f60-8f27-ecd8311c8f77`。

- `28334` 重现了读档重试和活动战重连。运行目录为房主 `p22-song04-a/20261130-134158-328-9764669f` 与客机 `p22-song04-b/20261130-134228-076-799b510e`。两端结算后走过右战斗门。右侧通道的探针在 `(135.93, 4.57)` 被屋檐阻挡。插件 SHA-256 `47C945F91ED7F9828E6B75485DA31C2D44C2B344A5F9F59A9A2B70FA454FA24B`，MVID `838674e7-3d81-4577-ac2c-5eadbef7747b`。后续探针提前到 `x≈132.5` 起跳，并在 `x≈134` 接原生二段跳。
- `28335` 整轮通过。房主 `p22-song04-a/20261130-135223-440-5973b58d` 档 1 与客机 `p22-song04-b/20261130-135253-338-86e33313` 档 2 使用 `-ReadSaveRetry -ReconnectInBattle -NativeExit`。客机以服务端连接代数 3、访问 10 开启尝试 2、epoch 3，房主以连接代数 1、访问 6 在 epoch 4 接管。客机以连接代数 4、访问 12 实际步行进场并使第三波敌人从 55 HP 降到 25 HP。前两波敌人保持退役。两端原生结算后先步行越过右战斗门，再由移动和跳跃输入触发 `right2`，分别在访问 7 和 13 从 `Song_10/left1` 到达。
- `28336` 整轮通过。房主 `p22-song04-a/20261130-135559-358-55cf98f9` 档 1 在服务端连接代数 1、访问 6 先跨原生唤醒盒，取得 epoch 1、尝试 1。客机 `p22-song04-b/20261130-135629-190-4b320bd9` 档 2 在访问 6 的走廊等到第二波，步行入场后验证本机关门和血量。两端原生完成后均在访问 7 到达 `Song_10/left1`。
- `28337` 整轮通过。房主 `p22-song04-a/20261130-135905-858-a64c85cb` 档 1 和客机 `p22-song04-b/20261130-135935-565-46a9d457` 档 2 在访问 6 先移到唤醒盒外，再连续发出两端步行输入。双方都在第一波就关闭本机战斗门。服务端只建立一次尝试和权威，由房主在连接代数 1、epoch 1 推进。双端完成五波并在访问 7 到达 `Song_10/left1`。

`28335` 至 `28337` 的插件 SHA-256 为 `24AACC094D9A1B1783CF41EA11B2C4CFD6AA4F64F2EE14D259171E0CC6B5784F`，MVID `f825ca8a-1af5-4e50-b9c1-5f51433e5bba`。

- `28346` 投铃专项通过。房主 `p22-song04-a/20261130-142139-246-5906f3fa` 档 1、访问 6 和客机 `p22-song04-b/20261130-142209-158-267f25b7` 档 2、访问 6 在客机权威 epoch 1、尝试 1 进入第三波，快照为 `55,35 HP`。客机离场时，同一原生投铃实例 `-176570` 回到对象池，日志记录 `spawned=False active=False reason=visit`。房主接管，客机以服务端代数 3、访问 8 回到走廊并再次入场。两端完成后在访问 7 和 9 到达 `Song_10/left1`。插件 SHA-256 `662249780C67894FF7725307C41CB55A953EE22D0649578770324948A61DD3F0`，MVID `65d1670d-ee59-45bf-a5dc-daefca1103c2`。日志汇总在 `artifacts/song04-p22-28346.txt`。
- `28348` 和 `28349` 旧消息专项通过。运行目录分别为 `p22-song04-a/20261130-142923-721-8ca487dd`、`p22-song04-b/20261130-142953-331-dd888897` 和 `p22-song04-a/20261130-144651-925-41250fe2`、`p22-song04-b/20261130-144721-042-dae3e966`。两轮均用档 1 和档 2。客机读档后以服务端连接代数 3、访问 10 开启尝试 2、epoch 3。房主在连接代数 1、访问 6 以 epoch 4 接管。客机以代数 4、访问 12 重连入场。服务端拒绝旧 epoch 和旧尝试的 `EncounterHitRequest`、`EncounterPublish`、`EncounterWithdraw` 各一条，共六条。第三波在重投后仍为 `55,35 HP`。客机的原生针击由房主结算，分别使血量降至 `15,35` 和 `25,35`。两轮均验证第四波余敌进入第五波、双端原生结算和在访问 7、13 到达 `Song_10/left1`。插件 SHA-256 `69F8BE32EA26B06A85256E07FCCD3FEE1084D7A1B3FC535317515F60DF660D04`，MVID `308c2d2e-b9f0-487b-b70c-e290b5c6d44b`。日志汇总在 `artifacts/song04-p22-28348.txt` 和 `artifacts/song04-p22-28349.txt`。

### 双端测试耗时

`28349` 复跑 `28348` 的相同夹具和断言。测试脚本只构建一次 Release，两端校验使用同一插件 SHA-256。文件应答在检查一次后每 25 ms 再查，旧脚本每次先等 200 ms。两端仍串行冷启动，逐击读库存和 450 ms 的固定等待仍在。

| 阶段 | `28348` | `28349` |
| --- | ---: | ---: |
| 首端启动到次端启动 | 29.6 s | 29.1 s |
| 首端启动到首次战斗库存 | 60.2 s | 59.8 s |
| 首次到最后一次战斗库存 | 128.5 s | 113.7 s |
| 最后一次战斗库存到双端退出 | 11.4 s | 11.1 s |
| 首端启动到双端退出 | 200.1 s | 184.7 s |

计时来自两端 `run.json` 时间戳和归档战斗库存 JSON 的写入时间。`28349` 两端从启动到菜单就绪分别为 20.0、19.6 秒，含构建和准备的脚本总耗时为 187.0 秒。两轮分别发出 51、46 次针击和 135、149 次库存请求。两轮均为单次样本，游戏推进和重试次数存在波动。PowerShell 7.6.9 和 Windows PowerShell 5.1 均通过 `Test-DevTools.ps1 -WithGameAssets`。

战斗结算在场景资产中配置 `openGatesOnEnd=1` 和 `setPDBoolOnEnd=song_04_battleCompleted`。`endScene`、`activeAfterBattle`、结束事件注册及额外持久标记均为空。原生 `EndBattle` CIL 以这些字段为条件执行后续效果。坐标 `(121.49, 37.57)` 的 `Collectable Item Pickup` 是独立场景根对象，结算控制器没有指向它的配置。此场对照以原生完成标记和开门为结算验收，后续另选有原生奖励的遭遇战验证通用来源发奖。

```powershell
Set-Location E:/projects/SilkConnect
& ./scripts/Build.ps1 -Configuration Release -WithSSMP
dotnet run --project ./tests/RoomRules -c Release
$fixture = for ($side = 1; $side -le 2; $side++) {
    $fixtureProfile = @('final-room-a', 'final-room-b')[$side - 1]
    $run = Get-ChildItem -LiteralPath "artifacts/profiles/$fixtureProfile/runs" -Directory |
        Sort-Object Name | Select-Object -Last 1
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $run.FullName 'run.json') | ConvertFrom-Json
    if (!$manifest.storageVerified) { throw "Unverified fixture storage for $fixtureProfile" }
    Join-Path $manifest.storage "default/user$side.dat"
}
$roomTest = @{
    HostProfile = 'p22-song04-a'; GuestProfile = 'p22-song04-b'
    HostFixture = $fixture[0]; GuestFixture = $fixture[1]
}
& ./scripts/Test-Song04.ps1 @roomTest -Port 28323 -LateSceneLoad
& ./scripts/Test-Song04.ps1 @roomTest -Port 28326 -QueuedHandoff
& ./scripts/Test-Song04.ps1 @roomTest -Port 28335 -ReadSaveRetry -ReconnectInBattle -NativeExit
& ./scripts/Test-Song04.ps1 @roomTest -Port 28336 -HostFirst -NativeExit
& ./scripts/Test-Song04.ps1 @roomTest -Port 28337 -ConcurrentEntry -NativeExit
& ./scripts/Test-Song04.ps1 @roomTest -Port 28346 -ProjectileHandoff -ReconnectInBattle -NativeExit
& ./scripts/Test-Song04.ps1 @roomTest -Port 28349 -ReadSaveRetry -ReconnectInBattle -StaleTraffic -NativeExit
```

## 协议 23 · 通用遭遇战

`Song_04` 与 `Chapel_Wanderer` 使用同一个 `BattleEncounter`。场景访问由房间通告提供，控制器 ID 独立路由入场、权威、波次、死亡槽和尝试。血量快照采用有界变长槽位，最大 64。Release 构建 0 警告、0 错误，房间规则共 157 项通过。新增 11 项覆盖同场模拟控制器的不同首入者、独立尝试与命中序号，以及 1、3、64 槽位和错误长度、超量、超血量拒绝。

2026-11-30 双端运行使用 Steam build `22479045`、游戏 `1.0.30000`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。两轮使用同一插件，SHA-256 `8734E232EE2933AF13239B9127865ACCAA92AF564F905BB0297AA46B57DE0CEB`，MVID `f3bf2aa7-a948-4375-aa80-7f08a3c780dd`。每轮的两份 `run.json` 均确认 `storageVerified`、`windowHiddenAtStartup`、`audioMutedAtStartup` 为真，`exitCode=0`，并记录 `exitedUtc`。BepInEx 和 SSMP 仍记录隔离启动的 Unity 日志转接及缺少 Steam DLL 提示。局域房间连接、交互和进度按下列断言验收。

| 端口 | 双端运行目录（`artifacts/profiles` 下） | 档位与房间访问 |
|---|---|---|
| `28353` `Song_04` | `p22-song04-a/runs/20261130-152614-027-eac0f5fe`、`p22-song04-b/runs/20261130-152642-471-7ac55cc0` | 房主档 1、代数 1、访问 6。客机档 2 以代数 2、访问 6 开启尝试 1，读档后以代数 3、访问 10 开启尝试 2、epoch 3。房主接管 epoch 4，客机以代数 4、访问 12 重连。 |
| `28354` `Chapel_Wanderer` | `p22-mother-a/runs/20261130-153457-385-c57951f6`、`p22-mother-b/runs/20261130-153526-278-47ca564d` | 房主档 1、代数 1，客机档 2、代数 2。两端访问均为 6。客机玩家 1 首先走入触发盒，取得 epoch 1、尝试 1 的权威。 |

- `28353` 从 `Song_04/bot1` 实际步行入场，验证读档新尝试、第二波迟入的血量与退役、第三波交接和现场重连、六条旧消息拒绝以及重连客机的针击结算。第四波带着 `45 HP` 余敌进入第五波，最后 10 槽归零。两端在各自原生结算后步行越过战斗门，再从 `Song_04/right2` 到 `Song_10/left1`，实际访问为 7 和 13。汇总 `artifacts/song04-p23-28353.txt`。
- `28354` 从 `Chapel_Wanderer/left1` 进入。两端用原生移动走到东侧落脚点再往西入场。客机在控制器自身的碰撞盒触发第一波。客机进入第二波后，房主仍能走过东门到 `x≈46`，本机控制器仍未开战。房主继续走进触发盒后才关门，接上第二波两敌，`Pilgrim 02` 保持 `17 HP`，首波三敌均死亡且未激活。第四波结算以原生 `completed` 和东门阻挡碰撞解除验收，两端从 `x≈46` 步行越过 `x=55`。此路线验到场内东门。汇总 `artifacts/wanderer-p23-28354.txt`。
- 针击探针在游戏内检查原生可攻击状态，逐次调用原生针击。批量清怪在测试中仍用定位辅助，入场和离场用原生移动输入。与同夹具、同断言的 `28349` 相比，`28353` 的外部针击请求从 46 降到 13，库存请求从 149 降到 102。单次总耗时 `187.0 s → 186.8 s`，两端冷启动仍串行。早期 `28350` 遇到攻击冷却，`28351` 遇到磁盘写满，`28352` 的固定攻击位置没能结束第五波。测试驱动补了原生冷却检测和漏击后的换位，启动脚本也取消了复制失败的重复等待。

沿用上一节的 `$roomTest` 和夹具后复跑。

```powershell
& ./scripts/Test-Song04.ps1 @roomTest -Port 28353 -ReadSaveRetry -ReconnectInBattle -StaleTraffic -NativeExit
$wanderer = $roomTest.Clone()
$wanderer.HostProfile = 'p22-mother-a'
$wanderer.GuestProfile = 'p22-mother-b'
& ./scripts/Test-WandererEncounter.ps1 @wanderer -Port 28354
```


## 协议 24 · 常驻双端回归

2026-11-30 使用 Steam build `22479045`、游戏 `1.0.30000`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`。游戏程序集 SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`。Release 构建无警告和错误，157 项房间规则通过。

- `28355` 教堂及 `28356` 五波为分开启动的协议 24 回归。构建 SHA-256 `73A1E5465855FA6BE78BD1F35A032C6B7F6C2F16A42AB4FC0F718B81731FC857`，MVID `2f35909a-dba7-4cd9-8616-2c5d0e82bd2b`。四份清单确认隔离存储、隐藏、静音、`exitCode=0` 和 `exitedUtc`。教堂双端档 1／2 在访问 6，客机连接代数 2 首入。五波原生出口两端访问 7／13。用例摘要为 `artifacts/wanderer-p24-28355.txt` 和 `artifacts/song04-p24-28356.txt`。
- `28357–28360` 复用房主档 1 的 PID `23604` 和客机档 2 的 PID `26628`，清单分别在 `artifacts/profiles/p22-song04-a/runs/20261130-161502-339-1767dd83/run.json` 与 `artifacts/profiles/p22-song04-b/runs/20261130-161502-474-05a61c46/run.json`。构建 SHA-256 `36277D67217B27A5888CD07C8A0B942F01D31784501F14FE1E0A6904917578E1`，MVID `c4c49a83-98bd-4630-a62f-b9607f06cd8d`。两份清单均确认隔离存储、隐藏和静音。
- `28357` 教堂四波与 `28358` 五波共 `262.9 s`，其中构建、并行启动和验证 `25.5 s`。早先两项分开运行共 `310.5 s`。教堂客机在代数 2、访问 6 先步行入场，两端验证第二波迟入、HP 和原生右门。五波客机读档后在代数 5、访问 14 获得尝试 2、epoch 3。房主在 epoch 4 接管，客机代数 6、访问 16 重连。六条旧消息拒绝，两档均用原生输入到 `Song_10/left1`，访问 11／17。证据在 `artifacts/room-suites/20261130-161457-238-4ab9b0b8/suite.json`。
- `28359` 和 `28360` 都在原进程中通过跳蚤用例。房主在 `Bone_06` 触发原生救援 FSM，客机在 `Tut_02` 保存接收回执。客机退标题再原生读档，计数仍只增加一次。第二轮常驻校验 `0.2 s`，全轮 `50.3 s`。证据在 `artifacts/room-suites/20261130-162009-380-76fcaa8f/suite.json` 和 `artifacts/room-suites/20261130-162355-234-e91927cc/suite.json`。

- `28365/28366/28365` 在相同 PID 上依次通过教堂四波、Song_04 五波和跳蚤救援，`336.0 s`，其中复用校验 `0.2 s`。教堂客机代数 28、访问 71，取得 epoch 25、尝试 6。五波客机读档后以代数 31、访问 79 开启尝试 8、epoch 29，房主档 1 在访问 51 接管 epoch 30，客机以代数 32、访问 81 重连。六条旧消息均拒绝，当前血量与波次保持一致，客机原生针击造成伤害。两端到达 `Song_10/left1` 的访问为 52／82。证据在 `artifacts/room-suites/20261130-164711-209-1be64491/suite.json`。完整报告先写入磁盘，同轮终端摘要因 PowerShell 变量名冲突报错。修正后 `28367` 在相同两端通过且一行 JSON 正常输出，证据在 `artifacts/room-suites/20261130-165338-697-d9e35df6/suite.json`。两端随后均正常退出，清单载有 `exitCode=0` 和 `exitedUtc`。
- 冷启动命令 `Test-RoomSuite.ps1 -Case Flea,Flea -Port 28368` 在新的 PID `16516/21156` 上重复开房两次，均通过，输出一行 JSON 并自动退出。总耗时 `107.4 s`，构建、启动及校验 `23.4 s`。两份清单隔离存储、隐藏、静音均为真，均记录 `exitCode=0` 和 `exitedUtc`。证据在 `artifacts/room-suites/20261130-165606-174-bf7a775d/suite.json`。

```powershell
& E:/projects/SilkConnect/scripts/Test-RoomSuite.ps1 -KeepRunning
& E:/projects/SilkConnect/scripts/Test-RoomSuite.ps1 -ReuseClients -Case Flea -Port 28359
```

`Library_02` 的单端隔离样本从原生 `left1` 进入，确认同场存在入门战与侍僧战两个控制器。入门战有五波，侍僧战有六波。样本当时只激活入门战分支，未走入战斗区。证据为 `artifacts/profiles/p22-song04-route/runs/20261130-154919-838-c104a045/ec5e16d8fe0341b2998bf9696829a4b6.json`。同场双路由、侍僧战奖励和两端出口仍待验收。

## 协议 26 · 完整道具与碎片共享抽查

2026-11-30 基于 Steam build `22479045`、游戏 `1.0.30000`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`（`Assembly-CSharp.dll` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）。Release 构建零警告零错误，插件 SHA-256 `E32D9E57D45854912A3D40BC019F2988C142B8D887881DFA1780F1EEB7627350`，测试探针 SHA-256 `85FA5C0155C8AB4EC6F05587DFB47B36FF14C31D2F7D47944CA7C59A5DD90D72`。`RoomRules` 全部 227 项检查通过（含完整目录计数、唯一性、排除念珠/甲壳碎片兑换品与牢狱钥匙、20 面具 / 18 线轴全量合成推演、工具袋/制作匣 4 级上限及旧档不完整并集拦截）。PowerShell 7 与 Windows PowerShell 5.1 均通过 `Test-DevTools.ps1 -WithGameAssets` 与 44 个脚本语法校验。

- **扩展范围（全部追加式 ID `260..374`，协议升至 `26`）**：
  - 简易钥匙 4/4（补 `Dust_06` `CollectedDustCageKey` 与 2 处商店，覆盖第三幕 Grindle 回退商店）。
  - 制造金属 8/8（6 处世界拾取 + 2 处商店）。
  - 苍白油 3/3（补 `Aqueduct_05_festival` 庆典皮纳塔 3 路径变体）。
  - 忆境纪念盒 20/20（补 `Bone_18` 双变体、`Bone_10` `Rock Rollers`/第三幕回退与 2 处商店）。
  - 唯一钥匙：补 `ArchitectKey` 与双向统一地面/商店的 `WardKey`（`Song_Enclave` `collectedWardKey` + `MerchantEnclaveWardKey`）。
  - 工具袋升级 4/4 与制作匣升级 4/4（2+3 商店、`Journal` / `Crow Feathers` 任务、`Bone_12` 飞针挑战）。
  - 面具碎片 20/20（补 2 商店 + 4 任务）与线轴碎片 18/18（补 3 商店 + `Coral_Judge_Arena` 商队首领 NPC + `Ward_09` 拯救谢尔玛任务，与 `PlayerDataFixer.FixSilkSpools` 逐项一致）。
  - 55 个永久红/蓝/黄工具（含 `Dazzle Bind Upgraded` / `Mosscreep Tool 2` / `Curve Claws Upgraded` 升级替换保护，保留本机纹章/配装/弹药，排除 `Extractor`/`Silk Snare` 与三选一 `WebShot`）。
  - 统一去重挂钩：`ShopItem.SetPurchased` + `ShopItem.IsPurchased`（免重复扣费与 Craftmetal、支持打开确认窗口时延迟结算）、`QuestBoardInteractable` 发奖回调、`GetQuestReward`/`V2`、`SavedItemGet`（`Bone_12`）、`CreateObject`（`Coral_Judge_Arena` 与 `Ward_09` 的 `Silk Spool UI`）。
- **双端实机每类 2+ 来源抽查（`ItemFragment`，`Test-ItemFragmentSpotCheck.ps1`）**：
  - 独立运行证据：`artifacts/room-suites/20261130-222032-007-53ad1eec/suite.json`（端口 `61348`，用例 `43.0 s`，总耗时 `68.0 s`）。房主与客机 `run.json` 均确认 `storageVerified=True`、`windowHiddenAtStartup=True`、`audioMutedAtStartup=True`、`exitCode=0`。
  - 一次同步 9 大类共 23 项来源（简易钥匙 2、制造金属 2、苍白油 2、忆境纪念盒 2、唯一钥匙 2、工具袋 2、制作匣 2、面具碎片 4 触发 `+1` 最大血量、线轴碎片 2 触发 `+1` 灵丝上限、红/蓝/升级工具 3），客机原生弹窗全部显示中文本地化与原生图标（如 `工具袋已扩容` / `Inv_tool_pouch_upgrade`、`制作匣` / `icon_tool_kit_upgrade`、`蜇刺碎片` / `T_sting_shard`、`黑色爪镜` / `T_dazzle_bind_dark`），未解锁被替换的旧版 `Dazzle Bind`，保留客机纹章、槽位与磨针等级，且保留客机本地 `Ant Trapper` / `Journal` / `Crow Feathers` 任务与 `MetCaravanTroupeLeaderJudge` 状态同时写入 `SilkConnect` 去重回执。客机退标题原生读档并重连后 23 项计数与标记完全一致、零重复发放。
- **Protocol 26 全量 5 用例实机回归**：
  - `artifacts/room-suites/20261130-222320-145-030e6b2f/suite.json` 中 `Room`（`12.1 s`）、`Flea`（`27.8 s`）、`Song04`（`116.5 s`）、`ItemFragment`（`50.2 s`）一次通过；同轮 `Wanderer` 二波单次斩击遇 `Pilgrim 02` 滞空跳攻挥空，于同构建复跑 `artifacts/room-suites/20261130-223005-340-91d6a94d/suite.json` 通过（`59.7 s`）。全部 6 份 `run.json` 均为 `exitCode=0`，残留进程为 `0`。

```powershell
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 build
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 suite -Case @('Room','Flea','Wanderer','Song04','ItemFragment') -Port 0
```

## 协议 27 · 队友状态 HUD、伤害占比榜、地图标记与 `/tp`

2026-11-30 基于 Steam build `22479045`、游戏 `1.0.30000`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`、SSMP `v0.3.1`（`Assembly-CSharp.dll` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）。Release `-WithSSMP` 构建零警告零错误，插件 SHA-256 `FC6CDCA2DBC3EDCEFA75B2E893A184706C7BA2E81294543E55A3E17E533BEE22`，测试探针 SHA-256 `DDED1D1AAB8DAE12BC2F61D37B9D7DD1BB2DC0D99682DE5B206E0968B712F4CA`。`RoomRules` 全部 243 项检查通过（含新增 16 项 `TeleportAndEncounterRanking`：`/tp` 引号/前缀/歧义解析、高额 `int` 伤害、多波遭遇战交接保留与重试清零）。PowerShell 7 与 Windows PowerShell 5.1 均通过 `Test-DevTools.ps1 -WithGameAssets` 与 45 个脚本语法校验。

- **来源与许可声明**：`src/SilkConnect/Room/NativeMaskGraphic.cs`、`src/SilkConnect/Room/RoomHud.cs`、`src/SilkConnect/Room/TeammateMapService.cs` 与 `src/SilkConnect/Room/TeammateTeleport.cs` 改编自 `E:/projects/hollowConnect` `v0.3.3`（提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，许可 `GPL-3.0-only`），各文件头均保留来源与版权声明。
- **双端综合实机用例 `UiAndTp`（`Test-CoopUiAndTp.ps1`）**：
  - 证据：`artifacts/room-suites/20261130-231209-060-a3f4249d/suite.json`（端口 `57213`，用例 `27.9 s`，总耗时 `54.6 s`，双端 `run.json` 均确认 `storageVerified=True`、`windowHiddenAtStartup=True`、`audioMutedAtStartup=True`、`exitCode=0`，残留进程为 `0`）。
  - 验收覆盖：
    1. `TeammateStatus` 与 `BossDamageRanking` 默认关闭。
    2. `/schud on` 聊天命令实时开启队友状态 HUD，右上角显示自己一行青蓝色高亮标记、队友行、经服务端回声测得的实时 RTT（`18–31 ms`）、5 颗《丝之歌》原生面具图标（`usingNativeMasks=True`）及原生 `NotoSerifCJK` 字体；暂停与打开聊天时自动隐藏并恢复。截图证据：`artifacts/profiles/p22-song04-a/runs/20261130-231212-912-ac93ea49/ui-and-tp-57213-ab854a61/001-hud-teammate-status.png`。
    3. 队友地图标记：调用原生 `GameMap.GetMapPosition` 在房主与客机端投影有效坐标（`(-13.25, -13.43)`），打开地图后激活 1 个着色队友图标，关闭地图后立即清零，且不改写地图探索状态。
    4. `/tp` 聊天命令：校验空参数用法提示与未知目标错误提示；跨场景唯一前缀 `/tp SilkH` 从 `Tut_01` 原生转场至 `Tut_02` 并精准落位房主身旁（误差 `0`，且 `respawnScene` 不变）；房主原生左移后同场景带引号 `/tp "SilkHost"` 直接瞬移对齐（误差 `0`）。
    5. 客机离房后房主 HUD 显示 `Disconnected` 离线淡出状态且清除 RTT，重连后自动恢复在线与 RTT。
    6. 伤害占比榜：房主启用后双端进入 `Tut_03` Mossbone Mother 原生遭遇战，双人分别原生攻击命中后双方同步渲染 2 行 `伤害占比` 榜单（`Mossbone Mother · 累计`、`SilkHost · 你 50.0%`、`SilkGuest 50.0%`、无原始数值）；按 `F1` 仅隐藏本机榜单而不影响客机，再按 `F1` 恢复。截图证据：`artifacts/profiles/p22-song04-a/runs/20261130-231212-912-ac93ea49/ui-and-tp-57213-ab854a61/002-hud-damage-ranking.png`。
- **协议 27 回归串跑（`Room`、`Flea`、`ItemFragment`）**：
  - 证据：`artifacts/room-suites/20261130-225404-881-2311c23c/suite.json`（总耗时 `122.4 s`）：`Room`（`14.3 s`）、`Flea`（`29.0 s`）、`ItemFragment`（`47.9 s`）全部一次通过，双端正常退出，残留进程为 `0`。

```powershell
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 build
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 suite -Case @('UiAndTp','Room','Flea','ItemFragment') -Port 0
```

2026-12-01 checkpoint continuation: protocol 34 p35 Cog phase-two handoff, native terminal/late-entry continuation and both floor exits passed on the recorded build. Protocol 35 BattleScene reliable native checkpoint baselines are under development, not yet runtime accepted. Library dual-controller native gameplay and broader Boss/projectile coverage remain open; see [implementation evidence](COMBAT-IMPLEMENTATION-20261201.md) and [coverage data](combat-runtime-coverage.json). Modules 1–3 remain in progress; no full regression was run.


### 2026-12-01 协议 39：Library 两个控制器的定向玩法证据

Library_02 普通控制器 3 和 Acolyte 控制器 4 已分别用常驻双端经本机原生西侧入场触发，完成波次、终局与双方战斗门通行；另一控制器保持独立。两个测试均在出口预算错误后用同一构建补走到 x>=99，原失败保留。包含原生针击和原生环境击杀，不能称为全程仅针击。该测试使用门外竞技场 fixture，未验收从 left2 的完整探索路线。插件 5F32966D…B09E9F4 / harness DF083798…991AA5；完整哈希、run/case 路径、初始化修复与耗时见 [实施记录](COMBAT-IMPLEMENTATION-20261201.md#protocol-39-library-controllers-and-native-initialization-2026-12-01-evening)。后续路径缓存、脱离父级子对象和 Shrine 更改不包含在该构建证据内，三模块仍未总验收。


### 2026-12-01 用户锁定的模块 1 阶段边界

按用户最新指令，模块 1 收束为普通怪、Song04（含投射物交接）、Library 双控制器、Cog 500、Shrine 501 的核心模式覆盖；其余 17 个纯 FSM Boss 不作为本轮阻塞。交接保留 Boss 本体与核心控制 FSM，非核心瞬时攻击盒/特效允许停用或重置，不再逐对象增加 IL/OnAwake/AddComponent 特判。刚增加的 DamageHero.OnAwake 反射恢复已经撤掉；缺失的瞬时碰撞刚体在交接时停用，不创建组件。本次 Release 构建零警告零错误。

已有运行证据仍按各自构建归档。Shrine 已验证原生入场和远端针击 360→347；20:29 构建因瞬时 DashSlash Hit 刚体缺失阻塞交接，20:43 构建因控制器混入钟台/长椅奖励子树导致检查点超限，均未验收完整终局。新改动将本机钟台/长椅/奖励子树排除于战斗检查点；其核心交接尚无新构建实机通过证据，不标作全游戏或全部分支支持。按用户指令立即推进模块 2 与 3，最后再统一安排完整回归。


### 2026-12-01 模块 2 命中许可验收

协议 42 将原生接受命中后的 Silk/Nail/Reaper 许可绑定实际攻击者 connection、visit、entity/lifecycle、epoch/attempt 和 attack sequence。原始 HitInstance 与 attackCount 在攻击者本机一次性消费；未完成或异常的原生命中不授予许可，扣血为零也由原生接受路径决定。未删除阶段无敌或方向格挡；rapid 工具窗口仍按攻击者隔离。

Release 构建零警告零错误。1.0.30000 / Steam 22479045；插件 3E8DE34A47476181AB04CB9337FAD70924D700F3A0D3568C33722D63A3AAA46B，harness AD1F799A83C014345CDFB217134AA45BD4EDAD588698CE87836E9CABFF8CF7BD。host run 20261201-210517-943-3e3fc40a / hit-silk-28396-ee1fc75b，guest 20261201-210539-608-4fdc63ed / hit-silk-28396-f6b16d56：双方真实原生针击、共享 HP 和攻击者独占回丝通过；七场景覆盖 Full、FirstHit 首击/非首击、None、禁丝、重复/延迟请求、重复许可和零整数扣血回丝。WorldCombat 规则组 32 项通过，覆盖许可去重、乱序、旧连接/生命期/权威/重试清理。

后续 Hunter_v2 在 28403 已通过双方实际针击的丝与 meter 独占结算；44B 的 28416 又通过修正夹具后的双方针击及七场景模式矩阵，完整身份和失败探针原因见实施记录末尾。28397/28398 第一刀未接受的证据保留，不把探针启动当作命中。Reaper/Warrior 特殊资源和真实 rapid 工具连击尚无本轮成对实机结论；不扩剩余纯 FSM Boss。

## 协议 44 · 本轮三模块阶段收口

当前实现、完整构建哈希、HC 文件级来源与失败材料见 [实施记录](COMBAT-IMPLEMENTATION-20261201.md#协议-44模块-23-与快照性能收口)。游戏保持 1.0.30000 / Steam 22479045 / Unity 6000.0.50f1。两个构建的结果严格分开：44A 为 22:01/22:02 run，44B 为 22:21/22:22 run，均为隐藏静音隔离双端。

| 模块 | 已实现 | 本轮定向实证 | 留待后续的边界 |
| --- | --- | --- | --- |
| 1 敌人/Boss/遭遇 | 通用活体与控制器路由、阶段/轮次、门同意/终局续接、核心检查点交接；瞬时子体允许停用 | 44A Song04 含 Throwing Bell 交接/原生终局/双方出口；Cog 第二阶段 3 核心 actor 交接；44B Library 控制器 3 全流程/独立路由/双方门出口 | Library 控制器 4 完整证据来自协议 39；Cog 完整终局来自 p35；Shrine 新核心交接/终局尚无新通过。其余 17 个纯 FSM Boss 按用户决定不扩展 |
| 2 命中与回丝 | 实际攻击者一次性原生许可，Full/FirstHit/None、禁丝、原始 attackCount/装备/容量、零整数扣血资格、rapid 按攻击者隔离 | 44B 28416 双方 Hunter_v2 原生针击，丝与 meter 各自独占；七场景含重复/延迟请求与许可重播通过；WorldCombat 32 规则通过 | Reaper/Warrior 特殊资源、真实 rapid 工具、同 Boss 近同时/阶段格挡等完整玩法矩阵未验 |
| 3 HC 平滑与性能 | 玩家有限预测，非玩家逐帧插值；逐实体调度；连续动画/粒子；低频检查点，服务端透传压缩字节，表现先脏检查 | 44A 普通怪/玩家 90ms 延迟、交接/迟入、Glob 峰值 6 颗并发；Song/Cog 片段与 44B Library 多实体 trace 证实包间移动/时钟连续；高频姿态 NativeBytes=0 | 仍有捕获尖峰及 Cog 交接 Tick 880ms；超过 6 弹、公网弱网、全工具/纹章视觉未验。长于 10s 的完整过程不能由单条 trace 宣称覆盖 |

44A host/guest：`20261201-220142-518-f1244123` / `20261201-220205-335-3ac9c1b7`；44B：`20261201-222157-060-f7b57ce7` / `20261201-222219-574-701d4da9`，根为 `artifacts/profiles/p36-library-{a,b}/runs/`。案例：`motion-28405`、`motion-28406`、`song04-28407`、`native-cog-28408`、`hit-silk-28416`、`library-28410`，完整后缀/身份在实施记录和机器覆盖清单中。

最小验证顺序为 Release build → 插件启动/身份核对 → 对应玩法。相关规则分组 153 项通过（含 CombatCoverage 65）；覆盖检查的 57 非专用控制器计数与全部 wire ID 唯一性已分开，包含两项专用 Boss。PowerShell 语法和 Test-DevTools -WithGameAssets 通过。没有运行无关地图、任务、道具的完整回归。旧探针失败原样保留：水面收输入与 fixture 自动回丝已用现场诊断分离；修改目标位置/关闭自动回丝后，伤害和资源断言保持原样通过。日志中的 SSMP 断线异常/原生货币回收异常及性能峰值仍列为限制，不将成功用例等同于零异常或公网无卡顿。
