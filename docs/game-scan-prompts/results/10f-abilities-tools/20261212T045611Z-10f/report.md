# 10f-abilities-tools · 能力、纹章、工具与招式扫描报告

- run-id：`20261212T045611Z-10f`
- 扫描时间（UTC）：2026-12-12T04:56Z 起，仅静态扫描；运行时未执行
- 范围：旧版 23 条解锁基线核对、新版 DLC 新增能力/纹章/工具、旧 66 + 新 4 个 ToolItem 效果字段
- 本轮仓库资料/脚本身份：`ProgressCatalog.cs` `51655 bytes`、`NativeInventoryAtlas.cs`、`UnlockProgress.cs`、`GatedAbilityProgress.cs`、`MovementProgress.cs`、`DivingBellKeyProgress.cs`、`SharedItemProgress.cs`、`ShopMapProgress.cs`（SHA-256 见 `result.json.repository_inputs`）
- result.json：`E:/projects/SilkConnect/docs/game-scan-prompts/results/10f-abilities-tools/20261212T045611Z-10f/result.json`
- 派生表：同目录 `abilities.csv`（27 行，含后补 `cross_refs` 列）、`tool-effects.csv`（70 行）
- raw 目录（本地、Git 忽略）：`E:/projects/SilkConnect/artifacts/game-scans/10f-abilities-tools/20261212T045611Z-10f/`

## 目标与输入身份

| 项 | 旧版（baseline_target） | 新版（target） | 来源 |
| --- | --- | --- | --- |
| 安装路径 | `E:/projects/SilkConnect/test-runtime/Host` | `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong` | 实际读取 `identity.json`（`10f:e0001`、`10f:e0002`） |
| Revision | 30000 | 33339 | `StreamingAssets/BuildMetadata.json` |
| Application.version | 1.0.30000 | 1.1.33339 | `globalgamemanagers` PlayerSettings 原始字节偏移 628/636（`version-probe.json`） |
| Unity | 6000.0.50f1-uum-100966-branch1 | 6000.0.61f1 | `silksong_assets.read_unity_version` |
| Assembly-CSharp SHA-256 | `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB` | `A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937` | 实际哈希 |
| Assembly-CSharp MVID | `d16b7df8-836a-4f56-9471-1c32983a4eee` | `d09c5986-2b06-4ab7-ac78-73cb41c05fbd` | Mono.Cecil |
| 场景 bundle | 590 | 662（71 个 `bay_*` + `cinematic_submarine_travel`） | 10b 场景索引 meta / bundle-hashes |
| Steam build | 22479045（历史；当前 appmanifest 已是 27278562） | 27278562 | `appmanifest_1030300.acf` |

`baseline_target.baseline_match=true`（assembly 哈希/MVID/版本号与 `scripts/game-target.json` 一致）；`target.baseline_match=false`（新版）。旧版槽位的 `globalgamemanagers` 哈希为 `C10693A1…`，与 game-target 中的 `6B68A9CA…` 不同（为本地测试槽副本），因此 Steam build 字段标为历史值而不是实测匹配；旧版身份以 BuildMetadata revision 30000 + assembly 哈希/MVID 为准（`10f:e0001`、`10f:e0044`）。

复用索引已按只读核对：`scene-index-old.sqlite` SHA-256 `7B02B759588B302B24CFEFE172202AAE6917FAE9BD7C562CD9E1C0796E5E68E3`（59,408,384 B，590 场景，Unity 6000.0.50f1-uum-100966-branch1）；`scene-index-new.sqlite` `D845E8D0EBECB37B62F8BE89AC461F3EE5C717CFB1918A8B280F29EC27303D95`（72,187,904 B，662 场景，Unity 6000.0.61f1）。索引只用于候选发现，结论回到 bundle typetree/FSM/CIL（`10f:e0003`、`10f:e0004`）。

## 覆盖率

| 范围 | 候选数 | 已处理 | 失败 | 暂缓 | 是否完整及限制 |
| --- | --- | --- | --- | --- | --- |
| 旧版 23 条解锁基线（02） | 23 | 23 | 0 | 0 | 每条在新版按场景+对象+FSM 重定位并做参数级比对；无移除 |
| 新版 DLC 能力/纹章候选 | 4 | 4 | 0 | 0 | Seafarer 纹章、Seafarer 升级、Seafarer hook、Bay 游泳机制；已有明确授予点或标为未判定 |
| 工具（旧版 66 + 新版新增 4） | 70 | 70 | 0 | 0 | 逐资产字段对比；65 个旧工具确认未变，Dustpilo 变更，4 个新增 |
| 合计 | 97 | 97 | 0 | 0 | `records_emitted=97`；`complete=false`（见未知项与静态范围限制） |

候选枚举方法：以 02 `unlocks.csv` 的 23 行为旧基线；新版能力/纹章候选来自 662 场景索引的 FSM/脚本名差异（新增 92 个 FSM 名、60 个脚本名、72 个场景）加 `crestitems.bundle` 资产差分；工具候选为 `toolitems.bundle` 全量 70 个 ToolItem。未纳入：奖励价格/库存明细（交 10h）、任务 NPC 身份（10g）、Boss 阶段（10c）、动态攻击对象实例（10e）、房间入口门槛细节（10b），这些只作为交叉引用。

## 已确认事实与证据

### 1. 旧版 23 条基线逐条核对

全部 23 条在新版存在；场景/对象/FSM 身份保持，pathId 因重打包小幅漂移（如 12565→12566、9529→9561）。逐项分类与关键证据：

| Stable ID | 类别 | 新版状态 | 旧→新定位 | 结论 | 证据 |
| --- | --- | --- | --- | --- | --- |
| SilkSpear | 丝技能 | 确认未变 | Mosstown_02 12565→12566，Shrine Weaver Ability/Inspection | `hasNeedleThrow`、ToolItemSkill PPtr `-5369489736234324368`、AutoSaveName 4 均相同 | `10f:e0015,e0016,e0029`；02:g01 |
| ThreadStorm | 丝技能 | 确认未变 | Greymoor_22 6406→6409 | `hasThreadSphere`、PPtr `1993222096136510720` | 同上；02:g02 |
| Sharpdart | 丝技能 | 确认未变 | Crawl_05 10537→10539 | `hasSilkCharge`、PPtr `1585555745105356996` | 同上；02:g03 |
| CrossStitch | 丝技能 | 确认未变 | Organ_01 20128→20129，Phantom/Control/UI Msg | `hasParry`+`defeatedPhantom`、PPtr `-3662081063902731353` | `10f:e0016,e0029`；02:g04 |
| RuneRage | 丝技能 | 确认未变 | Memory_First_Sinner 8970，Memory Control/Get Rune Bomb | `hasSilkBomb`、PPtr `872042451760532288`、AutoSave 8 | 02:g05 |
| PaleNails | 丝技能 | 确认未变 | Cradle_03_Destroyed 4867→4868，Silk Needle Spell Get/End | `hasSilkBossNeedle`、PPtr `-1205503152857387994`、SetToolUnlocked | 02:g06 |
| CrestWanderer | 纹章 | 确认未变（模板变更见 1.1） | Chapel_Wanderer 9529→9561 | Crest Type=2、Crest Object `5788453860600060951`、`completedMemory_wanderer` | `10f:e0016,e0027`；02:g07 |
| CrestReaper | 纹章 | 确认未变 | Greymoor_20c 11130→11144 | Crest Type=1、`4317158447965344822` | 02:g08 |
| CrestBeast | 纹章 | 确认未变 | Ant_19 14975→15024 | Crest Type=3、`1937123653103864116` | 02:g09 |
| CrestArchitect | 纹章 | 确认未变 | Under_20 4210→4224 | Crest Type=5、`455281690579697454` | 02:g10 |
| CrestShaman | 纹章 | 确认未变 | Tut_05 6056→6070 | Crest Type=6、`1070944708740162358` | 02:g11 |
| CrestWitch | 纹章 | 确认未变 | Belltown_Room_doctor 560，Doctor Fly/Dialogue/Crest Change | 动作、PPtr `-6732603067074693041`、AutoSave 19 全同 | `10f:e0028`；02:g12 |
| SwiftStep | 移动 | 确认未变 | Bone_East_05 9700→9701 | Ability=1、`hasDash` | `10f:e0016,e0029`；02:g13 |
| ClingGrip | 移动 | 确认未变 | Shellwood_10 10756→10757 | Ability=3、`hasWalljump` | 02:g14 |
| SilkSoar | 移动 | 确认未变 | Abyss_08 8890→8891 | Ability=7、`hasSuperJump` | 02:g15 |
| Clawline | 移动 | 确认未变 | Under_18 10757→10768，Shrine Weaver HarpoonDash | Ability=5、`hasHarpoonDash` | 02:g16 |
| FaydownCloak | 移动 | 确认未变 | Peak_08b 8413→8437，DJ Get Sequence | `hasDoubleJump`；Has Needolin?/Has DJ? 两个 gate 仍在 | `10f:e0046`；02:g17 |
| Needolin | 移动 | 确认未变 | Belltown_Shrine 5979→5976，Spinner Boss/Final Bind Burst | 写 `hasNeedolin`+`spinnerDefeated`；Boss Scene “Has Needolin?” gate | `10f:e0046`；02:g18 |
| DriftersCloak | 永久 | 确认未变 | Bone_East_Umbrella 604，Seamstress/Msg | `hasBrolly`，CreateUIMsgGetItem(“Brolly”) | `10f:e0029`；02-abilities-crests:g19 |
| ChargeSlash | 永久 | 确认未变 | Room_Pinstress 1211，Ground Sit/Save | `hasChargeSlash`+SaveGame | 02-abilities-crests:g20 |
| NeedolinMemory | 永久 | 确认未变 | Tut_04 4672→4688，Snail Shamans Set/Update Quest | `hasNeedolinMemoryPowerup`+BeginQuest | 02-abilities-crests:g21 |
| CrestUpgradesAndSlots | 开槽/升级 | 确认未变 | Weave_10 3166 Crest Upgrade Shrine | 升级 PPtr `6705178508534042444`、`-6288622698014856631` 相同；73 states | `10f:e0029`；02:g22 |
| CrestTempStoryState | 临时状态 | 确认未变 | Slab_16 12845、Shellwood_25b 1309、Memory_Red 40269 | Cloakless `5587408546623100964`、Cursed `-7913772844581392707`、AutoEquipCrestV3 均同 | `10f:e0020,e0029`；02:il0001/il0007 |

丝技能 CIL 直接字段引用在新版仍为 0（`hasNeedleThrow`/`hasThreadSphere`/`hasSilkCharge`/`hasParry`/`hasSilkBomb`/`hasSilkBossNeedle`），授予只走 FSM 字符串写入；这与 02 旧版结论一致（`10f:e0019`）。

#### 1.1 六基础纹章共用模板的变更（影响所有纹章授予流程，但不改各纹章字段）

新版 `Crest Get Shrine / Control` 模板状态数 69→82，新增 Seafarer 分支与升级/收尾状态（`Seafarer`、`Seafarer 2`、`Seafarer Upgrade`、`Seafarer Upgrade 2`、`SF Bind Drop/Land`、`Crest Upgrade Msg`、`Crest Return End`、`Finish Quest?`、`Returning` 等），删除 `Final Bind?`。关键动作差异：

- `Crest Set` / `Crest Set 2` 的 EnumSwitch 增加 `SEAFARER` 分支与 CrestType=8；原有 REAPER→SPINNER 的枚举值/事件顺序不变。
- `Check Unlocked` 由 `GetIsCrestUnlocked + ActivateGameObject` 变为 `BoolTest(Interrupted By Event) + GetIsCrestUnlocked`。
- `Crest Change` 的 `AutoEquipCrestV2` 升级为 `AutoEquipCrestV4`（UnlockCrest、ToolsActiveStateControlV2、Wait 不变）。
- `End 2` 去掉 SetMeshRenderer/ActivateGameObject，新增 `AwardQueuedAchievements`，仍保留 `SetPlayerDataVariable + SaveGameV2`。
- `Crest Set 2` 新增 `SetObjectValue(Finish Quest)`。

六条基础纹章各自的 Crest Type、Crest Object PPtr、`completedMemory_*` 与分支参数均未变（`10f:e0016`、`10f:e0027`）。Witch 走 Doctor NPC 独立 FSM，完全未变（`10f:e0028`）。

### 2. 新版新增纹章：Seafarer（CrestType 8）与 Seafarer_v2

- 资产：`crestitems.bundle` 新增 `Seafarer`（pathId `-1305540154580452895`，previousVersion=null）与 `Seafarer_v2`（`517878558220616444`，previousVersion=`Seafarer`）。两者均为 7 槽：1 Skill + 1 Red 解锁，另 1 Red/2 Blue/2 Yellow 中间各 1 个锁定（`10f:e0011`、`10f:e0032`）。
- 授予点：`Bay_02`（24640）与 `Bay_Fort_08`（6752）的 `Crest Get Shrine/Control` 使用默认 `Crest Upgrade=0`，走基础 Seafarer 授予；`Bay_01_boss`（7852）与 `Bay_Treasure_Island`（8937、8463）带有 `PlaymakerFSMVariableOverrides`，强制 `Crest Upgrade=1`，走升级分支（`10f:e0030`、`10f:e0031`）。
- 基础流程：`Crest Set → Seafarer` 状态把 `Crest Object` 设为 Seafarer，字符串变量写 `Memory Scene=Memory_Seafarer`、`PD Bool=completedMemory_seafarer`；随后 `Crest Change` 执行 `UnlockCrest + AutoEquipCrestV4`，`Seafarer 2` 设 AutoSaveName 38，`End 2` 保存。
- 升级流程：`Seafarer Upgrade` 把 `Crest Object` 设为 Seafarer_v2、`PD Bool=upgradedSeafarerCrest`，调用 `SetEndingCompleted(CompletionState=16)`，Achievement `BAY_DEFEAT_BLUEBLOOD`；`Seafarer Upgrade 2` 设 AutoSaveName 40（`10f:e0030`）。
- 存档字段：`PlayerData` 新增 `completedMemory_seafarer`、`upgradedSeafarerCrest`（174 个新增字段之一，0 个删除）；`upgradedSeafarerCrest` 被 `PlayerData.CountGameCompletion` 读取（0x06002C86 IL_003A），`completedMemory_seafarer` 无 CIL 直接引用（`10f:e0014`、`10f:e0019`）。
- 消费点：`Bay_Fort_12` 的 `Bay Smeebug` Dialogue 在 `Pre Assault` 状态调用 `GetIsCrestUnlocked(Seafarer)` 并据 `smeebugSeafarerConvo` 分支（`10f:e0045`）。

### 3. Seafarer hook 与 Bay 游泳（移动相关新增机制的边界）

- 新脚本 `SeafarerHookCondition`（字段 `isAllowed`）、`SeafarerHookSkipBoxSnap`；`Seafarer Control` FSM 出现在大量 `Bay Prawn`/`Crypt Worm`/`Giant Centipede` 对象上，状态 `Active,Hook,Tear`（`10f:e0042`）。
- 新脚本 `SaltWater`（`surfaceWater`、`overrideActive`、`saltSpeedOverride`、`insideHero`）、`SwimSpeedDamper`（`multiplier`、`sprintMultiplier`、`heroDashInactiveTime`）、`SwimBumpResponse`；`HeroController` 有 `IsSwimming/NotSwimming/CanSwim`，没有专门的 Seafarer hook 方法（`10f:e0042`、`10f:e0043`）。
- 这两项均未发现 PlayerData 能力字段或明确解锁点，分类为“新增（机制）/未判定（授予）”，见 `10f:u0003`~`10f:u0005`。

### 4. 新版工具与旧工具差异

`toolitems.bundle`：旧 66 个具名 ToolItem → 新 70 个，新增 4 个；旧资产逐字段比对仅 `Dustpilo` 变更（`10f:e0009`~`10f:e0012`）。

| 工具 | 类型 | 效果可见字段 | 获取来源 | 证据 |
| --- | --- | --- | --- | --- |
| Deep Pearl | Blue | 被动，无 states/damageFlags，display `DEEP_PEARL_NAME` | `Bay_Cave_10` CollectableItemPickup（对象 `Pickup Return`，item PPtr→Deep Pearl，persistent itemData.ID 为空） | `10f:e0033`、`10f:e0034` |
| Linecaster | Red | 3 个 usage 状态，FsmEventName `LINECASTER`，SilkRequired=1，cooldown 0.4；状态条件 `hasLavaLure`/`HasLocketLure`；`statePdInt=LinecasterToolState`；无 ThrowPrefab | `Bay_Mansion_Interior` NPC `Bay Mansion Attendant` Dialogue 状态 `Get Linecaster`：`SetToolUnlocked(Linecaster)` | `10f:e0033`、`10f:e0035` |
| Salt Satchel | Blue | 被动，无 states/damageFlags | 任务 `Retrieve Fishing Hooks`（quest pathId `3370240834090267672`）`rewardItem=Salt Satchel`，rewardCount=1 | `10f:e0033`、`10f:e0036` |
| Treasure Tracker | Yellow | 被动，无 states/damageFlags | `Bay Shopkeeper Stock` 的 ShopItem `Bay Treasure Tracker`：Purchase，350 Money，`PurchasedBayTreasureTracker`，savedItem=Treasure Tracker | `10f:e0033`、`10f:e0037` |
| Dustpilo（变更） | Red | baseStorageAmount 6→5；display/desc 由 `Tools/DUSTPILO_*` 改为 `Bay/BAY_TOOL_SALTPILO_*` | 新版 ShopItem `Bay Saltpilo`（360 Money，savedItem→原 Dustpilo pathId `8842377241343763690`）；H 稳定 ID `shop:bay_shop:bay_saltpilo`，但 H 同时标记为 orphan：`u-shop-orphan-saltpilo`（未被任何 shop stock 引用），可达性未定；旧版来源未知（08:u0001） | `10f:e0010`、`10f:e0038`、`10f:e0049`；08:u0001 |

旧 66 个工具的升级/替换链保持 08 的结论：`Dazzle Bind→Dazzle Bind Upgraded`、`Mosscreep Tool 1→2` 原生 `getReplaces` 并 Lock 旧工具；`Curve Claws→Curve Claws Upgraded` 的 `getReplaces=null`，只共享 countKey（`10f:e0007`、`10f:e0012`）。新工具均无 `getReplaces`。

工具字段统计（全部 70 行见 `tool-effects.csv`）：

- ToolItemType：Red=0（25 个）、Blue=1（25 个）、Yellow=2（14 个）、Skill=3（6 个）；`ToolCrest` 槽位 Type 复用同一枚举（`10f:e0039`）。
- ToolDamageFlags：None=0、Shredding=1、Spearing=2、Searing=4。非零工具：Screw Attack/Conch Drill/Cogwork Saw/Brolly Spike（Shredding）、Harpoon/Sting Shard/Extractor（Spearing）、Wisp Lantern/Flintstone/Lightning Rod/Zap Imbuement（Searing）、Pimpilo（Shredding|Searing）（`10f:e0040`）。
- 只有 `Linecaster` 与 `Rosary Cannon` 在 ToolItem 资产内带 usage states；其余工具的效果逻辑在 HeroController/ToolItemManager/FSM 中，资产只暴露类型、弹药/充能、伤害标记与条件字段（见 unknown `10f:u0008`）。

### 5. 工具/纹章的装备读取与战斗启动入口（新版 CIL）

- `ToolItemManager.GetBoundAttackTool`（0x06003A88）读取 `PlayerData.CurrentCrestID`（IL_0043）与 `ToolEquips` 数据（IL_0058），再经 `GetToolForBinding` 解析槽位工具。
- `HeroController.GetWillThrowTool`（0x06000E8F）在 IL_001C/0044/0055 三次绑定 `AttackToolBinding`；`ThrowTool`（0x06000E92）在 IL_0025 取绑定；`DidUseAttackTool`（0x06000E93）在 IL_003F/004D 上报 `ReportBoundAttackToolUsed`。
- `ToolItemManager.SetEquippedCrest`（0x06003A79）按名字在 `crestList` 中解析并写 `ToolEquips`；`TryReplenishTools`（0x06003A8C）遍历 `GetCurrentEquippedTools`；`AutoEquip(ToolCrest)`（0x06003A95）使用 `CurrentCrestID/PreviousCrestID`（`10f:e0023`、`10f:e0025`）。
- `HeroController.CanFloat` IL_0038 读取 `hasBrolly`；`CanNailCharge` 读取 `hasChargeSlash`；`HasNeedolin` IL_0006 读取 `hasNeedolin`（`10f:e0024`）。
- `ToolItem.Unlock`（0x06003A0C）与旧版同流程，但新版在 IL_0198 追加 `CollectableItemManager.IncrementVersion()`，并把 UI 弹窗参数泛化为 `UIMsgPopupBaseBase`；`ToolCrest.Unlock`（0x060039A3）263 字节与旧版一致（仅编译器闭包编号不同）。`PlayerData.OnBeforeSave`（0x06002C91）173 字节，字段序列与旧版 0x060029D5 完全相同（`10f:e0020`~`10f:e0022`）。

## 补引用的 E/H/B/G 稳定 ID（只读 10e/10h/10b/10g）

本节为交付审阅后补的有界引用，未重扫、未修改 10e/10h/10b/10g 结果；原 `gate_refs`/`acquire_refs` 文字保留，新增字段/追加文本如下（`10f:e0048`~`10f:e0053`）：

| 新增/变更项 | E/H 稳定 ID | B/G 稳定 ID | 说明与限制 |
| --- | --- | --- | --- |
| CrestSeafarer | `H:crest_shrine:bay_02:crest_get_shrine`；`H:crest_shrine:bay_fort_08:crest_get_shrine` | `B:10b:new:0145`；`B:10b:new:0298` | 0145 为 Bay_01:top2→Bay_02:bot2 代表入口边；0298 为 Bay_Fort_12:right1→Bay_Fort_08:left1（进入 Bay_Fort_08 的边）；0272/0273 是从 Bay_Fort_08 出去的边，不能当入口。仅基础授予两处（Crest Upgrade=0） |
| CrestSeafarerUpgrade | `H:crest_shrine:bay_01_boss:crest_get_shrine`；`H:crest_shrine:bay_treasure_island:crest_get_shrine`；`H:crest_shrine:bay_treasure_island:crest_get_shrine_return` | `B:10b:se:0041`；`B:10b:new:0403`；`G:dlc:seafarer_crest` | se:0041 为 additive loader（gate 含 `completedMemory_seafarer==true`）；0403 为 Bay_Treasure_Island door_arriveByBoat，arrival-only 且目标未解析；G 的 story-gate 直接写 `upgradedSeafarerCrest`。`quest:Bay Crest Pt3` 在 Bay_Fort_08 结束，未见与升级神龛绑定，故未写 |
| SeafarerHook | `E:E-T07`（bay_prawn） | — | E-T07 为 `Bay Prawn`，FSM `Follow Surface+Water Control+Seafarer Control`；其它 Seafarer Control 敌人稳定类型未逐条确认 |
| BaySwimMechanics | `E:E-T23`（salt_water）；`E:E-T24`（deep_salt_region） | — | E-T23=SaltWater+SurfaceWaterRegion；E-T24=DeepSaltRegion；只确认环境组件，授予/门槛仍是 `10f:u0005` |
| Deep Pearl（tool） | `H:pickup:bay_cave_10:9238` | — | 与 10f 的 `Bay_Cave_10` pathId 9238 一致 |
| Linecaster（tool） | `H:npc:bay_mansion_interior:attendant_linecaster`；另记 `H:quest:bay_linecaster` | `G:quest:Bay Linecaster` | H 的 quest 奖励是 `Crest Socket Unlocker`，不是 Linecaster 工具；G 的 `quest:Bay Linecaster` 是同一 NPC 任务（奖励 Crest Socket Unlocker），工具本体仍以 NPC 来源为准 |
| Salt Satchel（tool） | `H:quest:retrieve_fishing_hooks`（quest pathId `3370240834090267672`） | `G:quest:Retrieve Fishing Hooks` | H 与 G 指向同一任务；10g report 稍后，任务/NPC 细节待其 report 对账 |
| Treasure Tracker（tool） | `H:shop:bay_shop:bay_treasure_tracker` | — | H 记 `PurchasedBayTreasureTracker`，350 Money |
| Dustpilo / Bay Saltpilo（tool） | `H:shop:bay_shop:bay_saltpilo` | — | H 标记 orphan（`u-shop-orphan-saltpilo`，未被 stock 引用）；可达性待实机，写入 `10f:u0006` |

未写入的 G 映射：`quest:Bay Crest` / `quest:Bay Crest Pt2` / `quest:Bay Crest Pt3` 与 Seafarer 神龛没有直接 FSM/资产引用；10g 的 `dlc:bay_crest_pt3_end` 在 Bay_Fort_08 End Scene 完成，不等于 Bay_02/Bay_Fort_08 的基础授予或 Bay_01_boss/Bay_Treasure_Island 的升级。保留为待 10g report 对账项。

## 与现有实现的差异## 与现有实现的差异

| 项目 | 现有实现 | 原生事实 | 状态 |
| --- | --- | --- | --- |
| Seafarer 纹章 | `ProgressCatalog.Unlocks` 无 Seafarer；`CrestType` 无 8 | 新 CrestType=8，`ToolEquips[Seafarer].IsUnlocked`；升级字段 `upgradedSeafarerCrest` | 目录缺项（`10f:u0009`、`10f:p0001`） |
| Seafarer_v2 | 无 | `previousVersion=Seafarer`，`UnlockCrest`+`AutoEquipCrestV4`，EndingCompleted=16 | 目录缺项 |
| 新工具 Deep Pearl/Linecaster/Salt Satchel/Treasure Tracker | `ProgressCatalog.Tools` 无 | 4 个新 ToolItem，IsUnlocked 持久化；Linecaster 另有 lure 条件状态 | 目录缺项（`10f:p0002`） |
| Dustpilo | `ToolDustpilo` 登记，无来源 | 新版同一 ToolItem 变成 Bay 商店 `Bay Saltpilo`，显示名/描述改到 Bay 表，baseStorage 5 | 现有目录名称/来源需更新（`10f:p0003`、`10f:u0006`） |
| RuneRage 场景标记 | `Unlocks` 写 `"Slab_10b"` | 实际写字段在 `Memory_First_Sinner` 状态 16；`Slab_10b` 只以 Ability=8 选择分支并进入记忆 | 目录场景标签与原生写点不一致（沿用 02 结论；`10f:e0029`） |
| 六基础纹章授予 | `UnlockProgress` 直接 `ToolCrest.Unlock` | 新版模板 `AutoEquipCrestV4`、Check Unlocked 增加中断 BoolTest、End 2 增加成就发放 | 现有逐纹章分支字段仍成立；需实机复核 V4 行为（`10f:p0004`） |
| 工具授予 | `ToolItem.Unlock` 流程按旧版建模 | 新版 Unlock 末尾新增 `CollectableItemManager.IncrementVersion()` | 行为差异小，但会影响库存版本/UI 刷新 |
| 移动/永久能力 | SwiftStep/ClingGrip 直接写；SilkSoar/Clawline/FaydownCloak/Needolin 用资格回执 | 新版 enum/字段/授予点未变；新增 Seafarer hook 与 Bay 游泳不属于 PlayerData 能力 | 现有实现继续成立；新机制未接入 |

## 静态推导与假设

- `derived`：Bay 四个 Seafarer 神龛中，`Bay_02`/`Bay_Fort_08` 是基础授予（无 override，Crest Upgrade=0），`Bay_01_boss`/`Bay_Treasure_Island` 是升级授予（override=1）。依据是 `PlaymakerFSMVariableOverrides` 的 bool 覆盖与 `Seafarer` 状态的 `UPGRADE` 分支（`10f:e0030`、`10f:e0031`）。
- `derived`：`Memory_Seafarer` 不是场景 bundle（662 场景中不存在，索引无 transition 目标），该字符串可能指向未打包/内存内序列或被裁掉的记忆内容；不能据此认定记忆不存在（`10f:u0002`）。
- `inferred`：Seafarer hook 需要 Seafarer 纹章才能使用；依据是 `SeafarerHookCondition` 组件只出现在 Bay 敌人、`Bay_Fort_12` 用 `GetIsCrestUnlocked(Seafarer)` 分支，但没有找到 hook 方法读取当前纹章的 CIL 证据（`10f:u0003`、`10f:u0004`）。
- `inferred`：`Dustpilo` 与 `Bay Saltpilo` 是同一 ToolItem 资产（pathId `8842377241343763690`）的改名复用，而不是新资产；依据是 ShopItem savedItem 与 ToolItem pathId 相同、显示键迁移（`10f:e0010`、`10f:e0038`）。
- `derived`：65 个旧工具在资产层未变；战斗效果仍由原 HeroController/ToolItemManager 路径驱动，但新版 `ToolItem.Unlock` 追加了 `IncrementVersion`，不能仅凭资产相等断言运行时行为完全一致（`10f:u0008`）。

## 未知项与待决策规则

| ID | 问题 | 已有证据 | 不能确定的原因 | 下一步最小调查或决策 |
| --- | --- | --- | --- | --- |
| 10f:u0001 | Bay_02 与 Bay_Fort_08 哪个是 Seafarer 基础授予的正式神龛 | e0030、e0031 | 两者默认参数相同，静态无 quest/transition 区分 | 分别进入两神龛，读 `ToolEquips[Seafarer]` 与 PersistentBool |
| 10f:u0002 | `Memory_Seafarer` 从哪里加载 | e0030、e0013 | 662 场景无该 bundle，索引无 transition | 运行时观察 `BeginSceneTransition` 目标或解析 Addressables catalog |
| 10f:u0003 | `SeafarerHookCondition.isAllowed` 的判定依据 | e0042、e0043 | 只有序列化 bool 与敌人 FSM，HeroController 无 hook 方法 | 读该组件 CIL 方法并做有/无 Seafarer 对比 |
| 10f:u0004 | Seafarer hook 是纹章固有攻击还是工具 | e0032、e0042 | 未发现带 hook usage 的 ToolItem；Seafarer 有 Skill/Red 槽 | 检查 hook 输入路径与空槽测试 |
| 10f:u0005 | Bay 游泳是否需要能力/纹章 | e0042、e0014 | `SaltWater`/`SwimSpeedDamper` 为区域组件，无 PlayerData 字段 | 裸档与带 Seafarer 对比 `CanSwim`/速度 |
| 10f:u0006 | Dustpilo→Saltpilo 改名对旧档与购买去重的影响 | e0010、e0038 | ShopItem 无 playerDataBoolName，唯一性依赖 ToolItem.IsUnlocked | 已有 Dustpilo 的存档购买 Bay Saltpilo，验证不重复扣费/解锁 |
| 10f:u0007 | 三个升级神龛副本是否都可到达 | e0030、e0031 | 三处 override 相同，quest/剧情状态未静态证明 | 完成 Bay Boss/记忆后看哪个神龛触发 AutoSave 40 |
| 10f:u0008 | 65 个旧工具玩法效果是否与旧版完全一致 | e0012、e0022、e0025 | 资产相等但逻辑在 CIL/FSM；只 diff 了 Unlock | 代表性工具实机冒烟（Straight Pin/Curve Claws/Dazzle Bind/Harpoon） |
| 10f:u0009 | Seafarer 与 Seafarer_v2 是否要拆成两个共享回执 | e0011、e0014、e0030 | 基础解锁存 ToolEquips，升级存独立 bool | 产品决策后做迟入/升级同步测试 |

待决策：`10f:p0001`（Seafarer 是否入共享目录及升级粒度）、`10f:p0002`（新工具共享边界，Linecaster lure 是否本地）、`10f:p0003`（Dustpilo/Saltpilo 身份）、`10f:p0004`（六基础纹章模板 V4 是否需逐项复验）。

## 与并行任务的对账状态

- 10g（任务/NPC）：已产出 `quests.csv`/`npc-transitions.csv`/`story-gates.csv` 并只读引用其稳定 ID；report 稍后，任务/NPC 细节仍待其 report 对账。
- 10h（奖励/商店）：已只读使用 `results/10h-rewards-collectables/20261212T045702Z-10h/reward-sources.csv`，补入上述 9 条稳定 ID 引用；价格/库存明细仍以 10h 为准。
- 入口门槛引用 10b：`Bay_02`/`Bay_Fort_08`/`Bay_01_boss`/`Bay_Treasure_Island` 的可达性以 10b `rooms.csv`/`transitions.csv` 为准，本轮未修改其结论。
- 动态攻击对象引用 10e：Seafarer hook 已补 `E:E-T07`（Bay Prawn），Bay 游泳补 `E:E-T23`/`E:E-T24`；Crypt Worm/Giant Centipede 的 10e 稳定类型未逐条确认，实例生命周期仍交 10e。

## 待实机的最小场景

全部 `not_run`（静态扫描未启动游戏）。详见 `result.json.runtime_cases`：

| 用例 | 前置 | 原生入口 | 观察点 |
| --- | --- | --- | --- |
| 10f:r01 | 房主有 Silk Spear，客机无 | `Mosstown_02` 神龛 | `hasNeedleThrow` 只写一次，`hasSilkSpecial`、无重复弹窗 |
| 10f:r02 | Seafarer 未解锁 | `Bay_02`/`Bay_Fort_08` 神龛 | `ToolEquips[Seafarer].IsUnlocked`、`completedMemory_seafarer`、V4 自动装备 |
| 10f:r03 | Seafarer 已解锁 | `Bay_01_boss`/`Bay_Treasure_Island` 升级神龛 | `upgradedSeafarerCrest`、EndingCompleted、成就 |
| 10f:r04 | Bay 商店可达 | Bay Shopkeeper / Bay Treasure Tracker | 350 Money 扣一次、`PurchasedBayTreasureTracker`、工具解锁 |
| 10f:r05 | Bay Mansion Attendant 任务可用 | `Bay_Mansion_Interior` NPC | `SetToolUnlocked(Linecaster)` 一次、lure 状态本地 |
| 10f:r06 | Fishing Hooks 任务可交 | 任务 `Retrieve Fishing Hooks` | Salt Satchel 只发一次 |
| 10f:r07 | Deep Pearl 未拾取 | `Bay_Cave_10` `Pickup Return` | 持久标记、重复进入不重复发放 |

## 可复现命令与原始输出

本轮私有脚本（均在本任务 raw/scripts，未修改共享扫描器）：

| 脚本 | 用途 |
| --- | --- |
| `scripts/Get-Identity.ps1`、`Get-Mvid.ps1`、`identity.py`、`read_version.py` | 两版身份/哈希/MVID/版本 |
| `scripts/scan_candidates.py` | 场景索引 FSM/脚本/场景差分与候选 |
| `scripts/dump_assets.py`、`summarize_tools.py` | toolitems/crestitems/shopitems/collectableitems 资产 dump 与逐字段对比 |
| `scripts/dump_shrines.py`、`dump_fsm_full.py`、`inspect_fsm.py` | 神龛/基线 FSM typetree 与参数级比对 |
| `scripts/find_refs.py` | bay_* 场景与数据 bundle 的 PPtr 引用扫描（2 worker） |
| `scripts/Get-FieldRefs.ps1`、`Get-MethodIL.ps1`、`Get-EnumValues.ps1`、`List-Types.ps1` | 新版 CIL 字段引用、方法 IL/token、枚举值 |
| `scripts/build_deliverables.py` | 生成 abilities.csv / tool-effects.csv / result.json 并校验证据引用 |

关键命令（完整参数、UTC、退出码见 `result.json.commands`）：

```text
python -I scripts/identity.py
python -I scripts/scan_candidates.py
python -I scripts/dump_assets.py
python -I scripts/summarize_tools.py
python -I scripts/dump_shrines.py raw/shrine-spec.json raw/shrines.json
python -I scripts/dump_fsm_full.py raw/baseline-spec.json raw/baseline-fsm-full.json
python -I scripts/find_refs.py raw/dlc-targets.json raw/dlc-refs.json
powershell -File scripts/Get-FieldRefs.ps1 -GamePath <new> -Fields <20 flags>
powershell -File scripts/Get-MethodIL.ps1 -TypeName <PlayerData/ToolCrest/ToolItem/ToolItemManager/HeroController>
powershell -File scripts/Get-EnumValues.ps1 -TypeName <ToolItemType/ToolDamageFlags/WeaverSpireAbility>
```

关键 raw 文件（SHA-256/字节见 `result.json.raw_manifest` 与 `input_manifest`）：

| 文件 | 内容 |
| --- | --- |
| `raw/identity.json` | 两版安装、assembly/ggm/BuildMetadata/Steam appmanifest 哈希与版本 |
| `raw/candidates.json` | 场景集合差（+72/-0）、FSM/脚本名差分、bay 场景对象清单 |
| `raw/asset-dumps/{old,new}-toolitems.json`、`new-crestitems.json`、`new-shopitems.json` | 资产 typetree 全量 dump |
| `raw/tool-summary.json` | 70 工具与 13 纹章的结构化摘要 + 旧/新 diff |
| `raw/baseline-fsm-full.json` | 23 条基线 + 临时纹章的旧/新 FSM 参数级快照 |
| `raw/shrines.json`、`raw/bay-overrides.json` | Bay 神龛 FSM 与变量覆盖 |
| `raw/dlc-refs.json`、`raw/dlc-grant-objects.json` | DLC 工具/纹章 PPtr 引用扫描与新授予对象 |
| `raw/fieldrefs-new.json`、`il-*.json`、`enum-*.json` | 新版 CIL 证据 |

## 跨 run 证据口径

本 run 新增 `cross_evidence_ids` 列，用于放置不属于 10f 本地证据集的跨 run 引用。规则：

- `abilities.csv.evidence_ids` 与 `result.json.items[].evidence_ids` 只写本地 `10f:*`；这些 ID 必须能在本 run `result.json.evidence` 解析。
- `abilities.csv.cross_evidence_ids` 写 `02-*` 跨 run 证据，当前 26 条（22 行）；解析位置为 `docs/game-scan-prompts/results/02-abilities-crests/20261130T153814Z-4b8e2d15/result.json`（旧版 405 条 evidence）。
- 迁移时把历史简写 `02:g19`、`02:g20`、`02:g21` 规范为 `02-abilities-crests:g19`、`02-abilities-crests:g20`、`02-abilities-crests:g21`，三条均已在 02 result.json 中核对存在。
- `cross_refs` 中的 `E:*`/`H:*`/`B:*`/`G:*` 稳定 ID 是任务结果表的行 ID，不是 evidence_id；对应依据已在本 run `evidence` 的 `10f:e0048`~`10f:e0053` 中记录输入哈希与位置。
- `CrestTempStoryState` 原 `evidence_ids` 为空、相关定位写在 `gate_refs` 文本中；本轮从其 `gate_refs` 提取 4 条 `10f:*` 填入本地 `evidence_ids`，`gate_refs` 原文（含 2 条 `02-*` 文字）保持不变，不重复计入迁移数。

## 自检

- `result.json` 可被 Python `json.load` 解析；`items=97`、`evidence=53`、`unknowns=9`、`policy_questions=4`、`runtime_cases=7`（覆盖计数未变）。
- `abilities.csv` 27 行 × 23 列（新增 `cross_refs`、`cross_evidence_ids`），`tool-effects.csv` 70 行 × 15 列；`candidates_discovered=processed+failed+deferred=97`，`records_emitted=97`。
- 补引用映射：4 条能力/机制行（`cross_refs`）+ 5 条工具行（`acquire_refs`）；其中 B 4 个边/加载器 ID、G 3 个稳定 ID，共 7 条新增 B/G 引用。
- 证据列口径：`evidence_ids` 只保留本地 `10f:*`，共 26 条 `02-*` 跨 run 证据（22 行）迁入 `cross_evidence_ids`；迁移时把 3 个旧短 ID（`02:g19/g20/g21`）规范为 `02-abilities-crests:g19/g20/g21`。
- 所有本地 `10f:` evidence/unknown 均可解析；`cross_evidence_ids` 的 `02-*` 证据在 `docs/game-scan-prompts/results/02-abilities-crests/20261130T153814Z-4b8e2d15/result.json` 中解析（405 条 evidence）。
- 未启动游戏、未调用 Start-Debug/Test-RoomSuite/MCP 运行时、未修改游戏/存档/插件/生产源码、未提交。
