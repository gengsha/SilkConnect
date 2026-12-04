# 综合测试前收尾交接（2026-12-02）

当前房间协议以源码 RoomPlugin.Protocol 为准：**45**。本轮聚焦已有功能的性能、Shrine/Cog 专项和日常验证入口。灵活索敌已实现，沿用 FLEXIBLE-TARGETING-20261202.md 绑定构建的专项证据；本轮没有重新实现，也没有把旧构建通过直接算作新候选通过。全游戏全套回归留待下一阶段。

## 候选与证据

最终候选及结果见 [机器记录](pre-integration-verification-20261202.json)。编译输入按文件 SHA-256、SDK、游戏引用和 SSMP 依赖固定；DLL 副本、隔离存档和原始日志位于 Git 外 artifacts/pre-integration-20261202/ 与各 artifacts/profiles/preint-* 运行目录。当前分支 codex/bootstrap 的 HEAD 尚未建立；本轮准备文本源码基线供审查，不虚构已有提交。

游戏在本机重新核对为 1.0.30000 / Steam build 22479045，Unity 6000.0.50f1-uum-100966-branch1，Assembly-CSharp MVID d16b7df8-836a-4f56-9471-1c32983a4eee；四项 game-target 文件哈希匹配。运行均使用隐藏静音的独立 profile 和可丢弃测试档，Boss 通过原生场景转场进入，再用真实输入跨过本机入口。

## 修复内容与语义

- NativeFsmCheckpoint.SceneIndex 改为携带父路径的深度优先遍历，每层只统计一次同名兄弟序号；只读索引期间复用 TransformPath 快照。保留 first-path-wins、附加场景前缀、别名顺序及同步恢复批次的缓存寿命。
- 原生回调释放原来逐 actor 枚举全部已加载 Component，现改查原来已支持的四类物理代理，包含子类、非激活和持久场景对象，每次重新枚举，不跨场景缓存。另加 RebindCallbacks/RemoveOwned 计时，继续恢复完整必需状态。
- Cog 精确门子树内只接 OPEN 的原生地板 FSM 此前没有被登记；现在将 Profile.BarrierSignal 接收者一并登记，仍走原生终局/事件放行。测试路线清除入场回滑，并在地板 x=32 处停步落下；严格要求到达 Cog_04。
- Shrine 交接新增精确 scope/attempt/entity/lifecycle 的退役证据。缺失对象只有在权威快照证明该 checkout 已终止或被新 lifecycle 取代时，才作为已过期引用恢复为 null；存活、未知、跨 attempt 和未来 lifecycle 的依赖继续等待，不把新池对象绑定给旧生命周期。场景/attempt 重置清除证据，过时快照不能抹掉终止状态。
- Shrine 脚本等待驱动 ready、在原生受击窗口内有界重试真实针击；结尾发送真实 Cast 完成三次 Bind，并用原生 QuickCast 确认 Needolin 授予消息。未修改 HP、无敌、FSM 状态或直接发奖。

## 日常验证入口

~~~powershell
# 默认运行所有已发现规则套件，任一失败都会使 build 失败
.\scripts\SilkDebug.ps1 build
# 明确的局部验证
.\scripts\SilkDebug.ps1 build -RuleSuite RoomRules,TargetingRules
.\scripts\Test-Rules.ps1 -Suite RoomRules -Filter WorldReferenceLifetimes
# 明确跳过，不会显示规则全部通过
.\scripts\SilkDebug.ps1 build -NoRules
.\scripts\Test-DevTools.ps1 -WithGameAssets
~~~

Test-Rules 动态发现 tests 下同名 csproj，报告 available/selected/skipped suites 和 all/partial 范围；RoomRules 固定使用本机 SSMP 引用，其他套件解析真实计数。进程非零退出、缺少摘要、零检查及断言失败均不能被当作通过。旧 -RuleFilter 保留为 RoomRules 的明确局部运行。MCP build 同步支持 ruleSuites。规则数量是断言数量，不等于覆盖率。

## 综合测试接续顺序

1. 用机器记录核对候选 DLL、harness、编译输入及 Steam 基线。构建、插件启动通过后再开始玩法；更换构建需重新绑定验证状态。
2. 两人基础流程：开房、选档警告、迟入、重连、保存失败恢复、同源领取/消费、共享进度与任务/故事门；隔离档测试后检查原生存档续接。
3. 战斗回归：普通敌人 → Song_04 → Library_02 双控制器 → Cog 500 → Shrine 501。覆盖权威离场/重连、死亡重试新 attempt、多阶段与弹幕；每个场景分别保存原生入口、伤害、终局、门和原生退出证据。
4. Shrine 补充首次对话、Memory 谜题实际返回、未拥有能力访客的完成早于入场、右门外防误入、上门向外退出、终局途中交接/重试。已完成档的原生重访专用用例不能代替 Memory 谜题物理返回。
5. 灵活索敌沿已实现功能回归：3 人以上、空中投射物子体目标继承、Cog/Shrine/Song 多目标、倒地/死亡观战回退；再做救援/观战/UX/皮肤/视觉、特殊纹章回丝和真实 rapid 工具矩阵。
6. 最后做可见窗口长时游玩、公网延迟/抖动/断线、高密度多投射物与性能预算。17 个未登记纯 FSM Boss 继续按用户决定按需扩展，不能自动列为本轮适配缺陷或覆盖完成。

## 最终候选与实际结果

本轮收尾完成，可开始综合测试；当前没有阻止启动综合测试的硬阻塞。以下结果只属于此固定候选，并保留后续回归和日志风险。

| 身份 | 值 |
| --- | --- |
| 插件 SHA-256 | `6025DD925CE33358C02832CAD8BCA64E88CE59169F7CE5573286DE89332E01E0` |
| TestHarness SHA-256 | `9AB18F9D88FBF0F78A4F96666766BE83BB00C2767BB324AD2EA555DA3BD475D5` |
| 插件 / harness MVID | `82c4ace7-50a3-47df-86ad-7af2f77b252f` / `953a0125-1c80-40e2-995a-5b9a85ce6dde` |
| 编译输入摘要 | `0A6AC4C21BE1D59BCA6CA1D40E7E263380F814ECCA8B0ED9A12CE0748F40C719`（154 个 src 输入，完整清单及算法见 JSON） |
| 构建 | SDK 9.0.101；Release WITH_SSMP，0 警告 / 0 错误；无 SSMP 插件单独构建同样通过 |
| 规则与工具 | 9 套 / 1,677 条断言通过；65 个 PowerShell 脚本语法通过；Test-DevTools -WithGameAssets、规则入口集成检查与 Python MCP 语法通过 |

规则分别为 Progress 340、Rescue 85、Room 607、Scaling 71、Skin 37、Spectate 56、Targeting 90、Ux 250、Visual 141。曾误将不带 SSMP 的构建用于 TestHarness，暴露其已有战斗探针对 WITH_SSMP 的依赖；该失败日志保留。无 SSMP 的验证范围是插件 csproj（或 Build.ps1 -NoHarness），联机 harness 使用 -WithSSMP。

| 定向场景 | 当前候选实际通过 | 证据 |
| --- | --- | --- |
| Cog 500 | 原生 left1 入场、门外/迟入保护、真实针击、二阶段 3 核心 actor 接管、原生终局、完成早于本机入场续接，双端原地板出口到 Cog_04 | preint-rc3-a/b 的 native-cog-28574-*；日志 rc3-cog.log |
| Shrine 501 | 原生 top1 重试入场、门外/迟入、真实伤害、核心交接/重连及交接后针击、同 attempt 假死续战、双方各 3 次真实 Bind、原生授予与 Memory_Needolin | preint-rc3-a/b 的 native-shrine-28573-*；日志 rc3-shrine.log |
| Shrine 已完成档续接 | 双方用原生 top1 转场重访后不重播奖励，跨左侧战斗门，右侧原生 right1 退出到 Belltown_06 | rc3-shrine-continuation/report.json；此 setup 不代表 Memory 谜题物理返回 |
| 引用等价 | Cog 4,043 个索引键、323 个代理；Shrine host 重访 2,318 个键、260 个代理；新旧集合各四次完全一致，两端 Shrine 均检查通过 | rc3-cog-index.json；rc3-shrine-continuation/*-scene-index-equivalence.json |

运行路径均以 artifacts/pre-integration-20261202/ 或各 profiles 的 run 为根，机器记录列出全部准确路径和日志哈希。最终两个 profile 的 RPC 结果中没有 combatError/failed/error；这不等于零错误游戏日志。运行结束已关闭本轮所有游戏进程，最终 CIM 游戏进程清单为空。

## 性能结果与剩余预算

实际交接比较取相同脚本、相同二阶段/三 actor 和 handoff.json 位置，均为场景 visit 内含式统计；每侧仅一个样本，没有多轮置信区间。

| 指标 | 本轮初始构建 A15BDF57… | 最终候选 6025DD92… | 峰值变化 |
| --- | ---: | ---: | ---: |
| SceneIndex（1 次） | 8.111 ms | 6.927 ms | -14.60% |
| 单 actor Restore（3 次）峰值 | 50.425 ms | 36.933 ms | -26.76% |
| CombatRuntime.Tick 峰值 | 181.958 ms | 134.007 ms | -26.35% |

历史 FD7F0741… 构建的 122.193 / 174.241 / 221.270 ms 独立保留，不作为此次因果基线。只读同帧索引诊断中，Cog 旧算法 118.543–139.518 ms、新算法 7.639–9.651 ms；Shrine host 旧算法 118.522–124.852 ms、新算法 3.792–4.617 ms。该诊断在暂停的单个主线程调用中交替执行两种算法，缺少实际恢复所处的外层上下文，不能用来冒充真实交接速度；代理计时始终旧后新，保留顺序偏差。诊断在 handoff.json 保存后执行，未污染上表交接窗口。

最终交接 RebindCallbacks 3 次均值 38.469 ms、峰值 38.974 ms；RemoveOwned 3 次均值 37.244 ms、峰值 37.888 ms。134 ms 的 Tick 峰值仍可能明显卡顿，其他场景 Capture、高密度弹幕、公网与长时预算继续列为综合测试事项。

## 失败分类与尚存风险

- 产品问题已修复：Cog OPEN-only 地板接收者漏登记；Shrine 已退役攻击铃的精确生命周期引用导致交接永久等待；原生 Memory 转场期间旧 FSM 观测空引用。
- 测试驱动修正：Cog 入场回滑与已开地板的定长跳跃越过孔口；Shrine 驱动 ready 的下一帧采样、Tele In 期间一次针击未命中、遗漏 Rebind Ready 的 Cast，以及平台原生授予消息需要 QuickCast。各失败原始目录与日志保留，替代西侧 Hang_07 出口不计入原路线通过。
- 夹具问题：一次旧 profile 重启因额外插件条目被校验拒绝，后改新隔离 profile；能力前置关系与测试档一起校验，没有修改个人档。
- 尚存日志问题：连接时 SkinSyncClient 可能早于 client addon ID 发送；客机断线/重连路径记录 SSMP DTLS 接收线程空引用；关服回调可能在 NetServer 停止后发送；另有 BepInEx log writer、隔离 steam_api64、缺少 SSMP handler 和离线收包日志。它们没有阻止本轮定向用例完成，但应先做连接生命周期专项，不将成功脚本称为零异常运行。
- 首次剧情对话、收到共享 Needolin 后的原生首胜任务分支、Memory 谜题物理返回、未拥有能力访客的终局早于入场、上门向外退出，以及结尾中途交接/重试仍需综合回归。现有结果不覆盖 Black Thread 变体或其他 17 个纯 FSM Boss。

历史构建与失败证据保持原文；本轮没有新复制 HC/HKMP/SSMP 源码，既有来源与许可归属继续保留。开源拆仓和许可证选型不在本轮范围。
