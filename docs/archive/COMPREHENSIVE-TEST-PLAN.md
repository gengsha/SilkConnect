# SilkConnect 综合测试计划与使用指南

本文件记录 SilkConnect 联机插件的 **6 阶段综合测试架构**、统一总控脚本 [Test-Comprehensive.ps1](file:///e:/projects/SilkConnect/scripts/Test-Comprehensive.ps1) 的运行方式、日志审计口径以及无法无头自动化的可见窗口/公网手工回归清单。

## 一、运行入口与分层（Tier）

所有自动化联机测试均使用**可见普通窗口**（默认 `1280x720`，清晰无开场残留模糊）、**进程内默认静音（聚焦窗口按 `F7` 开关声音）**、独立 `LocalLow/SC*` 存档目录的隔离 Profile（见 [Start-Debug.ps1](file:///e:/projects/SilkConnect/scripts/Start-Debug.ps1)），严禁污染个人 Steam 存档。

```powershell
# 查看全部 6 阶段 25 项套件目录
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -List

# 仅运行 Stage 0 预检（双构建 + 目标游戏哈希 + 9 组规则 + DevTools + MCP 语法）
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Preflight

# 快速综合回归（Stage 0 + 规则边界 + 纹章/神殿边界 + 连接生命周期 + 跨子系统 + 3 人联机）
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Fast

# 核心全模块综合回归（Stage 0–5 全核心联机套件，不含超长 Shrine 完整 Boss 击杀与可选皮肤包）
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Core

# 全量综合回归（含 ProgressRecovery、Shrine 501 完整三 Bind 与可选 -IncludeSkins）
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Full

# 按阶段或按单项套件精准复跑
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Stage 0,1,5 -FailFast
pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Suite ConnectionLifecycle,CrossSystemIntegration,ThreeClientIntegration -SkipBuild
```

## 二、6 阶段套件编排

| Stage | 套件名称 | 脚本 | 覆盖范围 | Tier |
| ---: | --- | --- | --- | --- |
| 0 | `Preflight` | 内置（调用 `Build.ps1` / `Test-Rules.ps1` / `Test-DevTools.ps1`） | 目标游戏 4 项哈希与 MVID、Release `WITH_SSMP` + 非 SSMP 双构建、全仓 9 组规则套件、脚本语法、`Test-DevTools -WithGameAssets`、Python MCP 语法 | `Preflight`, `Fast`, `Core`, `Full` |
| 1 | `PolicyBoundaries` | [Test-PolicyBoundaries.ps1](file:///e:/projects/SilkConnect/scripts/Test-PolicyBoundaries.ps1) | 玩法边界 1–5：选档摘要（第 1/2 幕）、`BrokenSilkShot`/`ToolPouchCaravan`/`Curve Claws`、路线 B 6 能力即时同步 + `TimePasses` 遮罩守卫、重启幂等 | `Fast`, `Core`, `Full` |
| 1 | `RoomSuiteAll` | [Test-RoomSuite.ps1](file:///e:/projects/SilkConnect/scripts/Test-RoomSuite.ps1) | `Room`、`Wanderer`、`Song04`（重试/重连/旧包/原生退出）、`Flea`、`ItemFragment`、`UiAndTp` | `Core`, `Full` |
| 1 | `QuestSync` | [Test-QuestSync.ps1](file:///e:/projects/SilkConnect/scripts/Test-QuestSync.ps1) | 6 组任务同步：完成前后接取结算、跨幕保护、互斥分支、离线重连、重启幂等 | `Core`, `Full` |
| 1 | `StoryGates` | [Test-StoryGates.ps1](file:///e:/projects/SilkConnect/scripts/Test-StoryGates.ps1) | 6 组故事门：潜水钟/`Abyss_08`、钟镇针琴、三石板钥匙 + `Cloakless` 被俘延迟保护、三旋律/第三幕隔离 | `Core`, `Full` |
| 1 | `ProgressRecovery` | [Test-ProgressRecovery.ps1](file:///e:/projects/SilkConnect/scripts/Test-ProgressRecovery.ps1) | 原生写入后保存中断与恢复回归 | `Full` |
| 2 | `HitSilkModes` | [Test-HitSilk.ps1](file:///e:/projects/SilkConnect/scripts/Test-HitSilk.ps1) | `Hunter_v2` 双端原生针击 + 7 场景回丝许可矩阵（`Full`/`FirstHit`/`None`/禁丝/重复/延迟/零伤） | `Core`, `Full` |
| 2 | `LibraryEntry` | [Test-LibraryEncounters.ps1](file:///e:/projects/SilkConnect/scripts/Test-LibraryEncounters.ps1) | `Library_02` 双控制器入口战（控制器 3） | `Core`, `Full` |
| 2 | `LibraryAcolyte` | [Test-LibraryEncounters.ps1](file:///e:/projects/SilkConnect/scripts/Test-LibraryEncounters.ps1) | `Library_02` 双控制器侍僧战（控制器 4） | `Core`, `Full` |
| 2 | `NativeBossCog` | [Test-NativeBoss.ps1](file:///e:/projects/SilkConnect/scripts/Test-NativeBoss.ps1) | `Cog_Dancers` (500)：原生 `left1` 入场、二阶段 3 actor 交接、终局、原生地板出口至 `Cog_04` | `Core`, `Full` |
| 2 | `NativeBossShrine` | [Test-ShrineBoss.ps1](file:///e:/projects/SilkConnect/scripts/Test-ShrineBoss.ps1) | `Belltown_Shrine` (501)：原生入场、核心交接、3 次真实 Bind、原生针琴授予与 `Memory_Needolin` | `Full` |
| 3 | `DynamicHealth` | [Test-DynamicHealth.ps1](file:///e:/projects/SilkConnect/scripts/Test-DynamicHealth.ps1) | Boss/普通怪动态血量、房主锁定、F8 设置、小数累加扣血与回丝 | `Core`, `Full` |
| 3 | `FlexibleTargeting` | [Test-Targeting.ps1](file:///e:/projects/SilkConnect/scripts/Test-Targeting.ps1) | 灵活索敌候选排序、房主同步与倒地/离场排除 | `Core`, `Full` |
| 3 | `RescueWatchLink` | [Test-RescueWatchLink.ps1](file:///e:/projects/SilkConnect/scripts/Test-RescueWatchLink.ps1) | 救援次数预算、茧复活、死亡观战与主动 `/watch` 联动 | `Core`, `Full` |
| 3 | `VoluntaryWatch` | [Test-Watch.ps1](file:///e:/projects/SilkConnect/scripts/Test-Watch.ps1) | `/watch` 与 `/unwatch` 同场景/跨场景跟随、目标切换及 `PlayerId=0` 双向观战 | `Core`, `Full` |
| 3 | `UxAndDiagnostics` | [Test-Ux.ps1](file:///e:/projects/SilkConnect/scripts/Test-Ux.ps1) | 中/英/日词典、F8 设置、聊天 Tab 补全、屏外/跨房指引、诊断导出与紧急回椅 | `Core`, `Full` |
| 3 | `VisualsAndEffects` | [Test-Visuals.ps1](file:///e:/projects/SilkConnect/scripts/Test-Visuals.ps1) | 统一队友透明度（100/75/50/25/0%）与池化轻量红道具特效 | `Core`, `Full` |
| 3 | `SkinsManager` | [Test-Skins.ps1](file:///e:/projects/SilkConnect/scripts/Test-Skins.ps1) | 皮肤扫描、热切与队友同步（`-IncludeSkins` 且本机存在测试皮肤包时启用） | `Full`（可选） |
| 4 | `ShrineAndCrestMatrix` | [Test-ShrineAndCrestMatrix.ps1](file:///e:/projects/SilkConnect/scripts/Test-ShrineAndCrestMatrix.ps1) | 特殊纹章（`Reaper`/`Wanderer`/`Warrior`）成对原生针击与攻击者独占回丝矩阵；`Belltown_Shrine` 提前获得路线 B 针琴未遭遇保护 + `right1` 门外防误入 | `Fast`, `Core`, `Full` |
| 5 | `ConnectionLifecycle` | [Test-ConnectionLifecycle.ps1](file:///e:/projects/SilkConnect/scripts/Test-ConnectionLifecycle.ps1) | 冷启动连接、3 轮快速断连重连幂等、房主关服换端口重启恢复及全日志分类审计 | `Fast`, `Core`, `Full` |
| 5 | `CrossSystemIntegration` | [Test-CrossSystemIntegration.ps1](file:///e:/projects/SilkConnect/scripts/Test-CrossSystemIntegration.ps1) | 单局连续多子系统联动：选档摘要 + 路线 B 能力 + 早期丝技能（`Parry`/`SilkBomb`/`SilkBossNeedle`）+ `Bone_East_08`/`Peak_08b` 场景安全 + 动态血量 + 灵活索敌 + `/watch`/`/unwatch`/`/tp` + 透明度 + 重启幂等 | `Fast`, `Core`, `Full` |
| 5 | `ThreeClientIntegration` | [Test-ThreeClientIntegration.ps1](file:///e:/projects/SilkConnect/scripts/Test-ThreeClientIntegration.ps1) | 3 端真隔离联机（`SilkHost` + `SilkGuest1` + `SilkGuest2`）：3 方迟入进度并集、3 人几何倍率（`50% -> 1.75x`）与 `/watch` 降回 2 人（`1.50x`）、3 方索敌、离场重连幂等与全员日志审计 | `Fast`, `Core`, `Full` |

## 三、候选绑定与日志分类口径

每次综合测试运行均在 `artifacts/comprehensive/run-<stamp>/` 下生成 `report.json` 与 `summary.md`：

1. **候选强绑定**：通过 [ComprehensiveHelpers.ps1](file:///e:/projects/SilkConnect/scripts/ComprehensiveHelpers.ps1) 校验 [game-target.json](file:///e:/projects/SilkConnect/scripts/game-target.json) 全部 4 个游戏文件哈希与 `Assembly-CSharp.dll` MVID，并固定记录 `SilkConnect.dll`、`SilkConnect.TestHarness.dll` 的 SHA-256/MVID 与 `src/` 源码输入摘要。更换构建后旧结果不自动沿用。
2. **进程清理门禁**：每个套件结束均强制断言零残留 `Hollow Knight Silksong` 进程。
3. **三桶日志审计（`Audit-BepInExLog`）**：
   - `silkConnectErrors`（**硬失败门禁，必须为 0**）：任何 `SilkConnect` 插件 `[Error]`/`[Warning]`、`[progress] warning:` 或 `NetServer is not started, cannot send data` 异常。
   - `knownLifecycleOrUpstream`（**持续追踪**）：SSMP 上游断连/重连期记录（如 `SSMP.Networking`、`PacketManager` 未就绪 addon ID 等），完整记录条数以便收敛。
   - `expectedIsolationNoise`（**隔离环境固有**）：无头/隔离环境 `Unable to start Unity log writer`、`steam_api64`、DebugMod 语言表提示及 HarmonyX 探针字段提示。

## 四、可见窗口 / 公网 / 人工游玩验收清单

以下事项不适合纯无头自动化，需在可见窗口真人联机中收口：

- [ ] **可见窗口 UI & 实体热键**：主菜单联机入口排版、选档确认弹窗中文/英文/日文字体清晰度、F8 设置面板滚轮/键盘操作、聊天框输入法与 Tab 补全、队友地图图标与屏外箭头视觉。
- [ ] **关键长路线实操**：`Bone_East_08` 第四合唱完整击杀、`Peak_08b` 雪山完整爬升、深渊潜水钟完整下潜/逃离/修钟返航、`Belltown_Shrine` 首次对话 + `Memory_Needolin` 物理返回 + `top1` 向外退出。
- [ ] **公网弱网与长时游玩**：公网延迟（80–200ms）/抖动/丢包下 30+ 分钟连续游玩、切房密集期帧时间与高密度多投射物性能预算观察、离线改配置后重新开房检查。
- [ ] **逐任务原生交互与按需扩展**：46 项 `AcceptGatedSettle` 愿望的 NPC/任务板原生对话交付抽检；其余 17 个纯 FSM Boss 按实际联机体验按需扩展，不作为首版阻塞。

## 五、最新综合测试运行记录（2026-12-02）

- **目标游戏**：Silksong `1.0.30000`（Steam build `22479045`，`Assembly-CSharp.dll` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`，`game-target.json` 全部 4 项文件哈希通过）。
- **候选身份**：
  - `SilkConnect.dll` SHA-256 `E79BB558D2E57F17BC31E8A12E47AEAEF6F2AEDB2508475681D81248E7140EC5`（MVID `ad004fcc-4038-4e2c-b7da-05eca752a8f6`；`Release + WITH_SSMP` 与非 SSMP 独立构建均为 0 警告 0 错误，含本轮 `RoomServer` 关服 `NetServer.IsStarted` 发包守卫修复）。
  - `SilkConnect.TestHarness.dll` SHA-256 `37DC91F564ECD79BC15E7F45B5F328F4B13DB5FD037AFE047484531627BAD13B`（MVID `4c9af06b-d212-4a41-9e84-45cf9e7c64f2`）。
  - `src/` 源码输入摘要：`AE61E0CE211CB41477A86AA58BC47B67BDC60C8408E28AC79ADCEF4CAA7DEF1A`（155 个文件）。
- **本候选一次性完整 `-Tier Fast` 综合验收（6/6 全绿，`failed=0`，耗时 `788.3s`）**：总报告 `artifacts/comprehensive/run-20261202-180839-728-706233db/report.json`（汇总 `summary.md`），全程 0 残留进程、0 SilkConnect 错误：

| Stage | 套件 | 结果 | 耗时 | 证据日志 |
| ---: | --- | --- | ---: | --- |
| 0 | `Preflight`（双构建 + 目标哈希 + 9 组 1,707 条规则 + 73 脚本语法 + DevTools + MCP） | **passed** | 49.5s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage0-Preflight.log` |
| 1 | `PolicyBoundaries`（5 组规则边界用例） | **passed** | 144.0s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage1-PolicyBoundaries.log` |
| 4 | `ShrineAndCrestMatrix`（`Reaper`/`Wanderer`/`Warrior` 特殊纹章 + `Belltown_Shrine` `right1`/`top1` 提前针琴边界） | **passed** | 278.8s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage4-ShrineAndCrestMatrix.log` |
| 5 | `ConnectionLifecycle`（冷启 + 3 轮快速重连 + 换端口重开 + 日志三桶审计：主客机 `silkConnectErrors=0`, `other=0`） | **passed** | 76.0s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage5-ConnectionLifecycle.log` |
| 5 | `CrossSystemIntegration`（单局连续选档摘要 + 路线 B + `Parry`/`SilkBomb`/`SilkBossNeedle` + `Bone_East_08`/`Peak_08b` + 动态血量 + 灵活索敌 + `/watch`/`/unwatch`/`/tp` + 透明度 + 重启幂等） | **passed** | 128.5s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage5-CrossSystemIntegration.log` |
| 5 | `ThreeClientIntegration`（3 端迟入并集 + 3 人几何倍率 `1.75x`→`/watch` `1.50x` + 3 方索敌 + 重连 0 重复弹窗 + 全员 0 错） | **passed** | 109.7s | `artifacts/comprehensive/run-20261202-180839-728-706233db/stage5-ThreeClientIntegration.log` |

- **首个测试版打包产物（`0.1.0-test`）**：
  - 压缩包：`artifacts/releases/SilkConnect-0.1.0-test-windows.zip`（`3,381,573` 字节，SHA-256 `221062A85DD7281BD1A5BC913BCD6EDC7FE0DA56C78DE2371D37E703C29334C6`，校验文件 `SilkConnect-0.1.0-test-windows.zip.sha256`）。
  - 纯净终端用户解压抽检（无 `TestHarness`/无 `DebugMod`，仅解压包内 3 个正式运行 DLL 至独立隔离环境）：全部 9 个 `SilkConnect 0.1.0` 插件与 `SSMP 0.3.1.0` 正常加载，`silkConnectErrors=0`、`knownLifecycle=0`、`other=0`，日志见 `artifacts/releases/SilkConnect-0.1.0-test-smoke/BepInEx.log`。

> 说明：`-Tier Core` / `-Tier Full` 的全量长跑回归及第四节可见窗口/公网手工清单可按需随时通过 `Test-Comprehensive.ps1 -Tier Core` / `-Tier Full` 接续执行。
