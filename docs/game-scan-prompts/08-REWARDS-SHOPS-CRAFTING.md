# 08 · 奖励、购买制作、重复领取与升级替换链扫描

你在 `E:/projects/SilkConnect`。先读根 `AGENTS.md`、本目录 `00-COMMON.md` 和最新 TODO。只做静态扫描，job-id 为 `08-rewards-shops-crafting`。

## 要解决的问题

现有非货币道具已大幅接入，但购买制作费用、Boss 奖励、重复奖励、互斥制作和升级替换仍有边界待确认。用原生目录提供事实，不替用户决定一人支付还是各档支付。

## 已有入口

- `ProgressCatalog.cs` 的 `Pickups`、`ShopCollectables`、`Tools`、`Upgrades`、`Fragments`。
- `SharedItemProgress.cs`、`FragmentProgress.cs`、`NativeInventoryAtlas.cs`、`ProgressRuntime.cs`。
- `scripts/silksong_pickups.py` 支持 `--game-path`、`--output` 和可选场景列表，但只扫其 ITEMS 中的组件式固定拾取，不能作为全部奖励目录。
- `ShopItem.SetPurchased/IsPurchased`、`GetQuestReward/V2`、`SavedItemGet`、NPC/FSM `CreateObject` 等原生入口，先核实实际类型与签名。

## 机械扫描步骤

1. 枚举商店商品、制作配方、任务/NPC 发奖、Boss/战斗奖励和世界拾取资产；对比现有目录，保留同种物品的不同来源与同源多变体，不因物品名相同就合并。
2. 逐个记录永久解锁/可消费库存/补货/重复可得/互斥分支/升级替换；查明实际扣费、购买标记、库存变动、销毁旧工具、保存和获得提示调用顺序。
3. 对独立共享来源给出原生稳定身份候选：任务/店铺/世界持久标记与变体映射；对重复奖励给出原生事件实例身份是否可用的证据，不自行创造网络事件 ID 方案。
4. 重点检查 55 永久工具的替换链和商店升级，三选一 SilkShot/WebShot 制作分支、Extractor/Silk Snare 等剧情工具、三把 Slab Key，以及 Boss 掉落中尚未绑定的来源。
5. 检查念珠、甲壳碎片、可兑换它们的道具、针等级和个人弹药/消耗是否可能从共享入口混入。现有排除范围与 TODO 冲突时列成决策问题，不能擅自扩展同步。
6. 对旧档来源证据区分原生来源标记、任务完成、购买标记与仅有库存。库存不足以证明领取过哪个来源；列出无法安全导入的类别。

## 每条记录字段

`reward_source_key`、物品/资产身份、来源类别、场景/任务/商店/配方身份、首次/重复/互斥条件、价格与币种/材料、扣费/发放/保存顺序、原生已领标记、替换链、同源变体、旧档证据、当前 ProgressId/排除原因、证据、未知项。

## 范围边界

任务生命周期由 `01-quests` 深入，能力和纹章由 `02-abilities-crests` 深入，Boss 终局触发由 `05-encounters-bosses` 深入。你负责“奖励从哪里来、何时支付、是否可重复、怎样识别同一来源”。不分配新协议 ID，不修改源码或已定费用边界。

## 输出

交付 `report.md`、`result.json`、`reward-sources.csv`、`policy-questions.md`。把已接入、原生存在但未接入、明确排除、待规则决定四类分别列出，给出能直接支撑开发决策的原生证据。
