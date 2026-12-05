# SilkConnect 联机重构第一阶段验收记录

工作分支为 `codex/coop-performance`。`2b81f71` 增加帧级同步与 GC 采样，`3261a1c` 限制普通位姿应用并抑制静止抖动，`5f7a917` 增加房间主线程接收预算、紧凑位姿协议和首击修复。联机协议升级到 57，双端须使用同一协议。

## 帧时间

在同一台机器运行两个隔离客户端，帧率上限 60。`Bone_03/right1` 包含离线、单人房间、双人同场和同场复跑各两个约 10 秒的客户端窗口。用相邻 `frameTimes` 的差值计算整个帧间隔，合并八个窗口后用线性插值计算分位数。阈值为严格大于。同步阶段使用墙钟埋点，父子阶段可能重叠。原始 traces 和两个运行 manifest 保留在 [全帧对照](../artifacts/frame-study-refactor-p57-20261204-234130-946/whole-frame-analysis.json)。采样入口为 [Measure-FrameStudy47.ps1](../artifacts/Measure-FrameStudy47.ps1)，场景设为 `Bone_03`、入口 `right1`、窗口 `10` 秒。

| 样本 | 间隔数 | P95 | P99 | 最慢 | >30 ms | >60 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 原始基线 | 4,722 | 19.277 ms | 28.288 ms | 237.228 ms | 15 | 1 |
| p57 性能样本 | 4,734 | 19.299 ms | 28.010 ms | 220.605 ms | 14 | 2 |
| 原始基线，仅双人同场复跑 | 1,167 | 21.082 ms | 28.242 ms | 237.228 ms | 5 | 1 |
| p57，仅双人同场复跑 | 1,175 | 19.752 ms | 27.453 ms | 220.605 ms | 4 | 2 |

p57 最慢帧止于房主 Unity 帧 5855。此区间 Gen0 计数增加 1，权威采样为 0.001 ms，编码、接收应用和两类队列应用均没有测得开销。带埋点的改造前复跑最慢帧为 237.273 ms，同区间 Gen0 增加 1，接收应用为 0.096 ms。p57 另一帧为 67.713 ms，Gen0 计数保持不变，接收队列排空 0.002 ms、等待 0.997 ms。样本支持 GC 时间关联，分配来源、GC 实际耗时和玩家报告的周期性卡顿根因仍待定位。测量覆盖 SC 主线程回调应用，不覆盖 SSMP 解码、引擎渲染或操作系统调度的单独成本。

房间回调按连接代数进入 FIFO，每次排空至多 32 项或约 1 ms，首项总能执行。待应用的普通世界位姿按实体合并，由多个作用域共享应用预算。命中路径在基线尚未完成时允许提前排空一次，因而同一帧可超过一次预算，单个回调也可以超过软限。位姿死区减少低速抖动，周期性修复继续发送。可靠基线、结算、场景访问、实体生命周期和修订号检查继续保留。

### 60 秒双端帧采样

`Measure-RoomFrames.ps1` 从两个一次性存档进入 `Bone_03/right1`，依次记录双端离线、仅房主联网、双人同场和同场复跑。八个窗口均为 60 秒、60 FPS 上限。TestHarness 在 `LateUpdate` 预分配缓冲区内记录 `Stopwatch`、Mono GC 计数、Unity `ProfilerRecorder` 和既有 SC 分阶段计时，采样完成后才序列化。`LastValue` 标到前一个完成的 Unity 帧。相邻 `LateUpdate` 之间跨 Unity 帧边界，分析同时保留区间两端的引擎帧证据。 [原始证据和运行清单](../artifacts/frame-study-p58-counters-60s) · [分析](../artifacts/frame-study-p58-counters-60s/analysis.json)

| 窗口 | 客户端 | P95 ms | P99 ms | 最慢 ms | >30 ms | >60 ms | >80 ms |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 离线 | 房主 / 访客 | 17.835 / 17.894 | 23.332 / 23.502 | 27.971 / 26.937 | 0 / 0 | 0 / 0 | 0 / 0 |
| 仅房主联网 | 房主 / 离线访客 | 18.826 / 18.739 | 25.003 / 24.689 | 59.524 / 519.323 | 9 / 13 | 0 / 2 | 0 / 1 |
| 双人同场 | 房主 / 访客 | 18.425 / 18.461 | 24.214 / 24.350 | 198.081 / 170.082 | 4 / 4 | 1 / 1 | 1 / 1 |
| 双人同场复跑 | 房主 / 访客 | 18.819 / 18.648 | 24.955 / 24.392 | 176.913 / 180.215 | 11 / 10 | 1 / 2 | 1 / 1 |

五个超过 80 ms 的区间均见 Gen0 增量及对应终止帧的 `GC.Collect`。同场的四次回收分别为 167.379、142.875、145.839、149.687 ms。仅房主联网期间，另一端仍离线时出现 519.323 ms 区间及 466.727 ms 的回收。五个区间中 SC 房间排空最多 0.012 ms，八个窗口最高为 0.272 ms、峰值队列 22。另有 63.267 ms 离线及 67.571 ms 同场区间，两次 Gen0 均无增量，`GC.Collect` 均为零。该零售构建的 `GC Allocated In Frame` 和 `GC.Alloc` 均不可用，Mono 每线程分配计数也始终为零。`GC Used Memory` 仅代表采样时堆占用。回收解释了本轮最大的尖峰，分配来源及玩家报告的约 80 ms 卡顿仍未建立对应关系。

生产插件 SHA-256 为 `5B2716DBE596F24BF745E79C394589BB6F14CD43BDA2F749929BCC52612335D0`，TestHarness 为 `A7EE9C994A3FF3419ABC032D17FD118BDABA7B44A4E96D6FF4450B6AB91DCA39`。Release 零警告、零错误，3 秒双端冒烟和 60 秒对照均完成。运行日志保留了隔离启动时的 BepInEx 日志写入器提示、SSMP Steam API 缺失提示和房主退出阶段的连接关闭提示。数据来自 UDP 房间。

```powershell
./scripts/Build.ps1 -Configuration Release -WithSSMP
./scripts/Measure-RoomFrames.ps1 -HostSave $hostFixture -GuestSave $guestFixture -OutputDirectory $output -Seconds 60
python ./scripts/analyze_room_frames.py $output --out (Join-Path $output 'analysis.json')
```

## UDP 流量

对照为 HC `Crossroads_01` 和 SC `Bone_03`，同机回环，按方向分别累计实际 UDP 数据报，房间总量为四向之和。表格使用十进制 KB/s 的 UDP 载荷。原始 CSV 和 `summarize.py` 也保留 IPv4/UDP 开销口径。普通场景是近似负载对照。 [统一抓包汇总](../artifacts/hc-sc-udp-20261204/summary-compact-p57.json)

| 窗口 | 方向 | HC KB/s | SC KB/s | SC / HC |
| --- | --- | ---: | ---: | ---: |
| 同场站立 | 房间总量 | 36.76 | 40.36 | 109.8% |
| 同场站立 | 房主上行 | 11.20 | 14.64 | 130.7% |
| 同场站立 | 房主下行 | 7.12 | 5.53 | 77.7% |
| 同场站立 | 访客上行 | 5.85 | 5.03 | 86.0% |
| 同场站立 | 访客下行 | 12.58 | 15.15 | 120.4% |
| 房主移动 | 房间总量 | 42.48 | 42.37 | 99.7% |
| 房主移动 | 房主上行 | 14.00 | 15.58 | 111.2% |
| 房主移动 | 房主下行 | 7.19 | 5.54 | 77.0% |
| 房主移动 | 访客上行 | 5.84 | 5.03 | 86.0% |
| 房主移动 | 访客下行 | 15.44 | 16.23 | 105.1% |

同场站立的房主上行由之前约 18.7–18.8 KB/s 降到 14.64 KB/s。普通位姿保留会话、访问、epoch、作用域、attempt、实体、生命周期、修订和运动值。房主同场复跑中的应用层序列化统计由 2,284 个 `WorldPose`、221,548 B、最大 97 B 变为 2,308 个、143,096 B、最大 62 B。该统计含本进程服务端转发且排除 UDP 封装。Boss 和遭遇战的 150% 门槛待验。

### 普通场景弱网回环

HC `v0.3.3` Unity 6 发行包运行在本机 Steam《空洞骑士》`1.5.12620`，与 SC 协议 58 在同一台机器顺序运行。两款游戏分别选 `Crossroads_01` 与 `Bone_03` 作为普通场景近似对照。中继对每向施加 40 ms 延迟、均匀 ±10 ms 抖动和 1% 配置丢包，独立流随机序列的 seed 为 `410581`。每个站立或移动窗口约 10 秒。统计到达中继的实际 UDP 数据报，含中继丢弃的报文及实际重发。复跑的整轮中继处置记录 HC 丢弃 85/6,888 个报文，SC 丢弃 80/6,621 个。 [首轮](../artifacts/hc-sc-udp-20261204/summary-weak-p58.json) · [复跑](../artifacts/hc-sc-udp-20261204/summary-weak-p58-reproduced.json)

| 窗口 | 方向 | HC KB/s | SC KB/s | SC / HC |
| --- | --- | ---: | ---: | ---: |
| 站立 | 房间总量 | 36.86 | 40.39 | 109.6% |
| 站立 | 房主上行 | 11.54 | 14.70 | 127.4% |
| 站立 | 房主下行 | 7.14 | 5.54 | 77.6% |
| 站立 | 访客上行 | 5.80 | 5.05 | 87.1% |
| 站立 | 访客下行 | 12.38 | 15.09 | 121.9% |
| 移动 | 房间总量 | 39.83 | 42.23 | 106.0% |
| 移动 | 房主上行 | 13.09 | 15.62 | 119.3% |
| 移动 | 房主下行 | 7.16 | 5.54 | 77.4% |
| 移动 | 访客上行 | 5.85 | 5.03 | 86.1% |
| 移动 | 访客下行 | 13.74 | 16.04 | 116.7% |

复跑含 IPv4/UDP 头时，站立和移动的房间总量分别是 HC 的 108.2% 和 105.2%。首轮按同一口径分别为 106.0% 和 105.5%，按 UDP 载荷分别为 107.0% 和 106.4%。两次普通场景对照均低于 150%。Boss 和遭遇战的同口径 HC 对照待采。

SC 两轮使用 `aad0b41` 的生产插件 `5B2716DBE596F24BF745E79C394589BB6F14CD43BDA2F749929BCC52612335D0`，首轮 TestHarness 为 `A48F33F16118C6D43CA7FF69BB570BA08FC1365AB9309C1B29E43A26C98BE921`，复跑的 TestHarness 为上节 GC 探针版本，流量脚本没有启用帧探针。HC 的 Unity Player 版本为 `6000.0.61f1`，两轮 HKMP DLL SHA-256 为 `2DBB2794B255379755E3BFB0AEF52FA2821CD2E7C05B4F22A8A0B6C2A1FB7B0F`，HollowConnect DLL 为 `E9A1285FD4FC9E0F07450DDEBCAF875916A7CC8C5024397EF70E427C0D0C7551`。复跑的 HC 测试插件为 `F28B5BF8F4A711EC16C27D65148CB93424F655792B1B65557EF48A6762F38478`。其他哈希见运行清单。

复跑工具在 [scripts/udp-budget](../scripts/udp-budget/README.md)。两轮均保留 `windows.json`、`udp.csv`、`udp-disposition.csv`、安装或运行清单及移动轨迹。HC 采集插件从独立测试代码调用游戏原生过渡和输入入口，HC 生产源码依据 `v0.3.3` 作为设计参考。

## 构建与实机证据

Silksong `1.0.30000`，Steam build `22479045`，Unity `6000.0.50f1-uum-100966-branch1`，SSMP `0.3.1.0`。游戏 `Assembly-CSharp.dll` SHA-256 为 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，SSMP SHA-256 为 `AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8`。

| 用途 | SilkConnect DLL SHA-256 | TestHarness DLL SHA-256 |
| --- | --- | --- |
| 原始帧基线 | `46BB542AC62A1270FE124F48844E7D588A91446AD5773D7E1EBF854936AE9DB2` | `8889FA9250CA6AA0CC56D436FFD654E20017BCB638516521AD6F63BEE2B2EE6E` |
| 带埋点的改造前帧基线 | `64EADF43A898273A95C6E39559605C50CBB98485174D19FFBCCBF8279D503D16` | `B90320C9C32131487B0CDC8A2F7D023733B096C4A14CE76A2C2DD6DC9557F600` |
| p57 帧样本 | `A305033DF781343AF74EBDC98AB253C62F74D162166E6A2FEC296AD9ED1AE778` | `E6A2EF55DED4581265A647234E0BDE7C6B2E85CA0D45E146FA664D54427B795F` |
| p57 UDP 样本 | `BAAC1E4A06D3680D34EF559B6D8A493519C86EC124886EC7D8A585C1085AEAB2` | `4392FD2F49ACF9FFA0DF202F2E9601CC7131A0F0CDAA80C517F6C454E5932734` |
| 首击修复后的 Release 回归 | `B94D312B2CFF15C38D7C4F1BE856DBF2467FB9D38E41E54CD06A22749BEC3978` | `225E9332691ED8B248B90E512444118725D6DB392F9A30BACE5662A29F72E599` |

- `scripts/Build.ps1 -Configuration Release -WithSSMP`，零警告、零错误。纯规则合计 1,831 项通过。PowerShell 语法、开发命令、CIL 和场景资源探针通过。`Test-DevTools.ps1` 现于成功分支清除预期失败遗留的 `$LASTEXITCODE`。 [规则结果](../artifacts/final-rules-20261205/report.json)
- `scripts/Test-WorldRecovery.ps1` 验证敌人受伤或死亡后的迟入、缓存接管、救援状态恢复、新实例以及非正常断线交接。 [世界恢复房主运行](../artifacts/profiles/cadence-world2-a/runs/20261204-235059-971-a33f2f81/run.json)
- `scripts/Test-FirstCombatHit.ps1` 验证 `Bone_03` 与 `Mosstown_02` 访客原生首击，分别在 94 ms 与 129 ms 内双方显示相同 HP，访客未在本地重复结算。 [首击房主运行](../artifacts/profiles/first-combat3-a/runs/20261205-001039-716-e8cc9bd2/run.json)
- `scripts/Test-LibraryEncounters.ps1 -ApproachFixture -ReadyTimeout` 验证第一位入场者的 `EncounterReady` 丢弃后，由第二位原生入场者接管，epoch 1 变为 epoch 2。双方用原生攻击推进并通过结算后的场内门，另一个遭遇的控制器保持独立。此用例覆盖故障接管和进行中入场，该普通遭遇的完成后迟入与重连仍待实机验收。 [遭遇回归](../artifacts/library-p57.log)
- `scripts/Test-NativeBoss.ps1 -Finish` 验证 Cogwork Dancers 原生入场、原生针击伤害同步、首位权威离开后接管、另一端完成前重连且完成后再入场、当地续接与打开地板门，双方进入 `Cog_04`。该轮首击者为房主客户端，访客当时为战斗权威。 [Boss 回归](../artifacts/native-cog-p57.log)
- `scripts/Test-GuestProgressIsolation.ps1` 验证 `TrustGuestProgress = false` 时，访客原生取得珊瑚钟殿钥匙不会使房主账本或存档获得钥匙。房主保存并重新加载后仍为原状态。另有隔离回归验证房主来源合并、访客消费后重连及重启不会补发、另一存档槽独立收到。 [默认隔离报告](../artifacts/profiles/guest-progress-a/runs/20261205-004549-140-dd6725b4/guest-progress-53858-f4f6e48b) · [消费与重启](../artifacts/profiles/p8reg-1205-b/runs/20261205-003133-876-4c6ab553/BepInEx.log)
- `scripts/Test-UnlockProgress.ps1 -Movement -FreshSaves` 使用新档及不同装备，验证房主原生授予疾风步与蛛攀术后，访客先保存再弹窗，装备和弹药保持原值，回访神龛进入 `Ability Collected`，重连和重新启动后无重复奖励。`-FreshSaves` 会要求未占用的隔离档位。 [移动能力回归](../artifacts/progress-regression-20261205/movement-fresh.log)

- `scripts/Test-UnlockProgress.ps1 -Movement -FreshSaves -GuestClingGrip` 在隔离房主启用 `TrustGuestProgress = true`，用不同档位验证房主原生授予疾风步、访客原生授予蛛攀术。房间从当次连接成员记录校验各自的来源，接收端先写档再弹窗，双方保留各自的负载基线。访客回访进入 `Ability Collected`，重连和重启后两项均无重复补发。 [双向移动能力回归](../artifacts/progress-regression-20261205/movement-bidirectional-fixed.log)

## 原生蕾丝初战

本机 Steam 资源确认 `Bone_East_01/right3` 进入 `Bone_East_12/left1`。`Boss Scene[0]/Lace Boss1[0]` 的 `Control` 提供 `Start Battle`，本地 `HealthManager` 的序列化 HP 为 250。原生死亡效果拥有 `defeatedLace1` 写入，`Boss Scene` 另有读取该旗标的停用条件，`Control` 的 `Death Pose` 也会出现在通往 `Idle` 的分支。完成态适配需要确认本地入场、死亡表现、旗标写入和门信号的顺序。静态出口为 `left1 → Bone_East_01/right3`、`right1 → Bellshrine_05/left1`、`bot1 → Room_Forge/top1`。 [FSM 与出口](../artifacts/lace-bone-east-12-scene-p57.json) · [死亡与入场组件](../artifacts/lace-bone-east-12-boundary-p57.json)

协议 58 的蕾丝适配复用同一套遭遇入场、权威检查点、结算和迟入基线。`Control` 在本地原生入场后才纳入战斗检查点。权威端保留死亡快照及退场位置，原生对象回收时不会覆盖完成依据。迟入端在本地入场后用原生死亡流程创建退场对象，由该对象发出 `BG OPEN`。

`Test-NativeLace.ps1` 用两个一次性存档全程复跑。访客先以原生针击命中并获得伤害归因，再接管战斗，最终榜单给同一访客结算 250 伤害。原房主在场外重连，原生入场后续接本地退场。双方均写入 `defeatedLace1`、打开战斗门并实际走到 `Bellshrine_05/left1`。竞技场外的独立机关门由测试 fixture 预设开启。使用 Silksong `1.0.30000`、Steam 构建 `22479045`、SSMP `0.3.1.0`。Release 构建零警告零错误，插件 SHA-256 为 `BADD59400748E41942342D9BC1EBE35DD334EE53EFAB267410609FF67A4B19D5`，1,832 项规则通过。 [完整双端日志](../artifacts/native-lace-p58-full.log) · [最终规则报告](../artifacts/lace-work-2ad5fc68/artifacts/rules-p58-final.json)

复跑时先构建 Release 插件和 TestHarness，再给两个互异测试 profile 分别运行 `Start-Debug.ps1 -RoomTest -BossRanking -DebugMod -Configuration Release`。随后给 `Test-NativeLace.ps1` 传同一对 profile 名和两个能载入正常玩法的隔离存档副本，参数为 `-HostProfile`、`-GuestProfile`、`-HostFixture`、`-GuestFixture`。脚本通过原生场景出口进入竞技场并为双端分别保存结果。

## Library Acolyte 清场与奖励

实机发现 `BattleScene.EndBattle` 会写入完成旗标并开门。场景原生的 `CheckCompletion` 负责激活指定奖励物，但只在控制器初始化时由游戏调用。联机终态现在让带结算对象的控制器在当前访问补跑一次该原生协程。拾取物自行读取本地原生领取回执。 [本机构建 CIL](../artifacts/library-p58-check-completion-il.txt)

`Test-LibraryEncounters.ps1 -ApproachFixture -Acolyte -LateCompletion` 使用两个隔离档。房主以原生针击清掉六波敌人。访客清场后连回房间，走入竞技场的原生触发范围后获得完成旗标、开门和一个可领取的 `Rosary_Set_Large`。访客经游戏原生拾取接口领取，数量从 0 到 1。保存、回标题、载档并重连后，原生场景回执仍在，数量为 1，奖励物保持不可领取。两端均通过竞技场右门。 [实机日志](../artifacts/library-p58-reward-r4.log) · [领取计数](../artifacts/lace-work-2ad5fc68/artifacts/profiles/library-p58-guest/runs/20261205-131213-902-29641cbf/library-28374-d89f77ca/reward-counts.json)

该轮使用同一 Silksong 和 SSMP 版本。Release 构建零警告、零错误，SilkConnect DLL SHA-256 为 `5B2716DBE596F24BF745E79C394589BB6F14CD43BDA2F749929BCC52612335D0`，TestHarness DLL SHA-256 为 `A48F33F16118C6D43CA7FF69BB570BA08FC1365AB9309C1B29E43A26C98BE921`。1,832 项规则通过。 [规则报告](../artifacts/lace-work-2ad5fc68/artifacts/rules-p58-library.json)

## HC 复用与边界

对照为 HollowConnect `v0.3.3`（`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`），以其 `docs/technical/SILKSONG-COOP-PORT.md` 为设计说明。连接代数、快照与实时消息排序、基线重放、来源去重、伤害账本和历史采样可作为纯规则复用候选。SSMP 已承担传输与客户端回调，房间派发和线上编码依赖该版本 SSMP 的接口。Silksong 的实体标识、HealthManager、PlayMaker 状态、场景门、死亡表现和保存回执需要本机运行时适配。

这一阶段新增的派发、编码、预算和首击逻辑由 SilkConnect 实现。基线中已有的 `PositionHistory`、救援与 HUD 源码保留各文件的上游标注。HC 自有代码为 GPL-3.0-only，原 HKMP 部分为 LGPL-2.1-or-later。后续复制源码时应逐文件保留上游版权、许可证和精确提交出处，并核验发行时所需第三方许可材料。运行时二进制、存档、插件和原始证据均保留在本地。

## 权威恢复与 Boss 流量收尾

`4be57fb` 修复接管时尚未初始化的 PlayMaker `NamedVariable` 包装类型，并重用遭遇战 HP 采样缓冲。`0a2bdeb` 将遭遇原生 FSM 检查点保留在房间服务端，在可靠升权基线中交给下一任权威。副本仍接收视觉、坐标、接触和结算消息。同生命周期的 HP 发布省去重复的完整表现和原生状态，同生命周期的待应用视觉继续保留。普通场景维持此前的实时检查点路径。线上编码仍为协议 58。

Silksong `1.0.30000`、Steam `22479045`、SSMP `0.3.1.0`。Release 插件 SHA-256 `1B6113645F4091A6129592DE3A0E48201CEFC4F96E282A7ED4159CF7AA5A2EFA`，TestHarness SHA-256 `F92F0A9E58ADC7079664E1D14C71E7461F4F39ADDC76A513B1BF7052EF546C05`。Release 构建零警告零错误，本轮九组规则共 1,638 条通过。Cog 双端干净回环验证了原生针击、战中迟入、权威接管、完成态重连续接及两端原生出口。数据见本地 `artifacts/native-cog-server-checkpoint-r1` 及同名 `.log`。

Cog 首击期的 SC 房间尝试载荷从 61.63 降到 48.67 KB/s（−21.0%），绝对载荷从 848,349 B 降到 697,710 B。10 秒应用层统计显示房主进程发送的 `WorldCheckpoint` 从 88,733 B 降到 0 B，访客权威仍发送 91,736 B。主要收益来自去掉副本方向的一跳。权威端周期检查点的采样、压缩与长帧效应仍需单独测量。

HC `v0.3.3` 用 Steam Hollow Knight `1.5.12620` / Unity `6000.0.61f1`，运行假骑士原生进入、伤害、交接、返回和毛里克原生结算、领取、退出与完成态重入。发布插件 SHA-256 `E9A1285FD4FC9E0F07450DDEBCAF875916A7CC8C5024397EF70E427C0D0C7551`。Boss Smoke SHA-256 `A6D334C2DBAE41C1F657D893CFD670B89BBC1D5AA80B228E46326BAB24536D47`。可选 Steam 模块 SHA-256 `232FA71371280392C80E3FE6FF1CD1AE4E2102834CD0D4E7438F62BA0C735E4E`。下表按房主上行、房主下行、访客上行、访客下行排列四向载荷速率。单位为十进制 KB/s。

| 阶段 | HC / SC 时长 | HC / SC 总载荷（B） | HC 四向 | SC 四向 | SC / HC 总载荷速率 |
| --- | ---: | ---: | --- | --- | ---: |
| 原生入场 | 7.795 / 11.635 s | 257,387 / 347,362 | 9.77 / 7.13 / 5.90 / 10.22 | 5.17 / 8.29 / 10.51 / 5.89 | 90.4% |
| 首击 | 4.325 / 14.334 s | 150,217 / 697,710 | 10.04 / 7.31 / 5.85 / 11.54 | 5.73 / 13.71 / 22.94 / 6.30 | 140.1% |
| 交接 | 9.556 / 0.454 s | 442,990 / 34,663 | 6.01 / 7.13 / 25.66 / 7.56 | 34.90 / 36.02 / 5.12 / 0.35 | 164.8% |

HC 首击使用测试夹具调用原生 HealthManager。SC 使用游戏针击。两者的权威方向和窗口长度不同。交接速率超过 150%，同等负载的 Boss 与遭遇战硬指标尚未验证。加计 IPv4/UDP 头后首击速率比为 134.8%，交接为 153.5%。完整分方向数据见本地 `artifacts/hc-native-boss-p58-udp-r3-vs-sc-server-checkpoint-r1.json`。采集入口见 [UDP 对照复跑](../scripts/udp-budget/README.md)。

Cog 弱网样本使用每向 40 ms、均匀 ±10 ms、1% 丢包和 seed `410581`。战中迟入、针击和接管通过。访客重连触发 SSMP DTLS 握手超时，弱网末段迟入与原生退出未获证实。验收脚本现在在结束战斗前检查访客房间就绪，并单独记录重连窗口。失败证据保存在本地 `artifacts/native-cog-server-checkpoint-weak-r1` 及同名 `.log`。

蕾丝通过原生港口转场、战中迟入、针击、权威交接、结算、已完成状态迟入与战斗门释放。收尾复跑的排行榜逐笔核对了接管前转发的 91 点及接管后本地针击的 119 点，合计 210 点。另一次日志记录 Boss 处于原生熔岩伤害状态时的 40 点扣血。脚本按独立探针记录的实际扣血断言排行榜，并限制过量伤害计入。收尾复跑在房主东侧出口输入脚本超时，该版本的东侧原生出口仍待复验。未改动原生出口断言。记录见本地 `artifacts/native-lace-server-checkpoint-r3.log` 及对应运行的 `native-ranking-reconciliation.json`。

60 秒同场剖面中最慢帧仍为 170–198 ms，主要尖峰与 Unity `GC.Collect` 对齐。玩家报告的约 80 ms 卡顿及对应分配来源仍待定位。这次 Boss 流量采样未生成可直接和 60 秒同场剖面对照的帧分位数。
同一生产构建的 Library Acolyte 双端回归通过独立入场路由、原生针击清场、结算和两端本地门退出。迟入访客恢复遭遇，只领取一次原生奖励，重载和重连后奖励没有重复发放。完整日志保存在本地 `artifacts/native-library-server-checkpoint-r1.log`。
