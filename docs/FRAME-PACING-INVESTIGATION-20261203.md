# SilkConnect Hotfix51 卡顿调查与代码审计交接

2026 年 12 月 3 日（北京时间）  
本报告覆盖稳定同房时的周期性微卡、两端长帧和关闭皮肤管理器对照。  
已确认原版皮肤重复恢复，并复现关闭皮肤后的长帧。玩家反馈的固定节奏微卡仍待定位。

> **2026-12-03 补充**：现场症状已修正为"移动中偶发约 200ms 长帧，房主开房、无人加入也复现"。回查既有产物后，`WorldCombat.ObserveNative` 的单次最高值为 115–309ms，与该症状吻合；证据与修复方向见第 9 节。前文的固定节奏结论保留为历史测量。

## 1. 给扫项目的人

| 先看 | 已有证据 | 还需要查什么 |
| --- | --- | --- |
| 默认皮肤恢复 | 双方使用原版皮肤时，约每 0.35 秒恢复一次远端原版材质。两端日志分别记录 113、114 次 | 给既有容器的默认状态加幂等判断。验证容器重建、切换皮肤和离场清理后仍能正确恢复。单独测这条路径的耗时与分配 |
| 双端卡顿与环境基线 | 皮肤完全关闭仍有约 1.44 / 1.46 秒的近同步长帧，两端 GC 计数均未增加 | 用两台机器有画面复现，并在同一时间轴看游戏主线程、渲染等待、操作系统调度和测试日志 I/O |
| 客机同步应用 | 客机 `WorldCombat.ApplyQueued` 单次最高 11.192 ms，`ReplicaPresentation.Apply` 单次最高 9.812 ms。房主与客机在本场景的接收负载明显不同 | 给包派发整批、应用队列和副本呈现加同帧关联。确认是在本来较忙的一帧上叠加开销，还是卡顿后的积压消化 |
| 救援 Boss 巡检 | 同房时两端约每 0.25 秒扫描。窗口内单次均值约 1.57–2.33 ms，最高 4.931 ms | 从 `BattleScene` 与敌人判定入手，测遍历与列表分配。评估事件驱动及低频兜底，保留迟生成、增量场景和胜利救援语义 |
| 托管分配和 GC | 185.350、377.970、342.453 ms 三个客机长帧间隔内观察到 GC 计数增加 | 抓每帧 GC 标记、分配量和具体堆栈。区分谁持续分配、GC 在哪一帧运行、GC 以外的时间花在哪 |

用户现场反馈是“每隔一小段时间卡几帧，FPS 显示正常”，房主更明显，客机也偶尔遇到。60 FPS 下单帧预算约 16.67 ms。平均 FPS 会稀释短暂停顿，所以复测应同时看单帧时间和连续超预算帧。还应在总帧时间平稳时单独观察角色、敌人和镜头，排查插值、位置纠偏或动画重启造成的局部跳动。现有样本捕获了整帧间隔尖峰，现场的固定间隔轻微卡顿尚未稳定复现。

## 2. 实验设置与构建身份

- 游戏 Steam `1.0.30000`，build `22479045`。Player.log 记录 Unity `6000.0.50f1-uum-100966-branch1 (16f07294548e)`。SSMP `v0.3.1`，SilkConnect 房间协议 `51`。
- 两端是同一 Windows 主机上的 `perf46-a`（房主客户端及房内服务端）和 `perf46-b`（客机），用 `127.0.0.1` 本地房间、隐藏静音、`vSync=0`、`targetFrameRate=60`、独立 profile 与一次性存档。DebugMod 和测试 harness 随测试启动，使用无敌状态。两端从 `bot1` 进入 `Bone_03`，静置预热后测离线，再测两人同房。房间状态证据记录两端 `connected = true`、`roomReady = true` 和同一场景。[关闭皮肤后的房间状态](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/3-off/room-status.json)
- 完全关闭组通过隔离测试环境变量，在皮肤插件 `Awake` 建实例、绑定设置、创建引擎与 UI、注册客户端和服务端 addon、订阅场景事件前返回，并设置 `enabled = false`。两端启动日志有 `[skins] disabled before initialization`，且没有皮肤 `ready`、`client.ready` 或 `server.ready`。开关是启动级，对照双方使用同一个构建。正式源码已撤回该诊断补丁。[诊断补丁](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/diagnostic-build.patch) · [关闭组日志](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/0-off/perf46-a-bepinex.log)
- 原版组保留皮肤插件和同步注册，双方使用原版 `atlas0`。自定义组开启显示队友皮肤，双方实际渲染本地及远端星见雅 `scskin:b8d799d2019a8758:Knight:atlas0`，本地替换已完成，皮肤 UI 关闭。两组 `FullThemeEnabled = false`。相同自定义包可能复用本地纹理缓存，换场景、当场切换、异种皮肤冷加载、全主题以及玩家实际使用的皮肤组合留待测量。[自定义组日志](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/1-custom/perf46-b-bepinex.log)
- 合格轮次为 `0-off → 1-custom → 2-native → 3-off`。首个试跑因日志断言漏匹配贴图名外的引号，在确认同房自定义状态时退出。正式实验计划中的 `4-custom` 在中断时尚未生成样本。这两部分均未计入表格。完整轮次合计 **40 个窗口**，每轮每端 2 个离线窗口与 3 个同房窗口，每窗口约 10 秒。当前样本量适合定位候选路径，估计不同条件的尖峰发生概率仍需要更多等时对照。[对照脚本](/E:/projects/SilkConnect/artifacts/Measure-SkinFrameStudy.ps1) · [对照汇总](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/result.json)

| 用途 | SilkConnect DLL SHA-256 | MVID |
| --- | --- | --- |
| Hotfix51 已打包 DLL，历史基线 | `A35FBAEF66D1D95C886506EB3AD5C29E0E74B658C9F6161069C76B8C0C68E402` | `94ffff44-c96e-4642-a2ff-09b3d6aed204` |
| 本报告皮肤对照，包含隔离开关 | `780FC598E58D68C284B745EF33AE41E22527F8F569A217442FB20544CCF640DA` | `1ddb290c-e022-49cd-804b-16ce361890b2` |

对照 harness SHA-256 为 `26440A8C096567CE0D74F82EA7B74DC426F9D6839A74978AAD2F3FCCAB033104`，MVID 为 `d746bc30-d8cf-4115-8384-329e019ef43d`。SSMP DLL SHA-256 为 `AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8`。游戏 `Assembly-CSharp.dll` SHA-256 为 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`。各轮进程与版本记录见 `manifests.json`。[第 0 轮 manifest](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/0-off/manifests.json)

## 3. 测量口径

- `debug.motion` 的 `framesOnly = true` 路径从测试 harness 的 LateUpdate 回调记录 `Time.realtimeSinceStartupAsDouble`。相邻样本相减得到帧间隔，覆盖主线程工作、等待和进程调度。此处缺少每帧 CPU/GPU 阶段分解。窗口按 `unscaledTime` 停止，尾部越过截止的间隔可能落在窗口之外。数据在停止时一次性写 JSON。[帧记录器](/E:/projects/SilkConnect/src/SilkConnect.TestHarness/DebugMotionTrace.cs:14) · [harness LateUpdate](/E:/projects/SilkConnect/src/SilkConnect.TestHarness/TestHarnessPlugin.cs:31)
- P95/P99 用各窗口内帧间隔排序后的最近秩，`ceil(p × n)`，表格显示各窗口分位数范围。`>33 / >50 / >100 ms` 是严格大于阈值的帧间隔数。`collectionFrames` 记录从上一采样点到当前采样点观察到 `GC.CollectionCount(0)` 变化的位置。GC 计数只标记时间关联，增量切片、收集实际耗时、分配来源均需另外采样。[Unity 增量 GC 手册](https://docs.unity3d.com/6000.0/Documentation/Manual/performance-incremental-garbage-collection.html)
- `windowTiming` 统计已埋点方法的调用数、均值、单次最大值。计时为包含子调用的墙钟耗时，父子区间会重叠，同一窗口的最大值也可能出自不同帧。历史包的 `collections` 只有窗口级计数。`network` 字节口径为序列化工作量（包括服务端转发，排除 UDP 封装），不代表客机的实际接收带宽。`RoomClient.ReceiveCombat` 的 `calls` 是回调调用数。[CombatTiming 实现](/E:/projects/SilkConnect/src/SilkConnect/Combat/CombatTiming.cs:42)
- 复核时从 40 份原始 `frameTimes` 重算 P95、P99、最大值、阈值计数及 GC 标记索引，与汇总逐项匹配。所有窗口均有 `targetFrameRate=60` 且以 `time-limit` 结束。汇总 `result.json` SHA-256 为 `72CB8C84E15DDBA1DFDCA33267DB1BE52387D6871CC4551CDC17D316BF4D7678`。

## 4. 数据

### 4.1 同房窗口

每行含同一轮、同一角色的 3 个窗口，合计约 30 秒。P95、P99、峰值单位均为 ms。`>33/50/100` 为这三条阈值的计数，GC 为窗口内计数变化之和。

| 轮次 | 角色 | P95 范围 | P99 范围 | 最大帧间隔 | >33/50/100 | GC |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 0 完全关闭 | 房主 | 19.28–19.77 | 26.20–28.67 | 32.447 | 0/0/0 | 0 |
| 0 完全关闭 | 客机 | 19.49–19.85 | 25.38–26.58 | 185.350 | 1/1/1 | 1 |
| 1 星见雅 | 房主 | 18.48–19.35 | 24.21–25.14 | 36.310 | 1/0/0 | 0 |
| 1 星见雅 | 客机 | 18.85–19.18 | 23.28–25.06 | 377.970 | 2/1/1 | 1 |
| 2 原版皮肤 | 房主 | 19.68–20.24 | 24.46–27.02 | 651.859 | 1/1/1 | 0 |
| 2 原版皮肤 | 客机 | 19.95–20.47 | 24.93–27.18 | 632.205 | 2/2/2 | 1 |
| 3 完全关闭 | 房主 | 19.52–28.81 | 23.59–525.45 | 1444.341 | 15/12/7 | 0 |
| 3 完全关闭 | 客机 | 18.50–26.92 | 23.49–522.32 | 1460.993 | 21/12/7 | 0 |

离线 16 个窗口、约 160 进程秒，只有 1 个 `>33 ms`（原版组房主 36.672 ms），`>50 ms` 和 GC 计数变化均为 0。同房 24 个窗口、约 240 进程秒，`>50 ms` 共 29 次，其中 24 次集中在第 3 轮。该轮的一个停顿簇被两个进程分别记录，表中的计数是各端的帧间隔数。首轮关闭组和自定义组的主要差异均来自单个长帧，两轮关闭组内部差异也很大。

### 4.2 定位具体长帧

文件名 `shared-<窗口>-<端>.json` 中端 `0` 是房主，端 `1` 是客机。下表 `索引` 为 `frameTimes` 中长间隔的终点索引，帧耗时为该索引与前一个样本之差。

| 对照样本 | 索引 | 帧间隔 | GC 计数增加 |
| --- | ---: | ---: | --- |
| [0-off / shared-2-1.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/0-off/shared-2-1.json) | 457 | 185.350 ms | 有 |
| [1-custom / shared-2-1.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/1-custom/shared-2-1.json) | 446 | 377.970 ms | 有 |
| [2-native / shared-2-1.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/2-native/shared-2-1.json) | 132 | 342.453 ms | 有 |
| [2-native / shared-2-0.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/2-native/shared-2-0.json) | 234 | 651.859 ms | 无 |
| [2-native / shared-2-1.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/2-native/shared-2-1.json) | 219 | 632.205 ms | 无 |
| [3-off / shared-2-0.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/3-off/shared-2-0.json) | 234 | 1444.341 ms | 无 |
| [3-off / shared-2-1.json](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/3-off/shared-2-1.json) | 235 | 1460.993 ms | 无 |

第 3 轮第 2 窗口在约 **16:22:51–16:22:56** 观察到两端形态相近的无 GC 计数变化的停顿簇。大帧间隔依次约为 `1.45 s → 0.82 s → 0.52 s → 0.68 s → 0.42 s → 0.20 s → 0.17 s`，中间还有较短帧。跨端时间由各进程日志中的 UTC 与单调时间对近似换算。两端同机，采样形状支持优先调查共享因素，包括系统调度、渲染与磁盘，也应查同一事件是否让两端同时进入重路径。没有系统或渲染时间线可再缩小范围。

### 4.3 已打包版本的历史基线

另一次 `Bone_03` 测试直接使用 Hotfix51 包内 DLL。四个同房窗口 P95 为 21.86–22.90 ms。两个窗口最高分别 265.61、255.66 ms，GC 窗口计数各为 1。另两个窗口最高 31.85、32.80 ms，GC 计数为 0。双端离线窗口也有 85.89、98.87 ms 的峰值，GC 计数为 0。房主单独在线时房主端峰值 40.46 ms，另一端当时离线为 32.11 ms。这证明已打包 DLL 也能观察到尖峰，并补上本次对照缺少的房主单在线样本。历史窗口各自的测试条件和构建身份保持独立。[Hotfix51 原始窗口](/E:/projects/SilkConnect/artifacts/frame-study-hotfix51-zip-20261203-155957-827/manifests.txt) · [Hotfix50/51 汇总](/E:/projects/SilkConnect/artifacts/fix51-frame-summary.json)

Hotfix50 历史样本中，旧的扫描及采样合并路径 `WorldCombat.Sample` 单次最高 1.892 ms。Hotfix51 新拆分的 `WorldCombat.ScanSceneRoots` 单次最高 0.570 ms。两个埋点覆盖范围不同，可据此给当前扫描排序，收益比例需要同口径测量。

## 5. 按代码路径扫

### 5.1 皮肤管理器遗漏了默认状态的幂等判断

1. `SkinSyncClient.Tick` 在连接中按 `unscaledTime` 每约 0.35 秒调用 `ReconcileRemoteContainers`。遍历同场、有容器的队友，对使用原版、没有匹配包或关闭队友皮肤的队友传 `pack = null`。接到皮肤状态更新时也会进入应用路径。[SkinSyncNetwork.cs](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinSyncNetwork.cs:355)
2. `ApplyRemotePlayerSkin` 比较上次和目标包 ID。同 ID 时，只有 `pack != null` 才调用 `IsRemotePlayerAlreadyApplied` 走提前返回。原版的目标 ID 是空串，所以即使上一次已经恢复默认，仍会进入协程路径。底层 `IsRemotePlayerAlreadyApplied` 本身已有 `pack == null` 的纹理判断。[应用入口](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinRuntimeEngine.cs:148) · [状态检查](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinRuntimeEngine.cs:610)
3. `ApplyRemoteRoutine` 收集远端 TK2D collection 并执行原版恢复，默认分支还会检查缓存逐出并写 `remote.restoredDefault` 日志。该分支在首次 `yield` 之前结束，启动协程本身也会在调用帧产生工作。日志反映路径被调用，材质已相同时 `SetMaterialTexture` 可跳过写入，全局同步入口也会在 `changedMaterials` 为空时返回。调查时应分别计量收集、实际材质修改、缓存检查和日志。两端本轮 `remote.restoredDefault` 各 113、114 条，日志里多数相邻记录约差 0.35 秒。自定义组每端各观察到 1 条 `remote.applied`。[协程分支](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinRuntimeEngine.cs:402) · [材质更新](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinRuntimeEngine.cs:556) · [默认组房主日志](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/2-native/perf46-a-bepinex.log) · [默认组客机日志](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/2-native/perf46-b-bepinex.log)

**最小修复评估**。复用已存在的默认皮肤状态检测，先确认触发跳过时检查的是当前容器及实际材质。覆盖 `自定义 → 默认`、`默认 → 自定义`、隐藏后再显示队友皮肤、同一个 `playerId` 换容器、进出房和断线。稳定默认后重复恢复应消失，容器或目标状态变化后应仍能重新应用。先单独测此项，判断它能解释多大的周期性开销。场景刷新、贴图冷解码以及全主题单列性能用例。`LoadImage` 即使按每帧一张分片，单张解码和材质刷新仍可占用所在帧。[本地场景刷新](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinsPlugin.cs:135) · [纹理解码](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinRuntimeEngine.cs:719)

### 5.2 客机同样在 Unity 主线程付同步成本

```mermaid
flowchart LR
    A[SSMP 客机消息回调排队] --> B[ThreadUtil.Update 主线程批量派发]
    B --> C[RoomClient.ReceiveCombat 检查会话]
    C --> D[CombatRuntime.Receive 按消息类型分派]
    D --> E[WorldCombat 按实体和版本保留更新]
    D --> F[PlayerMotion 等其他消息路径]
    E --> G[RoomPlugin.LateUpdate 应用世界同步队列]
    G --> H[ReplicaPresentation 应用表现]
    G --> I[提交位置目标给 ReplicaMotion 平滑]
```

- SSMP 客机 dispatcher 调用 `ThreadUtil.RunActionOnMainThread`。`ThreadUtil.Update` 在锁内复制待执行动作列表并清空原列表，随后遍历执行本批。扫这里时量每帧整批时间、锁等待、动作数、入队到执行延迟以及不同频道的贡献。单个业务回调计时只覆盖进到该回调后的工作。数据报解析、分片、分发和转发分别找对应线程和时间。房主还运行本地服务端，`RoomServer.ReceiveCombat` 有自己的 `gate`，需要单独分析服务端锁持有时间和向多个成员转发时的分配量。[客机 dispatcher](/E:/projects/SilkConnect/artifacts/upstream/ssmp-research/SSMP/Networking/Packet/PacketHandlerRegistry.cs:132) · [主线程派发](/E:/projects/SilkConnect/artifacts/upstream/ssmp-research/SSMP/Util/ThreadUtil.cs:40) · [房主服务端入口](/E:/projects/SilkConnect/src/SilkConnect/Room/RoomPlugin.cs:1078) · [分片入口](/E:/projects/SilkConnect/src/SilkConnect/Room/SsmpDatagramFraming.cs:12)
- `RoomClient.ReceiveCombat` 进入 `CombatRuntime.Receive`。敌人更新在 `WorldCombat` 里按生命周期与修订号过滤并保留最新值。`RoomPlugin.LateUpdate` 驱动战斗 tick，再应用基线、检查点、视觉、位姿与音频。现有每帧额度含 `SamplesPerFrame = 16`、`SnapshotsPerFrame = 6`、`UpdatesPerFrame = 16`，按工作件数限制。一件重更新仍可能占用较多时间。`ApplyUpdates` 的 `Where(...).Take(updates).ToArray()` 会产生临时工作集，值得检查非空队列的调用频率与实际分配。优化时保留旧修订拒绝及基线优先，避免未就绪实体拖住其他实体。角色表现有单独分支，也需纳入采样。[接收入口](/E:/projects/SilkConnect/src/SilkConnect/Room/RoomPlugin.cs:336) · [消息分派](/E:/projects/SilkConnect/src/SilkConnect/Combat/CombatRuntime.cs:309) · [队列应用](/E:/projects/SilkConnect/src/SilkConnect/Combat/WorldCombat.cs:662) · [角色表现](/E:/projects/SilkConnect/src/SilkConnect/Combat/PlayerMotion.cs:12)
- 同房时房主端 `ReceiveCombat` 每 10 秒约 11–13 次，客机大部分窗口约 1,300 次，完整范围 803–1,313。这里实测的是房内角色及场景权威配置下的业务回调次数。客机同步队列最高 11.192 ms，出现在第 3 轮双端停顿窗口。自定义组一次表现应用最高 9.812 ms，同窗口队列最高 9.896 ms。这些窗口内峰值需要逐帧定位。尤其要检查卡顿后积压是否让下一帧的工作变重。

| 同房埋点 | 房主单次最高 ms | 客机单次最高 ms | 覆盖范围 |
| --- | ---: | ---: | --- |
| `RoomClient.ReceiveCombat` | 0.324 | 0.470 | 单次 SilkConnect 战斗回调 |
| `PresentationCodec.Decode` | 0.195 | 0.513 | 表现负载解码 |
| `ReplicaPresentation.Apply` | 0.222 | 9.812 | 单个表现应用 |
| `WorldCombat.ApplyQueued` | 0.036 | 11.192 | 一次世界同步队列应用，含子调用 |
| `WorldCombat.Tick` | 10.468 | 11.225 | 一次世界 tick，含队列应用与其他逻辑 |
| `WorldCombat.ScanSceneRoots` | 0.282 | 0.525 | 一次已埋点根扫描 |
| `RescueClient.ObserveBossCompletions` | 4.373 | 4.931 | 一次救援 Boss 状态巡检 |
| `ReplicaMotion.LateUpdate` | 0.068 | 0.210 | 单个组件回调，客机每窗口 6,030–10,800 次 |

### 5.3 救援 Boss 巡检有独立的固定节奏

`RescueClient.Tick` 在连接时每 0.25 秒调用 `ObserveBossCompletions`。后者先走 `FindLoadedSceneComponents<BattleScene>()` 检查完成状态，视结果调用 `HasOtherLivingBossInScene`。泛型枚举为查询创建根和组件列表，遍历加载场景及持久场景，获取各根下的目标组件。实测两端每 10 秒通常约 40 次，墙钟均值约 1.57–2.33 ms/次，最高 4.931 ms。2 ms 每秒四次的平均占比很低，落在本来接近预算的一帧上仍可能造成有固定节奏的延迟。[计时入口](/E:/projects/SilkConnect/src/SilkConnect/Rescue/RescueClient.cs:369) · [巡检与遍历](/E:/projects/SilkConnect/src/SilkConnect/Rescue/RescueClient.cs:533) · [存活 Boss 查询](/E:/projects/SilkConnect/src/SilkConnect/Rescue/RescueClient.cs:632)

审计顺序为分开计时 `BattleScene` 枚举、存活 Boss 枚举、路径及类型判定，确认每帧有哪些调用方。按当前场景实例维护可失效的候选集合时，要覆盖增量场景、后生成 Boss、销毁/禁用、原生死亡和未走原生回调的完成路径。可先在普通房用诊断开关分别停一次扫描验证节奏，再以原生入口进入 Boss 场景验证救援完成、观战和权威切换。骨洞根扫描是另一个埋点，单独比较。

### 5.4 分配、测试日志和未覆盖分支

| 扫描入口 | 查找内容 | 对照方式 |
| --- | --- | --- |
| SSMP `ThreadUtil.Update`、战斗包解析和房主转发 | 帧级动作列表分配、空批复制、委托、包复用与转发副本、队列堆积及锁等待 | 记录各类动作数与批耗时。用分配堆栈确认热点，再评估复用列表或队列 |
| `WorldCombat.ApplyUpdates`、`ReplicaPresentation.Apply`、`PresentationCodec` | LINQ 临时数组、JSON/解压数组、碰撞和动画重复刷新、相同状态的修复帧、冷绑定 | 用 `kind`、场景、队列深度、同帧实体数、更新前后实际变化量对照。验证旧消息和动画修复的语义 |
| `TestRuntime`、`SkinsPlugin.LogSkins` | 测试态事件 `AutoFlush`，事件触发的 BepInEx 日志主动 flush，50 ms 日志 flush 定时器。原版组高频皮肤日志可能增加测试中 I/O | 做测试日志详细/安静对照，记录是否发生在长帧之前。运行时保留批次计数，避免逐包同步写盘 |
| 原生场景进入、迟入、Boss 接管 | 首个基线、可靠分片、`NativeFsmCheckpoint` 解析、场景索引、引用绑定及组件恢复 | 做切房和交接专项，记录关键状态准备完成时间。稳定同房结果用于普通战斗基线 |
| HUD、地图、队友状态、聊天、诊断面板 | 每帧布局、字符串、集合与 OnGUI 重绘次数，地图或网络事件能否触发重复刷新 | 保持业务状态相同，分别记录界面开启和关闭。用窗口可见性、焦点及平台标记关联帧时间 |
| 游戏与主机共享因素 | 主线程实际在跑、被抢占或等待，GPU/渲染线程、磁盘与运行日志、后台程序、帧率限制与窗口状态 | 同机双端重现后用两台机器有画面复测，或录系统与引擎时间线，识别两端同步尖峰的共同前因 |

隔离日志多轮都有 BepInEx `Unable to start Unity log writer`、测试安装缺少 `steam_api64`、部分进程退房后收包。房间握手和同房状态均通过。现有性能记录缺少可用于把这些日志与长帧建立因果关系的数据。[测试日志实现](/E:/projects/SilkConnect/src/SilkConnect/TestRuntime.cs:79) · [皮肤日志入口](/E:/projects/SilkConnect/src/SilkConnect/Skins/SkinsPlugin.cs:594) · [Boss 检查点恢复](/E:/projects/SilkConnect/src/SilkConnect/Combat/NativeFsmCheckpoint.cs:371)

## 6. 复测和修复验收

1. **拿到玩家同款症状。** 同样存档、场景、移动路线和图形设置，采无模组单机、SilkConnect 离线、房主单独在线、双端分房、双端同房。对照房主和场景权威互换。以实体较少和较多的普通场景各做一组，重复原来卡得明显的操作。玩家同时记录是否整画面一起停、只是远端角色跳、还是输入被暂时锁住。稳定同房与迟入、换房、Boss 交接分别统计。
2. **让开关能回答具体问题。** 在相同场景用等时交错顺序分别验证默认恢复幂等、救援巡检、队列/派发成本，单次只改变一项。皮肤再覆盖原版、相同包缓存、不同包和全主题。正式分支沿最小修改走，诊断开关限定隔离构建。至少几轮更长的稳态窗口用于覆盖 GC 周期并降低一次系统停顿对结果的支配。
3. **把事件写进同一帧证据。** 用预分配环形缓冲保存 `frameCount`、单调时间、跨端时钟锚点、场景 visit/权威、GC 计数与 `GC.Alloc` 等可用标记。每帧加 SSMP main-thread batch 长度及耗时、收包 `kind` 计数、应用前后队列深度与耗时、救援巡检、皮肤扫描/恢复/解码计数与耗时。将渲染线程、主线程等待、系统调度和 I/O 作为长帧的时间线轨道。Unity Recorder 标记以当前游戏可用集合为准，先确认标记单位和采样更新周期。Harmony 全回调分析和关闭渲染的实验单独运行。[现有 `debug.nativeProfile`](/E:/projects/SilkConnect/src/SilkConnect.TestHarness/DebugNativeProfile.cs:17)
4. **用可判定的结果归因。** 若帧间隔反复与约 0.35 秒恢复对齐，且幂等单项修复消除了该节奏，可归到皮肤恢复。若约 0.25 秒巡检稳定占据长帧，且单项减负后频率/耗时随之下降，可归到巡检。若派发或应用时间随队列增加并占据先发生的长帧，优先处理同步。若两端同时出现等待且游戏内 marker 合计较低，转查渲染、系统调度和 I/O。若全局帧时间平稳而敌人或队友跳动，再核对样本间隔和 `ReplicaMotion` 纠偏。[副本位置更新](/E:/projects/SilkConnect/src/SilkConnect/Combat/ReplicaMotion.cs:35)
5. **记录性能和行为两套结果。** 性能按角色输出 P95/P99/P99.9、`>33/50/100 ms` 每分钟次数、最长连续坏帧、GC 同帧比例、分配量和当时队列深度。行为验证包括同房及迟入、敌人位姿/攻击/HP/死亡、同类旧包拒绝、救援 Boss 胜利、观战和断线恢复。每次记录游戏 build、DLL 哈希、传输拓扑、profile、房间及权威角色。目标是对应的热点和帧间隔同时改善，并保留同步正确性。

## 7. 复用 HollowConnect 时的边界

参照本地 HollowConnect `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`。其交接文档的可用设计包括同场景路由、覆盖式高频表现更新、可靠状态/结果单独交付、连接/场景/重试的生命周期隔离。它们可用于审查 SilkConnect 的合并和跳过条件。现有采样给出了定期恢复和主线程应用的审计入口。确认 `KeepLatest` 和皮肤状态检查在哪些边界生效，再决定是否迁移逻辑。报告阶段未复制上游实现。后续如复用应记录 tag、原文件与许可证。[HollowConnect v0.3.3 迁移交接](/E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md) · [既有 SilkConnect 性能资料](/E:/projects/SilkConnect/docs/COMBAT-PERFORMANCE-20261202.md)

## 8. 复核入口

- 每轮目录含 `manifests.json`、`room-status.json`、帧样本、BepInEx 与 Unity 日志。`result.json` 汇总每个窗口的分位数、长帧索引和方法计时。[对照汇总](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/result.json)
- 原测法保留在 `Measure-SkinFrameStudy.ps1`，依赖本机隔离 profile、可丢弃存档、Steam 游戏、星见雅样本和诊断补丁。复跑时用带补丁的 Release 构建，核对两端启动日志及贴图状态。上次中断后，隔离游戏已退出，两个隔离 profile 的皮肤配置和 DLL 已恢复，正式 Release 重建哈希与 Hotfix51 一致。原始日志与二进制留在 Git 忽略的 `artifacts/`，报告可以入仓。[实验脚本](/E:/projects/SilkConnect/artifacts/Measure-SkinFrameStudy.ps1) · [诊断补丁](/E:/projects/SilkConnect/artifacts/skin-frame-study-20261203-161431-646/diagnostic-build.patch)

## 9. 2026-12-03 补充：症状修正后定位到 `WorldCombat.ObserveNative`

现场症状修正为：**不是固定节奏微卡，而是移动过程中偶发约 200ms 长帧；房主开房、无人加入也会卡**。按这个症状回查既有产物，`WorldCombat.ObserveNative` 的单次耗时与长帧量级吻合。

### 9.1 既有产物证据

`timing` 是 scene-visit 生命周期累计，不是 10 秒窗口：

| 样本 | 端 | calls | mean ms | max ms |
| --- | --- | ---: | ---: | ---: |
| hotfix52-walking-bone03 | 房主 | 8 | 14.694 | 115.117 |
| hotfix52-walking-bone03 | 客机 | 8 | 15.008 | 117.046 |
| candidate-walking-bone03 | 房主 | 8 | 18.833 | 148.138 |
| candidate-walking-bone03 | 客机 | 8 | 30.256 | 238.311 |
| hotfix51-zip | 房主 | 8 | 33.027 | 258.929 |
| hotfix51-zip | 客机 | 8 | 28.130 | 219.421 |
| tut01-hotfix47 | 房主 | 3 | 107.879 | 211.418 |
| tut01-hotfix47 | 客机 | 3 | 99.204 | 191.379 |

- `calls` 很小（3 或 8），均值被一两次尖峰拉高；这是一次性批量工作，不是周期任务。
- 房主空房样本与双端样本的 max 同量级，说明它不依赖远端玩家。
- 旧表汇总的是 `windowTiming`。同一批产物里，`candidate-bone03` 的 `windowTiming` 只有 4 次、最大 0.498ms，`timing` 却是 8 次、最大 266.198ms；`candidate-walking` 的 `windowTiming` 甚至没有该键。尖峰发生在 10 秒测量窗口之前（进场景/预热），所以此前的帧表看不到它。

### 9.2 代码路径

1. `RoomPlugin.LateUpdate` → `CombatRuntime.Tick` → `WorldCombat.Tick`；只要 `room.IsConnected` 为真，每帧调用 `BindScannedHealth()`（`src/SilkConnect/Combat/WorldCombat.cs:781-783`）。
2. 房主客户端连接的是本机服务端，`IsConnected` 为真；`HasSceneAudience` 只影响重扫间隔和发送节奏，不阻止绑定（`WorldCombat.cs:146-160`、`:856`）。
3. `Bind` 对每个新 `HealthManager` 调用 `ObserveNative`（`WorldCombat.cs:243`）。后者遍历整个层级的所有 `MonoBehaviour`，对 Assembly-CSharp 类型反射并 Harmony patch `OnEnable`/`OnDisable`、`Update`/`FixedUpdate`/`LateUpdate`，以及所有嵌套迭代器的 `MoveNext`/`get_Current`（`WorldCombat.cs:253-293`）。
4. `BattleEncounter.Bind` 对每个波次敌人在同一帧再调用一次 `ObserveNative`（`Combat/BattleEncounter.cs:220`）。
5. `patched` 按 `MethodBase` 去重，所以同类敌人第二次以后变便宜；首次遇到某类敌人或某个复杂层级时，单次 patch 批量就是一次 100–300ms 的同步停顿。移动触发的原因是进入新区域、新敌人生成或战斗开始，第一次绑定该类型。

### 9.3 修复方向

1. **无同场景队友时不绑定、不 patch、不发布**：用 `room.HasSceneAudience` 门控 `WorldCombat.Sample`/`Tick`/`BindScannedHealth` 与 `BattleEncounter.Bind`。房主空房的同步成本直接归零；迟入时再绑定。注意 `BattleEncounter.BindingChecked` 不能在无队友时置位（见风险审计 P1-5），否则迟入永远不绑定。
2. **分摊首次 patch**：`ObserveNative` 改为按帧预算排队，或按类型在加载/菜单阶段预热。patch 是类型级静态前缀，可以脱离具体实例预跑。
3. **收窄 patch 范围**：只 patch 真正承担 AI/伤害分发的组件，避免整层级所有 `MonoBehaviour` 与所有迭代器。
4. **补计时拆分**：`ObserveNative` 内部分成反射扫描、已有 patch 检查、Harmony patch 三段；报告同时汇总 `timing` 的 scene-visit 最大值，不只看 `windowTiming`。

### 9.4 与风险审计的关系

这不是 `MOD-RISK-AUDIT-20261203.md` 列出的权威/存档/断线漏洞导致的；它是同一绑定路径上的独立性能问题。风险审计 P0-2（未绑定窗口本地结算）和 P1-5（BattleEncounter 一次性绑定）与修复区域重叠，改动需一起评审，避免修 correctness 时引入新的周期扫描或让迟入永远不绑定。
