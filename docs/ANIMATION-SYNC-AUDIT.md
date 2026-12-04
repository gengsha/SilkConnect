# 联机移动与动画同步核查

当前状态（2026-12-01 夜间，协议 44）：下文是初始静态核查基线。命中许可与回丝、HC 短历史插值/动画连续播放、低频独立检查点及压缩字节透传均已实现；已验案例、构建身份、性能尖峰和未验范围以 [实施记录](COMBAT-IMPLEMENTATION-20261201.md#协议-44模块-23-与快照性能收口) 和 [TODO](TODO.md) 为准。初始“尚无确认/直接写坐标”不再描述当前代码，不能从专项通过推导全游戏通过。

核查日期：2026-12-01。范围为当前 SilkConnect 源码、锁定的 SSMP 0.3.1 发行程序集及 hollowConnect v0.3.3。仅做静态核查，未修改生产实现、未构建或启动游戏，观感尚未双端验收。

## 结论

| 对象 | 当前实现 | 结论 |
| --- | --- | --- |
| 远端玩家移动 | SSMP 每渲染帧预测位置并消退视觉误差，按 RTT 调整参数 | 已有平滑机制，抖动、丢包、急停和换场观感待验收 |
| 远端玩家动作与特效 | 发送片段 ID、起始帧及特效数据，本机动画器继续播放 | 已有事件动画同步，不能由此认定玩家必然卡顿；持续播放状态恢复尚未确认 |
| SilkConnect 接管的敌人 / 遭遇战移动 | 收包后直接设置 Transform / Rigidbody2D 坐标 | 缺少逐帧插值，存在网络采样跳点风险 |
| SilkConnect 接管的敌人 / Boss 动作 | 战斗协议没有片段、播放序号、时间、速度、循环状态和子对象表现快照 | 完整表现同步尚未实现；本机仍在播放动画不能证明与权威动作一致 |

整套联机动画不能标记为已达到 HC 后期水平。早期 HC 的具体引入 / 修复提交本次未定位，对照的是指定 v0.3.3 的最终实现。位置跳点、动作不一致和反复从开头播放是不同问题，需要分别验收。

## 版本和证据

- 开发目标见 [game-target.json](../scripts/game-target.json)：游戏 1.0.30000、Steam build 22479045、Unity 6000.0.50f1。本次没有新的运行结果。
- SSMP：0.3.1.0；SHA-256：AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8；MVID：fe22fb50-e31d-4908-b219-74ddb9b086d0。依赖哈希与 game-target.json 一致。
- SSMP 研究源码：5c544abeef73911dbf50871fc07a51e21b44bea0，工作区干净。关键组件、字段及调用另行核对发行 DLL 的 CIL。
- REA 程序集身份记录：ev_ca15d307d56bfacd44e31b0b610b0e6ff69d72dff6fb9abe8eb027b77be70a7a。未加载或执行目标；本机无 ilspycmd，方法证据由 Mono.Cecil 读取。
- HC：v0.3.3 / ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd。PresentationComponent.cs、CombatStateComponent.cs、PositionInterpolation.cs 和 PredictiveInterpolation.cs 与标签无差异，实际玩家插值调用还核对了 PlayerManager.cs。

## 玩家已有的机制

SSMP PlayerManager.UpdatePosition 将坐标交给 PredictiveInterpolation.SetNewPosition；OnUpdate 每帧调用 ManualUpdate，并提供 RTT。插值器包含限幅外推、收包后的视觉误差消退、断包减速和大距离强制落位。它仅处理坐标。SetNewPosition 使用 SetNewState 的默认参数，不能将后者支持的可选序号和快照间隔当作玩家调用路径已经提供的数据。

AnimationManager.OnAnimationEvent 发送动作事件，通常从第 0 帧开始；AnimationInfo 的通用字段是 ClipId、Frame 和 EffectInfo。接收端 UpdatePlayerAnimation 按纹章解析片段后调用 tk2dSpriteAnimator.PlayFromFrame，并播放对应特效，动画器在本机继续推进。因此并非每个网络包只显示一张图片。

这条通用路径没有持续的动画时钟、速度和播放序号修复状态。重复动作、特殊取消、迟入、对象池复用及网络抖动下的连续性仍需验收；事件播放方式本身不足以证明已出现卡顿。

## 敌人 / 遭遇战的缺口

- [CombatRuntime.cs](../src/SilkConnect/Combat/CombatRuntime.cs)：Tick 至少间隔 0.07 秒发送单个当前目标姿态；副本收到 Pose 后直接设置 body.position。速度保存为 replicaVelocity，恢复权威时用于原生刚体，未用于副本逐帧插值。
- [BattleEncounter.cs](../src/SilkConnect/Combat/BattleEncounter.cs)：SendPoses 至少每 0.04 秒轮流选一只存活敌人发送，不是每只每 0.04 秒。ApplyPose 直接设置 Transform.position 和 body.position，速度保存为 ResumeVelocity。多敌人时每只的间隔拉长，实际送达还受网络调度和同消息 ID 合并影响。
- [CombatPacket.cs](../src/SilkConnect/Combat/CombatPacket.cs)：姿态只有坐标、速度和朝向，没有动画状态；生产战斗代码没有当前片段 / 播放时间的采集与重放。暂停副本原生 AI 不等于同步了权威动作。

上述结论适用于当前接管目标，并非所有游戏敌人和 Boss 都已接入同一实现。投射物专项轨迹处理不能替代通用表现层。

## HC v0.3.3 对照

- PositionInterpolation / PositionHistory 保留短坐标历史，在 LateUpdate 逐帧插值；仅玩家启用有界预测，敌人不外推。强制落位、换父级、失活和交接清理旧历史。
- HC PlayerManager 实际使用 PositionInterpolation；目录仍有 PredictiveInterpolation.cs，不代表该类仍是当前玩家插值入口。
- PresentationComponent 记录片段、播放序号、时间、FPS、循环方式、播放 / 启用状态及渲染和粒子状态。副本连续播放，仅在换片段、重播、停播或显著漂移时定位，避免每次网络采样从开头播放。
- CombatStateComponent 区分碰撞 / 伤害状态与表现，子动画快照也避免每个更新倒回。副本寻帧抑制原生动画事件，交接恢复对应职责，避免为修正画面而重复生成攻击或推进死亡 / 剧情。

这些是待适配参考，尚未移植。实际复用须记录文件、提交、版权及许可：HC 自有代码保留 GPL-3.0-only，修改版 HKMP / SSMP 的上游部分保留 LGPL-2.1-or-later 等原有声明。本次未复制生产实现。

## 用户确定的实施基线

2026-12-01：所有平滑统一参考 HC v0.3.3，包括玩家、普通敌人、Boss、弹幕 / 投射物、子对象及动画 / 特效。当前 SSMP 已有插值只描述现状，不能替代最终 HC 基线要求；具体任务见 TODO。

弹幕纳入 HC 非玩家实体路径：Entity 为副本创建 PositionInterpolation，接收姿态经 SetNewPosition 更新短历史；原生副本运动控制与网络位置写入须统一，EntityManager 负责生成、回收与旧场景清理。参考源码已与 v0.3.3 标签核对；这是实施要求，尚未代表 SilkConnect 的弹幕平滑已完成或实测通过。

## 后续与可复查材料

[TODO](TODO.md#联机动画与移动平滑待实现验收) 已登记敌人插值与调度、可恢复动画表现、玩家连续性，以及命中 / 死亡 / 交接联动。开发时按改动范围做最小验证；完整全套回归仍等功能做齐后统一安排，使用隔离档与原生 Boss 场景入口。

原始 CIL 保存在 Git 忽略目录 artifacts/animation-sync-20261201/：Read-AnimationEvidence.ps1 与 ssmp-animation-il.json。脚本语法检查通过，成功读取 5 个类型、19 个方法。公共命令封装与资产探针均未改动。
