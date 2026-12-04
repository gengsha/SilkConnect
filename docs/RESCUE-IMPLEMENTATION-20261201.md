# 死亡、救援、复活与团灭（`SilkConnect.Rescue`）实现、溯源与验证记录（2026-12-01）

本记录对应 [TODO.md](TODO.md) 中“死亡、救援、复活与团灭”独立大模块，严格隔离在 `src/SilkConnect/Rescue/*`、`tests/RescueRules/*`、`scripts/Test-Rescue.ps1` 与本文档内，未改动 `Combat/*`、`Room/*`、`Progress/*`、`SilkConnect.TestHarness/*`、`SilkConnect.csproj`、`docs/TODO.md` 或 `docs/COOP-VERIFICATION.md`。

## 目标运行环境与构建身份

- 游戏版本：`Hollow Knight: Silksong` `1.0.30000`（Steam build `22479045`）
- Unity 版本：`6000.0.50f1-uum-100966-branch1`
- 目标程序集：`Assembly-CSharp.dll`（SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- BepInEx：`5.4.22.0`（SHA-256 `2674D3AECF3097BEE817ABE7E8BBCC42BF583DF51402069D5FCD4FBED55017CE`）
- SSMP：SHA-256 `AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8`
- 实测插件构建（`Release` + `WITH_SSMP`）：`SilkConnect.dll` SHA-256 `340A15EF107954119856F2CA2DD95EF5A615EBF5CA79B9EF076ACF8EA570A480`（MVID `c89e34ba-c838-4a04-9fe0-0272e4f9fca1`）
- 实测探针构建（`Release`）：`SilkConnect.TestHarness.dll` SHA-256 `301FD5125AEC60B888B0A2F64089A12F0CA35FF310359B69FB60DCB2C36B84EB`
- 非 SSMP 独立编译检查（`Release`，无 SSMP API）：0 警告、0 错误

## 设计溯源与许可记录

- 架构与状态机设计参考同级仓库 `E:/projects/hollowConnect`（基线 tag `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，许可 `GPL-3.0-only`），按《丝之歌》原生接口完全重写适配，文件级溯源如下（各源码文件顶部均已保留来源与许可注释）：
  - [RescueModels.cs](../src/SilkConnect/Rescue/RescueModels.cs) ← `HollowConnect.Core/Party.cs`、`EntryProtectionWindow.cs`、`HollowConnect/RescueOptions.cs`
  - [RescueParty.cs](../src/SilkConnect/Rescue/RescueParty.cs) ← `HollowConnect.Core/Party.cs`、`RescueRules.cs`、`RescueAnchor.cs`
  - [BossVictoryRecovery.cs](../src/SilkConnect/Rescue/BossVictoryRecovery.cs) ← `HollowConnect.Core/BossVictoryRecovery.cs`
  - [RescuePacket.cs](../src/SilkConnect/Rescue/RescuePacket.cs) ← `HollowConnect/Wire.cs`（适配至 SSMP `IPacketData` 独立附加频道 `SilkConnectRescue` v1）
  - [RescueServer.cs](../src/SilkConnect/Rescue/RescueServer.cs) ← `HollowConnect/CoopServerAddon.cs`
  - [RescueClient.cs](../src/SilkConnect/Rescue/RescueClient.cs) ← `HollowConnect/CoopRuntime.cs`、`RescueOptions.cs`、`BossVictoryRescue.cs`
  - [RescueCocoonService.cs](../src/SilkConnect/Rescue/RescueCocoonService.cs) ← `HollowConnect/ShadeService.cs`、`RescueFeedback.cs`
  - [RescuePlacement.cs](../src/SilkConnect/Rescue/RescuePlacement.cs) ← `HollowConnect/StoryRescuePlacement.cs`
  - [PersonalDeathContext.cs](../src/SilkConnect/Rescue/PersonalDeathContext.cs) ← `HollowConnect/PersonalDeath.cs`
  - [RescueVisualHide.cs](../src/SilkConnect/Rescue/RescueVisualHide.cs) ← `HollowConnect/PlayerVisualHide.cs`
- 《丝之歌》原生接口依据静态扫描报告 [07-death-rescue-primitives/report.md](game-scan-prompts/results/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/report.md) 及 CIL 核验（`HeroController.TakeDamage`、`Die`、`DieFromHazard`、`Respawn`、`FinishedEnteringScene`、`RelinquishControl`、`RegainControl`、`AcceptInput`、`IgnoreInput`、`AddHealth`、`AddSilk`、`DamageEnemies.DoDamage/OnTriggerEnter2D`、`HitTaker.GetHitResponders`、`NailSlash.StartSlash/OnAnimationEventTriggered`）。

## 核心实现清单与《丝之歌》原生差异对齐

1. **独立插件与零耦合网络频道（[RescuePlugin.cs](../src/SilkConnect/Rescue/RescuePlugin.cs)、[RescuePacket.cs](../src/SilkConnect/Rescue/RescuePacket.cs)）**：
   - 独立 BepInEx 入口 `org.silkconnect.rescue`（依赖 `ssmp`），独立注册 `SilkConnectRescue`（v1）客户端与服务端 Addon（不可靠 `Presence` + 可靠 `Event` 频道）。
   - 默认房主配置对齐 `hollowConnect v0.3.3`：`Enabled=true`、`Limit=0`（不限次，支持 `0/1/2/3/5/10`）、`BossVictoryRescue=true`、`DeathSpectate=false`、`EntryInvulnerability=true`（1.5s）、`AbandonKey=F6`；提供 `/screscue [status|giveup|next]` 客户端命令（测试探针子命令仅在 `--silkconnect-room-test` 启用）。
2. **纯 C# 规则引擎（[RescueModels.cs](../src/SilkConnect/Rescue/RescueModels.cs)、[RescueParty.cs](../src/SilkConnect/Rescue/RescueParty.cs)、[BossVictoryRecovery.cs](../src/SilkConnect/Rescue/BossVictoryRecovery.cs)）**：
   - 服务端单线程裁决：入房/离房救援计数保留、`Presence` 延迟心跳防覆写倒地坐标、`Down`/`LifeVersion` 单调版本化、5 单位服务端物理包络校验、次数上限与 `atBench` 存活期长椅恢复（原生复活回长椅不刷新次数）、`GiveUp`/观战切换、Boss 房局部失败仅遣返失败房内成员（不打断房外玩家）、Boss 胜利一次性零消耗救起、全队团灭 `Wipe -> Ready -> Release` 轮次屏障与旧轮次丢弃、不可安全落位时基于 `LastRescueVersion` 一次性凭证转个人返回。
   - 严格区分《丝之歌》原生路径（`RescueHazardRules`）：非致死地形危险放行原生 `DieFromHazard -> HazardRespawn`；仅当血量归零进入 `HeroController.Die` 且非钢魂（`permadeathMode == Off`）时才接管；钢魂档（`permadeathMode != Off`）直接放行原生死亡与 `PermaDeath` 流程；入场 1.5s 免伤仅屏蔽敌人伤害（`HazardType.ENEMY`），不拦截原生尖刺/酸液地形恢复。
3. **中立救援茧与真针击校验（[RescueCocoonService.cs](../src/SilkConnect/Rescue/RescueCocoonService.cs)、[RescueVisualHide.cs](../src/SilkConnect/Rescue/RescueVisualHide.cs)）**：
   - 在非激活暂存节点下安全剥离 `CustomSceneManager.heroCorpsePrefab` 的脚本/碰撞/刚体/音频（无模板或剥离失败时回退至程序化光丝茧精灵），**绝不实例化原生 `CollectableItem/ReturnCocoon` 或写入 `HeroCorpseScene/HeroCorpseMarkerGuid/HeroCorpseMoneyPool`**，避免误返还念珠与灵丝或污染真实尸体。
   - 挂载于 `PhysLayers.ENEMIES (11)` 并实现原生 `IHitResponder`；严格校验伤害为针击且来源 `Source` 为本地存活 `HeroController` 的激活子节点（实测日志确认远程 SSMP 视觉斩击 `Slash(Clone)` 因 `isChild=False` 被准确拦截）。
   - 救起后被救者通过 `AddHealth(1)` + `StartInvulnerable(INVUL_TIME)` 一血无敌起身，施救者获得 `AddSilk(3, true, SilkSpool.SilkAddSource.Normal)` 灵丝奖励并播放破茧视觉反馈。
4. **安全落位、移动平台与战斗封门隔离（[RescuePlacement.cs](../src/SilkConnect/Rescue/RescuePlacement.cs)）**：
   - 存活期间每 0.15s 采样安全脚印并绑定支撑碰撞体局部坐标；致死地形优先回溯安全脚印，再依次尝试近地支撑、常规脚印、同房存活队友地面、有存活队友站立的移动平台、带地面/蹬墙逃生校验（`PlayerData.hasWalljump` + `NonSlider`）的空中锚点。
   - 倒地后每 0.5s 复检落位及 `BattleScene` 战斗封门（`BG Control` / `Battle Gate`）隔离，连续 3s 与全部存活队友被封门隔开或锚点 3 次校验失败时自动转原生个人返回。
5. **个人原生死亡返回与团灭屏障（[PersonalDeathContext.cs](../src/SilkConnect/Rescue/PersonalDeathContext.cs)、[RescueClient.cs](../src/SilkConnect/Rescue/RescueClient.cs)）**：
   - 倒地瞬间快照个人 `respawn*`、`tempRespawn*`、`dreamReturnScene`、`bossReturnEntryGate`，返回或团灭时恢复个人复活点并启动原版 `HeroController.Die(nonLethal, frostDeath)` 协程。
   - `PersonalDeathContext.Arrived` 明确等待目标场景加载且 `!gm.IsInSceneTransition && !gm.RespawningHero && gm.HasFinishedEnteringScene && gm.GameState == GameState.PLAYING && currentHero.isHeroInPosition && !currentHero.cState.dead`，避免在原生 `HeroController.Respawn` 播起身动画期间过早加锁；`Lock(preserveNativeControl)` / `Unlock()` 同步追踪 `restoreControl` 与 `restoreInput`，确保个人返回及团灭释放后原生输入与控制完整恢复。

## 实机联调中发现并修复的运行时问题

1. **个人返回 / 团灭重生过早加锁导致 `hero.CanInput()` 永久为 `false`**：初版 `PersonalDeathContext.Arrived` 未等待 `gm.HasFinishedEnteringScene` 与 `gm.GameState == GameState.PLAYING`，导致客机在 `Tut_01` 仍处于 `ENTERING_LEVEL` 播原生 `HeroController.Respawn` 协程时提前触发 `Lock(preserveNativeControl: true)` 并夺走控制。已补齐到达条件与 `restoreInput`/`IgnoreInput`/`AcceptInput` 成对恢复，复测 Case 3 / 4 / 6 全部恢复原生可操作态。
2. **后台多开低帧率下探针挥砍同帧被动画更新结束**：后台多开窗口帧间隔约 `0.188s` 时，`probe slash` 在 `Update()` 内早于 `tk2dSpriteAnimator.Update()` 触发 `DoAttack()` 会导致多边形碰撞体在同帧开启又关闭、`FixedUpdate`/`Physics2D` 未能捕获重叠。已改为在 `WaitForEndOfFrame()` 后触发，使下一帧最先执行的 `FixedUpdate`/`Physics2D` 稳定命中 `RescueCocoonView`（真实玩家按键输入原本就在 `HeroController.Update()` 尾部触发，不受此探针时序影响）。
3. **测试夹具 `Tut_01` 开场教学剧情锁**：`host-default.dat` / `guest-default.dat` 默认 `bindCutscenePlayed=false`，原生重生回 `Tut_01` 会触发 `Tutorial Intro Cutscene` 的 `Hornet Down -> Disable Control`。已在 [Test-Rescue.ps1](../scripts/Test-Rescue.ps1) 加载双端夹具后置 `bindCutscenePlayed=true` 并在 Case 2 前清零房主灵丝以稳定验证灵丝奖励。

## 验证结果

### 1. 单元测试（`RescueRules` & `ProgressRules`）

- `dotnet run --project tests/RescueRules/RescueRules.csproj -c Release`：**70 项断言全部通过**（覆盖配置打包解包、1.5s 入场保护窗口、地形危险与钢魂拦截规则、倒地/针击救援/5 单位包络/预算耗尽/长椅恢复、离房重连保留计数、放弃与观战、Boss 房局部失败不影响房外玩家、Boss 胜利一次性零消耗救起、团灭 `Wipe -> Ready -> Release` 屏障与旧轮次拒收、锚点迁移与不安全复活回退）。
- `dotnet run --project tests/ProgressRules/ProgressRules.csproj -c Release`：**340 项断言全部通过**（零回归）。

### 2. 隔离双端实机联机回归（`scripts/Test-Rescue.ps1`）

- 测试脚本：[Test-Rescue.ps1](../scripts/Test-Rescue.ps1)（已通过 `scripts/Test-ScriptSyntax.ps1` 语法检查）
- 运行证据：[report.json](../artifacts/rescue/20261201-185218-369-7363f1a0/report.json)（`status = "passed"`，独立端口 `64740`，隔离档位 `rescue-a` 槽 1 与 `rescue-b` 槽 2，窗口隐藏且静音）
- 归档日志：[host-bepinex.log](../artifacts/rescue/20261201-185218-369-7363f1a0/host-bepinex.log)、[guest-bepinex.log](../artifacts/rescue/20261201-185218-369-7363f1a0/guest-bepinex.log)（双端 `SilkConnect` / `SilkConnect Rescue` 警告与错误均为 `0`）

全部 7 组通过的实机用例：

1. **Case 1 — 默认配置与入场 1.5s 免伤**：双端握手 `enabled=True limit=0 boss=True spectate=False entry=True`；客机进 `Tut_02` 后 1.5s 内敌人伤害被 `entryProtection.blocked` 拦截（血量维持 `5`），超过 1.5s 后正常扣血至 `4`。
2. **Case 2 — 非致死地形放行、致死化茧与真实针击救起**：非致死 `SPIKES` 伤害放行原生恢复（倒地计数不变）；致死伤害后客机原地化茧、房主场景生成 `SilkConnectRescueCocoon_1` 且客机原生 `HeroCorpseScene` 保持空串；房主执行真实原生针击触发 `client.cocoonHit -> server.revived -> client.rescuerReward`（客机日志同步验证远程 `Slash(Clone)` 被 `isChild=False` 拦截），客机以 `health=1` 复活且原生尸体仍为空，房主灵丝从 `0` 增至 `3`。
3. **Case 3 — 次数上限（`limit=1`）、长椅恢复与耗尽个人返回**：切至 `limit=1` 后观察到 `used=1/1`；存活态置 `atBench=true` 触发 `restSerial=1` 恢复 `used=0/1`；第 2 次倒地被真实针击救起后耗尽（`used=1/1`）；第 3 次倒地由服务端下发 `server.returnWithoutRescue`，客机执行原生死亡返回 `Tut_01` 且恢复可输入态（`hero.canInput=true`），房主留在 `Tut_02` 全程未被打断。
4. **Case 4 — 主动放弃（`/screscue giveup` 等同 F6）个人返回**：客机第 4 次倒地后主动放弃，服务端下发 `server.giveUp`，客机返回 `Tut_01` 且恢复可输入态，房主留在 `Tut_02` 未被打断。
5. **Case 5 — Boss 胜利零消耗救起**：客机在 `used=1, limit=2` 时第 5 次倒地；房主上报 Boss 胜利开启 `token=1`，服务端在存活房主坐标 `(145.80, 32.57)` 旁以 `health=1` 救起客机且 `used` 保持 `1`（零消耗）。
6. **Case 6 — 整队团灭 `Wipe -> Ready -> Release` 屏障与旧轮次拦截**：双端相继倒地触发 `server.wipe round=1`，双端均原生回各自复活点并完成 `Ready` 后同步收到 `Release`，双端均停在 `Tut_01` 且 `hero.canInput=true`；随后客机重放旧轮次 `round=0` 的可靠 `Down` 包被服务端 `server.staleRejected packetRound=0 activeRound=1` 拦截。
7. **Case 7 — 钢魂（`permadeathMode=On`）原生放行**：客机切至钢魂模式后承受致死伤害，日志记录 `steelSoul.passthrough permadeathMode=On`，未生成救援倒地（倒地总数保持 `6`）。

## 未验证边界（后续待补全的实战场景）

- **真实长椅坐姿（`respawnType=1`）重生与 `Bench Control` 交互**：本轮 `Tut_01` 夹具为非长椅点（`respawnType=0`），虽已在 `Lock`/`Unlock` 保留 `preserveNativeControl` 与 `restoreInput` 分支，仍需在真实收费/普通长椅复活点实测坐姿起身与团灭释放。
- **动态地形与真实 Boss 房复杂交互**：真实移动平台（`LiftPlatform` / `DustyPlatform`）载体随动重定位、真实 `BattleScene` 战斗门（`BG Control`）内外隔绝 3s 自动返程、真实 Boss 房开启 `DeathSpectate=true` 后的观战视角与 Boss 击杀自动结算、以及死亡保存回调窗口中途断线/退回主菜单边界，仍需结合完整 Boss 实机流程补充验收。
