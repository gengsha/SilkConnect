# Belltown_Shrine 原生 Boss 501 静态适配（2026-12-01）

2026-12-02 收尾更新：当前固定候选和准确验收范围见 [综合测试前交接](PRE-INTEGRATION-20261202.md) 与 [机器记录](pre-integration-verification-20261202.json)。下文历史结果继续绑定各自原构建。

本次只改 NativeBossCatalog.cs，新增 Test-ShrineBoss.ps1 与本文件。**静态字段与隔离测试脚本已交付；没有 build、启动、RPC 调用或操作运行中的客户端，没有实机验收。** 501 仍不能据此标为完整支持。现有 dirty 文件保留，500 Cog 条目未改。

## 已写入的精确适配

| 字段 | 501 值 / 依据 |
| --- | --- |
| Scene / SimulationScene | Belltown_Shrine；本 Boss 无 Cog 式附加 Boss 场景 |
| ControllerPath / SimulationRoot | Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0] |
| FsmName | Control，场景组件 5669 |
| EntryState | Battle Start；向变量 Spinner Boss 定向发 BATTLE START |
| CompletionFlag | spinnerDefeated；不使用 HP、FAKE DEATH、单段击倒作为终结 |
| TerminalState | Sequence End；保留现有目录的控制器收尾入口，含任务/成就与 BG OPEN；它不是本体授予/Memory 状态的替代品 |
| BarrierRoot | 上述 Boss Scene 路径下的 Gates[0] |
| BarrierReleaseState / BarrierSignal | Sequence End / BG OPEN；与该状态原生发给 Gates 子树的信号一致 |

真正主模拟子树是 Boss Scene，不只是 Spinner Boss。它还包含 HarpShots/Spinner BellShot 1（组件 5840）、Spinner BellShot 2（5839）、Spinner HarpShot 3、Ground Bells 等独立攻击控制器。本体路径为上述根下的 Spinner Boss[0]，Control 5979、Stun Control 5975、Fake Death 6184；原生初始 HealthManager HP=360、hasSpecialDeath=true。

## 原生入口、阶段和终局

- top1：Whole Scene[0]/top1[0]，世界坐标 (7,38.5)，相邻场景 Belltown_04/bot1。
- right1：Whole Scene[0]/right1[0]，世界坐标 (95,9)，相邻场景 Belltown_06/left3。右侧门原生 Start Closed=true，不能假定两个入口对首战都等价可通行。
- Boss Scene 的 Unencountered/Encountered 均以 Hero 世界 y<9.8 发 NEXT。首次分支经过 Speak Ready 的原生对话；重试分支经过 Spinner Look→Spinner Tele Out→Spinner Away→Battle Start。脚本采用 encounteredSpinner=true 的隔离重试档，通过 top1 的 GameManager 原生转场与实际走跳/下落进入，不强制 FSM、不广播 BATTLE START。
- 本体 Init 读取原生 HP，并以 0.7 系数更新 P2 HP；序列化 P2 HP=250 只是初始值，不能作为运行时固定阈值。Phase Check 保留 P1/P2/P3 路由。
- FAKE DEATH→Death Stagger F→Fake Death End→Tele Out；Rage Start 1 的 SetHP 引用 P3 HP=150。这是同一完整 Boss 的后续阶段，attempt 与伤害榜不能重开，spinnerDefeated 仍应为 false。
- 真正 ZERO HP 链经过 Death Stagger→Hornet Dash→多次 Bind/Binds，再到 Final Bind Burst。**Final Bind Burst 才原生写 hasNeedolin=true、spinnerDefeated=true、记录日志并执行 AddSilk；然后 Fade→Fade To Black→Get Needolin→To Memory Scene，原生 BeginSceneTransition 到 Memory_Needolin/door_wakeOnGround。**
- 控制器 Sequence End 会写 spinnerDefeated、发成就 DEFEATED_WIDOW、EndQuest、向 Gates 子树 BG OPEN，再 Has Needolin? 分支。另有全局 SPINNER SEQUENCE END→Set Sequence Completed，由 Bench Appear Sequence 的 Battle End 发出，后者也对 Gates 发 BG OPEN。不能用替代旗标或直接跳此控制器来证明本体授予、记忆与后续任务均通过。

## 门与边界证据

| 对象 | BG Control 组件 | 世界位置 | 原生 Start Closed |
| --- | --- | --- | --- |
| Gates/Battle Gate (1) | 5661 | (68.6097,10.0696) | true |
| Gates/Battle Gate (2) | 5690 | (52.0797,24.8596) | false |
| Gates/Battle Gate | 5706 | (36.3897,10.0696) | false |

三门均有实际非 trigger BoxCollider2D；Close 2 接收 BG OPEN→Open，Open 原生关闭碰撞，保留动画开门。它们还接收 BG QUICK OPEN/DESTROY。**Battle Gate (2) 另有组件 5617 / FSM：State 1 等 0.5 秒→Check，PlayerDataBoolTrueAndFalse 检查 spinnerDefeated=true 且 bellShrineBellhart=false，满足就发 BG QUICK CLOSE 给自己。** 完成同步早于本机入场时这条原生规则仍可能关上方入口，因此不能据“终局 BG OPEN 存在”声称迟入门控已完成。

## 供主代理集成的明确限制

1. 当前 EncounterRuntime.SimulationRoots 只对 CombatSceneObjects.Roots 返回的场景顶层根做路径相等比较。501 的精确 SimulationRoot 是嵌套对象，**仅合入本目录修改仍不会绑定该 driver**。需主代理在自己的写集内按已登记场景/精确后代路径解析并去重。不可改填整个 Black Thread variant 顶层来绕过，否则会把门、NPC、剧情和无关场景树扩大进模拟权威。测试对缺少 encounter=501 / prefab=Boss Scene 的 driver 明确失败。
2. Boss 主子树含本机入场控制器和本机门。通用冻结/检查点恢复必须保留本机入场门控，并保证附属攻击控制器停止副本模拟；不能通过冻结整个层级破坏门和本机剧情。Init 还会把 Aimer 与 DashSlash Effect 的 parent 设为 null，脱离根后的所有权与交接依赖不能仅靠当前父级判定。此处只交静态证据，没有扩大允许写集。
3. NativeBossEncounter 当前仅以 CompletionFlag 结算，continued 时若本地旗标已为 true 就不调用 TerminalState，若 false 则跳控制器 Sequence End。对 Shrine，前者不能证明副本本体会完整执行授予/Memory，后者也不能替代本体 Final Bind Burst。现有检查点/副本视觉无副作用约束下，需主代理继续接入本机原生奖励续接与既有来源 ID 去重。脚本 -Finish 要求双方真实到达 Memory 且各自 hasNeedolin/spinnerDefeated 成立，会把遗漏留为失败。
4. BarrierReleaseState=Sequence End 是短暂原生状态；正常路径自己的 BG OPEN 不依赖 Tick 采样，但目录的补发逻辑仅在 Tick 恰好看到此状态时执行。不得把这项补发登记视作终局早于本机入场或 Needolin 两分支的完整恢复方案。

以上是有源码/场景证据的集成边界，没有在本子任务中改写 NativeBossEncounter、EncounterRuntime 或 Progress/StoryGateGuard。

## 测试脚本与本次核验

默认运行或 -StaticOnly 只打开选定 Steam 安装的 Belltown_Shrine 单个 bundle，采用 open_scene_bundle 提供的 Unity 版本；读取精确 Boss 子树和两个原生入口，断言本体/门路径、5669/5979 FSM、入口/终局信号与 Memory 目标。输出 JSON 包含原始组件 ID、筛选状态的参数与对象引用，不写原始资产到 Git。通过 Read-GameIL.ps1 定向核对 CheckYPosition.OnEnter/DoCompare 和 BeginSceneTransition.OnEnter，不做全量扫描。

本次执行结果：

- Test-ScriptSyntax.ps1 -Path ./scripts/Test-ShrineBoss.ps1：PowerShell syntax OK (1 scripts)。
- Test-ShrineBoss.ps1 -StaticOnly：staticChecks=passed、runtimeAcceptance=not_run。
- 本机场景 bundle SHA256：4A3406F311B20F2C703FCDBC506F31794D641236E0CD37303BD080F946617317，与交付扫描一致。
- 本机 Unity：6000.0.50f1-uum-100966-branch1；Assembly-CSharp MVID：d16b7df8-836a-4f56-9471-1c32983a4eee，与扫描锁定 1.0.30000 / Steam build 22479045 对应输入一致。没有本轮新插件构建身份或运行结果。

未来由主代理选定空闲的匹配 Release 构建双端后显式运行：

~~~powershell
$shrineArgs = @{
    Run = $true
    HostProfile = 'shrine-a'
    GuestProfile = 'shrine-b'
    HostFixture = './artifacts/fixtures/host-default.dat'
    GuestFixture = './artifacts/fixtures/guest-default.dat'
    Port = 28385
    Handoff = $true
    Finish = $true
}
& ./scripts/Test-ShrineBoss.ps1 @shrineArgs
~~~

Runtime 分支总以 Reuse=true 调 Initialize-RoomTestCase：保持现有插件/测试工具构建哈希核验，不 build、不启动/退出客户端；**执行时会 reset 显式指定的两个隔离 profile、复制测试档和建立测试房间**。运行后保留客户端。不可把主代理正在使用的 profile 传给它。

运行范围：客人先进入/本机门外仍可进入→本机原生迟入→真实针击与双方 HP→可选交接、重连与交接后真实针击→可选完整假死与最终授予/双方 Memory 转场。记录 case.json、启动身份/游戏版本、native-scene-arrival、门与原生场景、分阶段 FSM 变量、遭遇 attempt、失败 inventory、result.json 到各 run 的 native-shrine-* 案例目录。脚本不合成命中、死讯或奖品；首次对话、记忆后返回、终局早于入场、最终实体出口、重试新 attempt 和高密度弹幕仍未实机覆盖。原生步行路线也只经静态几何推导，未实机标定；若路线不通会有界失败，不会改传送坐标绕过入口。

## 原始证据与来源

- 交付扫描 05：docs/game-scan-prompts/results/05-encounters-bosses/20261130T160429Z-3c2ed91d/result.json，arena:Belltown_Shrine / e-shrine / u-gate-scope；原始 artifacts/game-scans/05-encounters-bosses/20261130T160429Z-3c2ed91d/raw/fsm-belltown-shrine.txt（SHA256 ec0691721f2594dbd7cc40290b7bc9693a4c482e7572b4f20e3a2bd9d66b2bad）。
- 交付扫描 06：docs/game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/result.json，06-story-gates:e0029（5979 授予/Memory）、e0030（5669 任务分支）；原始 artifacts/game-scans/06-story-gates/20261130T161311Z-6a1f0d37/raw/fsm-detail/fsm-detail.json。
- 本机输入：E:/SteamLibrary/steamapps/common/Hollow Knight Silksong/Hollow Knight Silksong_Data/StreamingAssets/aa/StandaloneWindows64/scenes_scenes_scenes/belltown_shrine.bundle；CIL 输入为同安装的 Managed/Assembly-CSharp.dll 与 Managed/PlayMaker.dll。静态探针输出可由本文件列出的命令重现；本次未额外建立 Git 外证据文件，原始资产未复制。
- 本地实现语义：src/SilkConnect/Combat/NativeBossEncounter.cs、EncounterRuntime.cs、WorldCombat.cs、CombatSceneObjects.cs、src/SilkConnect.TestHarness/DebugSceneQuery.cs、DebugState.cs、scripts/RoomTestSession.ps1（均只读）。
- 设计参考：E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md；HC v0.3.3，提交 ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd。本次没有复制/改编 HC、HKMP、SSMP 源码；本地入口后关本机门、按终局续接的设计参考保留上述来源。HC 自有代码 GPL-3.0-only、上游许可维持各自原文；此处无新增上游代码归属项。

## 本机门控与原生终局续接代码（2026-12-01，本次追加）

此次在主代理分工下只修改 NativeBossEncounter.cs、NativeBossCatalog.cs，并追加本节。**源码已交付；没有 build、启动、退出客户端、RPC 或实机验收。** 主代理负责协议 39、NativeBodyLease、WorldCombat/EncounterRuntime 集成与选定构建的 Library/Shrine 实测。前文“仅目录/测试脚本”的交付范围属于第一次静态交付，不代表本次代码范围。

- OwnsGate 按已登记场景及精确 Gates 子树识别实际 BG CLOSE/BG QUICK CLOSE 接收者，补齐 EncounterRuntime.ForBossGate 所需接口。Install 对 Fsm.Event(FsmEvent) 过滤关门；原生入口已跨过且本机获准入场后才重放本机待关闭事件，终局/死亡/新 attempt 清掉旧队列。原生 Start Closed 的初始化快速关门保留，初始为开的上门在终局早于入场时不会被 5617 的延迟 BG QUICK CLOSE 封住。开门经原生 BG OPEN，等待接收状态可处理它后再重试；barriersReleased 只有本机已入场且非 trigger 实体门碰撞均解除后才置位。
- 原生状态入口改为观察 Fsm.EnterState(FsmState)。选定 PlayMaker 的正常 SwitchState 直接调用 EnterState；只观察 SetState 会漏原生跳转及短暂状态。普通开场仍以真实 Battle Start 为入口，不发送替代 BATTLE START。
- 已完成存档到达可处于 Defeated/Bellshrine Activated，没有原来的 CheckYPosition。此时复用 Encountered 中实际加载的 Hero/World/lessThan=NEXT、compareTo+offset/tolerance/activeBool 条件，并要求 Hero 位于两扇侧门的实际世界 x 范围内；不发送 NEXT，不强制开场。该附加范围防止 right1 的 y=9 但仍在原生右门外的位置被当作已经入场。登记的是精确左右门路径，不写死它们的世界坐标。
- Spinner 的完整本机收尾通过主代理提供的 WorldCombat.BeginLocalAftermath 显式释放本体后执行。只有已入场且 encounter Completed 才给副本这项许可；被动 FSM 检查点没有 StateChanged/OnEnter，不能当成该玩家已经执行 Hero 控制或授予。真正原生执行过的权威结尾继续原状态，副本从 Death Stagger 开始执行自己的原生流程。目录补充 hasNeedolin、Final Bind Burst，以及原始 Binds=3、每 Bind 减 1/Bind Burst 比较 0 的计数证据；重启本机结尾时恢复所有相关 IntAdd/IntCompare 原生变量引用，防止沿用权威已消耗的计数而跳过本机绑定。
- CanSimulate 保留真正已进入原生终局的权威在 Settling/Completed 后继续更新；actor 的 LocalAftermath 租约使其后续本机结尾不随交接重新冻结。Encounter 只在原生授予阶段确实执行且 spinnerDefeated 成立后发布终局，FAKE DEATH/Rage Start 1 不被当成结束。控制器 Sequence End 另外等待本机真正到达原生授予阶段且 hasNeedolin 成立，只负责其任务/门的原生续接；不替代授予和 Memory。能力仍由原生 Final Bind Burst 写入，已有 NeedolinEligibility 来源 ID/回执链保留，没有直接调用补发能力或改来源 ID。到达时本档已经 hasNeedolin 且 spinnerDefeated 的玩家，不重复播放本体结尾。
- Inventory 增加 aftermathState、nativeAftermathEntered、localAftermath、nativeGrantReached、ownedOnArrival、controlContinued、deferredGates、continuationWait，等待缺少本体/原生图/计数引用时有明确日志，不把缺证视为完成。

本次重复运行现有 Test-ShrineBoss.ps1 -StaticOnly 的场景部分，staticChecks=passed、runtimeAcceptance=not_run；同一 Steam bundle SHA256=4A3406F311B20F2C703FCDBC506F31794D641236E0CD37303BD080F946617317、Unity 6000.0.50f1-uum-100966-branch1。再次读取的变量表里，东侧 Battle Gate (1) 与西侧 Battle Gate 的 Start Closed 都是 true，上方 Battle Gate (2) 为 false；前文表中西侧 false 不再作为实现假设，代码逐门读原生变量。通过 Roslyn 9.0.101 对两个文件做启用 WITH_SSMP 的纯语法解析，无语法错误；这没有生成/加载插件，不是完整编译或玩法检查。新增 API 由 Read-GameIL.ps1 核对：Fsm.EnterState、SwitchState、公开 StateChanged 委托字段、GetOwnerDefaultTarget、FindFsmInt/FindFsmBool、CheckYPosition.DoCompare、IntAdd/IntCompare 字段。

尚待主代理选定构建实测：完整三次本机 Bind 与双方 Memory/door_wakeOnGround 到达、真实原生奖励/任务回执、首次对话及重试入口、终局先于本机入场/已完成存档到达/右门外防误入、假死至 P3 的同 lifecycle、终局前后与结尾中的交接，以及两侧门和上门的实际通行。该适配只登记普通世界的此精确 Boss 子树，Black Thread 其他变体未扩展；Aimer/DashSlash Effect 脱离父级后的战斗所有权仍由主代理通用 WorldCombat 实现处理。本次没有把这些运行场景标为通过。

设计出处继续为 HC v0.3.3 / ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd 的 LocalBarrierEvents、BossGateCompletion 与交接文档，以及本文件所列扫描 05/06 的原始 FSM。新增代码按当前 SilkConnect 接口重写，没有逐字复制或改编 HC/HKMP/SSMP 源码；HC 自有代码 GPL-3.0-only 与各上游原许可的来源约束保持。


2026-12-01 runtime follow-up (not acceptance): first attempted case native-shrine-28391 failed fixture validation before gameplay because Beastling Call requires Needolin. The retry fixture now disables both upgrades and Needolin coherently. Case native-shrine-28392 reached the native top1 route and Battle Start at hero (51.745,8.568), but NativeBossEncounter rejected the initial empty-attempt baseline and stayed epoch 0. Fixed nullable baseline acceptance while retaining same-epoch stale-empty rejection. Also added a scene/visit binding guard after observing the new scene's Spinner enter the outgoing visit's global stream before the scene observer committed visit 9. Retained failure evidence: host run 20261201-201819-652-db46eb70 / native-shrine-28392-24abf634; guest run 20261201-201852-906-52407a1d / native-shrine-28392-f35093c7. New runtime pass is still required.

## 2026-12-02 综合测试前收尾复验

此前“核心交接/完整终局未验收”的状态由本节固定候选的定向结果更新；历史失败范围保留。插件 `6025DD925CE33358C02832CAD8BCA64E88CE59169F7CE5573286DE89332E01E0`，harness `9AB18F9D88FBF0F78A4F96666766BE83BB00C2767BB324AD2EA555DA3BD475D5`，Steam 1.0.30000 / 22479045。native-shrine-28573-83255eae（host）与 -70b7aa99（guest）通过 top1 原生重试入口、门外/迟入保护、真实针击、核心权威交接、重连后原生伤害、同 attempt 假死续战、双方各三次 Cast Bind、原生授予和 Memory_Needolin 到达。rc3-shrine-continuation/report.json 补验双方已拥有能力的完成档经 top1 原生转场重访，未重播本机奖励、跨左门、原生 right1 退出至 Belltown_06。该转场 setup 不是 Memory 谜题的物理返回路线。

本轮实际修复已回收攻击铃检查点引用阻塞：仅权威终止生命周期证据可令精确过期对象解析为 null，存活/未知/未来 lifecycle 依赖继续等待；新池对象不绑定给旧引用。另修复卸载帧 Inventory 的失效 Unity FSM 读取。脚本修正 driver-ready 下一帧竞态、原生无敌窗口的有界真实针击、Can Bind/Rebind Ready 的 Cast，以及 UIMsgBase.WasSkipButtonPressed 接受 QuickCast 而非 Attack 的平台输入。旧失败 rc-shrine、rc2-shrine、rc2-shrine-retry 及更早尝试均保留并分类，不算作通过。

首次剧情对话、提前收到共享 Needolin 的首胜任务分支、Memory 谜题实际返回、未拥有能力访客的终局早于本机入场、右门外防误入、上门向外退出、结尾途中交接和新 attempt 重试仍待综合回归。Black Thread 变体及其他 17 个纯 FSM Boss 没有扩大适配。准确日志、MVID、编译输入和剩余风险见交接机器记录。
