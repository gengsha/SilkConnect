# 08-rewards-shops-crafting · 待决策规则（policy questions）

本文件只列选择、原生事实与证据，不替用户决定“一人支付还是各档支付”，也不新增协议 ID 或修改已定费用边界。

- run-id：`20261130T161311Z-2e8d5f40`
- 对应 `result.json` 的 `policy_questions`（`p0001`~`p0011`）
- 静态扫描，未运行游戏

---

## p0001 付费购买/制作/修复的支付方式

**问题**：一人支付后全队取得，还是每档各自满足费用条件后领取？

**原生事实**：
- `ShopItem.SetPurchased` 在发放前直接 `CurrencyManager.TakeGeo/TakeShards`；Craft 还 `requiredItem.Consume(Tool Metal)`；Repair 还 `upgradeFromItem.Consume(Broken SilkShot)`（`08:e0012`）。
- `ShopItemStats.CanBuy` 用本档 `PlayerData.geo` / `ShellShards` 与 `HasRequiredItems` 判断（`08:e0014`）。
- 原生商店流程不 SaveGame（`08:e0011`）。

**可选**：
1. 永久物允许一人支付后全队按来源回执解锁；
2. 每档各自支付，只同步已解锁结果；
3. 混合：永久工具一人支付，补货/货币各档各自付费。

**证据**：`08:e0012`、`08:e0014`、`08:e0011`、`08:e0027`

---

## p0002 三选一 SilkShot/WebShot 修复分支

**问题**：三条修复分支如何共享？

**原生事实**：
- `WebShot Forge` / `WebShot Architect` / `WebShot Weaver` 共享 `countKey=Broken SilkShot`，均 `getReplaces=null`（`08:e0006`）。
- Forge/Architect 是 Repair ShopItem（`upgradeFromItem=Broken SilkShot`，另需 1 Tool Metal + rosaries）；Peak_12 的 `Webshot Scene` 先 `CollectableItemTake(Broken SilkShot,1)` 再 `SavedItemGet(WebShot Weaver)`，需 1 Tool Metal（`08:e0020`）。
- 商店 `IsAvailable` 要求 `upgradeFromItem.CollectedAmount>0`（`08:e0013`）。

**可选**：
1. 共享 Broken SilkShot 与所选变体，其余变体按消耗后不可用；
2. 只同步“已修复”资格，由各档自己选分支；
3. 整条分支留本地。

**证据**：`08:e0010`、`08:e0020`、`08:e0006`、`08:e0013`

---

## p0003 工具升级链是否镜像原生 Lock

**问题**：`Dazzle Bind`/`Mosscreep` 原生 Lock 旧工具，`Curve Claws Upgraded` 不 Lock；共享时是否按原生差异处理？

**原生事实**：
- `ToolItem.Unlock` 在 `getReplaces != null` 时 `ReplaceToolEquips` + `Lock()`（`08:e0015`）。
- `Dazzle Bind Upgraded.getReplaces=Dazzle Bind`；`Mosscreep Tool 2.getReplaces=Mosscreep Tool 1`；`Curve Claws Upgraded.getReplaces=null`，仅 `countKey=Curve Claws`（`08:e0006`）。
- 现有目录把 `Curve Claws` 标记为 `ReplacedBy=Curve Claws Upgraded`（`08:e0025`）。

**可选**：
1. 完全镜像原生：Dazzle/Mosscreep Lock 旧工具，Curve Claws 不 Lock；
2. 统一锁定旧工具；
3. 不锁定，保留两件。

**证据**：`08:e0006`、`08:e0015`、`08:e0025`

---

## p0004 剧情任务工具 Extractor/Silk Snare

**问题**：是否纳入共享？

**原生事实**：
- 两者 `ToolItem.isCounted=0`（`08:e0006`）。
- `Extractor` 只由 `fsmtemplates_assets_areacrawl/blue_scientist_quest_sub` 引用；`Silk Snare` 有 `Weave_14` 世界拾取与 Enclave Caretaker/Crest Upgrade Shrine 的 FSM 引用（`08:e0033`、`08:e0010`）。
- 现有目录明确排除剧情工具（`08:e0027`、`08:e0025`）。

**可选**：
1. 维持本地（现有边界）；
2. 共享永久解锁；
3. 只共享任务资格，不共享工具。

**证据**：`08:e0006`、`08:e0010`、`08:e0033`、`08:e0027`

---

## p0005 三把 Slab Key

**问题**：维持本地，还是按 `HasSlabKeyA/B/C` 独立来源共享？

**原生事实**：
- A：`Slab_14`；B：`Slab_16` 三个变体；C：`Aqueduct_04`；各自 FakeCollectable `linkedPDBool=HasSlabKeyA/B/C`（`08:e0008`）。
- 锁读取三个 bool；TODO 说三者共用库存条目 `Slab Key`（静态未证明单一库存条目，`u0007`）。
- 现有 TODO 明确“牢狱三把 Slab Key 按原边界留本地”（`08:e0027`）。

**可选**：
1. 维持本地；
2. 改为按三个 bool 独立来源共享（库存条目共用）。

**证据**：`08:e0008`、`08:e0027`

---

## p0006 Boss 门控的工具拾取

**问题**：`Dazzle Bind`/`Zap Imbuement`/`White Ring`/`Wisp Lantern`/`Conch Drill` 是否随 Boss 首胜共享？

**原生事实**：
- 这些奖励是 Boss 场景内的 `CollectableItemPickup`，不是 Boss 死亡瞬间直接发放（`08:e0024`）。
- `Library_13` 的 Trobbio/Tormented Trobbio 各有独立拾取点；`Coral_29`/`Weave_03`/`Belltown_08` 同理。
- Boss 终局触发由 05 负责。

**可选**：
1. 只同步拾取/解锁，Boss 首胜与场景状态留本档；
2. Boss 首胜后直接发放奖励；
3. 整类留本地。

**证据**：`08:e0024`

---

## p0007 地图图钉/地图标记/Quill

**问题**：是否纳入共享？

**原生事实**：
- Shakra 库存含 4 个图钉（`hasPinBench/Tube/Bellway/Shop`）、5 个地图标记（`hasMarker_a`~`e` + `hasMarker`）、`Quill`（`hasQuill`）（`08:e0005`、`08:e0004`）。
- TODO 地图范围只列 14 张地图（`08:e0027`）。

**可选**：
1. 纳入（按 `hasPin*`/`hasMarker*`/`hasQuill`）；
2. 不纳入（仅 14 张地图）；
3. 仅 Quill 纳入。

**证据**：`08:e0005`、`08:e0004`、`08:e0027`

---

## p0008 可重复购买的逐次结算

**问题**：Tool Metal、Rosary String、Shard Pouch 等可重复购买如何按来源去重？

**原生事实**：
- 这些商品 `savedItem` 为 `CollectableItem`，`CanGetMore=true`，`IsPurchased=false`，可重复购买（`08:e0013`）。
- `ShopItem` 没有购买计数或事件 ID；`SetPurchased` 只增加 CollectableItem 计数（`08:e0012`）。
- `ShopItemStats.IsAtMax` 只对 CollectableItem 生效（`08:e0014`）。

**可选**：
1. 按购买事件序号（需上层事件 ID，原生无）；
2. 只同步首次解锁/回执，不逐次；
3. 维持各档独立。

**证据**：`08:e0012`、`08:e0013`、`08:e0014`

---

## p0009 旧档导入粒度

**问题**：工具只有 `ToolItemsData.IsUnlocked`，无法证明来源；旧档导入是否接受为通用解锁？

**原生事实**：
- `ToolItem.get_IsUnlocked` 读 `ToolItemsData.Data.IsUnlocked` 或 `alternateUnlockedTest`（`08:e0016`）。
- 工具没有独立购买 bool；`ShopItem.IsPurchased` 由 `SavedItem.CanGetMore()==false` 推导（`08:e0013`）。
- 同物品多来源（Curve Claws、Rosary Magnet）无法从解锁状态区分（`08:e0025`）。

**可选**：
1. 接受工具解锁作为通用回执（不区分来源）；
2. 只导入有原生来源标记（playerDataBool/PersistentBoolItem/QuestCompletion）的来源；
3. 工具按资产 ID 合并，商店/任务来源不回填。

**证据**：`08:e0013`、`08:e0016`、`08:e0025`

---

## p0010 同 flag 多资产如何登记来源

**问题**：`PurchasedBonebottom*`（Bonebottom + Grindle）、`PurchasedPilgrimsRest*`（Pilgrims Rest + Grindle）等共享同一原生 flag；来源 ID 是否拆分？

**原生事实**：
- 多个 ShopItem 资产共用同一个 `playerDataBoolName`（`08:e0004`）。
- 现有目录把这些合并为一个 ProgressId（`08:e0025`）。
- `ShopItem.SetPurchased` 只写这一个 bool（`08:e0012`）。

**可选**：
1. 按 flag 合并为一个来源 ID（现有做法）；
2. 按 ShopItem 资产拆分来源 ID，但共享同一原生 flag；
3. 按商店拆分并允许任一处解锁。

**证据**：`08:e0004`、`08:e0012`、`08:e0025`

---

## p0011 Tool Pouch 来源集合

**问题**：目录 4 个来源之外，原生还有 Caravan Leader 与 Jail Act 3 Craft Pickup；Belltown ShopItem 是孤儿。共享按哪个集合登记？

**原生事实**：
- 目录 4 个：PilgrimsRest、Bellhart、Journal、PinGallery（`08:e0025`）。
- `Aqueduct_05_caravan` Caravan Troupe Leader 的 `Award Tool Pouch`（`08:e0032`）。
- `Wisp_06`/`Hang_09` Craft Pickup 的 `Awards Tool Pouch=true`（`JAIL_ACT3_POCKET_PROMPT`，`08:e0029`、`08:e0030`）。
- `Belltown Tool Pouch` ShopItem 未被任何 ShopItemList/场景引用（`08:e0004`、`08:e0028`）。
- 上限是 `ToolPouchUpgrades` 4 级（`08:e0025`）。

**可选**：
1. 维持目录 4 个来源（忽略额外来源）；
2. 把 Caravan Leader/Jail Act 3 纳入候选，按实际存在来源重排 4 级；
3. 改为按 `ToolPouchUpgrades` 总数校验，不绑定来源。

**证据**：`08:e0025`、`08:e0029`、`08:e0030`、`08:e0032`、`08:e0004`、`08:e0028`
