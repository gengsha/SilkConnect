# SilkConnect 联机逻辑风险审计（2026-12-03）

## 元信息

| 项 | 内容 |
|---|---|
| 仓库 | `E:/projects/SilkConnect` |
| 分支 | `codex/bootstrap` |
| 审计对象 | `src/SilkConnect`（约 5 万行 C#，10 个功能域） |
| 审计方式 | 三个子智能体分片只读静态审计 + 横切检查 + 对关键结论逐条回读源码复核 |
| 运行时验证 | **无**。未启动游戏、未跑双端、未修改代码 |
| 结论性质 | 静态推导。标注「需实机」的项必须以双端运行结果为准 |

### 严重度定义

- **P0**：会让特定 Boss 战、断线场景或存档进度直接卡死/假死/丢失，发布前应修。
- **P1**：会造成状态不一致、越权、性能退化或难以排障，应在综合测试前修或明确接受。
- **P2**：低概率、边界条件或运维/文档问题，可排后。

### 威胁模型

- 私局局域网：对端基本可信，P0/P1 主要是**普通 bug 的扩散面**（一个错误 claim/快照污染全房）。
- 公开 Steam 房间 / 任意对端：对端不可信，标注「越权/自报」的项同时是作弊面。
- 本文不把静态结论写成玩法验收通过；所有数量、行号以当前工作树为准。

---

## 一、总体判断

没有发现"必然崩溃"的阻塞级缺陷，但有三类问题会让特定 Boss 战、断线场景或进度链直接坏掉，按发布门禁应视为 P0：

1. **BattleScene Boss 的假死/阶段回血被当成真死，且 HP 不可回升**。
2. **客机副本在"未绑定窗口"内本地结算，可本地击杀并写 journal，之后永久假死**。
3. **断线可以免死**：倒地时血量被压到 1，断线路径不执行原生死亡或回椅。

此外，进度系统对客机自报**没有任何来源证明**，能力解锁存在**直写原生标记**与文档矛盾，碎片并集是**硬相等、失败无补偿**。这些决定了当前版本更适合"可信私局"，不适合作为公开房间的默认形态。

### 风险矩阵（按分片统计，含跨片重叠）

| 分片 | 高 | 中 | 低 |
|---|---:|---:|---:|
| 网络 / 房间核心 | 2 | 6 | 4 |
| 战斗 / Boss / 缩放 | 4（1 近阻塞） | 6 | 1 |
| 进度 / 存档 / 救援 / UX | 4 | 3 | 3 |
| 横切 / 兼容 / 构建 | 2 | 2 | — |

---

## 二、P0：优先修

### P0-1 BattleScene Boss 的假死/阶段回血不可逆

**现象**

`BattleEncounter.Capture` 把原生 `isDead` / 0 HP 直接映射为"该槽位已终结"：

- `src/SilkConnect/Combat/BattleEncounter.cs:687`
- `src/SilkConnect/Combat/EncounterLedger.cs:72-76`（`CanFollow` 明确禁止 `Hp` 回升）
- `src/SilkConnect/Combat/BattleEncounter.cs:638-645`（剩余数达标即推进 Settling）
- `src/SilkConnect/Combat/BattleEncounter.cs:715-725`（客机收到 0HP 后 `Destroy` 该敌人）

`WorldCombat` 对 `hasSpecialDeath` 有专门豁免（`Combat/WorldCombat.cs:914-919`），但 `BattleEncounter` / `EncounterSnapshot` 完全没有这一概念。

**后果链**

假死瞬间 → 发布 0HP 快照 → 波次提前判定结束 → 客机销毁该敌人 → Boss 回血快照被 `CanFollow=false` 拒绝 → 客机永久 0HP、host 继续 → 双端卡死或 Boss 半死。

当前生成目录里的 `Arborium Keeper`、`Song Heavy Sentry`、`Memory_Ant_Queen` 等 BattleScene Boss 需要逐一核对是否存在假死/阶段回血：

- `src/SilkConnect/Combat/EncounterCatalog.Generated.cs:131`
- `src/SilkConnect/Combat/EncounterCatalog.Generated.cs:443`
- `src/SilkConnect/Combat/EncounterCatalog.Generated.cs:509`

**建议修复**

1. 捕获时若 `hasSpecialDeath && 原生控制器尚未完结`，不得发布 0/Dead。
2. `EncounterSnapshot` 增加阶段字段，允许同 attempt 内 HP 回升，但必须带阶段/墙钟或 revision 语义。
3. 客机不得销毁 `hasSpecialDeath` 的 staged 槽位，只做表现层隐藏。

**验证**

- 用带假死/回血的 BattleScene Boss 从测试档经原生场景入口进入，记录双端 HP 曲线、波次推进与销毁行为。

---

### P0-2 客机副本在未绑定窗口内本地结算

**现象**

- `WorldCombat.BeforeHit` 对未绑定的 `HealthManager` 直接 `return true` 放行：`src/SilkConnect/Combat/WorldCombat.cs:366`。
- 绑定是异步限速的：每帧 16 个、扫描间隔 0.35–1s：`Combat/WorldCombat.cs:153-175`。
- 动态血量的 `ApplyExtraDamage` 前缀只重写伤害数值，不阻断副本：`src/SilkConnect/Scaling/DynamicHealthRuntime.cs:160-173`。

**后果**

进场景后约 0.1–1s 内，客机的命中会被本地真实结算，并按本地倍率缩放；本地致死会先写 journal、掉落和任务标记。绑定完成后快照只回写 `hp`，不清 `isDead`，形成永久假死副本。DoT / imbuement 命中同样绕过 gate。

**建议修复**

1. 联机时未绑定的 `HealthManager` 一律视为非权威：阻断本地伤害并排队转发，或至少延迟到绑定完成。
2. `ApplyExtraDamage(int/HitInstance)` 对 `IsManagedReplica` 直接零化/跳过，并清理本地死亡状态。
3. 进入场景时先建立 actor 绑定屏障，再做本地命中判定。

**验证**

- 进场景后 0–1 秒内立即攻击普通世界敌；客机本地致死时观察绑定完成后的 HP / `isDead` / journal。
- 带 imbuement 的针击连续 8–10 次，观察客机副本 HP 与死亡。

---

### P0-3 单敌路径的 DoT / SetHP 不对外发布

**现象**

- `CombatRuntime` 只在原生 `TakeDamage` 之后发布 HP：`src/SilkConnect/Combat/CombatRuntime.cs:736-751`。
- 毒/电 DoT 走 `ApplyExtraDamage`，原生 `SetHP` 也不经过 `TakeDamage`。
- 特殊死亡豁免只对 Crawler 生效：`Combat/CombatRuntime.cs:141`。

**后果**

Collector / Gloomfly 中毒掉血时客机 HP 停滞；DoT 击杀后客机仍显示存活并继续发弹幕；Mother 假死被当作可逆状态处理失败。

**建议修复**

- 在 `Tick` 内轮询 `hp` / `isDead` 与上次发布值做差异发布。
- 把 `hasSpecialDeath` 的 staged 语义从 Crawler 扩展到所有相关实体。

**验证**

- 毒/电/zap 打死 Collector、打伤 Gloomfly / Mother，记录双端 HP 与死亡时序。

---

### P0-4 断线可以免死

**现象**

- 倒地时生命被写成 0 再 `AddHealth(1)`：`src/SilkConnect/Rescue/RescueClient.cs:1592`。
- `Down` 状态与控制锁：`Rescue/RescueClient.cs:1254-1300`。
- `OnDisconnect` 只清 `Down`、`personalDeath=null` 并 `Unlock()`，不执行原生 `Die` / 回椅：`Rescue/RescueClient.cs:342-367`。

**后果**

网络一断，玩家以 1 血原地复活并恢复控制；主机崩溃时客机状态与服务器不一致；若断线发生在茧/救援流程中，可能留下视觉或状态残留。

**建议修复**

- `OnDisconnect` 若处于 `Down`，执行 `personalDeath.Start()` 或走原生回椅路径，并上报 Returning。
- 对"倒地中断线 / 主机崩溃 / 重连"补专项测试。

**验证**

- 双端倒地后强断网络/杀 host，观察客机血量、控制权、茧视觉与重连后的复活点。

---

### P0-5 进度权威完全信任客机自报

**现象**

服务端只校验 `session` 与 `RoomRevision`，随后 `progress.Merge(packet.Id)` 并广播给所有客机：

- `src/SilkConnect/Room/RoomPlugin.cs:829-838`
- `src/SilkConnect/Progress/ProgressRuntime.cs:188-199`

没有任何"该客机确实拥有该进度"的证据（marker、任务完成快照、一次性 token 等）。

**后果**

- 公开房间：改包客机可把任意物品/任务/剧情 id 写进房主及所有客机存档。
- 私局：普通 bug 或旧包也会把错误 claim 扩散到全房，且难以回滚。

**建议修复**

- 服务端对每个 id 做反向可验证证明，或限制为仅 host 可声明、客机只上报可核对的本地证据。
- 对进度包增加限长与 revision 单调校验。

**验证**

- 注入伪造 `OfferProgress`，确认房主与其他客机的存档不被写入。

---

### P0-6 能力解锁直写原生标记，掩盖原生授予链

> **历史审计结论，已由 2026-12-10 的缓降斗篷专项规则覆盖。** 当前 `DriftersCloak` 的直写是需求明确的即时能力共享；`Brolly Get` 保留本地接取与裁缝交付，并通过 `StoryGateGuard`、任务结算回执和最小客机白名单避免重复奖励及危险剧情状态。下述现象、建议和验证项保留用于说明当时的风险，不应当作当前实现状态。

**现象**

`MovementAbilities` 中 `DriftersCloak` / `NeedleStrike` 通过 `SetPlayerDataBool` 直写 `hasBrolly` / `hasChargeSlash`：

- `src/SilkConnect/Progress/ProgressCatalog.cs:880-887`
- `src/SilkConnect/Progress/MovementProgress.cs:30`

与 `docs/PROGRESS-GAPS-20261201.md` §4「资格回执，原生标记保持本地」直接矛盾。TimePasses 掩码只覆盖 4 项（`Progress/StoryGateRules.cs:252-261`），剧情重定向只覆盖 `hasSuperJump` / `hasNeedolin`（`:423-464`）。

**后果**

客机提前拥有能力后，原生授予序列因 `HasClaim` 判定已拥有而不发放；"Brolly Get"、针升级及相关 NPC 分支可能卡死；世界观分支错乱。

**建议修复**

- 二选一：改回"资格回执 + 原生授予"，或接受直写并补齐掩码、重定向与任务链验证。
- 当前状态是"文档说 A、代码做 B，且 B 的覆盖不完整"，必须先统一。

**验证**

- 客机提前获得 `hasBrolly` 后，走完"Brolly Get"与依赖披风的 NPC 分支。

---

## 三、P1：应在综合测试前处理

| # | 问题 | 证据 | 后果 | 建议 |
|---|---|---|---|---|
| 1 | 场景权威=首个上报者，场景名无白名单 | `Combat/SceneCombatLedger.cs:52`、`Room/WorldCombatServer.cs:27-33`、`Room/MemberVisit.cs:32` | 伪造/异常 Visit 可抢占 Boss 权威，真实玩家 Publish 被拒（`SceneCombatLedger.cs:108-115`）；任意场景名建账本且条目不删除 → 内存增长 | 场景白名单；仅同场景 SSMP 玩家；权威绑定 + 超时回收；空闲账本回收 |
| 2 | Spectate / Targeting 队列无界、按 peer 放大 | `Spectate/SpectateNetwork.cs:147-155,233-238`、`Targeting/TargetingNetwork.cs:240-241,279-287` | 单客户端可拖慢 host、放大可靠流量、刷日志 | 队列上限 + 丢弃计数 + 令牌桶（`Visuals/ToolEffectNetwork.cs:155-163` 已有实现） |
| 3 | 观战标记纯客户端权威 | `Spectate/SpectateNetwork.cs:221-231` → `Scaling/DynamicHealthRuntime.cs:294-301`、`Targeting/TargetingRuntime.cs:955-961` | 自报 `Observing` 可隐身、免索敌、拉低 Boss 血量倍率 | 服务端校验进入观战时的真实场景/命令 |
| 4 | `/tp` 无解锁与地面校验 | `Room/RoomPlugin.cs:773-805`、`Room/TeammateTeleport.cs:145-167,220-228` | 可被传进未解锁区域、虚空或地形；队友可恶意信标 | 限制到本存档已访问场景；落点做 `Physics2D` 地面探测与失败回退 |
| 5 | BattleEncounter 绑定只尝试一次 | `Combat/BattleEncounter.cs:137-147` | 匹配 0/2 个控制器后 `BindingChecked=true`，该场景战斗永久本地化、无同步 | 仅成功或确认唯一无匹配时置位，可重扫 |
| 6 | 权威晋升时"空 checkpoint = 恢复成功" | `Combat/WorldCombat.cs:955-957` vs `Combat/BattleEncounter.cs:966-970` | 活体 actor 从冻结中间态解冻，交接后 Boss 无敌/无法结束 | 活体 actor 空 checkpoint 计入 barrier 等待 |
| 7 | `WorldHit` 在 host 未 ready 时静默丢弃 | `Combat/WorldCombat.cs:492` | 交接窗口内客机已消耗本地预览，但伤害与回丝丢失 | ready 前按 receipt 缓存，或回 NAK 让发起端重发 |
| 8 | 进度保存竞态 | `Progress/ProgressRuntime.cs:223-243` vs `:253-254` | marker/回执可能在 `save.Saving` 期间被改 → 半写存档 | 所有 PlayerData/SceneData 变更移到 `!save.Saving && CanSave` 之后 |
| 9 | 延迟地图购买漏门禁 | `Progress/ProgressRuntime.cs:494-510,533-536`、`Progress/ShopMapProgress.cs:85-99` | 只查 `CanSave`，未查 `CanApplyRemote/CanSaveProgress`；夺回战/无披风期间可能发图 | 补 `CanApplyRemote && CanSaveProgress` |
| 10 | StoryGateGuard 先改后恢复 | `Progress/StoryGateGuard.cs:354-371` | 中间抛异常 → 能力被永久清零并写档 | 先构造 mask，try/finally 立即恢复 |
| 11 | 碎片并集硬相等，失败无补偿 | `Progress/FragmentRules.cs:16-24`、`Progress/FragmentProgress.cs:71-79` | 目录漂移一项永久停发同类碎片/升级，只打一条 `incomplete union` 日志 | 差额补发/以实际值为准的迁移策略 + 落盘诊断 |
| 12 | 动态血量 Boss 判定靠名字启发式 | `Scaling/HealthScalingRules.cs:296-348` | scope 内未命中 name-hint 的附属物（Shrine `Spinner AtkBell` 等）被当 Boss 加血，解谜变慢 | 改 encounter/world actor 白名单，scope 内非目录实体默认 Ordinary |
| 13 | 缩放预算按 `InstanceID` 长期保留 | `Scaling/DynamicHealthRuntime.cs:32,138-152` | 池化实体 ID 复用继承余量，破坏同击同扣确定性 | Dead/Retired/新 lifecycle 时清对应预算 |
| 14 | 伤害榜记权威自报 Damage | `Room/RoomPlugin.cs:1036-1038` | 权威可自报 1e8 刷榜；累计理论溢出 | 用 HP delta 校验并 clamp |
| 15 | 多部位 Boss 伤害归属 | `Combat/NativeDamageCapture.cs:19-35`、`Combat/WorldCombat.cs:393-405` | `sendDamageTo` 指向子 HealthManager，但记账仍按外层 → 伤害榜记错、外层 HP 不降 | `AfterDamage` 解析实际 target 再发布/记账 |
| 16 | 救援位置/场景全由客机自报 | `Rescue/RescueParty.cs:165-186,393-409`、`Rescue/RescueServer.cs:105-133` | 可伪造倒地位置拉人传送、抢占零消耗救起 | 与房主观测/回放交叉校验位置与场景 |
| 17 | 版本不符时静默降级 | `Room/RoomPlugin.cs:210-218`、`Rescue/RescueClient.cs:238-240`、`Room/SsmpDatagramFraming.cs:26` | 热修后仍可建房，但战斗/进度/救援无声失效；IL 断言直接 throw 且 `RoomClient.Initialize` 无降级 → 整个 Room 插件构造失败 | 显式拒绝并提示；把战斗模块异常降级为 disabled，不抛到 addon 初始化 |

---

## 四、P2：可排后清理

- **协议号已漂移（修复前基线）**：本报告编写时代码为 `RoomPacket.Protocol = "51"`，README / `TODO.md` / `COOP-VERIFICATION.md` 仍写 45，`BOSS-PRESENTATION` 写 50。修复后代码已升到 **53**，README 与 `COOP-VERIFICATION.md` 已同步；本条目保留为历史记录。
- **断线瞬间发送无异常隔离**：`Room/RoomPlugin.cs:342,369-376,413-430` 中 `IsConnected` 与发送存在 TOCTOU，SSMP sender 断线会抛 `InvalidOperationException`（上游 `ClientAddonNetworkSender.cs:55-57`），导致 `LateUpdate` 整帧跳过、HUD 冻结并刷日志。
- **`DisconnectReturn` 协程被停止时 `returning` 永久为 true**（`Room/DisconnectReturn.cs:25-75`），之后所有"返回主菜单"被吞；应加超时/`OnDestroy` 复位。
- **`Teammates()` 直接索引字典**（`Room/RoomPlugin.cs:472-483`），不变量一破就是每帧 `KeyNotFound`。
- **皮肤远端隔离靠祖先名启发式**（`Skins/SkinRuntimeEngine.cs:647-659,265-278`），本地皮肤可能串到队友或反向。
- **救援次数按 `Name` 记账**（`Rescue/RescueParty.cs:37-55`），同名共用预算、改名重置。
- **`ProgressPacket` 客户端忽略 `RoomRevision`**（`Progress/ProgressPacket.cs:9-11,25-27`），旧 visit 迟到包可能被接受；Session 无长度上限。
- **全库 125 处 `catch`、约 30 处空 catch/仅注释**，网络与场景回调的解析错误容易被静默吃掉，排障困难。

---

## 五、文档与实现漂移

| 文档声称 | 代码实际 |
|---|---|
| 协议 45 / 50 | `RoomPacket.Protocol = "51"`，无变更记录 |
| `PROGRESS-GAPS` §4：DriftersCloak/NeedleStrike 只写资格回执 | 直接写 `hasBrolly` / `hasChargeSlash` |
| `STORY-GATES`：所有远程发放统一过 `CanApplyRemote/CanSaveProgress` | 延迟地图购买只查 `CanSave` |
| `SHRINE-BOSS-ADAPTER`：保证附属攻击控制器停止副本模拟 | 没有 FSM 级停模拟；`Owner` 对本地 boss node 返回 null 后一律放行 |
| `DYNAMIC-HEALTH`：副本绝不二次缩放、召唤物排除 | 未绑定窗口仍本地结算；排除靠名字启发式 |
| `COMBAT-IMPLEMENTATION`：missing combat references block promotion | 世界 scope 空 checkpoint 直接视为成功 |

---

## 六、已确认的正面项

以下项经代码复核成立，可作为后续修改的回归基线：

- SSMP 按 `(name, version)` 拒绝不一致 addon，两端协议不同无法入房。
- 畸形包读取失败会返回 false 并被丢弃；Room 侧对负值、超长场景名、控制字符有拒绝。
- 救援系统不写存档、不实例化原生尸体、不触碰 `HeroCorpseScene` / `MoneyPool`；茧在失联约 2 秒后自动移除。
- 皮肤系统不写 `PlayerData` / `SceneData`；指纹匹配与字段限长存在。
- 全库只有两处 `SaveGame`：`Progress/ProgressRuntime.cs:758`、`Ux/DiagnosticsAndRecovery.cs:496`。
- `RapidAttackIsolation` 未触碰原生 evasion，保持"不绕过无敌"的约束。
- 现有九套规则测试约 4400 行，但**未覆盖**：特殊死亡 Boss、未绑定窗口首击、DoT 击杀、倒地中断线、伪造 Visit、进度来源证明。

---

## 七、建议修复顺序

### 批次 1：战斗正确性（P0-1 / 2 / 3）

1. `BattleEncounter` 支持 `hasSpecialDeath` 与同 attempt 回血快照。
2. 联机时未绑定 `HealthManager` 一律非权威。
3. DoT / `SetHP` 轮询发布；特殊死亡豁免扩展到所有 staged boss。

配套双端测试：假死 Boss 回血曲线、毒杀 Collector、进场景首击、imbuement 连击。

### 批次 2：救援与断线（P0-4）

1. 断线时执行原生死亡或回椅并上报 Returning。
2. 补"倒地中断线 / 主机崩溃 / 重连"专项。

### 批次 3：进度完整性（P0-5 / 6 + P1-8/9/10/11）

1. 进度来源证明，或限制为 host 声明。
2. 能力直写改回执，或补齐掩码与任务链验证。
3. 保存变更统一延后到 `!save.Saving && CanSave`。
4. 延迟地图购买补门禁；碎片并集加差额补发与落盘诊断。

### 批次 4：网络健壮性（P1-1/2/3/4/7）

1. 场景白名单、权威超时回收、账本回收。
2. Spectate / Targeting 队列限速与丢弃计数。
3. 观战标记服务端校验；`/tp` 落点与解锁校验。
4. 发送路径统一 try/catch 或改队列。

### 批次 5：收尾

协议号与文档统一；空 catch 分类；皮肤/救援身份隔离；P2 清理。

**验证口径**按 `AGENTS.md`：最小改动先 build → 插件启动 → 隔离档单人 → 双端局域网 smoke；Boss 必须从测试档经原生场景入口进入，并记录构建身份、日志与游戏版本。

---

## 八、需要双端实机确认的清单

1. 毒/电/zap 打死 Collector、打伤 Gloomfly / Mother 的双端 HP 与死亡时序。
2. 带 imbuement 的针击连续 8–10 次：客机副本 HP、`isDead`、journal kill。
3. 进场景后 0–1 秒内立即攻击普通世界敌：本地致死时绑定后是否假死。
4. `hasSpecialDeath` / 阶段回血的 BattleScene Boss 假死与回血后的两侧 HP 曲线与销毁行为。
5. host 离开场景触发权威交接瞬间双方连续针击：丢失命中与回丝计数。
6. 断线重连后 guest 首击：序列窗口是否接受。
7. 2/3/4 人 + 中途倒地/离场/主动观战：倍率、实际扣血、两端显示 HP 是否一致。
8. Shrine 501 / Cog 500：guest 未入场阶段本地 Boss 是否仍有攻击/换阶段。
9. 存在缺失 prefab spawn 的场景：host 是否还能伤害世界敌。
10. 若确认存在 `sendDamageTo` 复合 Boss：伤害榜归属与两侧 HP。
11. 倒地中断线 / 主机崩溃：1 血留场、茧视觉残留、重连后回椅。
12. Slab_16 夺回战 / 无披风期间排队的地图购买是否被发放。
13. 客机提前获得 `hasBrolly` 后，"Brolly Get"及依赖披风的 NPC 分支是否卡死。
14. 双方装同一皮肤包时是否串皮；远端皮肤名/指纹畸形是否触发卡顿。

---

## 九、补充（2026-12-03）：移动中 200ms 长帧与绑定路径

现场症状修正为"移动中偶发约 200ms 长帧，房主开房、无人加入也复现"后，回查既有性能产物确认：根因在 `WorldCombat.ObserveNative` 的运行时 Harmony patch 批量，不是本文 P0/P1 的逻辑缺陷。

- `timing` 中该函数单次最高 115–309ms；房主空房样本 148–259ms，不依赖远端玩家。
- `calls` 仅 3 或 8 次，均值被一两次尖峰拉高；属于首次绑定某类敌人时的一次性批量工作。
- 旧性能表只汇总 `windowTiming`，尖峰发生在 10 秒测量窗口之前，因此未被看到。
- 代码路径：`WorldCombat.Tick` 在 `room.IsConnected` 时每帧 `BindScannedHealth`，`Bind` 对每个新 `HealthManager` 调用 `ObserveNative`，后者对整个层级的所有 `MonoBehaviour` 及其嵌套迭代器做运行时 Harmony patch；`BattleEncounter.Bind` 同样对每个波次敌人调用。

详见 [FRAME-PACING-INVESTIGATION-20261203.md](FRAME-PACING-INVESTIGATION-20261203.md) 第 9 节。

**与本文的交集**：P0-2 和 P1-5 都在这条绑定路径上。修复"无同场景队友时不绑定"必须同时修 P1-5 的 `BindingChecked` 置位时机，否则迟入永远不绑定；反过来，性能修复不应引入新的周期扫描。

---

## 十、修复复核（2026-12-04）

对工作树中的一轮修复做了只读复核，并运行 `scripts/SilkDebug.ps1 build`：Release 构建通过，九套规则 **1806/1806** 断言通过（`artifacts/rules/a6855494e33246ffb1db74264d2ea5a3/report.json`）。

注意：本轮修复改变了大量行号，上文 `file:line` 是**修复前基线**；本节按修复后的代码和 `docs/COOP-VERIFICATION.md` 的实机记录判断状态。

### 10.1 已闭环或基本闭环

| 项 | 复核 |
|---|---|
| P0-1 假死/回血 Boss | `Capture` 对 `hasSpecialDeath` 的最低 HP 钳到 1，`CanFollow` 仅禁止 0→非 0 复活。`COOP-VERIFICATION` 的 `SetSpecialDeath` 夹具已验证 30/30 → 0/1 → 19/19 且波次不变。自然触发路线仍待测 |
| P0-2 未绑定窗口 | `FindDamageActor` 改为按需绑定，绑定未完成时阻断本地命中；`CombatRuntime.AwaitingDamageBinding` 与 `ApplyExtraDamage` gate 补齐。`Test-FirstCombatHit` 记录入场后 73/125ms 命中由权威结算 |
| P0-3 DoT / SetHP | 新增 `ApplyExtraDamage` 前缀/后缀、`BeforeNailImbuement` 与 `PublishNativeHpChanges`；Collector 的 ticker 与 `ApplyExtraDamage` 两条入口已实机复验 |
| P0-4 断线免死 | `OnDisconnect` 保存 `personalDeath` 并调用 `Start()`；`DisconnectReturn` 等待 `DisconnectDeathPending`。`COOP-VERIFICATION` 记录强制结束房主后客机走原生死亡、尸体与个人复活点 |
| P0-5 进度来源 | 新增 `Cooperation.TrustGuestProgress`，默认 false；客机 claim 默认不合并，`Test-GuestProgressIsolation` 已验证房主不被写入。这是**行为变更**，见 10.3 |
| P0-6 能力直写 | 历史快照：当时 `DriftersCloak`/`NeedleStrike` 已从 `MovementAbilities` 移到 `GatedAbilities`；当前 `DriftersCloak` 已按 1C 规则恢复为即时共享能力，`NeedleStrike` 仍保持资格回执策略 |
| P1-1 场景权威/账本 | 场景名接入 `gameplayScenes` 白名单，pending visit 等待 SSMP 场景一致；权威 20 秒未就绪可轮换，空 world 账本移除 |
| P1-2 队列无界 | Spectate/Targeting 改用 `PacketInbox`，容量 256、单 peer 16、32/s 限速并记录丢弃 |
| P1-3 观战自报 | 服务端校验目标与场景一致后才接受 `Observing` |
| P1-4 `/tp` 越权 | 只允许 `scenesVisited` 中的场景，要求原生 entry gate，落点用安全探测 |
| P1-5 绑定只尝试一次 | `BindingChecked` 只在 `Bind` 成功后置位，`Reset` 可重扫 |
| P1-7 WorldHit 丢失 | 新增 `deferredHits`/`entryHits` 队列，按 epoch/attempt/visit 过期 |
| P1-8 保存竞态 | marker/回执/`ReconcileNativeArrival` 已移入 `!save.Saving && CanSave && CanSaveProgress` 块 |
| P1-9 地图购买门禁 | `TickMapPurchase` 补 `CanApplyRemote && CanSaveProgress` |
| P1-10 StoryGateGuard | 改为 `TimePasses` 前后缀临时 mask，`__state` 在改写前赋值，finalizer 恢复 |
| P1-12 缩放分类 | 未命中 name-hint 的 scope 内实体改为 `Ordinary`，不再整片当 Boss |
| P1-13 InstanceID 预算 | 改为 `ConditionalWeakTable<HealthManager, DamageScalingBudget>`，`OnDisable` 清理 |
| P1-14 伤害榜 | 服务端按 `HpDebit(before, after)` 记账并 clamp，不再直接信任 `packet.Damage` |
| P1-15 多部位归属 | `sendDamageTo` 经 `RedirectedTarget` 参与 gate，`Debits()` 按实际扣血目标记账 |
| P1-16 救援位置 | 服务端校验 native 场景、presence 年龄/锚点半径与 target 场景；身份改用 `AuthKey` 哈希 |
| P1-17 版本门禁 | 战斗初始化异常不再拖垮 Room 插件；不支持构建会在聊天框提示并停用战斗/进度/传送 |

### 10.2 仍未闭环

1. **`WorldCombat.ObserveNative` 的 200ms 尖峰（本报告第九节）没有修**。`BindScannedHealth` 仍只在 `room.IsConnected` 时每帧执行，房主空房 `IsConnected=true` 仍会绑定并 patch；`ObserveNative` 仍对整个层级所有 `MonoBehaviour` 和迭代器做同步 Harmony patch。新增的 `FindDamageActor` 还会在**首次命中回调内**按需绑定，可能把尖峰从扫描帧挪到战斗帧。现有 `COOP-VERIFICATION` 没有覆盖这一条。
2. **P1-6 空 checkpoint 仍视为恢复成功**：`WorldCombat.RestoreNative` 在 `NativeCheckpoint == null` 时直接 `return true`（修复后约 `Combat/WorldCombat.cs:1088`），活体 actor 仍可能从冻结中间态晋升。
3. **P1-11 碎片并集仍要求精确相等**：`FragmentRules.CanAdd` 的 `actual == knownReceipts` 未改，目录漂移一项仍会永久停发，只记录 `incompleteUnion`。
4. 版本门禁现在是“提示并降级”，不是“拒绝入房”；公开房间里仍可能出现一端功能缺失。
5. 本报告上文的行号和“协议 51”均为修复前基线；协议已是 53，行号需按当前树重算。

### 10.3 修复带来的行为/配置变更

- **客机进度默认不同步**：`Cooperation.TrustGuestProgress=false` 时只共享房主本机确认的进度；客机原生拾取不会进入房间账本。可信私局需房主手动开启。该行为已写入 README/COOP，但 F8 设置面板没有对应开关。
- **救援茧改为两次命中**：`RescueParty.CocoonHitsToBreak = 2`，多名队友可累计；`CocoonStruck` 包用于第一次命中的表现。属于玩法变更，需要确认 UI/提示与实际手感一致。
- **协议升到 53**：两端必须同时更新；旧 52/51 客户端会被 SSMP 版本校验拒绝。
- **构建脚本编码**：本轮新增的 `scripts/Package-Release.ps1` 是 UTF-8 无 BOM，Windows PowerShell 5.1 按 ANSI 解析中文 here-string 会报“字符串缺少终止符”，导致 `SilkDebug.ps1 build` 在语法检查阶段直接失败。复核时已补 UTF-8 BOM，随后构建通过；后续新增含中文的 `.ps1` 需要同样处理，或把 `Test-ScriptSyntax.ps1` 改为显式 UTF-8 读取。

---

## 十一、第二轮修复复核（2026-12-04 晚，协议 54）

本轮修复后 `scripts/SilkDebug.ps1 build`：Release 通过，九套规则 **1808/1808** 断言通过（`artifacts/rules/4ebf780f306544e185455b98fc92e147/report.json`），插件 SHA-256 `E9253C33DC17E2FBA45F967342EE6B033484F3A7B3ADB8A5CB21A34C6696680B`。协议已升到 **54**，`COOP-VERIFICATION.md` 已更新；`README.md` 第 16/26 行仍写协议 53，需要同步。

### 11.1 本轮确认闭环

- **`ObserveNative` 同步 patch 尖峰**：冷进程空房进入 `Bone_03`，`WorldCombat.ObserveNative` 从峰值 105.364ms 降到 0.020ms（`artifacts/audit1204-empty-final/combat.json`）。补丁改为队列化：每次 Tick 最多发现一个对象层级、安装一个方法；无同场景队友且本机权威时直接不安装。
- **P1-6 缺失 checkpoint**：`WorldCombat.PrepareNativePromotion` 现在对“已绑定、Alive、未恢复且 `NativeCheckpoint == null`”的 actor 标记为 `Missing world native checkpoint` 并阻止 ready，不再把空 checkpoint 当恢复成功。
- **P1-11 碎片/工具箱核对**：`FragmentRules.GrantBlock` 区分 `MissingReceipts`/`ExcessReceipts`/`AtCap`/`InvalidNativeState`，失败时记录档位、原生状态、已知凭据并在聊天框提示；历史 Bellhart 工具箱按“原生购入标记或旧回执”只计一档，重复凭据不会重复计数。
- **协议 54 能力位**：`RoomPacket` 增加 `CombatCapable`，服务端在登记 visit、候选权威和延迟队列前检查；协议 53 旧包因 addon 版本不同被 SSMP 拒绝。

### 11.2 仍未闭环 / 新发现问题

1. **空房 `WorldCombat.Tick` 仍有 113.7ms 峰值，200ms 症状没有真正消失**。`audit1204-empty-final/combat.json` 中 `WorldCombat.Tick` 594 次、均值 0.321ms、峰值 113.734ms；同一窗口 `PresentationCodec.Encode` 峰值 41.139ms、`NativeFsmCheckpoint.Capture` 33.062ms、`NativePhysicsSubscriptions.Capture` 15.178ms、`ReplicaPresentation.Capture` 18.37ms、`NativeComponentCheckpoint.Capture` 5.317ms。量级与一次首次 `WorldPublish` 的“表现捕获 + 原生 checkpoint + 编码”链吻合。
   - 原因：`WorldCombat.Publish` 在 `room.IsConnected` 且本机权威时无条件执行；`Packet` 对 `WorldPublish` 且 `Revision == 1` 的 actor 强制 `ReplicaPresentation.Capture(force: true)` 和 `CaptureNative`，`room.SendCombat` 即使没有接收者也会序列化。空房 `HasSceneAudience == false` 只改变了采样/发送节奏，没有跳过这套捕获。
   - 建议：空房跳过 `WorldPublish` 的 capture/serialize（仍可更新本地 HP/Life），等 `HasSceneAudience` 变真时强制补一次完整基线；或给首次 publish 的 native/presentation 捕获加每帧预算、按 actor 分摊。否则用户仍会在“房主开房、没人加入、移动触发首绑”时看到 100–200ms 长帧。
   - 注意：COOP 记录的跨切场 292.5ms 帧和首绑附近 125.0ms 帧需要分开看；前者可能是场景加载，后者与本节同源。

2. **`CombatCapable` 复核结论（修正上一条误判）**：`Room/RoomPlugin.cs:374` 的 Visit 包确实固定 `CombatCapable = true`，但 `RoomClient.Sample` 在 `combat == null` 时提前 `return`（`RoomPlugin.cs:361`），所以不支持构建或战斗初始化失败的客户端根本不会发布 Visit，服务端能力门禁实际成立。`CombatCapable` 字段总为 true 只是冗余，不是当前缺陷。
   - 仍建议改成 `CombatCapable = combat != null` 作为防御，避免以后有人移动 `Visit` 的发送位置或去掉提前 return；保留 `CombatCapable=false` 的合成测试即可。

3. **`ObserveNative` 的一帧一个 patch 存在短暂正确性窗口**：复杂敌人可能有几十到上百个方法，全部安装需要数十帧；这段时间里副本的自定义 `Update`/协程尚未被 `BeginNativeDispatch` 拦截。PlayMaker FSM 有全局 patch 兜底，`HealthManager` 伤害也有全局 gate，但副本 AI/表现仍可能在补丁完成前本地运行。建议补“复制体在补丁安装完成前不执行本地 AI/伤害”的专项测试，或先冻结/禁用相关组件直到对应类型 patch 完成。

4. `nativeObservedRoots` 以 `GameObject` 为键且只增不减，长时间多场景会话会积累已销毁对象的引用；建议改为 `ConditionalWeakTable` 或在 actor 销毁时移除。

5. COOP 仍将以下项列为待实测：原版 BattleScene Boss 自然假死/回血、独立电击与 Mother 特殊阶段、连续 8–10 次附魔针击、缺失 checkpoint 的故障注入、真实旧游戏构建。本文第九节的性能结论在第 1 条修正：`ObserveNative` 已修，剩余主因是首次 `WorldPublish` 捕获。

### 11.3 空房长帧的处理方案

目标：房主空房、无人加入时不做任何为远端服务的捕获/编码；有人进入同场景后再补完整基线。按改动量从小到大：

1. **最短路径：空房跳过首次 `WorldPublish` 的捕获和发送**
   - 在 `WorldCombat.Tick(ref samples, ...)` 的采样分支前加：`if (!room.HasSceneAudience) return;`（放在 `ApplyQueued` 之后，保证来包仍处理）。
   - 或在 `Publish`/`Packet` 内按 `room.HasSceneAudience` 把 `Presentation`/`NativeState` 置空，并让 `CaptureNative` 直接返回空。
   - 在 `HasSceneAudience` 由 false 变 true 时，把所有 actor 的 `NextSample`/`NextNativeSample` 置 0，并强制一次完整 `Publish`（需要给 `Publish` 加 `force` 参数，否则 `Revision > 0 && hp/life 未变` 会提前返回）。
   - 代价：迟入的第一帧仍可能承担一次完整捕获；空房症状消失。风险：空房期间 server world ledger 为空，迟入基线要靠入房后的发布补齐，需要双端迟入测试。

2. **推荐：轻量发布 + 延迟重负载**
   - `WorldPublish` 只带 HP/Life/位置/朝向，`Presentation` 和 `NativeState` 留空；继续喂 server ledger，迟入至少拿到轻量基线。
   - 把 `ReplicaPresentation.Capture` 和 `CaptureNative` 拆到后续的 `WorldVisual`/`WorldCheckpoint` 包，每帧最多处理一个 actor，直到所有活体 actor 补齐。
   - 这样可以同时解决空房 113ms 和联机首次入房/迟入的尖峰；实现量比方案 1 大，但不需要牺牲 ledger。

3. **长期：按需捕获**
   - 普通敌人（`IsOrdinaryActor`）的 `NativeCheckpoint` 只在以下时机捕获：有同场景队友、迟入/权威交接、或即将离开场景；空房和普通站桩场景不捕获。
   - 把 `NativeFsmCheckpoint.Capture` 按 FSM/组件/物理分层，做成跨帧增量；`PresentationCodec.Encode` 单独计时，避免把大包编码压在同一帧。
   - 对同类 prefab 缓存不可变部分（组件类型、路径、静态 FSM 结构），只序列化运行期状态。

4. **配套测量**
   - 在 `Publish`、`Packet`、`CaptureNative`、`ReplicaPresentation.Capture`、`SendCombat` 外层增加 `CombatTiming`，把 `WorldCombat.Tick` 的 113ms 拆成可归因的子项；当前只有 `NativeFsmCheckpoint.Capture` 等子项，缺少 `Publish` 整段。
   - 验收至少四组：空房静置/移动、首个队友入房、迟入、Boss/高复杂度 actor；记录 `Tick` 峰值、单帧间隔和 `ObserveNative`/`InstallNativePatch`。

**建议先做方案 1 验证空房症状消失，再演进到方案 2；方案 3 用于把联机入房尖峰也压平。** 方案 1 只改 `WorldCombat`，不影响协议；但如果空房期间完全不发布，必须确认迟入基线在 server ledger 为空时仍能正确建立。

---

## 十二、第三轮复核（2026-12-04 晚，空房轻量发布）

当前构建：Release `99B584DC6B0711B893FBE2D04E290EA038380C81BA833CFC9C2C8648F8D5D36A`，harness `3117D17C4B4FC6544035FE3BECE353FF98670D253A0F8E95026A0D3353565BB2`；九套规则 **1808/1808** 通过（本次复核重跑 `artifacts/rules/b1c57c66f8d24a6d97588f9c6963f36c/report.json`）。协议 54，`README.md`/`COOP-VERIFICATION.md` 均已同步。

### 12.1 空房长帧：已解决

`artifacts/audit1204-empty-cadence-check/combat.json`（同构建）：

- `WorldCombat.Tick` 602 次，均值 0.041ms，**峰值 3.786ms**（修复前 113.7ms）。
- `WorldPublish` 7 个包，共 1512 字节，`nativeBytes=0`、`presentationBytes=0`。
- `WorldPose` 70 个包，无原生/表现负载。
- `ObserveNative` 8 次，峰值 0.018ms；空房浏览记录内没有动态补丁安装。

说明轻量发布路径已经生效：普通 actor 的 `WorldPublish` 不再做 `ReplicaPresentation.Capture`/`CaptureNative`，空房只维护 HP/Life/pose 账本。`CombatCapable` 也已改为 `combat != null`（`RoomPlugin.cs:374`），与 `COOP-VERIFICATION.md` 一致，上一节的硬编码疑虑不再成立。

### 12.2 剩余风险：联机同场景仍有一次性捕获

`COOP-VERIFICATION.md` 的 `Test-FirstCombatHit` 记录：出现队友后，`Bone_03` 权威端仍有 **27.838ms** 的单次原生 checkpoint 捕获和 **40.864ms** 的 `WorldCombat.Tick` 峰值。原因是普通 actor 的轻量路径只在 `!HasSceneAudience` 时生效；队友进入后，`Tick` 末尾仍允许对普通 actor 做一次完整 `CaptureNative`。这已经从 113ms 降到 40ms 量级，但仍是可感知的入房尖峰。建议把“首次 checkpoint 捕获”也纳入每帧预算，或在 audience 上升沿分帧补齐。

### 12.3 新发现：solo 战斗路径仍有 117ms

`artifacts/solofight-baseline54/combat.json`（同构建，`Song_04`，单房主无队友）：

- `CombatRuntime.Tick` 666 次，均值 0.294ms，**峰值 117.306ms**。
- `WorldCombat.Tick` 仅 4.919ms，说明尖峰不在 world publish，而在 `encounter.Tick()` 路径。
- 同窗口：`PresentationCodec.Encode` 峰值 40.642ms、`NativeFsmCheckpoint.Capture` 16.351ms、`NativePhysicsSubscriptions.Capture` 7.668ms、`ReplicaPresentation.Capture` 8.008ms。
- 网络：`EncounterCheckpoint` 9 包 / 21736 字节（native 20395），`EncounterPose` 129 包 / 16181 表现字节。

代码对应 `BattleEncounter.SendPoses`：权威每 0.04s 对每个活体敌人调用 `ReplicaPresentation.Capture()` 并发送 `EncounterPose`，每 0.75s 对其中一个敌人 `CaptureNative` 并发送 `EncounterCheckpoint`；即使房主空房也没有 `HasSceneAudience` 门控。这是 world 路径修复前同样的“首次/周期捕获 + 编码”问题，只是发生在遭遇战路径。

建议照搬 world 的轻量策略：

1. 无同场景队友时，`EncounterPose` 只发位置/朝向，`Presentation` 留空；`EncounterCheckpoint` 延后。
2. 队友进入后，在 audience 上升沿按帧预算补 `EncounterPose` 表现和 `EncounterCheckpoint`，避免一帧 40ms 的 `PresentationCodec.Encode` 与 16ms 的 checkpoint 捕获叠加。
3. `EncounterPose` 当前对每个活体敌人每 0.04s 都做一次 `ReplicaPresentation.Capture()`；即使有队友，也可按敌人轮转或按变化捕获，而不是每个 tick 全量捕获。

### 12.4 其他

- `RescueClient.ObserveBossCompletions` 在空房 10 秒窗口内峰值 8.035ms，`RescueClient.Tick` 峰值 10.883ms；不是 200ms 级，但属于固定巡检成本，可继续事件化或降频。
- `COOP-VERIFICATION.md` 的 P1-6 `-MissingCheckpoint` 注入、`Test-WorldRecovery`、`Test-FirstCombatHit`、`Test-Fragments`、`Test-ItemFragmentSpotCheck -LegacyBellhartPouch` 均在该构建通过；自然假死 Boss、真实旧游戏构建、连续附魔针击仍待覆盖。
- 本节之后，第十一节 11.2 第 1 条的“空房 Tick 113.7ms”已被本轮修复取代，保留为历史记录。

---

## 十三、低于 10ms 的重构方案（对照 HollowConnect v0.3.3）

### 13.1 HollowConnect 为什么不卡

对照 `E:/projects/hollowConnect`（tag `v0.3.3`，commit `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`）：

- **客户端副本不跑原生逻辑**：`Entity.ProcessClientFsm` 直接 `fsm.enabled = false`，副本 `Rigidbody2D` 改为 `Kinematic`（`src/HKMP/Game/Client/Entity/Entity.cs:333-359`）。因此不需要对每个 `MonoBehaviour` 的 `Update`/协程做 Harmony patch，也不需要 `NativeComponentCheckpoint.SuspendChildren`。
- **Host 只发增量**：`OnUpdate` 每 0.05s 采样 FSM 当前状态和变量，只把发生变化的 float/int/bool/string/vector/object 引用写入 `EntityHostFsmData`（`Entity.cs:923-1030`）；位置/缩放/active 变化才发。
- **FSM 动作按事件同步**：`OnActionEntered` 发送 `(fsmIndex, stateIndex, actionIndex)`（`Entity.cs:755-799`），客户端用 `EntityFsmActions` 按 action 类型重放。该文件约 3333 行、155 个 get/apply 适配方法，是“一次性适配成本换掉每帧全量捕获”的核心。
- **迟入用整包实体列表**：`PlayerEnterScene` 携带 `EntityUpdateList`/`ReliableEntityUpdateList`，不是每帧完整 checkpoint。
- **没有 `NativeFsmCheckpoint`/`NativeComponentCheckpoint`/`NativePhysicsSubscriptions`/`ReplicaPresentation` 这套热路径捕获**；这些在 HKMP 源码中不存在。

结论：HKMP 的平滑来自**状态/动作增量 + 客户端 FSM 停用**，不是把完整原生状态序列化做得更快。

### 13.2 SilkConnect 的成本结构

以 `solofight-baseline54`（`Song_04`）为例：

- `CombatRuntime.Tick` 峰值 117.306ms
- `PresentationCodec.Encode` 40.642ms
- `NativeFsmCheckpoint.Capture` 16.351ms
- `NativePhysicsSubscriptions.Capture` 7.668ms
- `ReplicaPresentation.Capture` 8.008ms
- `NativeComponentCheckpoint.Capture` 1.892ms
- `ReplicaPresentation.Build` 3.323ms

这些都在同一帧内叠加。目标 <10ms 不能靠调参，必须把“完整捕获”从稳态路径移走。

### 13.3 分阶段重构

**Phase 0（1–2 天，先达 <10ms 的应急路径）**

- `BattleEncounter.SendPoses`：无同场景队友时 `EncounterPose` 只发位置/朝向，`Presentation` 留空；`EncounterCheckpoint` 延后到迟入/交接时再抓。
- 有队友时，`EncounterPose` 的表现捕获按敌人轮转/变化触发，不要每 0.04s 对每个活体全量 `ReplicaPresentation.Capture()`。
- `EncounterCheckpoint`/`NativeState` 只在权威交接、迟入、离开场景时生成；稳态不生成。
- 预期：solo 117ms → <5ms；co-op 首次入房 40.8ms → <10ms。该阶段不改协议，先验证收益。

**Phase 1（约 1 周，副本改成“木偶”）**

- 副本绑定后直接停用 `PlayMakerFSM`（`fsm.enabled=false`）、把 `Rigidbody2D` 设为 `Kinematic`、停用 AI 组件；保留动画/音频/VFX 白名单组件。
- 删除 `ObserveNative`/`BeginNativeDispatch` 在稳态的安装与 `NativeComponentCheckpoint.SuspendChildren` 依赖；不再对每个 `MonoBehaviour` 做 Harmony patch。
- Host 侧保留原生对象；客户端由状态/动作事件驱动。参考 HKMP 的 host/client 双对象模型，但 SilkConnect 可以先在现有单对象模型上停用组件，降低迁移量。
- 预期：去掉 27.8ms 的 native checkpoint 和补丁安装窗口；稳态 `Tick` <3ms。

**Phase 2（约 1–2 周，状态/动作增量协议）**

- 用紧凑 `FsmStatePacket`（entity/fsm/state index）、`FsmVariableDelta`（只发变化值，20Hz）、`FsmActionEvent`（fsm/state/action index + 少量参数）替代 `NativeState` 大 JSON。
- Host 挂 `Fsm.StateChanged` 和 action entry hook；位置/缩放/active 变化才发；HP/Life 独立通道。
- 迟入/交接发送一次完整 FSM 状态+变量快照（通常 <1–2KB），不发送组件/物理树。
- 客户端按 index 应用状态、变量和 action；不支持的 action 回退到状态同步，逐步补适配器。
- 预期：稳态单帧 1–3ms；`PresentationCodec.Encode` 从 40ms 降到 <1ms；包体从数 KB 降到几十到几百字节。

**Phase 3（2–4 周，行为覆盖与收尾）**

- 按 Boss/遭遇类型补 `EntityFsmActions` 风格的动作适配，覆盖投射物、召唤、随机动作、动画/特效。
- `NativeFsmCheckpoint`/`NativeComponentCheckpoint`/`NativePhysicsSubscriptions` 仅保留给冷启动/极少数无法适配的实体，或删除。
- 全量回归：solo、2P 同场、迟入、权威交接、Boss 阶段、假死/回血、投射物、死亡表现。

### 13.4 最小可行路线

如果只想先让当前症状低于 10ms：**Phase 0 就够了**。它不碰状态模型，只把遭遇战的 `Presentation`/`NativeState`/checkpoint 从稳态和空房路径移走；solo 117ms 和 co-op 40ms 都有望降到 5–10ms 量级。之后再决定是否投入 Phase 1/2 的“木偶 + 增量”重构，彻底消除周期性捕获。

### 13.5 风险与许可

- **动作覆盖**：HKMP 的 155 个 action 适配是主要工作量；未覆盖的 action 需要状态回退或专用适配，否则副本表现会缺失。
- **随机/物理**：随机动作、投射物、物理依赖需要宿主决定结果后下发；客户端只重放结果。
- **索引稳定性**：FSM/State/Action index 必须与两端资源一致；建议用资源哈希/版本校验。
- **许可**：HollowConnect 为 GPL-3.0-only；如复用 `EntityFsmActions`/实体模型代码，必须记录 tag、commit、原文件与许可证，并按 GPL 兼容方式处理 SilkConnect 的分发。

---

### 13.6 带宽实测与 CPU 结论的对齐（2026-12-04）

数据来自 `artifacts/hc-sc-udp-20261204/summary-repeat-clean.json`（HC v0.3.3 vs SC 协议 54）和 `artifacts/hc-frame-20261204/hc-frames-2/summary.json`（HC 帧日志）。

| 场景 | HC | SC | SC/HC | 150% 上限 |
|---|---:|---:|---:|---:|
| 房主单人 | 17.0 KB/s | 10.0 KB/s | 59% | 25.5 |
| 访客加入窗口总量 | 95.5 KB | 87.9–95.8 KB | 92–100% | 143.3 |
| 双人同场站立（总） | 35.9 KB/s | 47.5 KB/s | 132% | 53.9 |
| 双人同场移动（总） | 41.5 KB/s | 49.3 KB/s | 119% | 62.3 |
| 双人同场站立（房主上行） | 10.9 KB/s | 18.4 KB/s | **168%** | 16.4 |

包大小并不悬殊：HC p95/最大 441/1127 字节，SC 544/975 字节。HC 的帧日志里，shared-idle 最大 20.9998ms、shared-move 最大 28.811ms，均无 >33ms；SC 的 `solofight-baseline54` 仍有 117.306ms `CombatRuntime.Tick` 和 40.8ms 双端同场尖峰。

结论：

1. **总带宽没有超过 150%**（站立 132%、移动 119%），所以“SC 平均流量更大”不是卡顿的解释；HC 在 36–42 KB/s 下顺滑，SC 在 48–50 KB/s 下卡，差距在产生方式而不是总量。
2. **房主上行是唯一超标项**：SC 从单人 5.5 KB/s 跳到同场 18.4 KB/s，HC 从 11.2 到 10.9 基本不变。SC 多出来的部分正是有人进入后触发的表现/原生负载；这和 `PresentationCodec.Encode` 40.6ms、`NativeFsmCheckpoint.Capture` 27.8ms 的突发捕获是同一现象。
3. **HC 的包大小与 SC 接近**，但 HC 的 `OnUpdate` 只发 FSM 状态/变量增量和位置变化，客户端 FSM 已停用；SC 仍在大块捕获后压缩。因此 Phase 0/1/2 的方向是去掉捕获/压缩的 CPU 突发，不是继续压平均带宽。
4. 如果带宽预算是**按流**而不是按总量，房主上行需要再降约 11%（18.4→16.4 KB/s 以下）；可以从 pose/presence 频率或包体入手，但这不会消除 117ms/40ms 的帧尖峰。

---

## 附录：分片范围

- **网络/房间**：`Room/*`、`Spectate/*`、`Targeting/TargetingNetwork.cs`、`Visuals/ToolEffectNetwork.cs`、`TransformPath.cs`、`ProbePlugin.cs` 中网络生命周期部分。
- **战斗/Boss/缩放**：`Combat/*`（约 50 文件）、`Scaling/*`、`TestHarness` 中的战斗探针与故障注入器。
- **进度/存档/救援/UX**：`Progress/*`、`Rescue/*`、`Skins/*`、`Ux/*`、`Room/SaveJoinConfirmation.cs`、`Room/SaveJoinSummaryRules.cs`。
- **横切**：插件入口、协议常量、版本/MVID 门禁、Harmony 安装路径、构建与发布脚本、规则测试覆盖。
