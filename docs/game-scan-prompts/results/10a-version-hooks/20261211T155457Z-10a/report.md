# 10a-version-hooks · 游戏版本和联机挂钩差异 扫描报告

- run-id：`20261211T155457Z-10a`
- 扫描时间（UTC）：2026-12-11T15:54:57Z ～ 2026-12-11T16:19Z（命令逐条时间见 result.json）
- 范围：纯静态扫描；运行时未执行（runtime_status=not_run）
- 本轮仓库资料/脚本身份：仓库提交 `5e38b594d7a8a265849d02bd5acc84e0e46a855b`；关键源码与工具哈希见 result.json 的 `repository_inputs`；`SilkConnect.dll` Release 构建（诊断用，非源码证据）SHA-256 `F2814011A924216C6EB7D1A80F66B3BDAF5DE5AB7FCDF8FDB7645A7CC96938C7`
- result.json：`docs/game-scan-prompts/results/10a-version-hooks/20261211T155457Z-10a/result.json`
- raw 目录（本地、Git 忽略）：`artifacts/game-scans/10a-version-hooks/20261211T155457Z-10a/`

## 目标与输入身份

| | 旧版基线（baseline_target） | 新版目标（target） |
| --- | --- | --- |
| 安装路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` |
| BuildMetadata revision | `30000` | `33339` |
| Application.version（PlayerSettings 序列化值） | `1.0.30000` | `1.1.33339` |
| Steam build | `22479045`（来自 `scripts/game-target.json`；测试副本无 appmanifest，未实测） | `27278562`（实测 `appmanifest_1030300.acf`） |
| Unity | `6000.0.50f1-uum-100966-branch1`（UnityPy 读取 globalgamemanagers） | `6000.0.61f1`（同法） |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` |
| 与 `scripts/game-target.json` 匹配 | 是（baseline_match=true） | 否（baseline_match=false） |

版本证据：`10a:e0001`～`10a:e0004`。`Application.version` 是从 `globalgamemanagers` 的 PlayerSettings 原始字符串推导的，未启动游戏读取运行时值（见 U01）。

依赖/资产观察：

- `PlayMaker.dll` 两版 MVID 相同：`46c7fbba-a3a1-440d-8ba5-3ce9dd09b77b`（`10a:e0080`）。
- `TeamCherry.NestedFadeGroup.dll` MVID 变化：`6cef8212-b623-4b78-af33-e1a47c387d53` → `795011bb-43bc-4515-bc66-3b510339f355`，但 `FadeNestedFadeGroup` V1–V3、`NestedFadeGroupBase.FadeTo` 等被引用 API 签名相同（`10a:e0081`）。
- 本机 SSMP.dll 样本 MVID `fe22fb50-e31d-4908-b219-74ddb9b086d0`、版本 `0.3.1.0`，与插件 MVID 门控一致（`10a:e0082`）。
- 场景 bundle 实测：旧 590、新 662；集合差为新增 72 = `bay_*` 71 个 + `cinematic_submarine_travel` 1 个，移除 0（无其它非 bay 新增；`10a:e0094`）。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| Harmony/直接调用挂点（`Patch()` 源码调用点） | 180 | 180 | 0 | 0 | 目标均可回溯；部分为动态循环目标，只验证到方法名/类型层 |
| Transpiler 定义 | 15 | 15 | 0 | 0 | 关键 8 组逐条重放 IL 断言；整程序集扫描类为动态 |
| 版本门控与依赖检查位置 | 18 | 18 | 0 | 0 | 含 Application.version、MVID、SSMP、TypeByName、资产布局 |
| 事件/委托订阅 | 15 | 15 | 0 | 0 | 事件字段均存在；Unity 场景事件按 API 稳定性判断 |
| 反射驱动的扫描组 | 15 | 12 | 0 | 3 | NativeBodyLease、ReplicaPresentation、WorldCombat 原生生命周期为运行时动态集合 |
| **合计** | **243** | **240** | **0** | **3** | `complete=false`；records_emitted=67（hooks.csv 49 行 + gates.csv 18 行，按目标/模块聚合） |

候选枚举方法：私有源码扫描器提取 180 个 `.Patch(...)` 调用点、15 个 `IEnumerable<CodeInstruction>`/`CodeInstruction[]` 方法、15 个游戏侧事件订阅；再解析字面量目标与变量目标，生成 428 条类型/成员/IL 查询，对两版 `Assembly-CSharp.dll` 执行，并对 `PlayMaker.dll`、`TeamCherry.NestedFadeGroup.dll`、Harmony 等外部程序集做补充核对。未纳入：完整类型/成员 diff、DLC 场景对象普查、运行期 Harmony 应用结果。

派生表 `docs/game-scan-prompts/results/10a-version-hooks/20261211T155457Z-10a/call-sites.csv` 逐条展开全部 180 个 Patch 调用点（A-S001–A-S180，一条调用点一行）：73 条 `parser_status=resolved`，107 条 `parser_status=unresolved`（`resolution=dynamic`）逐条保留 `target_expr`，并在可解析时补 `target_type`/`target_member`；168 条已映射到 `hooks.csv` 的 `H-xxx`（其中 10 条已解析直挂点新增 H-055–H-064 逐目标行，A-S154 归入 H-030），12 条 SSMP/UI 动态目标保留空 `hook_stable_id` 并在 `notes` 写明原因。该表是 hooks.csv 聚合行的明细展开，不改变 hooks.csv 的聚合口径或主覆盖计数。

## 已确认事实与证据

### 1. 版本门控与影响面（critical）

`src/SilkConnect/Room/RoomPlugin.cs:37-38`：

```csharp
Application.version == "1.0.30000" &&
typeof(HealthManager).Module.ModuleVersionId == new Guid("d16b7df8-836a-4f56-9471-1c32983a4eee")
```

- 旧版：`1.0.30000` + `d16b7df8…` → true。
- 新版：序列化 bundleVersion `1.1.33339` + 程序集 MVID `d09c5986…` → 两个条件同时为 false（`10a:e0004`、`10a:e0010`）。
- `RoomClient.Initialize`（`RoomPlugin.cs:255-273`）在 false 时跳过 `CombatRuntime`、`ProgressRuntime`、`TeammateMapService`、`TeammateTeleportRuntime`、`SaveJoinConfirmation`、`DisconnectReturn`，但仍注册消息通道/命令并设置兼容性提示。新版可连上 SSMP，却没有战斗/进度/传送/选档确认/断线返回（`10a:e0097`）。
- `RescueClient.InstallPatches`（`RescueClient.cs:242-246`）在 false 时直接 return，`HeroController.TakeDamage/Die`、`CameraController.LateUpdate`、`HealthManager.SendDeathEvent`、`EnemyDeathEffects.ReceiveDeathEvent`、`RelinquishControl/RegainControl`、`BattleScene.Awake` 全部不挂钩（`10a:e0097`）。
- 反过来，Scaling/Spectate/Targeting/Visuals/Ux/Skins 没有游戏版本门控，会在新版继续安装各自挂钩（见“静态推导”）。

### 2. DeferredNativeGc（`10a:e0011`、`10a:e0012`）

- `DeferredNativeGc.Install` 先比较 `typeof(GCManager).Module.ModuleVersionId` 与 `ReviewedGame = d16b7df8…`；新版不匹配，返回 null，不 patch。
- 反射目标全部存在且签名相同：`GCManager.ForceCollect(bool,bool)`、`HandleGCStutter()`、私有字段 `pauseGCAttempts`、`SceneLoad.SceneLoadInfo`、`GameManager.SceneTransitionBegan`、`GameManager.screenFader_fsm`（属性）、`GCManager.HeapUsageThreshold`。
- `GCManager.Update` 两版 IL 逐条相同（39 条指令，old token `0x060043FE` / new `0x06004860`），`GuardAutoBranch` 依赖的模式（`ldc.i4.1`、`ldc.i4.0`、`ForceCollect`、`HandleGCStutter`、末尾 `ret`）在新版仍成立。因此新版只是被 MVID 门控挡住，而不是 IL 失配。

### 3. HeroController.TakeDamage / Die（`10a:e0020`、`10a:e0021`、`10a:e0022`）

| 项 | 旧版 | 新版 |
| --- | --- | --- |
| TakeDamage 签名 | `Void TakeDamage(GameObject, CollisionSide, Int32, HazardType, DamagePropertyFlags)`，public，token `0x06000E07` | 同前五参 + 可选 `Boolean playWoundAudio`，public，token `0x06000F2B` |
| TakeDamage IL | 1060 条；19 个 `stfld` | 1096 条；同样 19 个字段写入，新增 `UseLavaBell`、`StatusVignette.AddTempStatus`、`ApplyDeepPearl` 调用 |
| Die 签名 | `IEnumerator Die(Boolean nonLethal, Boolean frostDeath)`，private，token `0x06000EE1` | `IEnumerator Die(Boolean nonLethal, HeroController/DeathTypes deathTypes)`，private，token `0x06001013`；嵌套枚举 `Normal/Frost/Salt` |
| Die 迭代器 | `<Die>d__1101.MoveNext` 462 条 | `<Die>d__1201.MoveNext` 499 条；保留 `cState.dead`、`isFrostDeath`、`PlayerData` 尸体/复活/geo/silk 写入，新增 `pendingCocoonMoneyPool`、`saltAmount`，`GetHeroDeathPrefab` 改收 `DeathTypes` |

后果：`RescueClient` 和 `SpectateRuntime` 都用显式类型数组查找旧签名，新版本返回 null 并**静默跳过**补丁。Release 插件中已编译的 5 参 `HeroController.TakeDamage` MemberRef（`0x0A000553`）在新程序集上无法绑定（`10a:e0070`）。Rescue 受 SupportedGameBuild 门控；Spectate 不受门控，风险更高。

### 4. HealthManager 受击/死亡路径（`10a:e0030`～`10a:e0033`、`10a:e0060`）

- `TakeDamage(HitInstance)`：两版均 private，签名同；旧 1043 / 新 1068 条指令。两版都恰好 3 次 `stfld HealthManager.hp`（旧 `IL_0AD8/0AFD/0B15`，新 `IL_0AF0/0B15/0B2D`），`NativeDamageCapture.Transpile` 的 `count == 3` 断言仍满足。
- 新版新增 `HazardRespawnRestore.EnableRestore()` 调用，以及 FSM 事件 `DEALT NONLETHAL DAMAGE`、`DEALT LETHAL DAMAGE`；原有 `EXTRACT / TOOK HEAVY DAMAGE / HIT / HIT LANDED / DEALT ACTUAL DAMAGE / TOOK DAMAGE / SING DURATION END / WEAK HIT / TOOK SPELL DAMAGE / TOOK EXPLOSION DAMAGE` 均保留。
- `Die` 三个 public 重载签名不变（old `0x06001ACF–0x06001AD1`，new `0x06001CD0–0x06001CD2`）；主 8 参 `Die` 392→402 条，`ZERO HP / LAVA DEATH / FATAL DAMAGE / KILLED`、`AverageShake`、`SendDeathEvent()`、`EnemyDeathEffects.ReceiveDeathEvent(9 参)` 均保留；新增 `TagDamageTaker.ClearTagDamage()`。
- `OnEnable`（16 条）与 `OnDisable`（8 条）两版逐条相同。
- `HealthManager.Invincible(HitInstance)` 两版均 394 条；`IsolateBlockedHit` 断言在旧/新均为 11 次调用（8×`SendEventToGameObject` + `RecoilByDirection` + `RecoilLeft` + `RecoilRight`）和 4 次状态字段写入。
- `EnemyDeathEffects.ReceiveDeathEvent`：9 参重载两版都在（old token `0x060019D4`，new `0x06001BD1`），新版新增 6 参重载 `0x06001BD0`；9 参方法体内 `EmitEffects` 调用次数两版均为 1。

### 5. RecycleResetHandler.Add（`10a:e0040`、`10a:e0041`）

- 旧：`Add(GameObject, Action)` `0x06003060` 与 `Add(GameObject, Action<GameObject>)` `0x06003062`。
- 新：`Add(GameObject, Action)` `0x060033E5` 保留；第二个重载改为 `Add(GameObject, Action<GameObject,Object>, Object)` `0x060033E7`。
- 原生调用者迁移：`SpawnRepeatingSmart.DoSpawn`、`BlackThreadState.HandleDamagerSpawn`、`SpawnRandomObjectsRadialRandom.OnEnter` 改用新三参重载；`AudioEvent`、`BloodSpawner`、`HealthManager.TakeDamage` 等仍调用 `Action` 重载（`-Callers` 查询同时匹配 `Add`/`AddTempAction`，旧 29 条、新 30 条；新增 `ActiveCorpse.PlayVoice`）。
- 副作用：`Add` → `Extensions.AddComponentIfNotPresent<RecycleResetHandler>(go)` → `AddTempAction`；`OnDisable` 调 `OnPreRecycle`，后者依次执行并清空 `resetActions`，再以 GameObject 为参数执行并清空 `resetSelfActions`。新版 `resetSelfActions` 元素类型变为 `ValueTuple<Action<GameObject,Object>,object>`。
- `GlobProjectiles.HoldProbeShot`（`GlobProjectiles.cs:389`）的源码调用绑定 `Action<GameObject>` 重载；Release 插件 MemberRef `0x0A000DE4` 指向该已移除重载。新版若执行此路径会 `MissingMethodException`；源码对新程序集也无法直接编译通过。

### 6. CollectableUIMsg（`10a:e0050`、`10a:e0051`）

- 旧：`Spawn(ICollectableUIMsgItem, CollectableUIMsg, Boolean)` `0x0600115E`，另有 `Spawn(item, Color, CollectableUIMsg, bool)`；`Replace`/`ReplaceDelayed` 在 `CollectableUIMsg` 上。
- 新：`Spawn(ICollectableUIMsgItem, UIMsgPopupBaseBase, Boolean)` `0x060012CB`；替换 API 移到 `UIMsgPopupBaseBase`（新增 `replaceBurstEffect`、`replaceRoutine`、抽象 `SortingOrder`/`End`、`Replace`、`ReplaceDelayed`、`DoReplacingEffects`、`ReplacePosition`）；`CollectableUIMsg` 新增 `iconInitialScale` 与 `Awake`。
- `ICollectableUIMsgItem` 四个成员两版相同；`UIMsgPopupBase`2 的 `DisplayingItem` 属性两版都在。
- `ProgressRuntime.ShowNextPopup`（`ProgressRuntime.cs:1069`）的 Release MemberRef `0x0A000B24` 指向旧 `Spawn` 签名，新版不可绑定。ProgressRuntime 受 SupportedGameBuild 门控。

## 与现有实现的差异

1. **版本门控范围不一致。** Room/Rescue 有严格双条件门控；Scaling/Spectate/Targeting/Visuals/Ux/Skins 没有任何游戏版本判断。新版上会出现“部分插件完全工作、部分静默退化”的组合。
2. **Spectate 的伤害/死亡拦截会静默缺失。** `SpectateRuntime.Install` 对 `TakeDamage(5 参)` 和 `Die(bool,bool)` 的查找返回 null，仅跳过；`RegainControl`、`CanInput`、`CameraController.LateUpdate` 仍会挂钩。观战期间的真实受击/死亡语义未改变。
3. **Rescue 的 native 部分整体关闭。** 由于 SupportedGameBuild=false，救援茧、死亡上下文、镜头接管、Boss 胜利救起等挂点都不安装；Rescue 网络层是否仍对外表现为可用，需要运行期确认（U06）。
4. **编译期兼容性。** 当前 Release 插件对旧程序集编译，至少 3 个 MemberRef 在新版不存在：`RecycleResetHandler.Add(GameObject,Action<GameObject>)`、`CollectableUIMsg.Spawn(...,CollectableUIMsg,bool)`、`HeroController.TakeDamage(5 参)`。这些调用点多数位于被门控的 Combat/Progress 内，但重编译/移植时必须先改调用点。
5. **反射目标仍存在。** DeferredNativeGc、BossStageSync、BossOutcomeSync、SharedItemProgress、PlayerMotion、DynamicHealthRuntime、RapidAttackIsolation、Targeting 等使用的私有字段/类型/方法在新版均可解析；没有发现“目标类型整体消失”的挂钩。
6. **依赖程序集差异。** PlayMaker.dll 完全相同；NestedFadeGroup.dll MVID 变化但被引用 API 未变。SSMP 是插件依赖，未随游戏构建更新。

## 静态推导与假设

- **推导 D1：** 新版 `Application.version` 为 `1.1.33339`。依据是 PlayerSettings 序列化字符串（与旧版 `1.0.30000` 同位置、同格式）。运行时值未实测（U01）。
- **推导 D2：** 新版上所有 `SupportedGameBuild` 分支均为 false。两个条件分别独立失败，不依赖对方。
- **推导 D3：** 由于 Combat/Progress/Rescue 的调用点被门控，H-006/H-012/H-013 的移除重载问题在新版默认不会触发；但只要放宽门控或移植，就会立即变成运行期/编译期错误。
- **推导 D4：** Transpiler 结构断言全部通过（hp 3 次、Invincible 11/4、EmitEffects 1 次、LocateImpact/Reaper/IsolateAttacker、GCManager.Update、CreateObject 模式）。这不等于 Harmony 已在运行时成功应用，也不覆盖新增 DLC 组件类型。
- **假设 H1：** 新版 DLC 的 chamber/场景脚本仍主要走同一套 `HealthManager`/`HeroController`。DLC 场景对象未在任务 A 普查（任务 B/E）。
- **未判定：** 整程序集反射扫描（NativeBodyLease、ReplicaPresentation、WorldCombat）在新版的最终 patch 集合与开销；新增 FSM 事件对 Boss 状态机的影响；SSMP 0.3.1 能否在新版加载。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| U01 | 新版运行时 `Application.version` 的精确字符串 | PlayerSettings 序列化 `1.1.33339`（e0004） | 未启动游戏 | 新版隔离客户端启动一次，读 `probe.start` 的 `game=` |
| U02 | 三个整程序集反射扫描在新版的实际 patch 集合/行为 | e0091、e0090 | 运行时动态枚举 | 新版记录 `nativePatches`/transpiled 方法计数并与旧版对照 |
| U03 | TakeDamage/Die 语义变化对救援/观战的真实影响 | e0020、e0021、e0022 | 未实机 | 新版最小 debug 插件记录一次受击、一次死亡 |
| U04 | 新增非致命/致命 FSM 事件与 ClearTagDamage 对 Boss 状态机的影响 | e0030、e0031 | 事件消费者在场景 FSM 中，未普查 | 代表性遭遇战中记录事件序列并与旧版对比 |
| U05 | 对新版程序集重新编译时的完整错误集 | e0040、e0050、e0070 | 未对新程序集编译 | 隔离输出目录用新版 Managed 编译一次，收集错误 |
| U06 | SSMP 0.3.1 是否能在新版加载/联机 | e0082、e0100 | 插件兼容性未测 | 新版仅装 SSMP 启动，检查 chainloader 日志 |
| U07 | NestedFadeGroup MVID 变化是否带来行为差异 | e0081 | 只核对了公共 API | 对 `FadeTo`/`OnEnter` 做两版 IL diff |
| U08 | 哪些 DLC 内容依赖被改的 Hero/Health/CollectableUIMsg 路径 | e0094 | 任务 A 不做场景普查 | 用任务 B/E 的 DLC 场景与对象清单求交 |
| U09 | 是否存在仅新增于新版程序集、或旧版独有的挂钩目标 | e0090 | 未做全量类型/成员 diff | 运行完整 Assembly-CSharp diff 后与 hooks.csv 求交 |

待决策：Q01（是否给未门控插件统一加 SupportedGameBuild 门控）、Q02（新版是适配支持还是维持仅旧版支持）。见 result.json 的 `policy_questions`。

## 待实机的最小场景

全部为 `not_run`，仅给后续功能开发使用：

| ID | 前置 | 原生入口 | 步骤 | 观察点 |
| --- | --- | --- | --- | --- |
| RC-01 | 新版安装 + BepInEx + ProbePlugin，隔离档 | 启动到标题 | 启动可见窗口，读 `probe.start` | `game=` 版本字符串、MVID、SupportedGameBuild=false 提示 |
| RC-02 | 旧版 Host + Release 插件 | `Tut_02` 普通怪 | 受一次击、救援房内一次致死 | 旧版基线 TakeDamage/Die 钩子与救援茧 |
| RC-03 | 新版 + 临时放宽门控的构建 | 原生普通怪击杀 | 原生伤害击杀一只怪 | hp 三次写入、新 FSM 事件、SendDeathEvent/尸体路径 |
| RC-04 | 新版 + Spectate 插件 | 观战队友时被击中 | `/watch` 后让敌人命中本地角色 | 缺失 TakeDamage/Die 钩子是否导致真实扣血/死亡 |
| RC-05 | 新版 + DeferredNativeGc 默认开启 | 场景切换 | 进出一次场景，查日志 | `[native-gc]` 是否因 MVID 跳过、GC 原生行为 |

## 可复现命令与原始输出

所有命令记录（UTC、参数数组、退出码、raw 路径）见 `result.json.commands`。主要脚本与输出：

- `artifacts/game-scans/10a-version-hooks/20261211T155457Z-10a/scripts/Verify-Identity.ps1` → `raw/identity.json`
- `.../scripts/Read-PlayerSettings.py`、`Read-PlayerSettings-Types.py` → `raw/playersettings-*.json`
- `.../scripts/Inspect-Assemblies.ps1` + `queries-priority-members.json`、`queries-priority-il.json`、`queries-priority-params.json`、`queries-all.json`、`queries-events-ui.json` → `raw/priority-*.json`、`raw/all-targets.json`、`raw/events-ui.json`
- `.../scripts/Inspect-ManagedTypes.ps1` + `managed-patterns.json` → `raw/managed-types-old.json`、`raw/managed-types-new.json`
- `.../scripts/Inspect-PluginRefs.ps1` → `raw/plugin-refs-release.json`
- `.../scripts/Extract-SourceHooks.py`、`Resolve-Targets.py`、`Build-QuerySet.py`、`Build-HooksCsv.py`、`Build-CallSitesCsv.py`、`Build-ResultJson.py` → `raw/source-hooks.json`、`raw/patch-targets*.json`、`hooks.csv`、`call-sites.csv`、`result.json`
- `docs/game-scan-prompts/results/10a-version-hooks/20261211T155457Z-10a/call-sites.csv`：180 行调用点明细（A-S001–A-S180；73 resolved / 107 unresolved-dynamic；168 行有 `hook_stable_id`，12 行空映射均在 `notes` 说明原因）
- `E:/projects/SilkConnect/scripts/Read-GameIL.ps1` 逐方法输出 → `raw/readgameil/*.txt|json`
- 场景 bundle 清单 → `raw/scene-bundles-old.txt`、`raw/scene-bundles-new.txt`

限制：`-Callers` 查询均 `truncated=false`；`Read-GameIL -Json` 未用于本任务的长查询。未修改任何游戏、存档、插件、生产源码或共享脚本；未执行 `git add`/`commit`。
