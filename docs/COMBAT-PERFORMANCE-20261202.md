# 协议 45：三项性能优化与验证（2026-12-02）

2026-12-02 收尾更新：当前固定候选和准确验收范围见 [综合测试前交接](PRE-INTEGRATION-20261202.md) 与 [机器记录](pre-integration-verification-20261202.json)。下文历史结果继续绑定各自原构建。

本轮已实施高频包精简、玩家动画变化检测、原生 FSM 恢复批次缓存，并补正性能计数的时间窗口。最终 Release 构建及 588 项规则通过；最终构建双端实机已验证 Cog 原生进场、迟入、针击、二阶段交接及远端角色动画。仍有约 221 ms 的交接 Tick 峰值，保留进一步优化和全套回归待办。

结构化数据、完整哈希、原始证据路径和日志错误见 [性能验证清单](combat-performance-verification-20261202.json)。所有实机测试使用独立、隐藏、静音的双端进程和可丢弃存档；本轮六个测试进程已退出。

## 改动

1. **高频包。** 协议由 44 升至 45。WorldPose 仅传 session/visit、epoch、encounter/attempt、entity/lifecycle/revision、运动和压缩表现；PlayerPresentation 保留发送者 connection/visit、序号与压缩表现。路径、HP、命中和原生检查点继续由可靠消息传递。房间保留的晚加入基线从权威 ledger 取身份和 HP，避免紧凑位姿包把它们覆盖为空。紧凑解析清空旧可靠包字段，防止复用解析对象时残留数据。
2. **玩家动画。** 每 0.1 秒至多采样一次，在创建 JSON 和压缩前比较 animator、clip、播放 serial、FPS、循环方式、播放/启用状态。状态变化时发送，0.85 秒后到期补发修复帧（受采样和实际帧率影响）。房间、连接、visit 和远端成员版本变化时重置；本地播放时钟持续递进，不作为每次重发的理由。
3. **Boss 交接。** 同步恢复批次共享一次场景路径/别名索引和组件查询缓存，批次退出即丢弃 Unity 对象索引，避免跨场景持有对象。反射字段元数据按类型缓存。新增代理时刷新相关组件缓存；逐 actor 的准备、检查和原生状态应用保持原有顺序。
4. **测量。** 保留 scene-visit 累计 timing，同时增加独立 windowTiming，标注持续时间、终止原因和字节口径。trace 保存、时间/行数上限、替换和切场景都会结束该窗口。Restore 另列 Parse、SceneIndex、PrepareComponents、PrepareCallbacks、Apply 阶段。

两端必须一起升级到协议 45。已有 PlayerMotion 中的 hollowConnect v0.3.3 来源、提交与 GPL 声明保留。

## 对照数据

游戏为本机 Steam 1.0.30000，build 22479045；SSMP SHA-256 AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8。

### Tut_02 双端静止约 3 秒

用相同场景、同一脚本，从同一 visit 的计数器做前后相减。基线窗口 3.070678 秒，首轮优化窗口 3.082682 秒，差异约 0.4%。下表为 host 端**序列化工作量，含服务端转发，不含 UDP 框架开销**。

| 指标 | 协议 44 基线 | 协议 45 首轮优化 | 本次样本变化 |
| --- | ---: | ---: | ---: |
| WorldPose 序列化次数 | 1484 | 1484 | 相同 |
| WorldPose 字节 | 349372 | 178030 | 减少 49.04% |
| PlayerPresentation 序列化次数 | 83 | 9 | 减少 89.16% |
| PlayerPresentation 字节 | 20929 | 1575 | 减少 92.47% |

guest 端玩家表现为 27 次 / 6817 bytes → 3 次 / 529 bytes。最终构建另跑 3.079123 秒：host WorldPose 1456 次 / 177354 bytes，PlayerPresentation 10 次 / 1745 bytes，维持相同优化方向。

规则测试用实际固定版 SSMP Packet：相同代表性路径与表现数据，WorldPose 137 bytes，对照的完整 WorldSnapshot 232 bytes；它是编码大小测试，不能代替整个会话流量测量。

**口径修正：** 旧报告 timing.network 是 visit 累计值，render trace 的 seconds 可能只代表另一段录制/保存间隔；不能将两者相除推导 KB/s。以上数据来自受控前后差值，仍不是网卡抓包吞吐。优化收益是该场景实测，不外推全游戏。

### Cog 二阶段权威交接

三组都从隔离档经原生入口进入；每组累计计数里恰有 3 次核心恢复。Tick 最大值为本 visit 的观测峰值，未用 render trace seconds 作分母；首轮优化还运行了较长的终局流程，因此不把不同 visit 时长作为严格等时基准。

| 指标 | 协议 44 基线 | 协议 45 首轮 | 最终构建复验 |
| --- | ---: | ---: | ---: |
| Restore 调用 | 3 | 3 | 3 |
| Restore 均值 | 306.377 ms | 55.164 ms | 60.595 ms |
| 单次 Restore 峰值 | 544.921 ms | 158.217 ms | 174.241 ms |
| CombatRuntime.Tick 峰值 | 941.247 ms | 196.534 ms | 221.270 ms |
| SceneIndex 调用 / 成本 | 原实现每个恢复重建，未独立计时 | 1 / 116.430 ms | 1 / 122.193 ms |

首轮 Tick 峰值下降 79.12%，最终复验比同一基线下降 76.49%。SceneIndex 仍一次性花费约 122 ms，是后续优先定位点。尚未达到无明显停顿的目标，其他场景已知的 Capture 尖峰也没有据此结案。

## 规则与实机覆盖

- RoomRules 588 / 588 通过。其中真实 SSMP 包收发/长度/上限/旧状态清理 140 项、动画 cadence 11 项、独立测量窗口 5 项。测试同时修正了现有目录的过时数量断言：跳蚤 30、gated abilities 11；未为使测试通过而改变目录实现。
- 带 SSMP 的 Release 插件与 harness 最终构建零警告零错误；无 SSMP 构建也曾通过，之后的紧凑字段清理仅在 WITH_SSMP 条件内。最终构建曾遇到同时修改中的 UX 文件编译失败；相关文件完成后重建已通过，失败日志保留，未回退他人的改动。
- 最终构建 Cog 原生入口、门外保护、迟入、真实针击与二阶段交接通过。本次最终复验未使用 Finish，终局不归于这个构建的新验收。
- 首轮优化 Cog 原生终局和终局早于本机入场的续接通过，但原 Finish 脚本的 Cog_04 地板出口路线超时。补充实际原生跳跃/步行后，两端均从西侧进入 Hang_07。保留原失败；不把西侧出口补验描述成原地板出口脚本通过，也未确定关闭地板的原因是否与本次改动有关。
- 首轮优化的移动/跳跃/转向/停步脚本、40 个 WorldPose 的 90 ms 人工延迟、普通敌人权威交接和返回迟入均完成。此人为延迟用例不代表公网抖动验收。
- 首轮密集 Glob 用例发起 16 次生成。guest 活跃根对象逐帧记录峰值 **7** 个并发、总计 8 个不同实例，每个都有新网络样本；计数排除了灯光与粒子子对象。只覆盖该投射物族。
- 最终角色专项：host 的远端 Player Container 2 记录 127 帧、53 个新位置样本，115 帧同一动画状态下时钟递进，33 个位置移动帧发生在相邻网络样本之间；包含 Idle、Airborne、Land、SlashAlt、Run To Idle、Idle To Run、Turn。它是逐帧连续性证据，不作为所有纹章/工具效果的视觉验收。

日志仍有 BepInEx Unity log writer、隔离安装中的 steam_api64 初始化，以及 SSMP 缺少处理器/离房后收包错误。基线也存在相同类别的部分错误。扫描到的错误头已收入 JSON；没有宣称零错误日志，也没有证明它们与性能峰值的因果关系。

## 构建与证据身份

| 用途 | 插件 SHA-256 | harness SHA-256 |
| --- | --- | --- |
| 基线 44 | DD2B1B1D39B6DA90099A9F197805979B9EF9F6759C8EAC3F7E55733866BBFB0F | 6A5E79FBB1BF976C6DA10B44634112409A5391DBADEFE9FA8DD4707A21E3705B |
| 首轮优化 45 | 7C6877EF800E1AA5AE26473C0F2D1A60033FB19907706E7ECBC3F0BD93612C11 | 14EECA5AB2A4ACE35F635D4163B61007C3D2ABF140CA81457AD48DF22D150452 |
| 最终复验 45 | FD7F0741954A9EBD8E8A40A7AB2DED1404D973502E76BE477BE1E6542B3A177A | DE8E225943FE9146AF73841808F00FEC71AFD0174D79B1D502301C26CAC7925C |

首轮与最终构建间包含同时进行的其他功能修改和紧凑解析的残留元数据清理，因此分别标识；不将首轮数据冒充最终 DLL 的实测。本轮固定哈希的已验证 DLL 另存于 artifacts/performance-20261202/verified-build/；并行开发仍可继续更新其他模块源码，本文实机结论绑定表中构建。

原始运行位于 artifacts/profiles/perf44-*/、perf45-*/、perf45-final-*/；受控 idle、补充西侧出口、动画与构建/规则日志位于 artifacts/performance-20261202/。所有逐用例目录和 manifest 路径见 JSON，二进制、日志和存档均保持在 Git 外。

复验命令：

~~~powershell
.\scripts\Build.ps1 -Configuration Release -WithSSMP
$perfSsmp = & .\scripts\Get-SSMP.ps1
$perfRuleArguments = @('run', '--project', 'tests/RoomRules/RoomRules.csproj', '-c', 'Release', "-p:SsmpPath=$perfSsmp", '--', '--json')
.\scripts\Invoke-DevTool.ps1 -Tool dotnet -Arguments $perfRuleArguments
.\scripts\Test-NativeBoss.ps1 -HostProfile perf45-final-a -GuestProfile perf45-final-b -Port 28525 -MotionEvidence -MidPhaseHandoff
~~~

本次原始探针 Capture-Idle.ps1、Verify-Optimized.ps1、Verify-Final.ps1 均通过 PowerShell 语法检查；Summarize-Performance.mjs 从原始 JSON 生成机器清单。

## 保留待办

- 对大场景的一次性索引和原生 Capture 继续做预算分析；保持原生 FSM 交接的恢复语义。
- 地板出口关闭/原 Finish 路线超时需单独复现和定位，保留现有西侧物理出口证据。
- 其他密集投射物、Shrine 核心交接、纹章特殊资源/真实 rapid 工具、公网与全套回归仍按原计划验收。

## 2026-12-02 综合测试前收尾复验

最终候选插件 `6025DD925CE33358C02832CAD8BCA64E88CE59169F7CE5573286DE89332E01E0`、harness `9AB18F9D88FBF0F78A4F96666766BE83BB00C2767BB324AD2EA555DA3BD475D5`，协议 45。SceneIndex 逐层索引/只读快照与物理代理类型枚举保留完整恢复语义；同口径 Cog 三 actor handoff.json 从本轮初始 A15BDF57… 的 8.111 / 50.425 / 181.958ms，变为 6.927 / 36.933 / 134.007ms（SceneIndex / Restore 峰值 / Tick 峰值）。前文历史 122.193 / 174.241 / 221.270ms 没有被当作本轮起点。只读同帧新旧索引和代理集合均等价，时序偏差和诊断/玩法区分见交接。

Cog 原地板问题分为产品 OPEN-only 接收者漏登记和脚本跳跃越孔两项，均已修正；native-cog-28574 的双端原地板出口到 Cog_04 通过，不再靠 Hang_07 替代。Shrine 核心交接、完整假死/三 Bind/原生授予/Memory 与已完成档门/退出续接已通过最终候选。仍有 ~134ms Tick 峰值、其他 Capture/公网/密集弹幕预算和连接/退出日志问题，保留为综合测试风险；未宣称无卡顿或零异常。旧实机记录及失败日志不改写。
