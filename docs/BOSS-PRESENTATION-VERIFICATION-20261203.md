# 原生命中、击倒与遭遇演出验证

验证日期为 2026 年 12 月 3 日。两组实测均使用本机 Steam 丝之歌 `1.0.30000`（build `22479045`，`Assembly-CSharp.dll` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）。SilkConnect 使用 Release + SSMP，协议 `50`，插件 MVID `499c62e2-c8ce-48c2-a6db-9ff20111e55a`，SHA-256 `1F6645EA60387149385EAC1098BD6107ADBF6875229C09AF31E073673FE158AE`。两组各使用独立进程、隔离 profile 和一次性存档。双端须使用同一协议。

## 实现

- 恢复副本 `EnemyHitEffectsRegular.Update` 的逐帧复位。原生 `TakeDamage` 确认 impact 后再发送效果。只重放命中表现，副本自己的即时针击按攻击回执去重。权威负责 HP、阶段、战利品和剧情状态。
- 通用死亡效果由权威实际触发的 `EnemyDeathEffects.EmitEffects` 驱动，副本仅调用原生 emitter。已经结束的实体通过快照直接恢复终结状态。苔藓母兽继续使用现有 `Die` 专项续接。黑寡妇在 `Death Stagger F` 重放假死表现，在 `Death Stagger` 启动本地原生尾段。每位玩家分别完成自己的 Bind，房间遭遇完成仍由权威在 `Final Bind Burst` 推进。演出按权威、epoch、实体生命期或遭遇 attempt 去重。
- 黑寡妇飞铃从原生 `Sprite` 子节点采集三种贴图身份，副本以同一贴图名应用。

参照 HollowConnect Git tag `v0.3.3`（`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`）的 `BossDamageScaling`、`EntityHooks`、`HealthManagerComponent` 和复杂 Boss 本地续接设计。HollowConnect 自有修改为 GPL-3.0-only，HKMP 上游为 LGPL-2.1-or-later。本次新增逻辑依据丝之歌原生 CIL、场景数据与 SilkConnect 现有接口实现，既有文件保留来源标注。 [移植交接](E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md) · [HollowConnect 许可证](E:/projects/hollowConnect/LICENSE) · [HKMP 许可证](E:/projects/hollowConnect/HKMP-LICENSE)

## 隔离双端实测

### 黑寡妇

客机先从 `Belltown_Shrine/top1` 原生入场并取得场景权威，房主随后入场。两端分别记录到 28 次冲击和 28 次原生 `SpriteFlash`。房主副本的 25 次即时本地针击和 3 次权威命中重放，进入 `ReceiveHitEffect` 时的 `didFireThisFrame` 均为 `false`。三种飞铃贴图均在双端出现。双方共同采到的 20 个实体／生命期首次样本贴图一致。采样时点随端侧对象池和帧进度变化。

假死与真正击倒各自捕获到双端白色锐光，每个节点的 `Time.timeScale` 均降至约 `0.05`。两端在两个节点都记录到 `boss_death_pt_1` 和 `enemy_death_sword_old` 的播放源，`isPlaying=true`，监听器音量 `1.0`，节点窗口内混音输出非零。双方各完成三次原生 Bind，得到 Needolin 并进入 `Memory_Needolin`。主体插件与上一轮成功实测一致，该轮额外记录到双方 `boss_final_hit` 播放。 [用例结果](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-a/runs/20261203-131713-863-b6fe7ba3/native-shrine-28606-d5ebb066/result.json) · [房主副本记录](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-a/runs/20261203-131713-863-b6fe7ba3/native-shrine-28606-d5ebb066/native-presentation.json) · [客机权威记录](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-b/runs/20261203-131738-871-4d3911fd/native-shrine-28606-042245ab/native-presentation.json)

| 节点 | 房主副本画面 | 客机权威画面 |
| --- | --- | --- |
| `Death Stagger F` | [假死](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-a/runs/20261203-131713-863-b6fe7ba3/native-shrine-28606-d5ebb066/Death-Stagger-F-03-frame-03.png) | [假死](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-b/runs/20261203-131738-871-4d3911fd/native-shrine-28606-042245ab/Death-Stagger-F-03-frame-03.png) |
| `Death Stagger` | [真正击倒](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-a/runs/20261203-131713-863-b6fe7ba3/native-shrine-28606-d5ebb066/Death-Stagger-07-frame-03.png) | [真正击倒](E:/projects/SilkConnect/artifacts/profiles/widow-fx-check-b/runs/20261203-131738-871-4d3911fd/native-shrine-28606-042245ab/Death-Stagger-08-frame-03.png) |

### Song_04

两端经 `Song_04/bot1` 原生入场。五波、四五波重叠、双端结算和原生右门离场至 `Song_10/left1` 均通过。客机权威发送的 10 次 `EncounterDeathEffect` 都由房主副本重放，日志的实体、epoch、序列逐笔吻合。双端画面可见击杀锐光，最后一击的时间缩放都降到 `0.25`。权威记录到 10 次 `enemy_death_sword_old` 播放，副本记录到 9 次。第 9 个倒下的敌人在副本触发了同一原生音频路径，此时声源到摄像机的距离约为 `121.75`，超过原生全空间音源上限 `70`，因此 `AudioEventManager.TryPlayAudioClip` 拒绝播放。两端混音窗口均采到非零输出。 [房主副本记录](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-a/runs/20261203-133352-475-b74476ea/song04-28609-f21270cc/native-presentation.json) · [客机权威记录](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-b/runs/20261203-133417-976-e8c9f7b8/song04-28609-8bda7a3b/native-presentation.json) · [房主画面](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-a/runs/20261203-133352-475-b74476ea/song04-28609-f21270cc/Encounter-Death-04-frame-06.png) · [客机画面](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-b/runs/20261203-133417-976-e8c9f7b8/song04-28609-8bda7a3b/Encounter-Death-04-frame-06.png) · [房主日志](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-a/runs/20261203-133352-475-b74476ea/BepInEx.log) · [客机日志](E:/projects/SilkConnect/artifacts/profiles/song-fx-check-b/runs/20261203-133417-976-e8c9f7b8/BepInEx.log)

## 验证范围

Release + SSMP 构建零警告、零错误。RoomRules 665 项通过，含 12 项 Boss 演出节点规则。PowerShell 语法及 `Test-DevTools.ps1 -WithGameAssets` 通过。一次黑寡妇运行在建房时遇到 SSMP DTLS `Repeated extension: renegotiation_info`，随后使用相同主体插件的复跑通过。 [规则报告](E:/projects/SilkConnect/artifacts/rules/e6ed88ed6fe144a8b0b5450dd394b914/report.json)

声音通过原生音源和 Unity 监听器混音采样验证，物理设备听验与逐音轨录音待测。黑寡妇的完成后迟入补领、先完成尾段的副本提前离场、回忆返回后的通路，以及其他 Boss 的专用尸体表现仍未逐项实测。
