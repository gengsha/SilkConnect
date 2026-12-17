# SilkConnect 0.1.3 联机缺陷、专项恢复校验与分阶段整改任务书

- **文档日期**：2026-12-09
- **代码基线**：`E:/projects/SilkConnect` 分支 `codex/coop-performance`，基线提交 `a1b9d55`（0.1.3）+ 当前工作区已完成并复测的 P0/P1/P2 性能修复（13 个文件未提交）
- **当前验证构建**：
  - `SilkConnect.dll` SHA-256：`EB9D0012E28FF3197812B41CE5495BE3405F56C1D684636936C779B5B8F51A5E`
  - `SilkConnect.TestHarness.dll` SHA-256：`DC1F326E1111D921D8AB7516D9F1373CD7A242554C44440D2C6819B2B10959BA`
- **目标游戏版本**：Hollow Knight: Silksong `1.0.30000` / Steam Build `22479045` / Unity `6000.0.50f1-uum-100966-branch1`
- **用途**：汇总已完成基线、专项恢复校验缺口、残余风险，以及 **阶段 1 / 阶段 2 / 阶段 3** 的可分派任务清单。每项任务均按有界实现契约编写（目标行为、根因路径、允许范围、验证方式、通过标准），可直接拆单分派给开发者或子代理并行推进。

---

## 一、已完成基线（阶段 0 实机剖面 + P0 / P1 / P2 性能修复）

> 本节仅作为后续任务的基线参考，以下条目已在当前工作区完成实现并通过 `RoomRules`（含 `WITH_SSMP`，1356/1356）与 S1/S2/S3 双端实机复测，**无需重复开发**。

| 已完成项 | 核心改动 | 实机复测收益（阶段 0 → 修复后） |
| --- | --- | --- |
| **P0（含原阶段 1 切片 D）** | `WorldCombat.IsOwnedByBoundActor` 排除 `BattleEncounter`/`BattleWave` 敌人子节点；重写 `BossStageSync.ResolveTarget` 为单次 `GetRootGameObjects` 的 $O(N)$ 零分配寻路；`CombatSceneObjects.Roots()` 缓存加载场景列表并复用扫描缓冲 | S1 Guest `WorldAux` 触发 `96 次 (1579.9ms) → 0 次`；Guest `p99` `122.8ms → 24.2ms`；`>80ms` 帧数 `14 → 0`；托管堆增量 `+787.7 MiB → +55.0 MiB`（-93%） |
| **P1** | 收紧 `WorldCombat.Actor.BossActor` 与 `ObserveAudio` 至 `BossOutcomeSync.IsBossScene`；普通怪 `CaptureNative` 周期 `1.5s → 3.5s`、连战 `0.75s → 1.5s`；停止稳态转发 `EncounterCheckpoint` 与重复 `WorldCheckpoint`；`RoomReceivePolicy` 将 `WorldVisual` 与携带表现的 `EncounterPose` 放入独立 `StateKey` 合并通道（5s 生存期） | S2 Host `WorldCheckpoint` `511.5 KB → 136.0 KB`（-73%）；S1 Host `EncounterCheckpoint` `148.4 KB → 40.0 KB`（-73%）；S1/S2 队列最长等待分别下降 96% / 99% |
| **P2** | `ReplicaPresentation.Apply` 材质/精灵 key 命中短路；`VisualAssetIdentity` 改为按资源名先索引；`NativeChildOwnership.Register` 与 `BindScannedHealth` 共享 `TransformPath.ReadSnapshot()` 且每帧限额 4 个 + 时间预算；客户端启动预热 45 个常见敌人组件（111 处 Harmony 补丁，启动耗时 163ms） | S2 Guest `ReplicaPresentation.Apply` max `69.0ms → 3.7ms`（-95%）、`BindScannedHealth` max `41.7ms → 6.0ms`（-86%）、max 帧 `123.3ms → 27.4ms`；S3 Guest max 帧 `65.4ms → 29.3ms`；三场景 Host `InstallNativePatch` 全部 `55–98 次 → 0 次` |

---

## 二、任务分派总表（快速派单视图）

| 任务 ID | 所属模块 | 优先级 | 前置依赖 | 需产品/房主拍板？ | 建议分派方式 |
| --- | --- | :---: | --- | :---: | --- |
| **R1** | 专项恢复校验补验（`Test-WorldRecovery.ps1`） | 高 | 无 | 否 | 独立校验单 |
| **R2** | 启动预热补 2 行（消 S1 唯一 1 帧 45.7ms 冷 JIT） | 中 | 无 | 否 | 小型收尾单 |
| **1A** | 阶段 1 · 灰沼翼主三连修 + 通用震屏/循环音止漏 | **高（P0 玩法）** | 无 | 否 | 独立功能单（可与 1B/1C 并行） |
| **1B** | 阶段 1 · 第四圣咏团头身分离与战后软锁 + 多部位 Boss 普查 | **高（P0 玩法）** | 无 | 否 | 独立功能单（可与 1A/1C/1D 并行） |
| **1C** | 阶段 1 · 缓降斗篷尖刺受击 + 掉落桥接 + 任务/斗篷共享 | **高（P0 玩法）** | 已完成实现，待本轮专用实机验收 | **否** | 独立功能单 |
| **1D** | 阶段 1 · 钟道兽钻出预警雾/震地缺失、客机击杀尸体特效缺失、白球抢跑 + 测试夹具穿地与全屏模糊补证 | **高（P0 表现/过场）** | 无 | 否 | 独立功能单（可与 1A/1B/1C 并行） |
| **2A** | 阶段 2 · `ReplicaPresentation` 去 JSON 二进制化 + 全局字节令牌桶 | 低（按需） | 阶段 1 完成后复测决定 | 否 | 中期架构单 |
| **2B** | 阶段 2 · 高频弹幕副本池化、禁短命 Checkpoint 与连战扫描清理 | 中（按需） | 建议在 1A/1C 后推进 | 否 | 中期性能单 |
| **3A** | 阶段 3 · 实测 5 大场景 + 恢复 3 变体全链路双端验收 | 高 | R1/R2 + 1A/1B/1C/1D 完成 | 否 | 阶段收口验收单 |
| **3B** | 阶段 3 · 全仓规则套件、综合测试与长时切换稳定性回归 | 中 | 3A 通过 | 否 | 发布前回归单 |

---

## 三、专项恢复校验与残余风险（收尾任务 R1–R2）

### 任务 R1：补齐 `WorldCheckpoint` 恢复校验未测项并定位 `/tp` 倒地拒绝超时

- **背景与现状**：
  - 针对本次 P1 改动（`WorldCombatServer.cs` 仅转发 `scope 0` 首包 `WorldCheckpoint`，稳态仅服务端留存并在 `SendWorldBaseline` 交接下发），已执行一轮 `scripts/Test-WorldRecovery.ps1 -HostProfile phase0-a -GuestProfile phase0-b`（证据 `artifacts/profiles/phase0-a/runs/20261209-012128-547-e99ac81c/world-recovery-50948-782b913b/world-recovery.json`）。
  - **已通过项**：
    1. `late join retains damaged HP and terminal entity`（`hp=25`、`nativeCheckpoint=28`、`dead.life=Dead`）；
    2. `scene departure promotes replica with cached checkpoint`（权威离场交接：`epoch=4`、`authority=true`、`ready=true`、`frozen=false`、`nativeRestored=true`、`restoreError=""`）。
  - **未验证/阻断项（当前残余风险）**：
    1. 脚本在后半段无关的救援/传送断言 `Timed out: teleport rejects downed target` 处提前终止（且 `phase0-b` 在退出指令后未及时关闭进程，需强杀），导致脚本末尾的 **异常强杀进程交接（`ungraceful disconnect promotes host on surviving server`）** 未执行到；
    2. 同脚本的 **`-MissingCheckpoint`** 与 **`-ReadyTimeout`** 两个故障注入变体本次尚未运行；
    3. 需确认 `Timed out: teleport rejects downed target` 是纯测试脚本时序/配置问题，还是 `/tp` 对倒地目标的状态检查存在回归。
- **允许改动范围**：
  - 优先只读定位 `scripts/Test-WorldRecovery.ps1`、`src/SilkConnect/Room/TeammateTeleportRuntime.cs`、`src/SilkConnect/Rescue/`；若确认是产品缺陷再给出最小修复；不要顺带重构 `WorldCombatServer` 的已验证逻辑。
- **验证命令**：
  1. `pwsh -NoProfile -File scripts/Test-WorldRecovery.ps1 -HostProfile phase0-a -GuestProfile phase0-b`
  2. `pwsh -NoProfile -File scripts/Test-WorldRecovery.ps1 -HostProfile phase0-a -GuestProfile phase0-b -MissingCheckpoint`
  3. `pwsh -NoProfile -File scripts/Test-WorldRecovery.ps1 -HostProfile phase0-a -GuestProfile phase0-b -ReadyTimeout`
- **可观测通过标准**：
  - 三个变体均以退出码 `0` 结束，且 `world-recovery.json` 中 `"status": "passed"`；
  - 明确覆盖：`late join`、`scene departure`、`ungraceful disconnect`、`MissingCheckpoint` 门控与 `ReadyTimeout` 轮转，且无残留客户端进程。

### 任务 R2：消除 S1 Guest 仅剩 1 帧 45.7ms 冷 JIT 尖峰（`SyncStartupWarmup`）

- **背景与残余风险**：
  - P0+P1+P2 修复后，S1 Guest 的 `p99` 已从 `122.77ms` 降至 `24.18ms`，但仍残余唯一 1 帧 `>60ms`（第 1722 帧 `68.8ms`），事件追踪定位其中 `45.702ms` 来自全进程首次调用 `ReplicaPresentation.Build`（紧接着第 1723 帧第二次调用同类敌人即降至 `1.01ms`）。
  - 根因：`src/SilkConnect/Combat/SyncStartupWarmup.cs:33-36` 启动时仅调用了 `presentation.ApplyCompactAnimation(...)`，未触发 `ReplicaPresentation.Build()` / `Capture()` / `Decode()` / `Apply()` 及 `NativeChildOwnership` / `TransformPath.ReadSnapshot()` 的首次 Mono JIT 与静态构造。
- **目标行为**：
  - 在客户端启动预热阶段对临时不可见 `target` 完整执行一次 `Capture(force: true)` 与 `Apply(captured, snapshot: true)`，把该一次性冷 JIT 开销移至标题画面之前。
- **允许改动范围**：
  - 仅 [SyncStartupWarmup.cs](../src/SilkConnect/Combat/SyncStartupWarmup.cs)（在 `Run` 的 `try` 块中追加约 2–4 行，不借用任何真实场景对象或存档）。
- **验证命令与通过标准**：
  - Release 构建 0 警告 0 错误；
  - 复跑 S1（`Greymoor_04`）：Guest 日志中 `[room] sync startup warmup ready` 无报错，S1 Guest `ReplicaPresentation.Build` max 从 `45.7ms` 降至 `< 8ms`，Guest `>60ms` 帧数归 `0`。

---

## 四、阶段 1：实测 100% 实锤玩法缺陷修复（核心功能切片）

> 说明：原规划中的 **切片 D（`BossStageSync` 漏排除 `BattleEncounter` 敌人子节点）** 已在本次 P0 中完成并经 S1 实测验证归零；阶段 1 剩余 **1A / 1B / 1C / 1D** 四个互相独立的玩法与表现切片，可分派并行开发。

### 任务 1A：灰沼翼主（Moorwing / `Vampire Gnat`）三连修 + 通用震屏/循环音止漏

- **问题现象（实测反馈）**：
  1. 后进玩家画面持续不停晃动（至脱战/结束都不停）；
  2. Boss 扔出的飞刀（`Vampire Gnat Sickle`）飞行循环音效一直存在；
  3. Boss 被击杀后，主机正常走过场与开门，后进端看到 Boss 突然消失、无死亡过场、往左走的障碍物（`Bell Wall Gate`）始终封死无法通行。
- **已核实根因与代码路径**：
  1. **无限震屏（惠及所有使用 `Rumble` 震屏的 Boss）**：
     - `Vampire Gnat:Control[Multi Slash]` 与 `Vampire Gnat Corpse:Death[Steam]` 调用 `DoCameraShake` 播放 `Medium Rumble`（`CameraShakeTypes.Rumble`，`CanFinish()` 恒返回 `false`，须由 `DoCameraShake.OnExit`（`cancelOnExit = true`）或 `CancelCameraShake.OnEnter` 停止）。
     - [BossCueSync.cs](../src/SilkConnect/Combat/BossCueSync.cs#L51-L59)、[L110-L119](../src/SilkConnect/Combat/BossCueSync.cs#L110-L119)、[L178-L184](../src/SilkConnect/Combat/BossCueSync.cs#L178-L184) 仅同步了 `DoCameraShake*.DoShake`，完全缺失 `OnExit` 与 `CancelCameraShake` 取消同步；另 `WorldCombat.Freeze` 未像 [BattleEncounter.cs](../src/SilkConnect/Combat/BattleEncounter.cs#L1076-L1087) 那样在冻结前收尾中断的 `StartRoarEmitter`。
  2. **飞刀循环音（`Audio Loop Fly`）**：
     - `Vampire Gnat Sickle` 子节点 `Audio Loop Fly`（`Loop = True`）在 `Control[Init]` 由 `AudioPlaySimple` 启动，仅在 `Thunk`/`Shatter`/`Splash` 由 `AudioStop` 关闭。
     - 副本端 [WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs#L810-L845) 激活对象时先置 `applying = true` 并在冻结前执行 `SetActive(true)`，导致 `PlayMakerFSM.OnEnable()` 偷跑 `Control[Init]` 拉起循环音，随后第 845 行冻结导致本地永不运行 `AudioStop`。
     - 主机转发的 `CueAudioStop` 在 [NativeCombatActions.cs](../src/SilkConnect/Combat/NativeCombatActions.cs#L157-L169) 的 `StopClip` 中双重失效：（a）只扫 `audioPool`，关不到副本自带的 `Audio Loop Fly`；（b）`audioPool` 用 `PlayOneShot` 播放，`source.clip` 恒为 `null`，永远匹配不上 `clipName`。
  3. **Boss 突然消失 + 无过场 + 左门常驻**：
     - 完整死亡过场全部挂在 `Vampire Gnat Corpse` 上；[NativeDeathPresentation.cs](../src/SilkConnect/Combat/NativeDeathPresentation.cs#L55-L72) 显式传 `corpse = null`；[BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs#L70-L76) 的 `LocalCorpseBosses` 遗漏了 `Greymoor_08`，导致副本端直接 `SetActive(false)`。
     - 左侧障碍 `Bell Wall Gate` 无 `BG Control` FSM，仅靠 `EventRegister("VAMPIRE GNAT END")` + `EventResponder` 碎裂开启；该事件仅由尸体 `Death End`/`Deactivate` 发出，且不在 [BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs#L31-L68) 白名单内；同时 [BossStageSync.cs](../src/SilkConnect/Combat/BossStageSync.cs#L443) 跳过含 `"Gate"` 名称的对象。
- **目标实现方案**：
  1. **震屏取消同步与兜底**：在 `BossCueSync.cs` 新增 `CueCameraShakeCancel`（或复用现有 `WorldAuxKind` 取消子类型），hook `DoCameraShake.OnExit`（当 `cancelOnExit == true` 或 Rumble profile）、`DoCameraShakeV2.OnExit`、`CancelCameraShake.OnEnter`，在副本端调用对应 `CameraManagerRumbles` / `CameraShakeManager.CancelShake`；在切图、Boss 终态与 `BossCueSync.Reset()` 时强制清理本机由远端启动的持续震动。检查 `WorldCombat.Freeze` 冻结前清理已启动的 `StartRoarEmitter`。
  2. **飞刀循环音止漏**：
     - 调整 `WorldCombat.cs` 副本激活时序：在 `SetActive(true)` 之前先挂好冻结/拦截状态（或在 `SetActive(true)` 期间不放行未就绪副本的 `PlayMakerFSM.OnEnable`），避免 `Control[Init]` 偷跑 `AudioPlaySimple`；
     - 在 `WorldCombat.Freeze(actor, true)` 与对象停用/回收时，停止副本子树下所有 `loop == true` 的 `AudioSource`；
     - 修复 `NativeCombatActions.cs` 的 `Play` / `StopClip`：若按 clip 名称可停播，对需要支持 `StopClip` 的音源使用 `source.clip = clip; source.Play()`（或单独跟踪循环音源字典），并支持在目标副本子树上停止对应 `clip.name`。
  3. **死亡尸体过场与左门解锁**：
     - 将 `Greymoor_08`（`Vampire Gnat`）接入 `BossOutcomeRules.LocalCorpseBosses` 与 `BossOutcomeSync` 本地尸体生成链，确保副本收到死亡后本地生成 `Vampire Gnat Corpse` 播完死亡过场并自然发出 `"VAMPIRE GNAT END"`；
     - 同时把 `"VAMPIRE GNAT END"`（限定 `Greymoor_08` 场景）加入 `BossOutcomeRules` 事件转发白名单作为兜底，防止尸体异常或极晚迟入时 `Bell Wall Gate` 仍锁死。
- **允许改动范围**：
  - [BossCueSync.cs](../src/SilkConnect/Combat/BossCueSync.cs)、[NativeCombatActions.cs](../src/SilkConnect/Combat/NativeCombatActions.cs)、[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs)、[BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs)、[BossOutcomeSync.cs](../src/SilkConnect/Combat/BossOutcomeSync.cs)、[tests/RoomRules/Program.cs](../tests/RoomRules/Program.cs)（新增 `BossOutcomeRules` 断言）。
- **验证场景与通过标准**：
  - `RoomRules` 规则测试全绿（含新增 `Greymoor_08` 本地尸体与 `"VAMPIRE GNAT END"` 规则）。
  - 双端隔离实测（Host 与 Guest 均经 `Greymoor_16 left1 -> Greymoor_08 right1` 原生切入，Guest 后进）：
    1. 触发 `Multi Slash` 后再结束该招式，Guest 端相机震动状态恢复静止（无永久 Rumble 残留）；
    2. 触发飞刀攻击并待飞刀撞墙/回收后，Guest 端无任何 `Audio Loop Fly` 持续 `isPlaying == true`；
    3. Host 击杀灰沼翼主后，Guest 端可见 `Vampire Gnat Corpse` 死亡过场、`Bell Wall Gate` 碰撞体失效/渲染隐藏，Guest 可自由向左通行且无软锁。

---

### 任务 1B：第四圣咏团（Fourth Chorus / `Song Golem`）头身分离、硬直失步与战后软锁

- **问题现象（实测反馈）**：
  1. 后进玩家视角中，第四圣咏团的头和身体分离（头跟随主机同步，身体走本地随机 AI 与主机分叉）；
  2. 队友打出硬直时，头降到玩家高度，但身体仍在攻击；
  3. 击杀后先进玩家正常通行，后进玩家看不见头、身体无止境攻击并卡死在场地内。
- **已核实根因与代码路径**：
  - `bone_east_08_boss_golem.bundle` 中层级为：`Boss Scene -> song_golem (Animator, FSM:Control, 四臂与 Hand Damager) -> Song_Butt -> SG_waist -> Torso -> SG_head (唯一 HealthManager hp=500, FSM:Phase Control)`。
  - [WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs#L238-L257) 仅绑定挂载了 `HealthManager` 的叶节点 `SG_head`；[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs#L434-L449) 的 `Owner(Transform)` 只向上查找，对祖先 `song_golem` 全部返回 `null`，导致 `song_golem` 从未冻结，本地 `Control` FSM 自由随机出招。
  - [ReplicaMotion.cs](../src/SilkConnect/Combat/ReplicaMotion.cs#L35-L47) 以世界坐标覆写 `SG_head.transform.position`，将其从本地动画驱动的 `Torso` 上硬生生扯离。
  - `SG_head:Phase Control` 被冻结后不会向本地 `song_golem:Control` 发送 `STUN` 和 `ZERO HP`；死亡时主机 `SG_head.isDead == true` 使副本执行 `SG_head.SetActive(false)`（头消失、无受击框）；`BossOutcomeRules` 转发的 `"GOLEM DEATH"` 仅被落石与地板监听，不被 `song_golem`/`Boss Scene` 监听；`BossStageSync` 因 `song_golem` 子树含 `HealthManager` 拒绝同步停用；`BATTLE END` 仅限 `Slab_10b` 且 `defeatedSongGolem` 不在 `BossOutcomeSync.SyncableDefeatFlags` 中。
- **目标实现方案**：
  1. **控制根提升（核心）**：
     - 方案优先推荐：将 `Bone_East_08`（`Boss Scene/song_golem`）接入 [NativeBossCatalog.cs](../src/SilkConnect/Combat/NativeBossCatalog.cs) 专属 Boss 适配（或为 `WorldCombat` 引入受控的“祖先控制根”映射：遇到 `SG_head` 时以 `song_golem` 为冻结/同步/表现根，并将 `SG_head` 的 `HealthManager` 与其绑定为同一受管实体），确保副本端 `song_golem` 整体冻结、`Animator` + `Control` + 四臂 + `Hand Damager` + `SG_head` 统一跟随权威状态同步（不再单独用世界坐标硬扯叶节点 `SG_head`）。
     - 确认硬直阶段（`STUN`）、岩浆地板/落石联动（`GOLEM DEATH`）在主客两端一致呈现。
  2. **终局解锁与脱战**：
     - 在 [BossOutcomeSync.cs](../src/SilkConnect/Combat/BossOutcomeSync.cs#L48-L81) 补齐 `defeatedSongGolem`（核实 `completion_mechanisms.csv` 确认其非 H5 过场独占后放行）；
     - 补齐 `Bone_East_08` 终局延续逻辑：副本端收到 Boss 死亡/终局信号后，触发本地 `song_golem:Control` 退出攻击并停用（或走原生死亡退场），并向 `Boss Scene:Control` 发送 `BATTLE END` 解除场地封锁与战斗状态，避免任何软锁。
  3. **附带静态普查（1B-2）**：
     - 利用仓内 [bosses.csv](game-scan-prompts/results/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/bosses.csv) 与 `scripts/silksong_assets.py` 快速核查其余 46 个 Boss 中是否还有“`HealthManager` 仅挂在子骨骼/叶节点，而主 AI `Control` FSM / `Animator` 在祖先节点”的同类多部位 Boss；将排查结果记录在案（若有同类，一并评估抽象为通用祖先根映射表）。
- **允许改动范围**：
  - [NativeBossCatalog.cs](../src/SilkConnect/Combat/NativeBossCatalog.cs)、[NativeBossEncounter.cs](../src/SilkConnect/Combat/NativeBossEncounter.cs)（或 [WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs) 控制根映射）、[BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs)、[BossOutcomeSync.cs](../src/SilkConnect/Combat/BossOutcomeSync.cs)、[tests/RoomRules/Program.cs](../tests/RoomRules/Program.cs)。
- **验证场景与通过标准**：
  - `RoomRules` 全绿；
  - 双端隔离实测（原生切入 `Bone_East_08` + `Bone_East_08_boss_golem`，Guest 后进）：
    1. 战斗中 Guest 端 `song_golem` 已被冻结，头部与躯干相对位置保持正常不分离，手臂攻击与主机一致；
    2. Host 打出硬直时，Guest 端头与身体同步进入硬直低头态，身体不再独立攻击；
    3. Host 击杀第四圣咏团后，Guest 端身体停止攻击并完成退场、`Boss Scene` 结束锁定、`defeatedSongGolem` 同步生效，双方均可正常走离战场。

---

### 任务 1C：缓降斗篷任务（`Brolly Get`）—— 尖刺受击、掉落桥接与任务/斗篷共享

> **当前状态：代码实现已按需求方最终规则落地，静态规则验证通过；本节保留原始根因作为审计记录，验证项改为本轮专用实机验收。**

- **已确定规则**：
  1. **任务完成与斗篷授予方式**：
     - `DriftersCloak`（`hasBrolly`）是即时共享能力：任一玩家已拥有能力就发布房间事实，其他玩家无需接取或完成 `Brolly Get` 即可获得；本地能力接收保留原生提示与 `StoryGateGuard` 存档安全门控，并允许在 `Bone_East_Umbrella` 原生场景内应用。
     - `Brolly Get` 保留本地接取与裁缝交付流程，改为 `AcceptGatedSettle`：房间只共享“有人完成过”的事实，不把未接任务强制写成已完成；玩家接取过程中或刚接取后抵达裁缝处时，若房间已有完成事实，则立即走原生可完成/交付路径。
     - 任务结算不再依赖本档的 25 根 `Common Spine` 或任务奖励是否仍可领取；斗篷能力与任务完成标记分离，已有斗篷的玩家仍可正常接取并完成任务，结算具备存档回执幂等性。
  2. **客机（Guest）先完成时的方向性**：
     - 默认仍保持 `TrustGuestProgress = false`；仅对 `DriftersCloak` 能力事实与 `QuestBrollyGet` 完成事实放行客机上报，其他客机进度仍被拒绝。

- **已核实根因与代码路径**：
  1. **后进打不了已发射的尖刺（1C-1，无策略争议，可直接做）**：
     - `Spine Floater Spine` 无 `HealthManager`，依赖 `Control` FSM 进入 `Fire`/`Thunk`/`Break Antic` 后通过 `ReceivedDamageBase.OnEnter()` 动态挂接 `ReceivedDamageProxy : IHitResponder` 接收针击，命中后切 `Spawn Pickup`。
     - 副本端因 [WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs#L769-L780) / [L845](../src/SilkConnect/Combat/WorldCombat.cs#L845) 生成即冻结，`ReceivedDamageProxy` 从未注册；且 [CombatRuntime.cs](../src/SilkConnect/Combat/CombatRuntime.cs#L75) 仅 patch 了 `HealthManager.Hit`，完全不转发对无 `HealthManager` 物体的针击。
     - 同时，`Spine Pickup` 通过 `SetCollectablePickupItem.OnEnter()` 直接调用 `CollectableItemPickup.SetItem(item, false)`，绕过了 [WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs#L74-L77) / [L141-L147](../src/SilkConnect/Combat/WorldAuxRuntime.cs#L141-L147) 的 `HealthManager.SpawnItemDrop` 与 `PersistentEnemyItemDrop.DropItem`，导致主机打落的尖刺核心也不会共享给队友。
   2. **任务与斗篷不共享（1C-2，已修复）**：
      - [QuestCatalog.cs](../src/SilkConnect/Progress/QuestCatalog.cs#L214-L215) 将 `Brolly Get` 设为 `QuestSyncPolicy.AcceptGatedSettle`；[QuestProgress.cs](../src/SilkConnect/Progress/QuestProgress.cs) 在本地接取后根据房间完成事实入队，交付时保留原生裁缝流程。
      - [ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs#L887-L891) 将 `DriftersCloak` 放入 `MovementAbilities`，直接授予 `hasBrolly` 并记录 `Bone_East_Umbrella/DriftersCloakEligibility`；[RoomPlugin.cs](../src/SilkConnect/Room/RoomPlugin.cs) 对能力与该任务完成事实使用最小客机白名单。
- **目标实现方案**：
  - **1C-1（受击与掉落）**：
    1. 为无 `HealthManager` 的可击打同步投射物（如 `Spine Floater Spine`）在副本端挂轻量受击代理（实现 `IHitResponder`）或补 `Hit` 转发：后进端针击后发送定向受击请求给权威，由权威在原对象上重放 `ReceivedDamage` / `SMASH` 触发原生 `Spawn Pickup`；
    2. 在 `WorldAuxRuntime.cs` 补 hook `SetCollectablePickupItem.OnEnter`（或 `CollectableItemPickup.SetItem` 且限定战斗/尖刺来源上下文），将权威生成的 `Spine Pickup` 正常纳入 `WorldAuxRuntime` 掉落同步（遵守每玩家任务收集上限），让主客双方无论谁打断尖刺都能拾取或共享掉落。
  - **1C-2（任务与斗篷，已完成）**：`QuestCatalog` / `ProgressCatalog` / `ProgressRuntime` / `QuestProgress` / `RoomPlugin` 已按上述规则更新；`StoryGateGuard` 继续阻止危险存档时机，且结算回执防止重复发放。
- **允许改动范围**：
  - 1C-1：[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs)、[CombatRuntime.cs](../src/SilkConnect/Combat/CombatRuntime.cs)、[WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs)、[CombatPacket.cs](../src/SilkConnect/Combat/CombatPacket.cs)（尽量复用已有 `WorldHitRequest`/`WorldHit` 而不升协议号，除非必须扩展）。
  - 1C-2：[QuestCatalog.cs](../src/SilkConnect/Progress/QuestCatalog.cs)、[ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs)、[ProgressRuntime.cs](../src/SilkConnect/Progress/ProgressRuntime.cs)、[QuestProgress.cs](../src/SilkConnect/Progress/QuestProgress.cs)、[StoryGateGuard.cs](../src/SilkConnect/Progress/StoryGateGuard.cs)（如需守卫检查）及对应 `ProgressRules` / `RoomRules` 单测。
- **验证场景与通过标准**：
  - `RoomRules` + `ProgressRules` 全绿；
  - 双端隔离实测（`Bone_East_14` + `Bone_East_Umbrella`）：
    1. 权威端 `Spine Floater` 发射尖刺插地后，后进玩家用针攻击已发射的尖刺，权威端尖刺破碎生成 `Spine Pickup` 且后进端能成功拾取增加任务道具计数；
     2. 覆盖四个任务边界：未接任务不被房间完成事实强制完成；已接任务无本地尖刺材料时可立即交付；房间完成事实在接取过程中到达时可在接取后立即交付；客机完成任务与仅客机拥有斗篷时都能在默认 `TrustGuestProgress = false` 下向房间发布对应白名单事实。
     3. 已拥有斗篷的玩家仍可正常打开裁缝的接任务流程；重连与保存读档后 `hasBrolly`、任务完成标记、资格回执均幂等，无重复 popup 或重复奖励。

---

### 任务 1D：钟道兽（Bell Beast / `Bone_05` + `Bone_05_boss`）钻出预警雾缺失、客机击杀特效缺失、白球抢跑与夹具穿地

- **问题现象（可见双端实测反馈，证据见 `native-bell-a` / `native-bell-b` `20261209-131555` 运行产物）**：
  1. 客机端钟道兽落地雾效（`Pt LandDust` / `Pt LandBell`）与钟弹轨迹特效正常，但**钻出前的地面预警雾依然缺失**；
  2. 击败钟道兽后，**客机看不到击杀/死亡过场特效**，钟道兽直接消失；
  3. 双方都出现了白球（`Silk Heart`），但主机端在击杀后落入异常态：画面全屏重度模糊，主机坐标卡在 `(78.230110, 1.525189)`（低于正常地面高度 `3.568` 约 `2.04` 单位），仅露双角在地板上方。
- **已核实根因与代码路径**：
  1. **钻出预警雾与地面抖动缺失（三处叠加）**：
     - **`Antic Bell Shaker` 100% 漏同步**：`Bone Beast:Control` 在 `Emerge Antic C` / `Emerge Antic L` / `Burst Antic` / `Rage Antic` 激活子物体 `Boss Scene/Bone Beast/Antic Bell Shaker`（`BoxCollider2D 9×2`，Tag `FloorDisturber`）以抖动地面 `Belltown_floor_main`（`FloorBells`）。该节点无渲染/粒子/伤害组件，被 [ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs#L48)、[L198](../src/SilkConnect/Combat/ReplicaPresentation.cs#L198) 过滤（`fields.Visible == false`），同时在 `Bone Beast` 子树下被 [BossStageSync.cs](../src/SilkConnect/Combat/BossStageSync.cs#L426)（`IsOwnedByBoundActor`）跳过。
     - **`PlayParticleEmitterInState` 粒子续播缺陷**：钻出预警粒子 `Pt AnticDust` / `Pt AnticDust L`（`looping=true, autoSeed=true, lifetime=0.75s`）和 `Pt AnticBell` / `Pt AnticRock` / `Pt AnticRock L`（`looping=true, autoSeed=false, 固定 seed=906285440, lifetime=1.0s–3.0s`）均由 `PlayParticleEmitterInState` 控制，退出状态调用 `Stop(StopEmitting)`，使 `isPlaying=true, isEmitting=false`。[ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs#L508-L514) 缺失 `else if (playing && emitting && !particle.isEmitting) particle.Play(false);`，导致固定 `seed` 粒子在旧粒子存活期内再次进入预警时无法重新发射。
     - **未关 `useAutoRandomSeed` 直接写 `randomSeed`**：[ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs#L511) 在写 `particle.randomSeed = state.Value<uint>("seed")` 前未先设 `particle.useAutoRandomSeed = false`；对 `autoSeed=true` 的 `Pt AnticDust` / `Pt AnticDust L`，若 `Play(false)` 重新生成客机随机种子，后续 `WorldVisual`（变化包、0.85s 修复或退出时 `emitting=false`）就会因 `seed` 不匹配再次触发 `restarted = true` 并调用 `StopEmittingAndClear()` 清空已发射的预警雾。
     - **需补证项**：本次测试 `scene.query` 未覆盖 `Bone Beast` 子节点 `Pt Antic*`，修复后需顺带实测确认 `Pt AnticDust` 在 `Bone Beast` 位于 `y = -12.51` 时 `particleCount > 0` 且不受 `cullingMode = Automatic` 二次剔除影响。
  2. **客机看不到击杀特效 + 白球提前 9.5 秒抢跑**：
     - `Bone Beast`（`hasSpecialDeath = False`）的完整约 9.5 秒死亡过场（`Stagger -> Steam -> Blow -> Submerge -> End Pause -> End`）全部位于 `localpoolprefabs_assets_areabone.bundle` 的 `Bone Beast Corpse`（`Death` FSM）中。
     - 客机收到 `WorldDeathEffect` 后，[NativeDeathPresentation.cs](../src/SilkConnect/Combat/NativeDeathPresentation.cs#L65) 显式调用 `Emit(effects, null)` 跳过尸体生成；[BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs#L70-L76) 的 `LocalCorpseBosses` 未收录 `Bone_05` / `Bone Beast`；[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs#L916) 直接 `SetActive(false)`，导致客机 Boss 瞬间消失。
     - 同时，[NativeOutcomeCatalog.cs](../src/SilkConnect/Combat/NativeOutcomeCatalog.cs#L30-L32) 监听 `Bone Beast:Control[Death Broadcast]`（击杀当帧 `05:18:52.973Z`）即刻签发 `Outcome`，[WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs#L503-L505) 在 `05:18:53.117Z`（仅 **144ms** 后）就向主客双方发送 `BATTLE END` 激活 `Silk Heart`；而原版 `BATTLE END` 应由 `Bone Beast Corpse:Death[End]` 在 9.5 秒死亡演出结束后发出，当前提前了约 9.5 秒并与主机尸体过场重叠。
  3. **主机卡入地板（已证实为测试夹具缺陷）与全屏模糊（待补证）**：
     - **卡入地板**：`Bone_05` 竞技场地板碰撞体 `TileMap Render Data/Scenemap/Chunk 0 2` 的 `Edge[1]` 为空心闭合框（顶边 `y = 2.0`、底边 `y = 0.0`），正常站立时 `hero.y = 3.568`；主机截图中 `Position = (78.230110, 1.525189)` 正落在该空心框底边 `y = 0.0` 上方被顶边 `y = 2.0` 封在地下。根因是 [Test-NativeBellBeast.ps1](../scripts/Test-NativeBellBeast.ps1#L101) 调用的 [DebugCombatProbe.cs](../src/SilkConnect.TestHarness/DebugCombatProbe.cs#L483-L531) `Attack()` 按 `Bone Beast` 碰撞框中心直接写 `hero.transform.position` 而未夹紧地板下界，在 Boss 低位/钻地（`LeapOut Y = 0.99` / `Dig In`）或负 `yDelta` 重试时将主机瞬移进地板碰撞框内部。
     - **全屏重度模糊（已定位并由全局测试规则基线修复）**：已核验 `native-bell-a`/`native-bell-b`/`p36-library-a` 截图与 `Tut_01` 场景包 `Tutorial Intro Cutscene`（`pathId 11149`）。根因是共享测试夹具 `host-default.dat`/`guest-default.dat` 带有 `bindCutscenePlayed=false`，载入 `Tut_01` 后开场状态 `Fade Up` 立即触发 9 秒的 `CameraBlurPlaneFade(Spacing=30 -> 0)`、`SetMainCameraFovOffset` 与 `PauseAudioListener`，测试脚本在 3–4 秒时直接转场至 `Bone_05`/`Tut_02` 打断淡出，导致挂载在持久化 `GameCameras` 上的 `CameraBlurPlane.Spacing` 永久停留在高位。现已在 [DebugWarp.cs](../src/SilkConnect.TestHarness/DebugWarp.cs) 的转场/重置/状态应用路径统一清零 `CameraBlurPlane`、`ForceCameraAspect` 偏移与 `AudioListener.pause`，并纳入全局清晰可见测试规则；1D 复测只需顺带核对 `cameraBlurSpacing == 0` 即可。
- **目标实现方案**：
  1. **粒子续播与随机种子修复（通用惠及所有 `PlayParticleEmitterInState` Boss）**：
     - 修改 [ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs#L502-L515)：在写 `particle.randomSeed` 前显式置 `particle.useAutoRandomSeed = false`；补充 `else if (playing && emitting && !particle.isEmitting) particle.Play(false);` 分支；避免仅因非重启帧的时钟/种子状态误触发 `StopEmittingAndClear()`。
     - 为 `Bone Beast/Antic Bell Shaker`（或同类无渲染器但带 `FloorDisturber` / 触发碰撞体的 Boss 子节点）补最小激活同步，使客机在钻出前摇时正常抖动地面铃铛。
  2. **钟道兽本地死亡尸体演出与 `BATTLE END` 时机对齐**：
     - 将 `Bone_05` / `Boss Scene[0]/Bone Beast[0]`（注意跨附加场景路径 `$scene:Bone_05_boss/Boss Scene[0]/Bone Beast[0]` 的匹配规则）接入 `BossOutcomeRules.LocalCorpseBosses` 与 `BossOutcomeSync.SpawnLocalAftermathCorpse`，使客机击杀时本地生成 `Bone Beast Corpse` 完整播放 9.5 秒死亡特效并由 `Death[End]` 自然发出 `BATTLE END` 激活 `Silk Heart`；
     - 调整 [NativeOutcomeCatalog.cs](../src/SilkConnect/Combat/NativeOutcomeCatalog.cs#L28-L33) / [WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs#L485-L507)：避免主机在 `Death Broadcast` 当帧（144ms）就抢跑触发 `BATTLE END`（仅保留给极晚迟入或无本地尸体场景的兜底，或改为在 `Bone Beast Corpse:Death[End]` 发送 `BATTLE END` 时再观察签发）。
  3. **测试夹具防穿地**：
     - 在 [DebugCombatProbe.cs](../src/SilkConnect.TestHarness/DebugCombatProbe.cs#L483-L531) 为 `Attack()` 增加地形射线/最小安全高度校验，禁止把测试主角瞬移进地板碰撞体下方；复测时顺带核对击杀后 `cameraBlurSpacing == 0` 与 `hero.y ≈ 3.568`。
- **允许改动范围**：
  - [ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs)、[BossOutcomeRules.cs](../src/SilkConnect/Combat/BossOutcomeRules.cs)、[BossOutcomeSync.cs](../src/SilkConnect/Combat/BossOutcomeSync.cs)、[NativeOutcomeCatalog.cs](../src/SilkConnect/Combat/NativeOutcomeCatalog.cs)、[WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs)、[tests/RoomRules/Program.cs](../tests/RoomRules/Program.cs)；测试夹具仅限 [DebugCombatProbe.cs](../src/SilkConnect.TestHarness/DebugCombatProbe.cs)（及必要时 `scripts/Test-NativeBellBeast.ps1` 增补 `Pt Antic*` 断言）。
- **验证场景与通过标准**：
  - `RoomRules` 规则测试全绿（含新增 `Bone_05` 本地尸体规则断言）；
  - 双端可见/隔离实测（`scripts/Test-NativeBellBeast.ps1 -VerifyCombat -VerifyOutcome`）：
    1. 钟道兽多次进入 `Emerge Antic C` / `Emerge Antic L` / `Burst Antic` 时，Guest 端 `Pt AnticDust` / `Pt AnticDust L` / `Pt AnticBell` / `Pt AnticRock` 均可见且 `isEmitting == true, particleCount > 0`，`Antic Bell Shaker` 同步激活带动地面铃铛抖动；
    2. 击败钟道兽后，Host 与 Guest 均完整播放 `Bone Beast Corpse` 死亡特效并延迟约 9.5 秒后再激活各自 `Silk Heart`（不再 144ms 抢跑）；
    3. 击杀后 Host 保持在正常地面高度（`hero.y ≈ 3.568`，不掉入 `y < 2.0`），画面清晰无异常模糊，双方均可正常触碰 `Silk Heart` 进入 `Memory_Silk_Heart_BellBeast`。

---

## 五、阶段 2：中期性能架构演进（原 P3，按需推进）

> **立项原则**：P0+P1+P2 已经把 S1/S2/S3 全部压到 `p95 ≤ 19.6ms`、`p99 ≤ 25.2ms`、S2/S3 `0` 帧 `>30ms`。**不要在阶段 1 之前盲目大改协议或重写序列化层**；仅在阶段 1 全部修复后、若长时多人实战（3–4 人同场、多波高密连战或弹幕密集 Boss）中实测到持续 JSON GC 或带宽瓶颈，再按以下 2 个独立切片推进。

### 任务 2A：`ReplicaPresentation` 热路径去 JSON 二进制化 + 全局表现字节令牌桶

- **背景与参照**：
  - 阶段 0/复测中，单次 `ReplicaPresentation.Decode`（`0.17–0.61ms`）和 `Capture`（`0.18ms`）均值已可控，但在高密多怪或 3–4 人场景下，`JObject`/`JArray` 分配仍是托管堆持续缓增（`+38–189 MiB / 16s`）的主要来源之一；且目前缺少 HollowConnect v0.3.3 的跨实体共享字节预算（`32 KB/s`、`8 KB burst`）。
- **目标行为**：
  1. 参考 `E:/projects/hollowConnect` (`v0.3.3`, `PresentationComponent.cs` / `PresentationState.cs`)，将 `ReplicaPresentation` 从 `Newtonsoft.Json`（`JObject`/`JArray` + UTF-8 + gzip）重构为：复用内存状态快照对象做字段级差量比较 + 紧凑二进制读写（`BinaryWriter`/`BinaryReader` 或 `Span<byte>`）+ 跨实体全局表现字节令牌桶（`PresentationBudget`），在高负载下自动限流保底帧率。
  2. 评估为 `BattleEncounter` 中的简单单节点敌人接入 `CompactVisualReplica`，减少连战期间全层级表现采集。
- **允许改动范围**：
  - [ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs)、[PresentationCodec.cs](../src/SilkConnect/Combat/PresentationCodec.cs)、[CompactVisualReplica.cs](../src/SilkConnect/Combat/CompactVisualReplica.cs)、[BattleEncounter.cs](../src/SilkConnect/Combat/BattleEncounter.cs)、[RoomPacket.cs](../src/SilkConnect/Room/RoomPacket.cs)（若改线格式需同步升协议号并更新 `CombatPacketRules`）。
- **验证与通过标准**：
  - `RoomRules`（含 `CombatPacketWire`）全绿，零协议解析回归；
  - 复跑 S1/S2/S3 对比当前基线：Host/Guest 16 秒托管堆增量再降 ≥ 40%，`WorldVisual` / `EncounterPose` 表现字节数明显下降，动画/碰撞/特效视觉零回归。

### 任务 2B：高频短命投射物副本池化、禁录短命 Checkpoint 与冗余场景扫描清理

- **背景**：
  - 实测审查发现三处中小级热路径浪费：
    1. `WorldCombat.cs:769-780` 副本生成投射物（如 `Spine Floater Spine`、`Vampire Gnat Sickle`）每次都执行非池化 `Object.Instantiate` + 临时 `staging` GameObject 创建与 `Destroy`，并在死亡/回收时销毁；
    2. `WorldCombat.cs:1263-1264` 的 `IsOrdinaryActor` 要求 `scopeId == 0`，导致连战内敌人发射的投射物（`scopeId != 0`）落入重型 20Hz 全量 JSON + 0.75s `NativeFsmCheckpoint` 路径；短命投射物本身也不应录制 64KB 级 `NativeFsmCheckpoint`；
    3. `EncounterRuntime.cs:59` 在同一场景存在未激活的备用连战控制器（如 `Greymoor_04` 的 ID 126 黑丝连战）时，每秒重复全场景扫描一次 `BattleScene`。
- **目标行为**：
  1. 为副本端高频 `Spawned` 且无 `HealthManager` 的投射物建立按 `Prefab` 复用的轻量对象池（回收时 `SetActive(false)` + 停循环音 + 释放 `ReplicaMotion`/`ReplicaPresentation` 并入池，而非销毁重建）；
  2. 对无 `HealthManager` 的纯投射物（含 `scopeId != 0` 场景）跳过周期 `NativeFsmCheckpoint.Capture`（避免给存活仅 1–2 秒的飞刀/尖刺做 FSM 检查点，同时核实 `PrepareNativePromotion` 在交接时不阻塞于短命投射物）；
  3. 对场景初始扫描已确认当前剧情态下不存在/已完成的备用 `BattleScene` 控制器降频扫描（如 5s 一次或仅在场景切换/黑丝状态变更时重扫）。
- **允许改动范围**：
  - [WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs)、[EncounterRuntime.cs](../src/SilkConnect/Combat/EncounterRuntime.cs)、[WorldCombatServer.cs](../src/SilkConnect/Room/WorldCombatServer.cs)（若涉及短命投射物交接门控，须补 `RoomRules` 单测）。
- **验证与通过标准**：
  - `RoomRules` 全绿 + `Song_04` 投射物交接/普通世界恢复不回归；
  - `Bone_East_14` 尖刺齐射与 `Greymoor_08` 双飞刀实测中，副本 `Instantiate`/`Destroy` 计数显著下降且无残影/无残留音效/无卡交接。

---

## 六、阶段 3：综合验证、跨场景回归与版本收口

### 任务 3A：实测问题全覆盖双端实机验收矩阵

- **前置条件**：任务 R1、R2、1A、1B、1C、1D（及若立项的 2A/2B）全部合入并构建干净 Release 产物。
- **必测 6 组双端实机用例**（统一使用 `test-runtime/Host` + `test-runtime/Guest`，记录构建 SHA-256、游戏版本与运行日志）：
  1. **灰沼酒馆左连战（`Greymoor_04` ID 127，后进打通至战后过场）**：全程 Guest `p99 < 25ms`、`0` 帧 `>60ms`、`WorldAux` 敌人泄漏 `0`、战后开门与过场双端正常；
  2. **缓降斗篷全流程（`Bone_East_14` + `Bone_East_Umbrella`）**：收集刺不卡（Guest max `< 30ms`）、后进可打已发射尖刺拿任务道具、完成任务后队友按既定方案获得斗篷且任务状态一致、重连读档幂等；
  3. **灰沼翼主完整讨伐（`Greymoor_16 -> Greymoor_08` 原生切入）**：后进不持续震屏、飞刀回收后无残留循环音、击杀后后进正常看尸体过场、左侧 `Bell Wall Gate` 解锁通行；
  4. **第四圣咏团完整讨伐（`Bone_East_08` 原生切入）**：后进头身不分离、硬直同步、击杀后身体退场且场地解锁无软锁；
  5. **钟道兽完整讨伐（`Bone_05` + `Bone_05_boss`）**：客机钻出预警雾/铃铛震动与落地雾/钟弹轨迹均正常、击杀后主客双方完整播放 `Bone Beast Corpse` 死亡过场再按原生时机出 `Silk Heart`、Host 不穿地且无全屏模糊，双方正常进入 `Memory_Silk_Heart_BellBeast`；
  6. **完整 `Test-WorldRecovery.ps1` 三变体**：默认（含强杀断线接管）+ `-MissingCheckpoint` + `-ReadyTimeout` 全部通过。

### 任务 3B：全仓规则套件、综合测试与发布收口

- **验证命令与门槛**：
  1. `scripts/Build.ps1 -Configuration Release -WithSSMP`：0 警告 0 错误；
  2. `scripts/Test-Rules.ps1 -Suite All`：全仓 9 组规则套件 100% 通过；
  3. `scripts/Test-Comprehensive.ps1 -Tier Fast`（及视需要执行一次跨 4–5 张图的连续 10–15 分钟长时双人游玩剖面）：确认无 SilkConnect 错误日志、托管堆无单调泄漏、无残留进程；
  4. `scripts/Test-DevTools.ps1 -WithGameAssets`（若期间改动了脚本工具）；
  5. 清理 `artifacts/profiles/<profile>/runs` 保持每配置最多保留最近 3 个运行目录，更新 [TODO.md](TODO.md) 与发布记录，再按需打版本包（如 `0.1.4`）。

---

## 七、分派执行注意事项（仓库红线提醒）

1. **隔离与预算**：所有实机验证仅使用 `test-runtime/Host`、`test-runtime/Guest`、`test-runtime/ThirdClient`，绝不在 `artifacts/profiles` 下复制整套游戏目录；每个 profile 下 `runs/` 最多保留最新 3 份；临时脚本与原始数据放会话 scratch 目录，不污染仓库跟踪树。
2. **最小改动边界**：每个任务仅修改该任务“允许改动范围”内的文件；验证前先明确写出通过标准；遇到阻塞做一次定向可用性检查后立即汇报，不反复盲试。
3. **版本控制**：未获用户明确指令前，不执行 `git commit`、`git merge`、`git revert` 或清理用户已有改动。
