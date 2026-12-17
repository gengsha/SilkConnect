# Combat implementation record, 2026-12-01

2026-12-02 收尾更新：当前固定候选和准确验收范围见 [综合测试前交接](PRE-INTEGRATION-20261202.md) 与 [机器记录](pre-integration-verification-20261202.json)。下文历史结果继续绑定各自原构建。

This is an implementation and evidence record, not a full-game acceptance claim.
The existing workspace was preserved; no reset, clean, personal-save edit, or
installation of the development plugin into the personal Steam profile was used.

## Runtime identity

- Local Steam game: `1.0.30000`, build `22479045`, Unity `6000.0.50f1`.
- Assembly-CSharp SHA-256: `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`.
- Assembly MVID: `d16b7df8-836a-4f56-9471-1c32983a4eee`.
- Protocol 32 adds per-controller ranking order and native damage-write credit to the scoped entity/hit contract.
  Both endpoints must use the same development build.

## Module 1: implemented and verified boundaries

- Reused delivered scan `05/20261130T160429Z-3c2ed91d`, including raw
  `encounters-detail.json`; no repeated full-game scan was used as a starting point.
- 53 additional checked layouts plus the four original catalogue controllers.
  Dedicated Mossbone Mother remains separate; empty `Under_07c` is excluded.
- Full nested actor paths, controller-specific routing, native survivor thresholds
  and 32-bit HP are retained, including the native 30,000,000-HP actor.
- `combat-controller-coverage.json` labels these layouts as static evidence, not
  gameplay acceptance. The 19 pure-FSM Boss arenas and 14 cross-room candidates
  are not equivalent to the serialized BattleScene catalogue.
- World entity fallback binds ordinary HealthManagers outside the existing
  adapters. Scene authority, baseline barrier, native HP/death, pool incarnation,
  per-entity pose order, late-join snapshots and handoff state are implemented.
  Dynamic objects require the matching native prefab to be loaded; unresolved
  prefabs are retained for retry rather than replaced by a guessed object.
- Pure-FSM phase/entrance/terminal behaviour has not received broad gameplay
  acceptance. Generic HP binding does not establish that every Boss gate,
  cinematic, reward, cross-room chain or phase transition is supported.

Related checks only:

- `CombatCoverage`: 63 checks passed; encounter rule groups: 48 checks passed.
- `WorldCombat`: 22 checks passed (phase refill, lifecycle, authority, handoff,
  bounded/directed one-shot receipt storage).
- Song04 passed with native entries/exits, overlapping waves, late join,
  handoff, reconnect and stale-message rejection:
  `artifacts/room-suites/20261201-112135-392-5d6291a9/suite.json`.
  Plugin `859059C4F6B7A663609BADCE24B911EF16CC2186F3BFBA1AB8C3B3697DB4CD6F`,
  harness `8BF37FE3A2441F8B2A3AF99283FB4BDCA15F8080EB7FE8570ECD9CFC93C453B4`.
- Earlier Wanderer pass:
  `artifacts/room-suites/20261201-105225-203-ac00aba1/suite.json`.
  This is not a pass for later builds or other generated layouts.

## Module 2: native hit settlement

- Authority intercepts the native `HeroController.SilkGain(HitInstance)` call
  reached by accepted native damage, not an HP-difference approximation.
- The actual attacker's retained native hit settles once with that save's crest,
  equipment and capacity; the authority never receives remote silk.
- Receipt scope includes connection, visit, controller, epoch, attempt, entity,
  lifecycle and attack sequence. Pending storage is bounded and visits clear it.
- Native scalar hit fields and tool identity are retained. Full/FirstHit/None,
  invulnerability, directional blocking and DoNotGiveSilk remain native decisions.
- Rapid bullet/bomb/storm counters are scoped by validated attacker with nested
  call restoration. Ordinary evasion and stage invulnerability are not cleared.
- A real probe found SSMP visual slashes directly damaging fallback actors. That
  unvalidated route is now rejected for managed actors; remote attacks enter only
  through validated forwarding. The original failed evidence is retained.
- Paired real Hunter needle attacks against two generic Tut_02 enemies passed:
  guest silk `1 -> 2` while host stayed `1`; host silk then `1 -> 2` while guest
  stayed `2`, with shared enemy HP agreement. Evidence directories:
  `artifacts/profiles/p22-song04-a/runs/20261201-113531-339-15ca7e5b/hit-silk-28359-f391b848`
  and `artifacts/profiles/p22-song04-b/runs/20261201-113551-220-fb484f8f/hit-silk-28359-facb97b3`.
  Build identities are in each parent `run.json`. This proves paired ordinary
  needle damage/silk, not all tools, modes, rapid windows or fault scenarios.

## Provenance

Reference revision: hollowConnect `v0.3.3`,
`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`.

`src/SilkConnect/Combat/RapidAttackIsolation.cs` adapts the scoped attacker-window
and nested restoration design of HC
`src/HKMP/Game/Client/Entity/IndependentHitEvasion.cs`. The Silksong rapid fields
and the native silk receipt implementation are specific to this target.
HC-owned code remains copyright its original authors and GPL-3.0-only;
HKMP upstream portions retain their original copyright and LGPL-2.1-or-later.
Reference license texts are `hollowConnect/LICENSE` and `hollowConnect/HKMP-LICENSE`.
Game code, binaries, saves and raw reverse-engineering evidence remain outside Git.

## Protocol 30–32 development evidence (afternoon)

- Scoped World streams now carry encounter ID, attempt and epoch for summoned/pool actors and projectiles. C# native update and iterator ownership guards suspend replica simulation; a frozen iterator yields a frame without consuming its stored Current. A cross-controller pool checkout detaches the previous entity rather than sharing one live object between ledgers. Specific cross-controller checkout gameplay acceptance remains pending.
- Ranking ordering is independent per controller/attempt/epoch. Ranking revision advances independently of encounter snapshots; phase/wave changes and handoff retain one encounter ledger. Native HP-write observation captures subtraction before a synchronous phase callback refills HP (observed Cog phase marker 99999). The same captured credit is now used in World, BattleScene and dedicated Mother publication paths.
- Authored additive scene loaders are followed through their explicit scene fields. Cog actors in Cog_Dancers_boss are identified by scene-qualified paths. Parent simulation roots own their pattern drivers while child HealthManagers retain separate identity and visual ownership.
- NativeBossCatalog registers only Cog_Dancers (500) and Belltown_Shrine (501). Terminal sentinel settlement is driven by each checked native completion flag, never intermediate actor HP. Widow remains untested and its complete simulation-root adaptation remains unresolved.
- Cog local entry is polled at its native Gates Close state. The scene visitor outside the arena receives no fighting poses and retains an open entrance. A terminal snapshot received before entry waits for that visitor's native entry, then continues through Wait and the original aftermath.
- Cog combat gates receive their authored BG OPEN only after the local terminal continuation reaches Lock Inspect Idle. This keeps the native lift/quest inspection running while releasing the arena barriers. Reference design: HC LocalBarrierEvents/BossGateCompletion, exact v0.3.3 revision above, original authors, GPL-3.0-only; implementation is target-specific.

Targeted evidence:

- NativeBossLifecycle: 17 checks passed; NativeDamageWrites: 5 passed. Release production+harness build: zero warnings/errors.
- p29 run: native phases and delayed local terminal continuation completed; clients remained responsive. Native exit check failed with closed combat gates, retained as a failed result. This supersedes the earlier p28 unresponsive-client result only for the exercised path; no claim of proven root cause.
- p30 host: artifacts/profiles/p30-cog-a/runs/20261201-154134-977-52576394; guest: artifacts/profiles/p30-cog-b/runs/20261201-154207-779-32a05082. Plugin SHA-256 B8CDD5E4665B94C719F1D41628DA86EA3CB844B0F08352284B9C090E1B8C8DB9; harness FD1ACF93DACD085B321D22A27734CBB50E55334764D022A5A1CB5C02C1470B33.
- The p30 scripted east exit was a route failure: combat gate FSMs were Opened with disabled colliders, but the east terrain blocked the walking driver. Supplemental native walking through the original west entrance transitioned BOTH clients to Cog_04; guest native-exit.json and both logs retain the result. Test-NativeBoss.ps1 now targets that verified west route. The full corrected script has not yet been rerun.
- Cog passed guest-first native entry, later host entry, real needle/shared HP, early phase-one handoff, native final flag, terminal-before-entry continuation, gate release and supplemental west exit. Arbitrary mid-phase native FSM/coroutine state transfer, right-side traversal, full quest/lift interaction and all Bosses remain unaccepted.
- Earlier scoped Song04 passes: p23 host 20261201-133904-049-112211dd / guest 20261201-133931-713-b3689e07; p25 host 20261201-140348-829-60319518 / guest 20261201-140421-405-da49ac46. Full focused Song04 suite: artifacts/room-suites/20261201-132248-380-88b093d4/suite.json. Build manifests distinguish these from later builds.

All three requested modules are still in progress. Library dual-controller native gameplay, the remaining pure-FSM Bosses/cross-room flows, complete attacker-local native callbacks and full visual/timing acceptance remain open. Static registration and limited passing scenarios do not establish full-game coverage.

## Protocol 33–35 checkpoint development and p35 acceptance

Protocol 33 p31 printed a handoff pass while two native actors were still frozen. That printed result is explicitly rejected as acceptance. Protocol 33 p32 then failed the tightened handoff gate because an FsmEnum was decoded as System.Enum and an effect-only pooled Roar Wave reference was missing. Both failed runs are retained under their profile directories.

NativeFsmCheckpoint now resolves the concrete FsmEnum type and scene object component identity; references to missing effect-only pool outputs become expired/null while missing combat references block promotion. Known delayed event queues and their payloads are transferred, old update/remove queues are cleared, and action-owned delayed handles point into the restored queue. The five checked tk2d PlayMaker wait/event action variants have their completion/trigger subscriptions reconnected after presentation relinquishes ownership, without invoking OnEnter or restarting native attacks. Wait's real clock is rebased; a new pool incarnation clears previous checkpoint state. Oversized checkpoints explicitly prevent promotion rather than silently resuming stale local AI.

Protocol 34 p35 completed Test-NativeBoss.ps1 -MidPhaseHandoff -Finish with both clients: guest-first native entry, later local entry and gate consent, real needle/shared HP, phase-two handoff with all three actors restored/ready/unfrozen, further native phases, final flag, completion-before-entry continuation, local combat gate release, and both floor exits into Cog_04/top1. The earlier label “west exit” was inaccurate: native aftermath opens floor trapdoors. The corrected input route and native transition are saved separately for both clients.

- Host: artifacts/profiles/p35-cog-a/runs/20261201-164720-839-8aae6123/native-cog-28377-fb3b8c96
- Guest: artifacts/profiles/p35-cog-b/runs/20261201-164753-473-34c844d0/native-cog-28377-e65e8f91
- Plugin SHA-256: 9FD77CF59650F0D2E48ABB3A7C2CF571775BBE61BC6A28C185817D7B61FF6542
- Harness SHA-256: 531CF2933868009542A40C284F97B5AD777B449E5B9F565D1E02139BB048F2F2
- Game 1.0.30000, Steam build 22479045, Unity 6000.0.50f1-uum-100966-branch1, assembly identity unchanged from the locked baseline. NativeBossLifecycle: 17 passed; production and harness Release build: zero warnings/errors.

The checkpoint is not a universal managed-process snapshot. Arbitrary C# iterator state, action-specific delegates beyond the five checked animation types, mutable arrays/custom runtime structs and process-local services still need adapters. Cog's exercised handoff passed; all Bosses and all phases have not been accepted. This implementation is target-specific; HC LocalBarrierEvents/BossGateCompletion remains a design reference at the exact GPL-3.0-only provenance recorded above.

The new combat-runtime-coverage.json separates authored enemy names, controller catalogue, native Boss adapters, projectile limitations and runtime cases. It does not turn scan enumeration into full-game support. Library remains unaccepted: both controller IDs bind, but native entry navigation has not reached their combat triggers. p35 measured the periodic combat Tick at about 5.9 ms mean/8.9 ms max while the scene reported roughly 1 FPS; this does not measure every native callback or the render thread and does not establish the cause.

Protocol 35 development additionally retains one native pose/checkpoint per BattleScene enemy at the server and sends reliable baselines before the scoped object barrier. A successor restores these before EncounterReady. Per-actor sequence ordering rejects old authority/attempt packets and permits fresh successor sequences. Runtime verification of this addition is pending.

## Protocol 36–37 checkpoint and projectile-handoff follow-up

Protocol 36 adds checked Rigidbody2D motion/constraints and collider/layer/HealthManager guard snapshots, root-relative FSM machine identities, stable managed pool entity/lifecycle references, reliable retained per-enemy handoff frames, and first-snapshot-per-epoch ordering. The WorldSnapshotOrder rule tests passed 9 cases; EncounterFrames passed 14. Read-GameIL can select a validated installed Managed assembly (default remains Assembly-CSharp); Test-DevTools -WithGameAssets passed including 51 script syntax checks. This remains a bounded native checkpoint rather than a universal C# process snapshot.

Protocol 37 additionally restores the lazily created CustomPlayMakerCollisionStay2D/TriggerStay2D via the two verified native GetEventSender factories. Five checked collision action variants remove old action-owned responders and reconnect active callbacks after promotion, without OnEnter/OnExit. Vector2 ray caches are copied; fixed-update counters are rebased to the receiving process. Static ContactPoint2D buffers are native class caches and are not serialized. Native component/body/presentation samples are captured together; a complete presentation sample is forced inside each native checkpoint so delta suppression cannot omit it.

The first protocol 37 Song04 ProjectileHandoff restored both live enemies plus the scoped throwing bell and reached epoch 2 local.authority. It subsequently failed when the native needle could not damage Pilgrim 03 Song (35 HP after 32 attempts). The runtime query found its real root BoxCollider disabled while its AI continued In Range/Throw/Recover. The projectile probe previously forced Throw before the entrance's Activate/Active state, skipping native hurtbox activation. The probe now requires an enabled own non-trigger collider and a combat state before requesting Throw; the test waits and records this readiness. The harness no longer selects unrelated layer-27 physics pushers as hurtboxes. This corrected case must pass before projectile-handoff acceptance.

Failed-case evidence (not acceptance):

- Host: artifacts/profiles/p36-library-a/runs/20261201-174930-751-db0c078a/song04-28380-3712860c
- Guest: artifacts/profiles/p36-library-b/runs/20261201-174951-581-ca1d4590/song04-28380-b5271385
- Plugin SHA-256: 4A1E8063D2D8DB559F344DD494FEE5486FCC9D19C8C8961E4929BDDDA7DD2096
- Target game remains 1.0.30000 / build 22479045 / Unity 6000.0.50f1-uum-100966-branch1; run manifests retain assembly/build identities.
- Targeted CIL: artifacts/probes/p36-custom-proxy-factories.json, p36-collision-action-cache.json, p36-physics-event-state.json. Runtime: p37-song-query.json, p37-song-checkpoint.json, p37-song-native-graph.json, p37-song04-failed.json under artifacts/probes/.

Library remains unaccepted. Render-enabled and camera-suspended four-second samples both advanced about six frames; managed PlayMakerFixedUpdate accounted for about one second of that sample, leaving substantial engine/persistent-callback time unmeasured. The opt-in bounded native profiler now also includes persistent scene behaviours and available Unity engine marker recorders; it always removes patches/recorders and restores cameras. These diagnostic changes do not establish the cause or a Library gameplay pass.

These are SilkConnect-specific adapters based on the checked target CIL, not imported HC code. Existing HC-derived motion/presentation provenance remains at v0.3.3 / ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd and GPL-3.0-only; existing upstream license notices remain applicable. All three requested modules remain in progress.

## Protocol 38 native physics observers and Song04 acceptance

NativePhysicsSubscriptions retains actual FsmStateAction delegate targets from the checked custom collision/trigger, PlayMaker proxy, and PlayMakerUnity2DProxy containers. Existing action-owned observers are removed at promotion, then the exact typed delegates and FsmGameObject change observers are restored. Non-action local subscribers remain local. Checked native factories materialize missing event proxies without OnEnter. The pending observer/body state is discarded on epoch changes, pool lifecycle changes and teardown. Private inherited event backing fields are included. This replaces a five-action-only callback reconstruction with the subscriptions actually present in the native checkpoint. Arbitrary C# component/iterator state is still outside this checkpoint.

Focused Test-Song04 -ProjectileHandoff -KeepClients passed on protocol 38: native guest-first entry, local later gate closure, third-wave throwing-bell identity on both peers, outgoing pool cleanup, restored enemy and projectile handoff, actual post-handoff needle kills, fourth/fifth overlapping waves, native terminal flag, partner completion-before-entry continuation, and both exits through the arena's right combat gate. Supplemental native transitions are recorded in the same run logs.

- Host: artifacts/profiles/p36-library-a/runs/20261201-181200-751-a9086a5b/song04-28380-5f9434e6
- Guest: artifacts/profiles/p36-library-b/runs/20261201-181221-140-15772529/song04-28380-4774a3ad
- The corrected native thrower-ready observation is saved as thrower-native-ready.json in the guest case.
- Plugin SHA-256: C7932229E1107A7F02C09D89B0E63BE309FF9FD0F20F6F305FDDA86A4E4DE996
- Harness/build identity is retained in run.json and the launched DLL hashes; game 1.0.30000 / Steam 22479045 / Unity 6000.0.50f1-uum-100966-branch1. Release production+harness build: zero warnings/errors.
- Targeted WorldSnapshotOrder 9/9 and EncounterFrames 14/14 passed. No unrelated regression suite was run.

The preceding protocol-37 run at host 20261201-180131-694-075ad717 / guest 20261201-180152-693-4982acc9 failed with missing PlayMakerUnity2DProxy and is not acceptance. Its failure led to the protocol-38 typed observer checkpoint. Module 1 still requires Library gameplay and remaining Boss/cross-room adapters; modules 2/3 are not complete.


## Protocol 39 Library controllers and native initialization (2026-12-01 evening)

Fixed dormant BattleWave ownership: WorldCombat now uses GetComponentInParent<BattleWave>(true) for scene sampling and native adoption. An inactive wave ancestor previously let dormant serialized enemies enter the global world stream before BattleWave activation. That froze Custom Target? initialization, dropped the native TARGET HERO/BATTLE START ordering, and left hurtboxes disabled. Current Library bindings show completed native initialization (Preacher Pray); no manufactured target event or forced combat state is used by the accepted cases.

NativeBodyLease retains intended body type/velocity/angular writes while a replica is physically kinematic. Checked Assembly-CSharp callsites read/write that intent; authority release restores it without replaying an FSM state. The former Song04-only Enter Fall workaround was removed. FSM checkpoints now preserve switchToState, Started, Finished and activeStateEntered instead of discarding a pending native transition. Native graph/reflection metadata and repeated object references are cached; paths remain scoped to synchronous capture, never across reparenting or pooling.

Focused runtime identity: game 1.0.30000 / Steam 22479045 / Unity 6000.0.50f1-uum-100966-branch1; Assembly-CSharp SHA-256 70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB. Plugin 5F32966D43B8DEE5A54A8F4209CAE353BEA02AE51A8DB61A683FF4F34B09E9F4; harness DF083798D4DD771CE7681134B16135ACA8A4EB047FB912920F5A5BF8EF991AA5. Release production+harness build passed with zero warnings/errors; isolated startup passed on both peers.

- Host run: artifacts/profiles/p36-library-a/runs/20261201-200418-308-d0033d14; guest run: artifacts/profiles/p36-library-b/runs/20261201-200446-329-7f4117fe.
- Ordinary controller 3: host library-28388-8098ce24; guest library-28388-49d508da. Guest entered through the native west combat boundary while host stayed outside; host then entered. Native attacks progressed all waves, both completion flags and local gates settled, and controller 4 stayed unstarted/uncompleted. Host walked to x=99.152; guest initial four-second walk reached x=95.361 from x=62.341, then native-gate-exit-supplement.json proves x>=99. Some enemies died to native spikes; this is not an all-needle-only kill claim.
- Acolyte controller 4: host library-28389-6fd96b32; guest library-28389-1f2bf817. Native entry, overlapping waves (remaining threshold 3), final completion and gates passed; controller 3 remained unstarted with its prior completion flag. Host native exit passed; guest native-gate-exit-supplement.json proves its physical exit. The first exit RPC was refused because the calculated step exceeded the harness 5000ms step limit. The test now uses two bounded native walking segments. These are arena fixtures outside the west gate, not an exploration-route acceptance.
- Earlier protocol-39 case 28387 (guest run 20261201-195015-150-8e88a697) failed in wave 3 after Song Reed reached 15 HP. Its native Defend state remained live, with authored invincibility; no phase/directional guard was removed. Inclusive NativeFsmCheckpoint.Capture mean was 53.425ms and CombatRuntime.Tick 173.712ms in the later diagnostic. The optimized 28388 guest snapshot before terminal reported Capture 38.266ms / Tick 27.776ms; Component capture 16.619ms still identified repeated hierarchy path construction. Subsequent snapshot path-index optimization and detached-child ownership changes require their own build/runtime validation; these two Library cases do not validate later code.

Raw diagnostics remain ignored under artifacts/probes/p39-library-*. Runtime evidence is distinct from static registration (59 serialized controllers, 57 generic nonempty layouts). Module 1 remains open for native Boss/cross-room breadth and robust handoff; modules 2 and 3 remain open. No unrelated regression suite ran. Native checkpoint/body/ownership code here is SilkConnect-specific, derived from local target CIL; HC v0.3.3 provenance and license records for existing adapted motion/presentation remain unchanged.


### Protocol 40 path snapshot follow-up

The corrected Test-LibraryEncounters case 28390 passed end-to-end without supplemental steps: native admission, independent controller 3, full native wave/terminal progression and both physical local combat gate exits. Host run 20261201-201434-515-5c6d661c / case library-28390-9762e29a; guest run 20261201-201457-645-dc5020de / case library-28390-0f912b9e. Plugin DAA7F39523DB9709AA5E19E2D4A83CB745943485C71CB94F860039BDB80A99EE; harness 36317523A74092B8D5953322FA5E74209643B5ACB0B5213E796557A08BDB2F14. Game/build identity remains the locked 1.0.30000 / 22479045 installation. Guest 063-native-completed-open-gates.json reports NativeFsmCheckpoint.Capture 636 calls / mean 3.290ms / max 11.278ms, component capture mean 1.450ms, physics subscriptions mean 0.439ms, CombatRuntime.Tick mean 4.041ms. These are inclusive measurements of this full encounter, not controlled same-frame benchmarks or visual smoothing acceptance.

TransformPath.ReadSnapshot builds root/sibling occurrence indices once within one synchronous read-only capture, discarding them before native reparenting can run. NativeChildOwnership retains only actual native descendants observed before SetParent, keeping authored relative identity when effects detach. Body, FSM, callback and presentation capture enumerate those children; object targets/Hero references are not adopted. Protocol 40 requires matching peers. Library exercises ordinary graph compatibility; detached Spinner effects and handoff remain a separate Shrine check. Subsequent detached wave-dispatch/lifecycle guards are not validated by this Library build.


### 2026-12-01 用户锁定的模块 1 阶段边界

按用户最新指令，模块 1 收束为普通怪、Song04（含投射物交接）、Library 双控制器、Cog 500、Shrine 501 的核心模式覆盖；其余 17 个纯 FSM Boss 不作为本轮阻塞。交接保留 Boss 本体与核心控制 FSM，非核心瞬时攻击盒/特效允许停用或重置，不再逐对象增加 IL/OnAwake/AddComponent 特判。刚增加的 DamageHero.OnAwake 反射恢复已经撤掉；缺失的瞬时碰撞刚体在交接时停用，不创建组件。本次 Release 构建零警告零错误。

已有运行证据仍按各自构建归档。Shrine 已验证原生入场和远端针击 360→347；20:29 构建因瞬时 DashSlash Hit 刚体缺失阻塞交接，20:43 构建因控制器混入钟台/长椅奖励子树导致检查点超限，均未验收完整终局。新改动将本机钟台/长椅/奖励子树排除于战斗检查点；其核心交接尚无新构建实机通过证据，不标作全游戏或全部分支支持。按用户指令立即推进模块 2 与 3，最后再统一安排完整回归。


### 2026-12-01 模块 2 命中许可验收

协议 42 将原生接受命中后的 Silk/Nail/Reaper 许可绑定实际攻击者 connection、visit、entity/lifecycle、epoch/attempt 和 attack sequence。原始 HitInstance 与 attackCount 在攻击者本机一次性消费；未完成或异常的原生命中不授予许可，扣血为零也由原生接受路径决定。未删除阶段无敌或方向格挡；rapid 工具窗口仍按攻击者隔离。

Release 构建零警告零错误。1.0.30000 / Steam 22479045；插件 3E8DE34A47476181AB04CB9337FAD70924D700F3A0D3568C33722D63A3AAA46B，harness AD1F799A83C014345CDFB217134AA45BD4EDAD588698CE87836E9CABFF8CF7BD。host run 20261201-210517-943-3e3fc40a / hit-silk-28396-ee1fc75b，guest 20261201-210539-608-4fdc63ed / hit-silk-28396-f6b16d56：双方真实原生针击、共享 HP 和攻击者独占回丝通过；七场景覆盖 Full、FirstHit 首击/非首击、None、禁丝、重复/延迟请求、重复许可和零整数扣血回丝。WorldCombat 规则组 32 项通过，覆盖许可去重、乱序、旧连接/生命期/权威/重试清理。

后续 Hunter_v2 在 28403 已通过双方实际针击的丝与 meter 独占结算；44B 的 28416 又通过修正夹具后的双方针击及七场景模式矩阵，完整身份和失败探针原因见实施记录末尾。28397/28398 第一刀未接受的证据保留，不把探针启动当作命中。Reaper/Warrior 特殊资源和真实 rapid 工具连击尚无本轮成对实机结论；不扩剩余纯 FSM Boss。

### 模块 3 的文件级改编来源

本轮使用 HC 标签 `v0.3.3^{commit}`，已解析为 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`；下列参考文件与该提交无本机差异。没有使用目录中遗留的 PredictiveInterpolation 作为最终算法。

| SilkConnect 文件 | HC 基线文件 | 复用方式 |
| --- | --- | --- |
| `Combat/PositionHistory.cs`、`Combat/ReplicaMotion.cs` | `src/HKMP/Fsm/PositionInterpolation.cs`（含 PositionHistory） | 短历史、逐渲染帧插值与玩家有限预测的改编；非玩家不外推 |
| `Combat/PlayerMotion.cs` | `src/HKMP/Game/Client/PlayerManager.cs`、上述 PositionInterpolation | 接管实际玩家位置写入路径的设计改编；SSMP 原生动作事件保留 |
| `Combat/WorldCombat.cs`、`Combat/BattleEncounter.cs`、`Combat/GlobProjectiles.cs` | `src/HKMP/Game/Client/Entity/Entity.cs`、`EntityManager.cs` | 姿态和原生模拟职责分离、生命周期清理的设计参考；协议/池与目标适配为 SilkConnect 实现 |
| `Combat/ReplicaPresentation.cs` | `src/HKMP/Game/Client/Entity/Component/PresentationComponent.cs`、`CombatStateComponent.cs` | 连续播放、序号/时间校正及副本回调隔离的设计改编；tk2d/Unity/粒子代码按丝之歌 API 编写 |

表中 SilkConnect 路径均相对 `src/SilkConnect/`。HC 自有部分保留原作者版权、`GPL-3.0-only`；继承的 HKMP 部分保持原作者版权与 `LGPL-2.1-or-later`，SSMP 保留其上游许可。许可来源见参考仓库 `LICENSE`、`HKMP-LICENSE`、`THIRD-PARTY.md`；不把上游代码重新授权成 SilkConnect 自有代码。本次仅将 `Visuals/ToolEffectNetwork.cs` 的 DisconnectEvent 订阅改为实际 API `ClientManager.DisconnectEvent` 以恢复构建，其余并行工作保持。

## 协议 44：模块 2、3 与快照性能收口

### 实现

- `CombatPacket` 将 NativeState 拆成可靠的 `WorldCheckpoint` / `EncounterCheckpoint`；World 每实体 50ms、Encounter 每实体 40ms 的姿态流不携带 NativeState。检查点按实体约 750ms 捕获，变化才发送；生成、迟入、HP/生命期发布仍保留必要基线。服务端校验连接/访问/轮次/epoch/生命期及独立检查点序号，合并最新姿态与保留检查点，不让空增量擦掉基线。
- `PresentationCodec` 在产生新载荷时 Deflate 一次，网络传长度和压缩字节。服务端 `CopyNativeFrom` / `CopyPresentationFrom` 原样转发，避免 Base64 和中转解压重压；消费端有 64KiB 展开上限。`CombatFraming` 17 项包含二进制透传及展开上限。
- `ReplicaPresentation` 先比较缓存组件的字段指纹，再为变化构造 JSON；未变仅约 850ms 发修漂移关键帧。无渲染/动画/粒子的纯逻辑、音效、触发分支不独立进入表现载荷，保留所需父 Transform。NativeFsmCheckpoint 不再嵌整份表现树。瞬时 DamageHero 子物体不纳入严格组件/FSM/物理订阅恢复，交接时可停用；副本物理停写仍覆盖这些子体。
- `PlayerMotion` 接管实际 SSMP PlayerManager 的位置入口，玩家短历史逐渲染帧插值、有限预测；`ReplicaMotion` 为普通敌人、Boss、通用生成物、专项 Glob 和子对象插值，非玩家不外推。每只活实体独立更新，CombatPose 使用 collection 发送，避免同消息 ID 把多实体压成最后一只。换父级、失活、回收、换场与交接清历史。
- tk2d 同步片段、真实播放序号、时间、fps、循环和启停；Unity Animator 同步状态/时间/速度，粒子同步 seed/时间/启停。副本连续播放，只在切片段、真实重播、停止或明显漂移时寻帧；清除/抑制 tk2d 事件与完成回调、Unity 事件/root motion/状态回调，交接时恢复原生职责。玩家保留 SSMP 动作/工具事件并补 10Hz 动画时钟。
- `DebugMotionTrace` 为 opt-in 有界逐渲染帧记录，停止时才生成 JSON。`Test-Motion.ps1` 覆盖原生跑跳、攻击、急停、转向、dash、90ms 故障延迟、切图交接和返回迟入；现有 Song/Library/Cog 脚本增加可选 MotionEvidence，不替换原生玩法驱动。

### 已验范围及构建身份

两组均为本机 Steam `1.0.30000 / 22479045 / Unity 6000.0.50f1`，隐藏静音隔离双端；协议 44 要求双方相同构建。构建均零警告、零错误。原始日志/截图/trace 保留 Git 外，不作为发布资源。

| 构建 | 插件 SHA-256 | Harness SHA-256 | 双端 run（`artifacts/profiles/p36-library-{a,b}/runs/`） |
| --- | --- | --- | --- |
| 44A | `BD53ACA63BBF718E4073A17E0D1DA42A9F75A5F6C94F33FEC0D440E089F93D22` | `BFF774245F92A74230FC153E87F92A9D83FE4A2229C81B643CBEA85A609B81AC` | host `20261201-220142-518-f1244123`；guest `20261201-220205-335-3ac9c1b7` |
| 44B | `49BDADCE0A7E7E1062BD37A9A8D9BF63C894B378C1B79EFABDDBF3F50897B3D9` | `2751730780379B7A0C146D9D9EFF4D9420C1333F79E8590839BEB46B1499557E` | host `20261201-222157-060-f7b57ce7`；guest `20261201-222219-574-701d4da9` |

- **44A 普通怪/玩家**：host `motion-28405-cefbd951`、guest `motion-28405-3fca26fe`，90ms 延迟、权威切图交接及返回迟入通过。guest trace 4.97s / 246 渲染帧：移动爬虫/飞虫每只 80–81 个新样本、235–236 移动帧，其中 159–160 帧发生在收包之间；远端玩家 80 样本、114 移动帧中 42 帧在包间。不能将 20Hz 配置值当作实测每只 20Hz。
- **44A 密集 Glob**：host `motion-28406-dd788305`、guest `motion-28406-2654eaea`；16 次原生 Spit，trace 实证最多 **6 颗同时活弹**。每颗记录 17–36 个新样本，25–37 个移动帧发生在包间，动画时钟本机连续推进。生命周期/回收脚本通过；不是百颗弹幕或公网压力验收。协议 43 的 `motion-28404` 保留稀疏 3 次 Spit 证据。
- **44A Song04**：host `song04-28407-38bb138c`、guest `song04-28407-6297379c`，双方原生入口、本机门同意、第三波敌人/Throwing Bell 交接、重叠波次、终局、双方出口及 Song_10 原生转场通过。trace 覆盖第二波和第三波一段：Handmaiden 171 个移动帧中 98 帧在包间；Throwing Bell 12 个移动帧中 8 帧在包间。记录最长 10s，**不声称该 trace 覆盖完整交接过程**，交接结果由独立状态/日志证明。
- **44A Cog500**：host `native-cog-28408-a1f954b6`、guest `native-cog-28408-a9433135`，原生入口、晚入、真实针击与第二阶段 epoch2 交接通过；三个核心 actor `nativeRestored=true`、`ready=true`、`frozen=false`。10s 阶段 trace 中 A/B 分别 172/171 个新样本，78/80 个移动帧中 51/53 帧在包间。该用例未带 Finish，终局/终局早于本机入场/双方原生出口仍引用已记录的 p35 完整用例，不升级为 44A 全流程通过。
- **44B 回丝**：host `hit-silk-28416-4e6b17a1`、guest `hit-silk-28416-2500ebf5`，双方 Hunter_v2 真实针击，各自丝 0→1、meter 0→1，对方不增；七场景 Full、FirstHit 首击/非首击、None、禁丝、重复/350ms 延迟请求、重复许可及零整数扣血全部通过。`native-silk-modes.json` 保存每次双方资源前后与许可重播结果。

### 测量及实际限制

44A Tut_02 的 `side-0.json`：WorldPose 3357 次序列化 / 793289 bytes，NativeBytes **0**；WorldCheckpoint 266 次 / 419386 bytes，其中压缩 Native 362120 bytes。一个静止 crawler 148 次表现捕获仅序列化 10 次，移动 crawler 148 次仅 14 次。NativeFsmCheckpoint.Capture 均值 1.481ms / 峰值 3.666ms，ReplicaPresentation.Capture 均值 0.165ms / 峰值 5.928ms；CombatRuntime.Tick 均值 1.948ms / 峰值 51.066ms。密集 Glob 的 ProjectilePose 298 次 / 61056 bytes，NativeBytes **0**。统计含 host 转发与基线，是该 scene-visit 的累计序列化工作量，不能与 render trace 的 seconds 相除推导吞吐，也不等于线上抓包或受控优化前后基准。协议 45 已另加独立 windowTiming，见 [性能优化记录](COMBAT-PERFORMANCE-20261202.md)。

已去掉高频大检查点重发/中转重压和未变化表现整树 JSON 构造，但**未证明所有卡顿消失**。密集 Glob 捕获曾出现 253.951ms 尖峰；Cog 捕获峰值 123.975ms，三个核心 Restore 均值 292.230ms / 峰值 432.204ms，交接 CombatRuntime.Tick 峰值 880.312ms。它们是当前实证的残留性能边界，不由提高发包频率掩盖；后续按具体场景做预算化/性能定位，不再扩展瞬时对象 VM 快照。区域标题遮挡的截图不足以单独证明视觉观感，当前连续性结论来自逐帧时序。

日志保留 SSMP SocketReceiveLoop 的断线异常及原生 CurrencyObject<SilkRationObject>/ShellShard 回收 LinkedList 异常，未将脚本成功描述为零运行时异常；其与本轮性能尖峰的因果关系未证明。Shrine501 的新核心交接/完整终局、Reaper/Warrior 特殊资源、真实 rapid 工具成对连击、所有工具视觉/纹章切换、超过 6 颗并发及公网抖动均未完成本轮玩法验收。其余 17 个纯 FSM Boss 按用户决定留待按需扩展。未运行无关地图/任务/道具全套回归。

### 失败探针与修正

44B `hit-silk-28413` 的非攻击者增丝失败由 fixture 的 `silkHearts=2` 自动回丝干扰，现将隔离档 silkHearts 设为 0。`28409/28411/28412/28414/28415` 连续攻击拒绝保留：现场为 x=6.64 / y=9.94、Surface Idle、controlRelinquished=true、canInput=false；本机 animator replicaControlled=false，非副本接管本机动画。旧探针选取西侧水上 crawler，出刀后掉入原生水面状态。`Test-HitSilk` 改为中央安全区域候选、仅对未出刀的 readiness 拒绝做有界等待，失败保存 attack-refused.json，finally 清元数据和网络故障。44B `28416` 修正后完整通过；没有放宽伤害/资源断言或强行清除游戏状态。

相关规则分组本次 88 项通过：CombatFraming 17、MotionHistory 8、ProjectileLifecycle 17、EncounterFrames 14、WorldCombat 32。Test-DevTools -WithGameAssets 已通过；新增/修改 PowerShell 另做语法检查。全套回归按用户要求另行统一安排。

44B Library 补验：host `library-28410-aae236e1`、guest `library-28410-37454eef`。控制器 3 原生入场、独立路由、波次/原生结算及双方物理战斗门出口通过；控制器 4 保持独立，完整 Acolyte 玩法仍引用协议 39 的独立用例。门外竞技场 fixture，不代表 left2 全探索路线。host 前 10s trace 中 Pilgrim 04 有 73 新样本 / 190 帧，183 移动帧中 110 帧在包间；Pilgrim 02 为 103 样本 / 269 帧，194 移动帧中 115 帧在包间，动画时钟连续。该窗口 EncounterPose 1825 次序列化，NativeBytes=0；独立 EncounterCheckpoint 133 次 / 304928 bytes，NativeBytes=285111。host Capture 均值 2.385ms / 峰值 11.203ms、Tick 均值 0.635ms / 峰值 47.474ms；guest Capture 3.051ms / 12.886ms、Tick 1.071ms / 64.236ms。完整 trace 保存时已过约 47s，采样本身只覆盖最初 10s。没有把当前构建控制器 3 通过描述成控制器 4 或 Library 交接新验通过。

最后的目录检查修正了测试自身的旧假设：57 是非专用 BattleScene 数量，唯一 wire ID 检查还应包含 Cog500/Shrine501。断言现比较全部目录长度，发现真实重复仍会失败；CombatCoverage 65 项通过。加上上列 88 项，本轮相关规则合计 153 项通过。未运行其他规则组。版权记录采用参考仓库声明：Copyright (c) 2026 HollowConnect contributors；HKMP 上游保留 Extremelyd1/HKMP 及其贡献者的原版权/许可。


## 协议 45：三项性能优化（2026-12-02）

高频紧凑包、玩家动画变化检测和同步恢复批次缓存已实施。独立测量窗口修正了旧累计计数与 trace 时长混用的问题。相同 Tut_02 约 3 秒样本中，1484 次 WorldPose 字节由 349372 降至 178030，host 玩家表现由 83 次降至 9 次；首轮 Cog 交接 Tick 峰值 941.247→196.534 ms，最终构建复验 221.270 ms，仍保留尖峰优化待办。

最终构建 588 项规则、双端 Cog 原生进场/迟入/针击/二阶段交接及远端玩家动画通过。首轮 Finish 原地板出口脚本超时，补验双方西侧 Hang_07 原生出口通过；两项结论分别保留。7 个并发 Glob 活跃根对象为该投射物族的样本，不代表全游戏验收。完整构建身份、失败记录、日志错误和范围见 [性能优化记录](COMBAT-PERFORMANCE-20261202.md) 与 [机器清单](combat-performance-verification-20261202.json)。

## 2026-12-02 综合测试前收尾复验

固定候选、机器记录和当前范围均已收口。插件 `6025DD925CE33358C02832CAD8BCA64E88CE59169F7CE5573286DE89332E01E0`、harness `9AB18F9D88FBF0F78A4F96666766BE83BB00C2767BB324AD2EA555DA3BD475D5`。Cog 原生二阶段交接/终局/完成早于入场及双端原地板出口到 Cog_04 全部定向通过；Shrine501 核心交接/重连/假死续战/双方三 Bind/原生授予及 Memory 到达通过，已完成档原生重访的左右门和 right1 到 Belltown_06 另行通过。NativeFsmCheckpoint 索引与代理枚举优化保留引用、生命周期及权威提升语义；精确已退役对象依赖和转场卸载帧观测问题一并修复。

9 套规则统一日常入口，1,677 条断言通过；65 个 PS 语法、Test-DevTools -WithGameAssets、WITH_SSMP 构建/插件启动与无 SSMP 插件构建通过。SceneIndex/Restore/Tick 同口径最终测量 6.927 / 36.933 / 134.007ms，性能和连接/退出日志仍有记录风险。灵活索敌已有实现和独立证据，后续只做综合回归；其他 17 个纯 FSM Boss 主动延期。未将本节扩为全游戏、所有分支、所有工具或公网验收。
