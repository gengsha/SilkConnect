# 战斗同步重构与隔离验证

协议 49。房间两端须使用同一协议。游戏为本机 Steam 1.0.30000，build 22479045，`Assembly-CSharp.dll` MVID 为 `d16b7df8-836a-4f56-9471-1c32983a4eee`。实机从独立 profile 与可丢弃存档启动，通过原生场景过渡进入 Boss 房间。各次构建身份、实际启动参数与日志保存在运行目录的 `run.json`、`BepInEx.log` 和 `events.jsonl`。

## 实现

- 客机针击沿用原版 `HealthManager.Hit` 的命中和格挡流程。客机预览保留攻击者命中特效，抑制敌方事件、阶段推进、后坐和伤害状态写入。场景或遭遇权威据原版结算分支扣血并记伤害归属，回执给实际攻击者发放满足原版条件的 Silk、针击纹章或 Reaper 收益。请求和回执沿用连接、visit、epoch、尝试、实体生命周期和序列校验。
- PlayMaker 的实际播放与生成调用提供原生音频和原生对象身份。池化对象沿用现有生命周期。服务器保留每个实体的最新可靠表现、接触状态、位置与原生检查点。客户端先绑定实体、应用快照，再处理后续增量。独立危险物在应用可靠表现时同步就位。钟道兽的专项绑定仅使用 `Bone_05_boss` 的八个预置钟和对应原版贴图数组，表现、碰撞和生命周期继续走共用路径。
- 采样按实体错开，先比较状态变化再编码表现。每帧最多处理 6 个绑定快照、16 个运行时更新和 16 个权威采样，常规标记的发现和绑定也按批次执行。高频位姿与可靠演出分流，保留静止及丢帧修复。主线程诊断读取与网络线程计数共用流量锁。

## 设计来源

参考兄弟仓库 HollowConnect `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，及仓库交接 `SILKSONG-COOP-PORT.md`。设计对照包括 `BossDamageScaling`、`EntityHooks`、`EntityFsmActions`、`CombatSpawns`、`PresentationComponent`、`CombatStateComponent` 和 `ClientManager` 的迟入快照。HollowConnect 自有修改使用 GPL-3.0-only，HKMP 上游为 LGPL-2.1-or-later。这里的新增实现依据丝之歌原版 CIL、场景结构和 SilkConnect 现有接口编写。仓库既有组件保留原有来源和许可证标注。

## 已验证

- Release + SSMP 构建通过。九套规则共 1,723 项通过，覆盖可靠表现位姿与生命周期的实际 SSMP 包读写。见 [规则报告](../artifacts/rules/hc33-p49-final/report.json)。
- 普通敌人两端原版挥针同步 HP，只有攻击玩家获得回丝和 Hunter 计数。七种用例涵盖 350 ms 延迟、请求重复、回执重放和零舍入伤害。见 [主机用例](../artifacts/profiles/hc33-hit-a/runs/20261203-004934-429-9152843a/hit-silk-28636-5d1b815c) 和 [客机用例](../artifacts/profiles/hc33-hit-b/runs/20261203-004958-346-fecdcfa8/hit-silk-28636-35e3e42b)。
- 齿轮舞者由客机先经 `Cog_Dancers/left1` 入场。主机门外保持保护，入场后接收相同遭遇的三名 actor。主机端六次预览均对应客机权威端六次结算，Dancer A 从 190 HP 降到 112 HP。原权威离房后主机恢复三份检查点并接管战斗。见 [主机用例](../artifacts/profiles/hc33-cog-a/runs/20261203-004533-774-0fe1f7c5/native-cog-28634-37941a25) 和 [客机用例](../artifacts/profiles/hc33-cog-b/runs/20261203-004557-933-4e51bb34/native-cog-28634-533eaa69)。
- 钟道兽由主机先经 `Bone_05/left1` 和 `Start Return Battle` 的原生返场流程开战。客机原版挥针八次，对应主机权威结算八次且 HP 仅在权威侧计算，两端由 150 降到 110。八个预置钟全部绑定。175 次双端采样中，左右攻击钟各端合计出现 80 条碰撞启用记录，每条均有已启用的贴图。演出窗口记录到 18 次主机侧 `WorldAudio` 序列化，含转发。见 [主机用例](../artifacts/profiles/hc33-bell-a/runs/20261203-004724-199-f5b231e3/native-bell-28635-2c0a00b5) 和 [客机用例](../artifacts/profiles/hc33-bell-b/runs/20261203-004748-481-0512727b/native-bell-28635-ce736b7e)。

- 最终构建重跑钟道兽返场。客机八次挥针中七次进入本机预览，主机权威结算七次，两端从 150 HP 降到 115 HP。180 次双端采样中，主、客机分别有 156、158 条攻击钟碰撞启用记录，均有可见贴图。客机离房，在主机两枚攻击钟处于 `Launch` 时立即重连，恢复了相同攻击钟的飞行位置、贴图和碰撞。原权威离房后，客机恢复了钟道兽和八个预置钟的检查点，九个对象全部通过权威就绪屏障。见 [发射与发起重连](../artifacts/profiles/hc33-bell-a/runs/20261203-005406-553-4a1ee082/native-bell-28638-8a4e3711/before-in-flight-join.json)、[重连客机](../artifacts/profiles/hc33-bell-b/runs/20261203-005430-494-877303de/native-bell-28638-7c980abc/after-in-flight-join.json) 和 [权威移交](../artifacts/profiles/hc33-bell-b/runs/20261203-005430-494-877303de/native-bell-28638-7c980abc/after-handoff.json)。

上述普通敌人、齿轮舞者和早期钟道兽数据使用插件 SHA-256 `7428D95813E3474D64B231B647D5258E550AC49672669F9DEC5AF83EDFA21442`。最终构建的插件 SHA-256 为 `67C02B6D5D24D676C15490111BEBB2108F19FE75BFB8D7F1571C4A84C956B560`，测试插件 SHA-256 为 `2A99404BAFB20236825ACAA94140F19FAD77ACBBFDE9D696E4A83F7FC32ACB53`。两次插件构建间只补了诊断读写锁，此锁仅在测试运行时使用。最终双端构建身份见 [运行清单](../artifacts/profiles/hc33-bell-b/runs/20261203-005430-494-877303de/run.json)。

## 主线程与对象采样

`frameTimes` 取主线程渲染帧记录。同步计数取相应 `windowTiming`。两组窗口在同机、隐藏、静音、60 FPS 上限的隔离双端上采集。

| 场景与客户端 | 帧间隔 p95 | 最大帧间隔 | 超 33.3 ms | CombatRuntime.Tick 峰值 |
| --- | ---: | ---: | ---: | ---: |
| `Tut_02` 主机 | 20.2 ms | 26.2 ms | 0/299 | 5.048 ms |
| `Tut_02` 客机 | 19.8 ms | 21.7 ms | 0/299 | 4.678 ms |
| `Bone_05` 主机 | 18.9 ms | 31.5 ms | 0/479 | 3.371 ms |
| `Bone_05` 客机 | 18.8 ms | 26.1 ms | 0/478 | 4.450 ms |

同场对象轨迹另录。初始区客机 `MossBone Crawler (4)` 的 194 个两次更新间隔中位数 50 ms、p95 66.7 ms。骸骨区客机钟道兽的 80 个间隔中位数 50 ms、p95 200 ms，另有四个单帧移动至少 1 世界单位的记录，四次均发生于帧间隔未超 33.3 ms 的时刻。该窗口包含静止修复和原生招式位移。此轮保留原插值参数。原始证据见 [初始区轨迹](../artifacts/profiles/hc33-cog-b/runs/20261203-004423-212-d8528c85/motion-28633-38432731) 与 [骸骨区轨迹](../artifacts/profiles/hc33-bell-b/runs/20261203-004150-443-bef0380b/native-bell-28632-27900c6b)。

实机使用 Loopback 直连。启动日志保留 BepInEx 日志写入和 SSMP Steam 初始化诊断，个别退出出现 SSMP 收到旧包的诊断。未对 Steam 联机、公网抖动、钟道兽首次藤条入口、各个落钟、其他 Boss 的召唤物、全部格挡反馈与纹章，以及预警音效实际可听性逐项验收。齿轮舞者交接用例停在常规战斗阶段。