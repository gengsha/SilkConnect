# 第四圣咏团双端开场实测 · 协议 65 · 2026-12-13

**用例未通过。** 北京时间 15:10–15:11 运行一次。双方经 `Bone_East_09/left2` 原生进入 `Bone_East_08/right1`，均在地面触发区内确认 `SG_head` 活跃且 HP 为 500。客机在音乐淡入后未通过站位检查，脚本在房主首次出针前停止。未覆盖持续攻击、落石同步、击杀与战后地板恢复。

## 开场约 8.5 秒

| 指标 | 房主 | 客机 |
|---|---:|---:|
| 采样时长（秒） | 8.516 | 8.492 |
| 连续帧号 | 3594–4105 | 1950–2460 |
| 帧间隔数 | 511 | 510 |
| 平均 FPS | 60.01 | 60.06 |
| P95（ms） | 17.821 | 18.051 |
| P99（ms） | 23.293 | 24.480 |
| 最长帧间隔（ms） | 24.149 | 29.214 |
| 超过 30 ms 的间隔数 | 0 | 0 |
| GC 次数 | 0 | 0 |
| Mono 已用内存起点 → 峰值（MiB） | 576.83 → 653.65 | 539.61 → 578.53 |
| 进程私有内存采样峰值（MiB） | 3152.34 | 3126.75 |

取双方进场就绪后各自第一条 `RoomPlugin.LateUpdate`，截止于客机 `music-after-approach.json` 的快照时刻。逐帧核对无跳号，三代 GC 计数均无增长。进程内存每秒采样一次，窗口内各 8 个样本。另按约 8.65 秒的完整 `debug.motion` 记录，房间队列处理峰值分别为 0.385 和 13.041 ms，客机队列等待峰值 50.363 ms。等待时间与帧间隔分开统计。场景开始至退出请求前双方均未见 `Failed to create packet`，无法据此计算丢包率。

动态 GC 策略延续丝母场次的 `headroomMiB=512`、`fallbackAfterSeconds=60`、`adaptive=True`。本段没有触发动态追加或回收，无法评价整场 GC 表现。

## 停止位置与证据

客机在 `fighting.json` 中位于 (81.633, 7.063)，位于 `Song Golem Floor (3)` 的碰撞范围内。该平台碰撞启用，横向范围约为 80.755–84.707。8.5 秒后 `SongGolem` 与 `H92 Chorus` 仍在播放，客机位于 (81.624, 2.568)，低于脚本要求的 5.5。此时角色在地面，可操作，无死亡或危险重生标记，Boss 仍为 500 HP。

客机脚下的 3 号平台和相邻的 2 号平台碰撞均已关闭，3 号平台 `Control` 从 `Step` 变为 `Idle`。此时还未执行脚本的 `Trigger-PlatformBreakSound`。缺少房主同一时刻的碰撞快照，无法区分原生平台变化和同步偏差。下一次采证可在音乐等待前后同步保存双方 2、3 号平台状态、碰撞与角色坐标，保留站位断言。

## 环境及本地记录

- 游戏 1.1.33339，Steam build 27278562，复用 Release + SSMP。可见、默认静音、隔离存档、回环直连。
- `Test-NativeFourthChorus.ps1 -HostProfile native-bell-a -GuestProfile native-bell-b -UsePrebuilt -CapturePerformance`。脚本退出码 1。两个客户端正常退出，退出码均为 0。两份隔离存档还原后与测试前及备份的 SHA-256 一致。
- `SilkConnect.dll` SHA-256 `8E2B3FEAF4B7CF4B1C410875C6137A39EAE327608123235DA36D03B3D22F535E`
- `SilkConnect.TestHarness.dll` SHA-256 `DAC8F4A3829505B56DF607BFC471C49D5C350663B15B8448F939C4B822E848B9`
- 房主 `artifacts/profiles/native-bell-a/runs/20261213-151009-204-6d15c32d/native-fourth-chorus-28338-d339cba9/`
- 客机 `artifacts/profiles/native-bell-b/runs/20261213-151035-873-ff06b956/native-fourth-chorus-28338-6ac9bb3b/`
- 两端均有 `native-entry.json`、`fighting.json`、`fight-frames.json`、`fight-room-events.json`，上一级含 `run.json` 和 `BepInEx.log`。客机另有 `music-after-approach.json`。房主另存 `fourth-chorus-opening-metrics.json`、`fourth-chorus-memory.csv`。本机证据随运行目录轮换。
