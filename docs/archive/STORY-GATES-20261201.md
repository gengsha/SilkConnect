# 潜水钟 / 丝涌（Silk Soar）跳过档恢复与五大故事门防护实现与验证记录（2026-12-01）

本记录对应 [TODO.md](TODO.md) 中“潜水钟 / 丝涌跳过档恢复 + 五大故事门防护”范围，严格隔离在 `src/SilkConnect/Progress/*`、`tests/ProgressRules/*` 与独立脚本/文档内，未改动 `Combat/*`、`Room/*`、`SilkConnect.TestHarness/*`、`SilkConnect.csproj`、`docs/TODO.md` 或 `docs/COOP-VERIFICATION.md`。

## 目标运行环境与构建身份

- 游戏版本：`Hollow Knight: Silksong` `1.0.30000`（Steam build `22479045`）
- Unity 版本：`6000.0.50f1-uum-100966-branch1`
- 目标程序集：`Assembly-CSharp.dll`（SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- 实测插件构建（`Release` + `WITH_SSMP`）：`SilkConnect.dll` SHA-256 `FB3052B24DCF4A2812D38DF8AFF104EBD47511DF8D3F17483FD9C2BCE71B5D1A`（MVID `06a83709-6a85-422b-a7ca-e122e3484f1f`）
- 实测探针构建（`Release`）：`SilkConnect.TestHarness.dll` SHA-256 `A51DF22A858088312BF6E99E195A80FF523C53EA8E13EE994E5E17CC35A9B88D`
- 非 SSMP 独立编译检查（`Release`，无 SSMP API）：0 警告、0 错误

## 实现清单与原生依据

基于静态扫描报告 [06-story-gates/report.md](game-scan-prompts/results/06-story-gates/20261130T161311Z-6a1f0d37/report.md)、原生 CIL（`PlayerData.OnBeforeSave`、`HeroSlabCapture.ApplyCaptured`、`GetPlayerDataBool`、`GetPlayerDataVariable`、`PlayerDataVariableTest`、`PlayerDataBoolTest`、`TestGameObjectActivator.Evaluate`、`DeactivateIfPlayerdataFalse/True.ForceEvaluate`、`PlayerDataCollectable.Get`、`CollectableItemStates.get_CollectedAmount`）及场景资产（`Dock_12`、`Room_Diving_Bell`、`Room_Diving_Bell_Abyss_Fixed`、`Abyss_08`、`Belltown_Shrine`、`collectableitems.bundle`、`fakecollectables.bundle`），实现以下模块：

1. **[StoryGateRules.cs](../src/SilkConnect/Progress/StoryGateRules.cs)**（纯 C# 规则引擎）：
   - **潜水钟 / 丝涌跳过档诊断（`DiagnoseDivingBell`）**：在不销毁 `player.hasSuperJump` 及既有共享回执的前提下，综合校验 `hasSuperJump`、`completedSuperJumpSequence`、`BallowMovedToDivingBell`、`BallowGivenKey`、`DockKey` 道具/回执、`Dock_12:Diving Bell Door`、`Room_Diving_Bell_Abyss:Wake Up Scene`、`diving_bell_door_breakable`、`BallowTalkedPostRepair`、`respawnMarkerName` 及主线任务完成态，区分 `NormalPreAbyss`、`NormalCompleted`、`SkippedByEarlySuperJump`（同时定位最早缺失阶段 `MissingBallowMove` -> `MissingDockKey` -> `MissingBellDoorUnlock` -> `MissingFirstDive` -> `MissingShrineAndEscape`）与 `InsufficientEvidence`（遇到矛盾证据如 `BallowTalkedPostRepair=true` / `Black Thread Pt3 Escape` 已完成 / `completedSuperJumpSequence=true` 但 `hasSuperJump=false` 时明确拒绝重定向并输出全部缺失/矛盾项）。
   - **钟镇圣殿 Needolin 跳过档诊断（`DiagnoseNeedolin`）**：识别 `hasNeedolin=true && spinnerDefeated=false && !The Threadspun Town` 的提前共享跳过档，矛盾态返回 `InsufficientEvidence` 并拒绝重定向。
   - **精确外科白名单（`ShouldRedirectFsmBool` 与 `ShouldRedirectSceneActivator`）**：仅对已验证的故事门 FSM 检查与非 FSM 场景激活器生效：
     - `Dock_12`：`Ballow Diving Bell NPC / Dialogue / Post Ver?`（`PlayerDataVariableTest`）与 `States`（`TestGameObjectActivator`，避免提前切到 `Repair` 并隐藏 `Standard`）
     - `Room_Diving_Bell` / `Room_Diving_Bell_Abyss_Fixed`：`Travel Sequence Control / Sequence / Going Down`（`GetPlayerDataVariable`）、`Gramaphone Interact / Dialogue / (Travel Dlg | Bench Dlg | First Post?)`、`Diving Bell Shielded`（`DeactivateIfPlayerdataFalse`）
     - `Abyss_08`：`weaver_spire_base control / Control / Idle`（`GetPlayerDataBool`，防止父物体在帧 2 因 `hasSuperJump=true && respawnScene!=Abyss_08` 自失活整个尖塔与神龛）、`Shrine Weaver Ability / Inspection / Collected Check`（`PlayerDataBoolTest`）、`Audio Loop Weaver Atmos`（`DeactivateIfPlayerdataTrue`）
     - `Belltown_Shrine`：`Boss Scene / Control / Has Needolin?`（`PlayerDataVariableTest`）
   - **石板狱防护（`IsSlabRemoteApplyBlocked` 与 `IsSlabSaveUnsafe`）**：
     - 远程发放延迟门控：记忆场景、`IsCurrentCrestTemp`、`CurrentCrestID` 为 `Cloakless` 或 `Cursed`、`Slab_16` 夺回披风战未完成且 `PreviousCrestID == "Cloakless"`、`disableSaveQuit`、`disableInventory`。
     - 存盘安全门控：阻止在 `IsCurrentCrestTemp`、`disableSaveQuit` 或 `Slab_16` 战中（`!slab_cloak_battle_completed && CurrentCrestID != "Cloakless" && PreviousCrestID == "Cloakless"`）触发 `GameManager.SaveGame()`，避免命中原生 `PlayerData.OnBeforeSave()` 的纹章互换逻辑将大黄蜂切回 `Cloakless`。
   - **第三幕 / 摇篮只读一致性诊断（`DiagnoseAct3Warnings`）**与 **全局禁止直接远程写入清单（`ForbiddenDirectRemoteFlags`）**：确保 `hasSuperJump`、`hasNeedolin`、`HasMelody*`、`UnlockedMelodyLift`、`soulSnareReady`、`blackThreadWorld`、`defeatedBellBeast`、`defeatedLastJudge`、`CaravanTroupeLocation`、`slab_cloak_battle_completed` 等关键故事门标记不被非门控远程同步直接改写。
2. **[StoryGateGuard.cs](../src/SilkConnect/Progress/StoryGateGuard.cs)**（运行时 Harmony 守卫）：
   - 挂载 7 处精确前缀：`GetPlayerDataBool.OnEnter`、`GetPlayerDataVariable.OnEnter`、`PlayerDataVariableTest.OnEnter`、`PlayerDataBoolTest.OnEnter`、`TestGameObjectActivator.Evaluate`、`DeactivateIfPlayerdataFalse.ForceEvaluate`、`DeactivateIfPlayerdataTrue.ForceEvaluate`。
   - 在 `ObserveSave` 中按存档槽去重输出 `storyGate.divingBell`、`storyGate.needolin` 与 `storyGate.act3Diagnostic` 结构化诊断日志；重定向生效时输出 `storyGate.redirect` 审计日志，**不改动 `PlayerData.hasSuperJump` 或 `PlayerData.hasNeedolin` 本身**。
3. **[SlabKeyProgress.cs](../src/SilkConnect/Progress/SlabKeyProgress.cs)**（三把独立石板钥匙同步）：
   - 原生 `Slab Key`（`CollectableItemStates`）为钥匙串视图，其数量动态派生自 `HasSlabKeyA`（怠惰之钥）、`HasSlabKeyB`（异端之钥）、`HasSlabKeyC`（叛教之钥）三项布尔。
   - 通过 Addressables 加载三份原生 `PlayerDataCollectable` 资产（`Assets/Data Assets/Collectables/Fake Collectables/Slab Key A/B/C.asset`），分别以独立 `ProgressId`（`580..582`）同步、写入 `SilkConnect / SlabKey/<Id>` 回执、递增 `CollectableItemManager` 版本号并弹出对应原生中文名称与图标（`I_slab_key`、`I_slab_key_gold`、`I_slab_key_brass`）；受 `StoryGateGuard.CanApplyRemote` 保护，被俘期间自动延迟并在脱困后补发。
4. **[ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs)** 与 **[ProgressRuntime.cs](../src/SilkConnect/Progress/ProgressRuntime.cs)**（含 **[SharedItemProgress.cs](../src/SilkConnect/Progress/SharedItemProgress.cs)**、**[UnlockProgress.cs](../src/SilkConnect/Progress/UnlockProgress.cs)**、**[FragmentProgress.cs](../src/SilkConnect/Progress/FragmentProgress.cs)**）：
   - 在枚举末尾追加 6 个稳定 ID：`SlabKeyA = 580`、`SlabKeyB = 581`、`SlabKeyC = 582`、`MelodyArchitect = 583`、`MelodyConductor = 584`、`MelodyLibrarian = 585`。
   - 将三旋律注册为**仅同步资格回执**的 `GatedAbilities`（`Under_17/MelodyArchitectEligibility`、`Hang_12/MelodyConductorEligibility`、`Library_08/MelodyLibrarianEligibility`），绝不提前设置 `HasMelody*` 或 `UnlockedMelodyLift`。
   - 将所有远程进度发放与 `ProgressRuntime.CanSave` / `TryCommitDeferredPurchase` 统一接入 `StoryGateGuard.CanApplyRemote` / `CanSaveProgress`。

## 验证结果

### 1. 单元测试（`ProgressRules`）

命令：`dotnet run --project tests/ProgressRules/ProgressRules.csproj -c Release`

- 结果：**340 项断言全部通过**（覆盖 6 个新 ID 唯一性与注册、三把石板钥匙与三旋律分类、`ForbiddenDirectRemoteFlags` 不变量、潜水钟各阶段与矛盾态诊断、Needolin 诊断、FSM/场景激活器白名单正反用例、石板狱俘获与 `Slab_16` 战中防 `OnBeforeSave` 互换规则、第三幕诊断及 `ProgressLedger` 合并去重）。

### 2. 隔离双端实机联机回归（`scripts/Test-StoryGates.ps1`）

- 测试脚本：[Test-StoryGates.ps1](../scripts/Test-StoryGates.ps1)（已通过 `scripts/Test-ScriptSyntax.ps1` 语法检查）
- 运行证据：[report.json](../artifacts/story-gates/20261201-160750-019-8dfc2a27/report.json)（`status = "passed"`，独立端口 `60710`，隔离档位 `sgate-a` 槽 1 与 `sgate-b` 槽 2，窗口隐藏且静音）
- 保存日志：[host-bepinex.log](../artifacts/story-gates/20261201-160750-019-8dfc2a27/host-bepinex.log)、[guest-rejoin-bepinex.log](../artifacts/story-gates/20261201-160750-019-8dfc2a27/guest-rejoin-bepinex.log)（两端 SilkConnect 警告与错误均为 `0`）

通过的 6 项实机场景：

1. **提前 `hasSuperJump` 跳过档诊断与 `Dock_12` + `Abyss_08` 实机重定向**：客机处于 `hasSuperJump=true, completedSuperJumpSequence=false` 时，诊断日志准确报出 `status=SkippedByEarlySuperJump earliestMissing=MissingBellDoorUnlock redirect=True`；进入 `Dock_12` 时 `TestGameObjectActivator(States)` 重定向生效（`Standard` 保持激活、`Repair` 保持关闭）；进入 `Abyss_08` 时 `GetPlayerDataBool(weaver_spire_base control / Idle)` 与 `PlayerDataBoolTest(Shrine Weaver Ability / Collected Check)` 双双重定向生效，尖塔父物体与丝涌神龛均保持激活且停留在 `Idle`（未被跳过到 `Ability Collected`），同时客机 `player.hasSuperJump == True` 完整保留。
2. **矛盾潜水钟存档拒绝重定向（`InsufficientEvidence`）**：客机同时具备 `hasSuperJump=true`、`completedSuperJumpSequence=false`、`BallowTalkedPostRepair=true` 时，诊断报出 `status=InsufficientEvidence redirect=False` 与具体矛盾字段；再次进入 `Dock_12` 时新增重定向计数为 `0` 且 `Repair` 状态保持不被强行改写。
3. **三把石板钥匙独立同步与原生弹窗**：房主解锁 `Key of the Indolent` 与 `Key of the Apostate` 后，客机独立提交 `SlabKeyA`（弹窗 `"怠惰之钥"`、`I_slab_key`）与 `SlabKeyC`（弹窗 `"叛教之钥"`、`I_slab_key_brass`），`HasSlabKeyB` 保持 `False`，回执 `SilkConnect:SlabKey/SlabKeyA`、`SlabKeyC` 落盘。
4. **石板狱 `Cloakless` 延迟发放与 `Slab_16` 战中 `OnBeforeSave` 防护**：客机处于 `Cloakless` 被俘态时，房主解锁的 `SlabKeyB`、`MapAbyss`、`ToolCompass` 全部被延迟且俘获前已持有的 `SlabKeyA/C` 完好；切入 `Slab_16` 夺回战态（`CurrentCrestID=Hunter, PreviousCrestID=Cloakless, slab_cloak_battle_completed=false`）期间，客机纹章保持 `Hunter` 未被 `OnBeforeSave` 换回 `Cloakless` 且远程发放继续延迟；标记 `slab_cloak_battle_completed=true` 后，三项延迟进度全部补发并弹出 `SlabKeyB`（`"异端之钥"`、`I_slab_key_gold`）。
5. **三旋律 / Needolin / SilkSoar 资格回执隔离与故事门保护**：房主同时拥有三旋律、旋律电梯、Needolin、SilkSoar、`defeatedBellBeast`、`soulSnareReady`、`blackThreadWorld` 后，客机仅写入 5 项资格回执（`MelodyArchitect/Conductor/Librarian`、`Needolin`、`SilkSoar`），所有 9 项原生故事门标记均严格保持 `False`。
6. **客机保存、重启、读档、重连幂等**：客机重启读档并重新入房后，三把石板钥匙及回执、资格回执全部持久化，原生门控标记维持 `False`，重连后重复弹窗计数为 `0`，双端 `SilkConnect` 警告/错误均为 `0`。

## 未验证边界（仍需实机整段流程验收）

- 本次实机自动化覆盖了上述 6 组关键状态、场景激活器与 FSM 分支实测，尚未替代人工/自动化跑完完整物理路线：潜水钟实乘下潜与深渊逃生平台跳跃全流程、被看守捕获进笼动画与 `Slab_16` 实战击杀、钟镇圣殿 `Widow` 实战后接取 Needolin 任务、三旋律演出及发条电梯启动、摇篮第三幕转幕演出。
