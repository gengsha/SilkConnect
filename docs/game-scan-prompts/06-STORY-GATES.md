# 06 · 深渊、牢狱、针琴、旋律与转幕剧情扫描

你在 `E:/projects/SilkConnect`。先读根 `AGENTS.md`、本目录 `00-COMMON.md` 和最新 TODO。只做静态扫描，job-id 为 `06-story-gates`。

## 要解决的问题

建立共享进度敏感的原生状态机与场景路线，分清“拥有道具/能力”和“已完成本档剧情”。调查旧档异常时给出缺项判据，不修改任何存档。

## 必扫流程与起始线索

以下名称和 pathId 仅为历史线索；按本轮 bundle 重新定位：

1. **潜水钟/高跳**：`Dock_12`、`Room_Diving_Bell_Abyss`、`Room_Diving_Bell_Abyss_Fixed`、`Abyss_08`；`hasSuperJump`、`BallowMovedToDivingBell`、`completedSuperJumpSequence`，首次 `door_wakeOnGround` 与修复后 `door_cinematicEnd`。
2. **罪石牢狱**：`HeroSlabCapture.ApplyCaptured`、`Slab_16`；货币暂存、无披风临时装备、任务物品清理、三把牢狱钥匙、取回装备、牢门与原生逃离。
3. **针琴**：`Belltown_Shrine`、`hasNeedolin`；首胜、任务分支、授予节点、后续入口。
4. **三乐章/升降机/摇篮**：`Song_Enclave`、`Cog_Dancers`、`UnlockedMelodyLift`；先查明三项旋律真实身份，不能凭显示名合并。
5. **终局/第三幕**：`Cradle_03`、`soulSnareReady`、`act3_enclaveWakeSceneCompleted`；结局选择、醒来、世界版本、复活点、存档写入。
6. **首胜影响交通/地形的关口**：先查 `Bone_05`、`defeatedBellBeast`，再找最后的裁决者等同类候选。商队迁营只作为 `04-fleas-caravan` 的交接引用。

## 机械扫描步骤

1. 对每条流程枚举已知字段的全部直接/字符串/FSM 读写，定位剧情判断、授予、保存、复活点更新和原生转场。
2. 形成状态转换表：当前条件 → 触发交互 → 读/写字段 → 保存/转场 → 下一原生节点。条件涉及本档、共享来源、临时场景状态时分别记录。
3. 对能力提前为真、道具已消费、Boss 首胜已存在但授予未执行等组合，标出会选择哪个静态分支；无法判定可达性的组合明确未知。
4. 输出“正常阶段所需的最小持久证据”和“候选缺项模式”。只写检测依据与需补的原生步骤，不能自动给出改字段修复方案。
5. 按双方进度不同的场景列将来最小验收路线：前置存档条件、原生入口、关键交互、预期落点/复活点和需观察字段。实机执行保持待测。

## 每条记录字段

`flow_key`、阶段、前置布尔/数值/任务状态、场景/入口、对象/FSM/方法、字段读写、授予/消费、保存点、复活点/世界版本变化、下一节点、提前共享分支、候选异常判据、相关现有代码、证据、未知项。

## 范围边界

任务清单由 `01-quests` 深入、能力资产由 `02-abilities-crests` 深入、战斗物理门由 `05-encounters-bosses` 深入。你负责它们组成的剧情顺序和持久状态。

TODO 牢狱段与协议 26 对三把 Slab Key 的共享表述可能存在差异：把它列为规则冲突，当前按已实现的本地边界描述，不自行启用同步。

## 输出

交付 `report.md`、`result.json`、`story-transitions.csv`，每条必扫流程附 Mermaid 状态图或等价表。报告必须分开静态可定位的转换、静态无法证明的可达性与待产品决定的共享边界。
