# 画面优先的同步接收 MVP

本次工作基于独立工作树 E:/projects/SilkConnect-perf-fix，分支 codex/coop-performance-fix，HEAD dfca3c0c1013db409c24047e10a7dbdad562354a。此前的 GC 延迟、进度采样和 encounter owner 索引改动继续保留。

## 应用路径与事件约束

| 路径 | 应用影响 | 本次策略 |
| --- | --- | --- |
| Member / Visit 回包 | 建立连接身份、visit 与场景成员信息，影响后续验证 | 可靠 FIFO，不合并、不按时间过期 |
| Combat baseline / ready / snapshot、命中与结算、出生/回收、checkpoint | 权威、生命、战斗状态、原生 FSM 和对象生命周期 | 接收层保持可靠 FIFO；已存在的 World 合并规则不变；每帧最多开始 4 个可靠 delivery |
| WorldPose / EncounterPose / Pose / ProjectilePose 的纯运动部分 | 插值位置与方向 | 相同完整作用域内 latest-wins，250 ms 本地排队期限；含视觉或 native payload 的包不进入此通道 |
| PlayerPresentation | 完整玩家动画状态，由串行号/播放时间描述 | 相同连接和 visit 内 latest-wins，250 ms 排队期限 |
| WorldVisual / BossPresentation / Impact / DeathEffect / WorldAudio | 视觉边沿、音效、原生表现 | 不在接收层合并；保留各应用端既有的 TTL、去重和 cosmetic budget |
| Progress | 合并单调 room ledger，触发任务完成队列；Sample 执行原生授予和异步 SaveGame | 每个可靠声明均进入 handler；按 17 个类别轮转对账，不清除 shared ledger；每轮只处理一个 facility 来源；原有存档成功确认、失败重试、跨档验证仍保留 |
| Presence | HUD、地图、RTT、队友状态 | 按 session / player / connection / visitRevision latest-wins，1 s 本地排队期限；echo 保留 FIFO |
| Ranking | 累计贡献和 attempt/epoch/revision 验证 | 保留可靠 FIFO，沿用服务端节流与客户端顺序验证 |
| Teleport 回复与 Tick | 放置本地角色、原生跨场转场与到达超时 | 保留 FIFO 和 serial 验证；不合并、不 TTL 丢弃，不延后转场落点处理 |
| Map / HUD | 原生 marker、Unity UI 更新 | 每次 map Tick 最多实例化一个 marker；HUD 100 ms 更新，抑制检查仍每帧执行 |

## 队列与预算

可靠消息使用一个全局 FIFO，保留跨子系统原始顺序。实时通道使用固定上限 512 个 key 的字典与轮转队列。key 包含 room 消息流、具体 CombatKind、session、visit、epoch、encounter、attempt、实体、lifecycle、publisher 及 publisher visit；玩家动画另外使用 attacker connection，投射物使用 launch Revision 与 AttackSequence。

每个实时条目记录到达时已入队的可靠序号。只有可靠前缀已交付后才能应用这个条目，避免姿态超越成员身份、出生、基线。更新同一个条目时也更新其栅栏；前后两次入队时间分别用于 latest 延迟和首次等待时间。旧 revision 不覆盖新 revision。连接重置清空两个通道，并用 generation 拒绝跨连接延迟回调。

RoomClient 接收总预算为 1 ms / Unity 帧、最多 32 次取包、最多 4 个可靠包；过期条目也消耗取包次数。每 3 个可靠包给满足栅栏的状态一次机会。命中回调中的重复 DrainIncoming 与 LateUpdate 共用同一帧的余额。

World 快照由每帧最多 6 个降为 2 个；快照、checkpoint 入应用队列、视觉和姿态的完整处理项共享 1 ms 的开始预算。未完成的 snapshot 和 repair 工作继续排队，权威 promotion 仍等待 pending 和 checkpoint 队列清空及原生恢复确认。权威恢复本身也按 actor 分帧：所有 scope 共用每帧一次原生恢复额度、处理项之间检查 1 ms 预算；重试等待中的 actor 不占用额度，其他 actor 仍可前进。

这些预算在完整处理项之间让出主线程，不会抢占正在运行的 Unity 调用、JSON 解码或 JIT 编译；因此不能从 1 ms 配置推出任何一次原生调用必然小于 1 ms 或 50 ms。首次接收、权威切换、原生 UI/转场与 Boss 路径必须由实机 trace 验收。

Progress 的常规类别轮转间隔是 100 ms；17 类在没有存档/剧情/UI 阻塞时名义周期约 1.7 s。存档繁忙、弹窗、原生拾取或剧情保护会进一步推迟，shared ledger 一直保留事实以便继续重试。facility 在自己的轮次内按来源循环，多个设施的最终修复需要多个轮次。这个 MVP 用更长的最终一致延迟换取分散的原生调用。

## 指标与可复核证据

沿用 PerformanceTrace 的固定 ring buffer 和数值结构体：kind 5 接收 drain、6 单项应用、7 Combat Tick、8 map purchase、9 Presence、10 Map、11 Teleport、12 HUD、13 Progress 对账、15 Room LateUpdate。kind 14 的 stage 10..17 分别记录可靠深度、实时深度、累计合并、累计跳过、latest 应用到 handler 延迟、首次排队延迟、本次 delivery 数和剩余深度。

kind 6 的结束值编码为 (RoomMessage << 32) | CombatKind，非 Combat 的低位为零。kind 16 stage 10..13 是接收至 World snapshot / visual / pose、Encounter pose 实际原生应用的耗时；kind 17 stage 10 是 ProgressId，紧邻 stage 11 是收到声明至成功 SaveGame 回调的耗时。没有记录的路径不能从这些字段推断已经验收。

修复了此前未写出的短 span 仍消耗 ring 事件编号的问题：span identity 与已写入 event identity 现在分开。测试框架的 debug.syncTrace 可启停、导出 trace 并读队列计数；只存在于隔离测试 harness。逐帧 frameCounters.localOperable 同时检查 PLAYING、无转场/暂停、角色存活、未 relinquish control 与 CanInput。Room LateUpdate 的总 span 无阈值过滤，每帧保存；超过 10 ms 时，kind 15 / stage 10 额外保存同帧状态位（PLAYING=1、转场=2、暂停=4、存活=8、控制已让出=16、CanInput=32）。正常可操作组合是 41。

测试覆盖 10,000 个实时样本合并、1,000 个可靠结果保序最终交付、基线栅栏、expiry、容量、pool lifecycle、重连身份、热路径零分配以及 100,000 个阈值过滤 span 的记录保留。零分配结果来自 net9 规则进程；不冒充 Unity Mono 的逐帧分配测量。

## 首次调用与原子工作边界

插件初始化时使用一次性 inactive GameObject 预热压缩往返、紧凑动画解析、泛型动画状态比较器、播放序号缓存、ReplicaPresentation 空 clip 停止路径，以及带简单物理组件的 native checkpoint 捕获/JSON/恢复往返。这个对象从未接入真实 avatar 或存档，释放回调缓存后销毁；失败只记录日志，不在玩法帧中重试。不能以预热成功推断所有 Boss、JSON/FSM 或真实 clip 路径均已预热。

kind 18..21 分别测量压缩、解压、玩家动画解析与应用；22..31 拆分玩家 Tick、Encounter、World、绑定扫描、原生观察安装、scope 轮次、scope 同步、队列应用、延迟命中、权威采样；32..38 继续拆分玩家状态采集/比较/发送、单个世界快照、权威恢复、checkpoint 采集和视觉 keyframe。kind 39 记录每个实际开始的 promotion actor 恢复，便于验证跨 scope 的单帧上限。原子 Unity 操作、单 actor 原生恢复和 Harmony.Patch 尚不能抢占；实机全程 trace 必须覆盖这些边界，不能只用等待稳定后的窗口宣称全面验收。

## 来源

参考 E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md；对应源基线 v0.3.3 = 007221ec23a1c3e1d15adea28e96e147c07ac75f。只参考其基线/连接/生命周期设计；本次没有复制 hollowConnect 源码或引入额外第三方代码。

实机证据、构建哈希、实际游戏版本和已验证/未验证项见 E:/projects/SilkConnect-perf-fix/artifacts/frame-first-20261205/acceptance-summary.md。该目录和一次性存档、游戏二进制都不进入 Git。
