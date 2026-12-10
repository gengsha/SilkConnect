# 联机进度同步覆盖范围与门控边界

日期：2026-12-10

依据：当前工作区代码（包含未提交改动），目标游戏资产基线为 Silksong 1.0.30000 / Steam build 22479045。

## 结论

当前实现是按稳定 `ProgressId` 共享“进度事实”的房间级并集，不是玩家存档镜像，也不是把游戏里所有同名物品、货币和世界状态自动同步。目录内的 ID 去重后进入待应用队列，由各玩家自己的存档按对应原生类型落地。网络收到新 ID 会触发入队；本地原生进度识别仍有有界采样，远端每次采样最多应用 1 个进度项，应用间隔至少 50 ms，提交候选扫描间隔至少 100 ms。

“目录覆盖”表示当前代码有明确的来源定义和应用路由；除特别注明外，不代表该目录每一项都经过双机实机逐项验证。

## 覆盖清单

| 类别 | 当前目录范围 | 同步语义 |
| --- | --- | --- |
| 即时行动能力 | 7 项：Swift Step、Cling Grip、Clawline、Faydown Cloak（二段跳）、Needolin、Silk Soar、Drifter's Cloak | 一名玩家确认拥有后，向房间提交 ID；其他玩家把对应能力写入自己的本机存档。部分能力附带远端来源回执，用于剧情门控保护。 |
| 原生剧情奖励资格 | 6 项：Needle Strike、Elegy of the Deep、Beastling Call、Melody Architect、Melody Conductor、Melody Librarian | 只共享资格回执，不直接替其他玩家写入最终原生能力/世界开关；仍由其本机原生流程授予。 |
| 其它能力与纹章解锁 | 12 项：6 个技能（Silk Spear、Thread Sphere、Silk Charge、Parry、Silk Bomb、Silk Boss Needle）和 6 个纹章 | 以独立解锁 ID 同步；原生获取场景仍会让本地流程优先完成。 |
| 任务 | 89 项任务资产均有分类：62 Wish、20 MainQuest、7 SubQuest | 47 项 `AcceptGatedSettle`（含 Brolly Get）共享完成事实；只在本机已接取且前置/互斥分支允许时结算。27 项 `LocalStoryGate`（7 个 Wish + 20 个 MainQuest）只记录房间完成事实，不自动完成本机剧情任务。Great Gourmand 走专用逻辑。7 个可重复 Courier Delivery 排除；7 个 SubQuest 是派生视图，不单独同步。 |
| 跳蚤 | 30 项：27 个普通 `SavedFlea_*`，另有 Caravan Lech、Troupe Hunter Wild、Giant Flea 3 个特殊原生标记 | 以各自 ID 去重；特殊救援映射到对应原生 `PlayerData` 标记。 |
| 钥匙类进度 | 当前显式登记 10 个来源 ID：4 个 Simple Key 来源、Architect Key、Ward Key、Ballow 的 Diving Bell Key、Slab Key A/B/C | 这些来源会合并到房间进度并按各自原生收藏物/标记应用。Ward Key 的商店与世界拾取是同一个来源 ID，不重复发放。不是对所有游戏内“钥匙”做通用扫描。 |
| 固定拾取物与商店收藏品 | 29 个已登记固定拾取来源、8 个非地图商店收藏品 | 按来源 ID 发放本地收藏物并更新相应原生标记；商店与固定世界来源按目录定义处理。Rosary Strings、Shard Pouches、Relics 等货币兑换型商品明确排除。 |
| 容量升级与碎片 | 8 项升级（4 Tool Pouch + 4 Tool Kit）；38 项碎片（20 Mask Shards + 18 Spool Fragments） | 共用来源去重并合并容量进度；存在容量上限或本机来源核对阻塞时不会越过限制强行发放。 |
| 工具 | 55 个已登记的永久工具解锁来源 | 按工具 ID 去重；替代/升级关系由目录约束。剧情任务工具（如 Extractor、Silk Snare）和互斥 SilkShot 制作分支不在这组通用工具目录内。 |
| 地图与交通设施 | 28 张地图（14 商店地图 + 14 世界地图）、10 个 Bellway、6 个付费 Tube、12 个长椅 | 同步解锁事实，并在对应场景刷新本地地图机器、交通站或长椅状态。默认开放的 `Tube_Hub` 不作为付费 Tube 来源。 |
| 其它专用进度 | Journal、Great Gourmand 完成/奖励、Ballow 的 Diving Bell Key | 使用各自专用判定与发放逻辑；仍以稳定 ID 进入同一房间进度账本。 |

目录总数和关键分类见 [ProgressCatalog.cs](../src/SilkConnect/Progress/ProgressCatalog.cs)、[QuestCatalog.cs](../src/SilkConnect/Progress/QuestCatalog.cs) 与 [ProgressRuntime.cs](../src/SilkConnect/Progress/ProgressRuntime.cs)。规则测试检查活动 `ProgressId` 注册完整且唯一、30 个跳蚤、7/6 两类能力、89 个任务资产及其同步策略、3 把 Slab Key、28 张地图和 6 个付费 Tube；这证明目录/规则约束，不等同于所有内容已实机验收，见 [ProgressRules](../tests/ProgressRules/Program.cs)。

## 不代表全量同步的内容

- 不复制完整 `PlayerData`、整份存档、玩家位置、战斗状态、任意任务变量或任意 `SavedItem`。
- 未登记的普通道具、消耗品、弹药、货币和世界标记不会因为名称相似就自动同步。货币兑换型商店商品明确不共享。
- 任务目录达到 89/89 的含义是这版游戏的任务资产都被分类；其中 27 个剧情门控任务不自动结算，7 个重复递送任务和 7 个派生子任务没有独立共享 ID。
- `ProgressCatalog` 的 ID 注册完整性测试只证明已定义的活动 ID 都有路由，不证明游戏中每一个可收集物都已经加入目录。

## 对门控的影响

**会有影响，但分为预期解锁和剧情保护两层。** 远端即时能力、钥匙、地图或交通进度写入本机原生字段/收藏状态后，原生游戏中检查同一字段的门、机器、NPC 或设施可能立即认定玩家满足条件。这是能力/钥匙共享的预期结果；它不是只同步 UI，也不会保证重播原生取得演出。

剧情门控保护的边界如下：

- 6 项 `GatedAbilities` 只记录资格，不远程直接设置最终原生剧情奖励字段。
- 明确列入禁写清单的剧情/章节标记不会由通用能力、拾取物、商店收藏品或可结算任务直接远程写入。规则测试对此做了约束。
- 对远端提前获得 `hasSuperJump` 或 `hasNeedolin` 导致跳过既有剧情链的情况，`StoryGateGuard` 会先诊断存档阶段，只对已核实的 Diving Bell/Abyss 与 Belltown Shrine 指定 FSM/Activator 检查做定点重定向；它不清除真实能力，也不重写整个剧情状态机。
- 对带远端来源回执的能力，`GameManager.TimePasses()` 会暂时遮蔽部分能力字段，避免原生 NPC/章节副作用提前推进；到达代码认定的本机里程碑后才清除对应远端专用标记。
- 在记忆场景、临时/受诅咒纹章、Slab_16 Cloakless 恢复战斗，以及禁用存档或背包的过场状态中，远端进度应用会延后；危险状态下也会阻止可能触发原生纹章交换/清除的保存。

因此门控保护是针对已识别边界的定点措施，并非对所有地图门、NPC 或剧情跳段的形式化证明。尤其是普通钥匙/即时能力按定义会使本机原生门控满足条件；尚未列入 `StoryGateGuard` 的门控仍可能被提前满足，需按具体场景验证。

此外，客机进度能否被房主接纳还有房间信任策略：默认关闭 `Cooperation.TrustGuestProgress` 时，未信任客机进度仅允许 `DriftersCloak` 与 `Brolly Get` 两个 ID；打开该选项后才接受其它客机提交。该策略控制“谁能提交共享事实”，与本机剧情门控保护是两层不同机制，见 [RoomPlugin.cs](../src/SilkConnect/Room/RoomPlugin.cs) 和 [StoryGateGuard.cs](../src/SilkConnect/Progress/StoryGateGuard.cs)。

## 验证状态

- 规则层已有目录完整性、去重、任务接取/前置/互斥和剧情禁写约束；本次只读整理文档，没有运行构建或测试。
- 本次对话中的 Faydown Cloak（二段跳）双机操作由用户监督并确认通过。此结果不能外推为 30 个跳蚤、89 个任务或全部钥匙/工具都已逐项实机验证。
