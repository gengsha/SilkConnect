# SilkConnect 性能审查与优化交接：协议 65

> 2026-12-13 已暂停性能专项，转回 Boss 适配。请先看[归档与实机基线](PERFORMANCE-ARCHIVE-P65-20261213.md)。以下保留 12 月 12 日的原始审查，所列优先级和未测试状态仅对应当时的工作区。

2026-12-12 · `E:/projects/SilkConnect` · `codex/coop-performance`

**审查对象是未提交的工作区，不是单独的 HEAD，也不是旧发布包。** 审查时 HEAD 为 `6936566`，另有 21 个已修改文件（+831 / -72）和未跟踪的 [Test-NativeBlueAngel.ps1](../scripts/Test-NativeBlueAngel.ps1)。其中包括 Blue Angel 战斗、投射物、阶段、奖励和房间协议 64 → 65 的改动。后续工作先看 `git status --short --branch` 和相关文件的增量，保留这些改动。下文行号指审查时的版本，修改后按方法名定位。

目标：[游戏清单](../scripts/game-target.json) 指定 Silksong 1.1.33339 / Steam build 27278562。审查读取了工作区源码、相关规则和场景脚本，并通过本机 Steam 程序集核对了 `GCManager.Update`。**未构建、未启动游戏、未取得协议 65 的帧时间、丢包率或内存曲线。** P0/P1 表示处理优先级，不代表测得的耗时排名。

## 一、优先判断

玩家报告的是偶发长帧、丢包和内存暴涨。三者可能互相放大：集中生成实体时，主线程同步遍历、编码、压缩；若消费赶不上，可靠消息积压、实时状态过期；积压对象延长存活时间，回收或下一次批量处理又可能拉长帧。**这条因果链需要同一时间轴上的数据证明。** 不应先把问题定性成网络丢包、GC 或内存泄漏。

| 优先级 | 编号 | 发现 | 来源与证据性质 |
|---|---|---|---|
| P0 | A | 全局 FSM 入口为无关状态计算完整路径 | 原有路径，能确认执行顺序，频率需测 |
| P0 | B | 可靠接收无队列容量和字节上限，状态受前置消息阻塞 | 原有队列，协议 65 调整了消费配额 |
| P0 | C | 短命特效的退场记录和奖励共同占用容量 | 原有路径，能确认满额后拒绝新 ID |
| P0 | D | 延迟原生 GC 的版本门禁与当前目标不匹配 | 已核对本机程序集；不是本版内存上涨的证据 |
| P0 | E | 新批量位姿绕过房间队列的栅栏和过期策略 | 协议 65 新路径，存在可推导的时序缺口 |
| P1 | F | 视觉首次创建重复解压、重复应用 | 原有路径，低风险，建议第一批修 |
| P1 | G | 活跃实体与历史记录混存，重入基线随历史增长 | 取决于新身份生成、复用、退场和重置方式 |
| P1 | H | 首发快照、层级重建、原生检查点的工作集中 | 原有重路径，协议 65 弹幕可增加并发压力 |
| P1 | I | 批量位姿仍分配完整对象，分片有额外复制 | 协议 65 新增批处理；分片成本原有 |
| P1 | J | 默认策略拒绝的访客进度可能持续可靠重发 | 原有策略与重试组合，取决于双方进度差 |
| P1 | K | 皮肤包数量上限不等于内存上限 | 取决于实际启用的皮肤和主题 |
| P2 | L | 遭遇战查找时排序、重复扫描和临时集合 | 可局部改，先处理调用次数高的路径 |

## 二、证据与修改方向

### A. 全局 FSM 钩子先做便宜的过滤

[WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs) 69、93–115 行：`ObserveNativeOutcome` 挂到 `Fsm.EnterState`。调用 `ForSource` 时，C# 先计算 `CombatSceneObjects.PathOf(owner.transform)`，然后才进入匹配。当前 [NativeOutcomeCatalog.cs](../src/SilkConnect/Combat/NativeOutcomeCatalog.cs) 只有 BellBeast 一条定义：`Bone_05_boss / Control / Death Broadcast`。无关状态也可能支付 [TransformPath.cs](../src/SilkConnect/TransformPath.cs) 79 行起的父链、同名兄弟索引、根对象枚举和字符串构造成本。

建议从同一份目录定义做状态、FSM 和场景预筛，候选才解析一次路径并复用到日志。只保护结算查找分支，不要提前退出整个钩子，避免跳过蓝天使等阶段观察或后续尸体 `Death / End` 处理。不要跨重挂父节点、池复用或场景切换永久缓存路径。

### B. 队列需要过载处理，不是简单增加每帧额度

[RoomReceiveQueue.cs](../src/SilkConnect/Room/RoomReceiveQueue.cs) 44–111 行：状态表最多 512 个键，可靠 FIFO 没有同等容量或字节上限。状态覆盖会更新它依赖的可靠前缀，消费只看状态队首。若队首持续刷新且其栅栏未满足，后面已可消费的其他状态也可能等待。普通运动有效期 250 ms，视觉 5 s，在线状态 1 s。

[RoomReceivePolicy.cs](../src/SilkConnect/Room/RoomReceivePolicy.cs) 和 [RoomPlugin.cs](../src/SilkConnect/Room/RoomPlugin.cs) 170–181、396–474 行：每 Unity 帧合计最多 32 次取包、约 1 ms，普通可靠最多 4 条，含辅助可靠总计最多 16 条。第五条普通可靠消息在队首时，后面的辅助消息不能越过它。在 60 FPS 下普通可靠理论上限为 240 条/秒，30 FPS 为 120 条/秒，耗时预算会进一步压低吞吐。这里的条数是应用层交付数，不是 UDP 数据报数。

先记录可靠队列的字节估计、最老等待、高水位和排空速度。按语义从生产端减少可替代工作：运动按实体保留最新状态，纯装饰允许降级，重要视觉保留关键边沿，恢复状态必须满足交接条件。伤害、奖励、死亡、生成和退场不能满队列就扔。超过可恢复负载时应有明确的降载或重新同步方案。不要用无界队列把掉帧转成永久延迟。

### C. 将辅助特效、终态防重与奖励事实分开

[WorldAuxServer.cs](../src/SilkConnect/Room/WorldAuxServer.cs) 31–67、152–165、250–262 行：`Retire` 仍写回 `auxiliary`；新 ID 到 2048 时拒绝，清场删除该场景非 Grant 记录，Grant 跨场景保留。客户端 [WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs) 移除临时视觉实体，但 [WorldAuxOrder.cs](../src/SilkConnect/Combat/WorldAuxOrder.cs) 保留终态，直到访问重置。客户端活跃表的 256 限制不能代替历史表限制。**这里是容量耗尽，不等同于无限泄漏。**

将活跃视觉、精简终态和持久奖励分别计量、分别管理；终态不应继续持有无用的完整视觉载荷。要能证明迟到帧、重发 Spawn、权威交接不会复活已终止对象，且迟到访客和未确认接收者仍可获得应得的奖励。不能只提高 2048，也不能按任意 TTL 删除奖励或防重证明。

### D. 当前目标没有安装旧版延迟 GC 补丁

[ProbePlugin.cs](../src/SilkConnect/ProbePlugin.cs) 63–70 行默认启用延迟配置，参数为 2048 MiB 额外阈值、600 秒回退。[DeferredNativeGc.cs](../src/SilkConnect/DeferredNativeGc.cs) 15、43–46 行只接受 `d16b7df8-836a-4f56-9471-1c32983a4eee`，增量 GC 也直接跳过。本机 `GCManager` 模块的 MVID 是 `d09c5986-2b06-4ab7-ac78-73cb41c05fbd`，与 RoomPlugin 和游戏清单一致。因此本版不能归因于这两个延迟参数，也不能假定已将 GC 移到黑屏。

本地 `GCManager.Update` IL 仍包含原生 `ForceCollect(true, false)` 和 `HandleGCStutter` 分支。[协议 58 历史记录](FRAME-PACING-REFACTOR-20261205.md) 第 31 行的同场回收为 167.379、142.875、145.839、149.687 ms，也有无 GC 的长帧。旧数据不代表协议 65 的分配来源和耗时。先量当前版本，再决定是否适配。不能只换 MVID；要复核实际 GC 模式、阈值、过场安全条件、原生分支副作用和内存回退行为。

### E. 蓝天使批量位姿绕过了生成前置条件

[RoomPlugin.cs](../src/SilkConnect/Room/RoomPlugin.cs) 372–393 行：`WorldPoseBatch` 在 `EnqueueIncoming` 直接送入 `ReceiveCombat`，不经过通用 FIFO 栅栏、状态过期和 drain 统计。[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs) 829–901、1300–1314 行仍检查访问、权威和生命周期，并通过 `poseWork` 合并，由应用预算消费。问题是：可靠生成已抵达但仍在房间队列时，战斗层还没有对应的 `pending` 或活跃实体，此时同一对象的第一批位姿会被拒绝，等待下一次有效采样。

保留批量传输。考虑为批量样本复用既有的按实体状态入口，或用有界待生成表绑定可靠前缀；避免一个批次计为一次却无限放大处理量。保留连接代数、Session、Visit、Epoch、Scope、Attempt、Entity、Lifecycle 和 Revision 检查。分别统计早到、过期、被更新覆盖和应用成功。发送端与服务端各自最高 30 Hz 刷新，端到端等待要实测。

[CombatPacketRules.cs](../tests/RoomRules/CombatPacketRules.cs) 113–148 行已经检查编解码和拆出子项能否合并，但没有走实际的批量接收入口。[RoomRules](../tests/RoomRules/Program.cs) 已有 FIFO 和配额约束。应补生成未排空时批量抵达、退场或复用后旧批次迟到的断言。不能仅用序列化测试证明时序正确。

### F. 首次辅助副本可重复解压四次

[WorldAuxPacket.cs](../src/SilkConnect/Combat/WorldAuxPacket.cs) 的 `Visual` getter 每次都解压，已有 `HasVisual`。在 [WorldAuxRuntime.cs](../src/SilkConnect/Combat/WorldAuxRuntime.cs) 247、433–434、527–564 行，发送侧压缩完又检查 `Visual.Length`；接收侧成功创建副本时 `CreateReplica` 内和调用者各应用一次，每次又读两次 `Visual`。对非空视觉，首次接收可解压四次、应用两次。

改为用 `HasVisual` 判断、每次只取一次内容，并保证首次创建只有一个应用入口。保留 `Tick` 中资源迟到后重试创建时的首次应用，以及 `restoring` 保护和已有对象后续更新。不要长期缓存所有解压字符串来换 CPU。

### G. 活跃集合应与历史证明分离

[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs) 379–409、1168–1192、1488–1498、2166–2198、2224–2289 行：原生池槽位能复用身份，副本每种 prefab 最多缓存 8 个。但回收对象不等于移除 `actors`、`sampling` 或 `nativeObservedRoots` 中的历史。新建不同身份越多，跳过失效条目的成本越大，未激活但仍有对象的条目也可能消耗采样名额。

[WorldCombatLedger.cs](../src/SilkConnect/Combat/WorldCombatLedger.cs) 保留已结束身份，[WorldCombatServer.cs](../src/SilkConnect/Room/WorldCombatServer.cs) 88–104、291–317 行在重入时遍历整个基线，终态会清除原生检查点，但可继承旧视觉。应区分场景原生对象、可复用动态槽位和不可复用的历史证明。先统计活跃数、历史数、保留字节和重入发送量，再让高频采样仅遍历活跃项。保留 [WorldReferenceLifetimes.cs](../src/SilkConnect/Combat/WorldReferenceLifetimes.cs) 对过期引用的判定及交接所需的身份上界。

### H. 分帧没有覆盖首次完整发布

[WorldCombat.cs](../src/SilkConnect/Combat/WorldCombat.cs) 每帧最多采样 16、快照 2、更新 16、绑定 4，快照和更新共享约 1 ms 的开始预算。`Packet` 1781 行起在满足条件的 `WorldPublish` 首次发布时仍会同步 `Capture(force: true)`，部分对象还会 `CaptureNative`。蓝天使是场景级池化投射物，不能假设它首发也必然采集原生检查点。注意初次采集和周期性工作不是同一个额度。

[ReplicaPresentation.cs](../src/SilkConnect/Combat/ReplicaPresentation.cs) 263、317、589 行起：使用时每约 1.25–1.61 秒可触发层级重建，多种 `GetComponents` 数组、集合、指纹、JSON 和接收侧 DOM 都有成本。[NativeFsmCheckpoint.cs](../src/SilkConnect/Combat/NativeFsmCheckpoint.cs) 372 行起还遍历变量、动作字段、组件与物理订阅。时间字段变化意味着生成整个 JSON 后再按字符串去重，不能避免采集成本。`CaptureNative` 的字符限制和 [PresentationCodec.cs](../src/SilkConnect/Combat/PresentationCodec.cs) 的 UTF-8 字节限制也应对齐。

按类型选择表现：纯装饰优先本地模拟；投射物、普通敌人优先紧凑位姿、动画与表现字段；复杂 Boss 保留完整修复关键帧及权威恢复检查点。将必要碰撞和初始身份与可推迟的表现工作分开。先绑定稳定结构，层级变化时失效，低频核对兜底。不能推迟必要的伤害、接触状态或恢复确认。

### I. 线上紧凑，内存中仍偏重

[CombatPacket.cs](../src/SilkConnect/Combat/CombatPacket.cs) 240–303 行：每批至多 24 项，但 `List`、`ToArray`、接收数组和逐项完整 `CombatPacket` 仍产生分配。发送和中继各有 LINQ 过滤与重新组批。模型可演进为批头共享路由、值类型样本存储运动和可选角度透明度。必须先证明发送缓冲区何时不再被 SSMP 持有，不能投递后立即归还。

[DatagramFragments.cs](../src/SilkConnect/Room/DatagramFragments.cs) 已有限制和去重，但每片会扫描超时表、创建临时序列、复制载荷，完成时再组装。[SsmpDatagramFraming.cs](../src/SilkConnect/Room/SsmpDatagramFraming.cs) 也有运行时反射。优先降低实际数据报分片比例，再按测量结果优化清理和复制。独立丢片率 p、分片数 n 时，首次接收不完整的概率为 `1 - (1 - p)^n`；1% 下 10 片约 9.6%，30 片约 26.0%。这不是最终可靠丢包率。

### J. 进度策略和重试不一致

[ProgressRuntime.cs](../src/SilkConnect/Progress/ProgressRuntime.cs) 346–358 行每约一秒重新提议已提交、未共享且本地仍成立的事实。[RoomPlugin.cs](../src/SilkConnect/Room/RoomPlugin.cs) 107、1149–1154 行默认不信任访客进度，[ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs) 1032 行仅放行两个例外。房主拒绝而无回执时，有进度差的访客可能继续发可靠包。不要为减少流量放宽权限。优先采用可恢复的退避；需要协商权限或显式拒绝回执时单独评估协议变化。保留重连、换档和策略变化后的恢复机会。

`AllIds()` 已缓存，成本主要在未提交项的 `HasClaim` 调用。内部扫描间隔 100 ms 并非每秒必执行十次：[ProbePlugin.cs](../src/SilkConnect/ProbePlugin.cs) 265 行普通采样约 250 ms，状态变化可提前触发。可以用变更通知触发局部核对，保留低频全量校验和成功存档回调。

### K. 皮肤需要按实际资源计量

[SkinCatalogRules.cs](../src/SilkConnect/Skins/SkinCatalogRules.cs) 125 行允许 8192 × 8192；按未压缩 RGBA32、不含 mipmap 估算，单张 256 MiB，并非实测占用。[SkinRuntimeEngine.cs](../src/SilkConnect/Skins/SkinRuntimeEngine.cs) 83–104、350–379、679–765 行：普通图集解码后不可读，完整主题另有原纹理备份及可读替换，按 4 个包淘汰时还排除了在用包。按像素格式、原始备份、活跃绑定和空闲纹理分别计量，预估峰值后再解码。不可为腾内存销毁仍在用的图集或丢弃还原数据。

### L. 其余值得做的局部优化

- [EncounterPoseServer.cs](../src/SilkConnect/Room/EncounterPoseServer.cs) 27 行：无视觉的位姿为找一个实体，调用 [EncounterFrames.cs](../src/SilkConnect/Combat/EncounterFrames.cs) 的有序 `Snapshot()`。改用字典按实体查询，保留同 attempt 跨 epoch 可沿用表现、不同 attempt 不继承的语义；完整基线继续有序。
- [CombatSceneObjects.cs](../src/SilkConnect/Combat/CombatSceneObjects.cs) 的 `Find` 对根对象逐一计算路径，`WorldCombat.FindReplicaPrefab`、`WorldAuxRuntime.FindUnambiguousPrefab`、[VisualAssetIdentity.cs](../src/SilkConnect/Combat/VisualAssetIdentity.cs) 存在缓存未命中后的全局搜索。已有冷却，不是每帧必扫。先计单次耗时和未命中原因，必要时按场景注册、共享索引并正确失效。
- `WorldAuxRuntime.Tick` 的集合快照、`RoomClient.SendCombat` 的捕获委托和 `RequiresChunk` 的计长遍历可按频率优化。区分生产路径和测试故障注入、诊断计数路径，不要为了消除 LINQ 破坏迭代时删除的安全性。

## 三、建议实施顺序

1. **低风险且可直接证明的浪费**：A、F、L 中的按实体查询。三项不需要修改协议。检查 J 的重发次数，涉及策略变化则单独处理。
2. **过载和时序**：E 的首次位姿、B 的队列指标与背压、C 的容量分离、G 的活跃集和重入成本。每项先写出相应的不变量，再选择最小改动。
3. **主线程和内存峰值**：H 的初次成本、资源失效和 K 的纹理预算；D 先量后适配，不绕过版本门禁。
4. **长期演进**：I 的轻量样本、按实体类型选择同步粒度、跨模块共享帧预算。以证据决定是否需要新抽象，不整体重写 SSMP 或现有战斗架构。

### 第一批实施边界

允许修改 `Combat/WorldAuxRuntime.cs`、`Combat/NativeOutcomeCatalog.cs`、`Combat/EncounterFrames.cs`、`Room/EncounterPoseServer.cs`；如需覆盖既有按实体查询规则，只改对应的 `tests/RoomRules/Program.cs` 小节。保护当前文件内已有的蓝天使适配。其余优先项是后续任务，不是第一批顺手改动的理由。

静态验收：无关 `EnterState` 不再为 `ForSource` 解析路径，实际候选只解析一次，原生阶段、死亡结算分支不变；非空辅助视觉成功首次创建只解压、应用一次，现有对象更新和延迟创建都可用；普通遭遇战按 ID 取历史表现时不排序，完整基线仍有序。静态推导注明未实机验证。

验证遵守 [AGENTS.md](../AGENTS.md)：先声明通过条件并一次检查本地依赖。可用时只做一次 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build.ps1 -Configuration Release -WithSSMP`，要求实际编译成功、没有跳过构建，生产与测试 DLL 均产出。`Get-SSMP.ps1` 缺少本地 `artifacts/upstream/ssmp-0.3.1/SSMP.zip` 时会下载，故缺依赖时停下，不下载、不替代、不重试。不跑全套测试，不提交、不清理或回退用户改动。

若实施任务包含实机验证，遵循 [双端测试标准](DUAL-CLIENT-GAMEPLAY-TESTING.md)，只从隔离测试档原生入场，默认静音、窗口可见。当前候选为 `Test-NativeBlueAngel.ps1 -VolleyOnly`。现有断言包括访客累计至少 15 个风暴实体、至少两枚活跃弹朝向匹配且光束可见、双端均捕获预警。这只验证功能，不覆盖整场结算、BellBeast 特例或性能改善。记录构建 SHA-256、游戏版本、双端日志和断言，正常退出并恢复快照存档、校验哈希。不得把下节指标当成额外测试授权。

## 四、验收与归因

复用 [PerformanceTrace.cs](../src/SilkConnect/PerformanceTrace.cs)、[DebugFrameCounters.cs](../src/SilkConnect.TestHarness/DebugFrameCounters.cs)、[analyze_room_frames.py](../scripts/analyze_room_frames.py) 和 [UDP 采集说明](../scripts/udp-budget/README.md)。以下只是建议的测量标准，不是本轮测试结果。

| 观测对象 | 应记录什么 | 如何判断 |
|---|---|---|
| 帧时间 | 双端分别记录 P95、P99、最大值、超过 50 ms 的帧和输入状态 | 60 FPS 环境下，稳定可操作窗口 P99 < 25 ms 作为初始目标；首次生成与切场另列 |
| 主线程 | 采样、生成、绑定、关键帧、压缩、解压、应用、引擎 GC 的同帧耗时 | 父子 span 不重复相加，单项不可抢占，1 ms 配置不等于 1 ms 实测 |
| 消息 | 可靠条数与字节、最老等待、合并、过期、容量拒绝、生命周期拒绝、实际应用年龄 | 正常负载下可靠等待 < 100 ms 为初始目标，突发后能排空，结算不得丢失 |
| UDP | 每方向实际字节、数据报、分片、缺片和重传 | 传输丢失、主动覆盖、过期和拒绝分别计数，不从视觉跳动反推网络丢包率 |
| 内存 | 进程私有字节、托管堆回收后低点、原生图形资源、活跃及历史记录和缓存字节 | 同等负载下看低点趋势，区分临时分配、对象滞留、纹理和队列积压；不可用的分配计数不能当成零分配 |
| 权威交接 | 新访客基线字节、首个可用状态、恢复确认和旧生命期拒绝 | 延迟下降不能以错误复活、重复奖励或跳过恢复换取 |

若后续试验统一预算，可先用每帧 2.5 ms 作为讨论起点：收包 0.6、状态应用 0.6、采样 0.5、表现及恢复 0.5、后台维护 0.3 ms。必须根据实际耗时调整，保证重要工作前进；不要把这些数值直接写成未经验证的硬限制。
