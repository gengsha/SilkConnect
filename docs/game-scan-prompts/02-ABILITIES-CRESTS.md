# 02 · 能力、纹章与原生授予时机扫描

你在 `E:/projects/SilkConnect`。先读根 `AGENTS.md`、本目录 `00-COMMON.md` 和最新 TODO。只做静态扫描，job-id 为 `02-abilities-crests`。

## 要解决的问题

区分永久解锁、剧情领取资格、临时可用能力、当前装备/技能绑定、纹章独立升级，找出提前共享会跳过原生流程的条件。

## 已有入口

- `src/SilkConnect/Progress/ProgressCatalog.cs` 的 `Unlocks`、`MovementAbilities`、`GatedAbilities`。
- `UnlockProgress.cs`、`MovementProgress.cs`、`GatedAbilityProgress.cs`、`ProgressRuntime.cs`。
- `scripts/Test-UnlockProgress.ps1`、`Test-GatedAbilityProgress.ps1`、`Test-SilkSoarEligibility.ps1` 只读其覆盖范围，不执行。
- 历史样本包含六丝技能、六基础纹章、疾风步、蛛攀术、爪钩、二段跳、针琴和高跳；本轮重新枚举原生目录。

## 机械扫描步骤

1. 枚举原生能力/技能/纹章资产与 `PlayerData` 对应标记，和现有目录逐项比对，列遗漏、同义项与互斥/替换关系。
2. 对每个永久标记搜索 CIL 读写者、字符串读写与 FSM action；记录真正的原生授予状态、所需前置、授予后的保存和提示入口。
3. 反向列出该标记会控制的 NPC、开场、神龛、场景分支和入口。重点检查高跳、针琴、二段跳、爪钩；不要仅因字段名像能力就认定能立即共享。
4. 枚举纹章永久升级、纪念盒开槽、装备栏/槽位/技能绑定和临时剧情装备的数据。记录它们是否共用字段、是否有独立持久标记及退出/读档时恢复逻辑。
5. 每项形成“接收资格 → 原生授予点 → 启用字段 → 后续流程”的静态关系。立即可发放、需本档阶段、临时效果分别标记为候选分类，并给证据与未知项。

## 每条记录字段

`unlock_key`、类型、资产身份、当前 ProgressId（若存在）、永久字段、资格字段、装备/绑定/消耗字段、原生授予场景/对象/FSM/状态或方法、前置、授予后写入、读该字段的剧情分支、升级/替换链、恢复逻辑、候选接收时机、证据、待实机问题。

## 范围边界

高跳与潜水钟完整路线由 `06-story-gates` 负责，你提供字段和授予节点。物品费用与工具替换链的全量目录由 `08-rewards-shops-crafting` 负责，你只记录会影响能力/纹章的连接点。不修改共享规则，不共享个人配装，不用静态判断宣告安全解锁。

## 输出

交付本 job/run 下的 `report.md`、`result.json`、`unlocks.csv`，以及“授予标记 → 受影响剧情读取者”表。已经有样本验收的能力保留其证据引用，剩余原生互动一律保留待实机状态。
