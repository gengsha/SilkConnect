# 钟道兽同类 Boss 表现覆盖核查

以 Silksong `1.0.30000` / Steam build `22479045` 为基准。沿用 [全 Boss 扫描的遭遇清单](game-scan-prompts/results/09-all-bosses-sync-primitives/20261207T155100Z-b84c2e91/bosses.csv)，对账 47 场遭遇涉及的 53 个场景 bundle。场景哈希与基线一致。资产探针还从 Boss Actor 的 `corpsePrefab` 指针追踪到 30 棵不同的原版尸体 prefab，并在其子树内核对死亡 FSM。

| 表现 | 命中遭遇 | 静态证据 |
|---|---:|---|
| 攻击预警粒子 | 32 / 47 | 预警命名状态中的启用动作引用了可解析的 `ParticleSystem`。是否需要预模拟由发射器和首次可见时机决定。 |
| 旋转物体 | 6 / 47 | Boss 本体之外，攻击物或机关的动作对可解析的刚体或 Sprite 对象施加角速度、扭矩或 `Rotate`。 |
| 原生吼叫波纹 | 42 / 47 | 启用的 `StartRoarEmitter` 明确开启波纹。另有 1 场的波纹参数待核查。 |
| 击杀白光 | 41 / 47 | 相关的原生死亡状态直接引用与钟道兽相同的 `Boss Death FinalHit` prefab。其中 31 场在尸体 FSM 中引用。 |

## 建议的接入顺序

1. **击杀白光先用钟道兽和灰沼翼主验证。** `Greymoor_08_boss` 的灰沼翼主已走本地尸体流程。它的 `Vampire Gnat Corpse` 在 `Death / Stagger` 中通过 `CreateObject` 引用同一个白光 prefab（`localpoolprefabs_assets_vampiregnat.bundle`，FSM pathId `8819520347174339408`）。可先复用尸体的原版动作，验收客机最后一击只出现一次白光，并核对原有门禁和结算时点。
2. **再接入按状态触发的吼叫和预警。** 灰沼翼主 `Control`（`greymoor_08_boss#479`）的 `Rage Roar` 与钟道兽一样开启波纹并设置 `stopOnExit=true`。它的 `Splash Out Antic` 也引用了 `Pt ReappearAntic`。同一个 Boss 的 `Rage Start` 使用短促波纹，巨型蜈蚣 `Body R Up` 则设置了 `noVisualEffect=true`，且后续 `Roar Head Up` 的显式停止动作已禁用。按实际动作参数和离开状态时机回放，保留原版差异。
3. **旋转通道先对齐已验证的飞钟，然后登记 `SG Lava Rock`。** `bone_east_08#8943` 的 `Drop` 对所属熔岩石施加角速度，可用既有位姿快照发送自转，绑定身份时保留控制器和所属对象。旋转命中还包含挂钟、摆动机关和松动的针，接入时按各自对象行为核对。

## 查表说明

- 已实测对应钟道兽双端测试的表现。其预警 FSM 通过运行时变量绑定 `Pt AnticDust` 等发射器，测试记录用于补齐静态资产中的空引用。格内数字统计启用的动作与状态引用，同一个对象可出现在多个状态。
- 每格展示一个代表性对象、状态和 FSM `pathId`。编号前标出实际包含该 FSM 的场景或外部 bundle。
- 候选项已追到原生动作和目标，适用性还要对照当前副本同步路径。待核查项需要补查运行时生成对象、FSM 模板、C# 脚本或不同触发名称。白光以 `sharedeffects_assets_all.bundle` 内的 `Boss Death FinalHit`（`CAB-8a8c6602f816213e05f1a46764b18e81`，pathId `1612069227077013650`）为匹配依据。
- 原始探针及全量动作引用保存在本机的 [复核脚本](../artifacts/game-scans/boss-presentation-coverage/20261209/probe.py) 和 [证据明细](../artifacts/game-scans/boss-presentation-coverage/20261209/evidence.json)。

## 47 场遭遇

| 遭遇 | 主场景 | 预警粒子 | 旋转物体 | 吼叫开始 | 击杀白光 |
|---|---|---|---|---|---|
| Bell Beast | `bone_05` | 已实测<br>`Pt AnticDust` · `Emerge Antic C`<br>`bone_05_boss#878` | 已实测<br>`BoneBeast AtkBell R` · `Launch`<br>`bone_05_boss#897` | 已实测 · 2<br>`Bone Beast` · `Rage Roar`<br>`bone_05_boss#878` | 已实测 · 1<br>`Bone Beast Corpse` · `Stagger`<br>`localpoolprefabs_assets_areabone.bundle#7494061637267897199` |
| Giant Centipede | `bellway_centipede_arena` | 候选 · 3<br>`Pt Dig` · `Appear Antic`<br>`bellway_centipede_arena#5861` | 待核查 | 波纹候选 · 3<br>`Centipede Control` · `Death Head Roar`<br>`bellway_centipede_arena#5699` | 待核查 |
| Skull King (Bonetown invasion) | `bonetown` | 候选 · 1<br>`Pt Drop Antic` · `Rewake Antic`<br>`bonetown_boss#4517` | 待核查 | 波纹候选 · 2<br>`Skull King` · `ReWake Roar`<br>`bonetown_boss#4517` | 同 prefab · 1<br>`Corpse Skull King Bonetown` · `Stagger`<br>`enemycorpses_assets_areabone.bundle#1777018821320254281` |
| Skull King (Bone 15) | `bone_15` | 候选 · 1<br>`Pt Drop Antic` · `Rewake Antic`<br>`bone_15#7688` | 待核查 | 波纹候选 · 2<br>`Skull King` · `ReWake Roar`<br>`bone_15#7688` | 同 prefab · 1<br>`Corpse Skull King SkullFragment` · `Stagger`<br>`localpoolprefabs_assets_areabone.bundle#-2526931811821570625` |
| Song Golem | `bone_east_08` | 待核查 | 候选 · 16<br>`SG Lava Rock` · `Drop`<br>`bone_east_08#8943` | 波纹候选 · 4<br>`song_golem` · `Roar Clamp`<br>`bone_east_08_boss_golem#253` | 同 prefab · 1<br>`song_golem` · `Death Start`<br>`bone_east_08_boss_golem#253` |
| Bone Flyer Giant (Beastfly rematch) | `bone_east_08` | 待核查 | 待核查 | 波纹候选 · 4<br>`Bone Flyer Giant` · `Intro Roar`<br>`bone_east_08_boss_beastfly#1211` | 同 prefab · 1<br>`Corpse Giant Bone Flyer Quest` · `Stagger`<br>`localpoolprefabs_assets_areabone.bundle#-6045720186517430605` |
| Ward Conductor | `ward_02` | 候选 · 17<br>`Pt Appear Antic TeleIn` · `Roar Tele Antic`<br>`ward_02_boss#1103` | 待核查 | 波纹候选 · 2<br>`Conductor Boss` · `Intro Roar`<br>`ward_02_boss#1103` | 同 prefab · 1<br>`Conductor Boss` · `Die`<br>`ward_02_boss#1103` |
| Cog Dancers | `cog_dancers` | 候选 · 4<br>`Pt Windup` · `First Windup?`<br>`cog_dancers_boss#3398` | 待核查 | 波纹候选 · 6<br>`Dancer B` · `C Roar`<br>`cog_dancers_boss#3398` | 同 prefab · 2<br>`Dancer B` · `Death Stagger`<br>`cog_dancers_boss#3398` |
| Vampire Gnat (Greymoor 05) | `greymoor_05` | 候选 · 1<br>`Pt ReappearAntic` · `Splash Out Antic`<br>`greymoor_05_boss#258` | 待核查 | 波纹候选 · 5<br>`Vampire Gnat` · `Quick Roar`<br>`greymoor_05_boss#258` | 同 prefab · 1<br>`Vampire Gnat Corpse` · `Stagger`<br>`localpoolprefabs_assets_vampiregnat.bundle#8819520347174339408` |
| Vampire Gnat (Greymoor 08) | `greymoor_08` | 候选 · 1<br>`Pt ReappearAntic` · `Splash Out Antic`<br>`greymoor_08_boss#479` | 待核查 | 波纹候选 · 5<br>`Vampire Gnat` · `Quick Roar`<br>`greymoor_08_boss#479` | 同 prefab · 1<br>`Vampire Gnat Corpse` · `Stagger`<br>`localpoolprefabs_assets_vampiregnat.bundle#8819520347174339408` |
| Spinner | `belltown_shrine` | 候选 · 2<br>`Pt Antic` · `Antic`<br>`belltown_shrine#5839` | 候选 · 2<br>`Large Bell` · `Add Force Left`<br>`belltown_shrine#6255` | 波纹候选 · 5<br>`Spinner Boss` · `Final Bind Burst`<br>`belltown_shrine#5979` | 同 prefab · 2<br>`Spinner Boss` · `Death Stagger`<br>`belltown_shrine#5979` |
| Bone Flyer Giant (Ant 19) | `ant_19` | 候选 · 2<br>`Pt Antic` · `Antic`<br>`ant_19#14887` | 待核查 | 波纹候选 · 4<br>`Bone Flyer Giant` · `Intro Roar`<br>`ant_19#15105` | 同 prefab · 1<br>`Corpse Giant Bone Flyer` · `Stagger`<br>`localpoolprefabs_assets_areaant.bundle#7090017365980289424` |
| Pinstress | `peak_07` | 待核查 | 待核查 | 波纹候选 · 1<br>`Pinstress Boss` · `Roar`<br>`peak_07#9171` | 待核查 |
| Clover Dancers | `clover_10` | 候选 · 4<br>`Pt Windup` · `First Windup?`<br>`clover_10#12203` | 待核查 | 波纹候选 · 6<br>`Dancer A` · `C Roar`<br>`clover_10#12203` | 同 prefab · 4<br>`Dancer A` · `Death Stagger`<br>`clover_10#12203` |
| White Cloverstag | `clover_19` | 待核查 | 待核查 | 波纹候选 · 2<br>`Cloverstag White Boss` · `Cast`<br>`clover_19#4411` | 同 prefab · 1<br>`Corpse White Cloverstag` · `Stagger`<br>`enemycorpses_assets_areaclover.bundle#5286654583432197324` |
| Coral Drillers | `coral_11` | 待核查 | 待核查 | 波纹候选 · 2<br>`Driller B` · `Roar G`<br>`coral_11#6027` | 同 prefab · 1<br>`Corpse Coral Conch Driller Giant` · `Stagger`<br>`enemycorpses_assets_areacoral.bundle#374922209813285697` |
| Coral Driller Solo | `coral_27` | 待核查 | 待核查 | 波纹候选 · 3<br>`Coral Conch Driller Giant Solo` · `P2 Roar`<br>`coral_27#14711` | 同 prefab · 1<br>`Corpse Coral Conch Driller Giant Solo` · `Stagger`<br>`enemycorpses_assets_areacoral.bundle#7435680287373211971` |
| Zap Core | `coral_29` | 候选 · 3<br>`Pt AttackAntic` · `Attack Antic`<br>`coral_29#21003` | 待核查 | 波纹候选 · 1<br>`Zap Core Enemy` · `Roar`<br>`coral_29#21003` | 同 prefab · 1<br>`Zap Core Enemy` · `Death Hit`<br>`coral_29#21003` |
| Garmond Black Threaded | `coral_33` | 待核查 | 待核查 | 波纹候选 · 1<br>`Garmond Black Threaded Fighter` · `Intro Roar`<br>`coral_33#2689` | 同 prefab · 1<br>`Corpse Garmond BlackThreaded` · `Start`<br>`localpoolprefabs_assets_areacoral.bundle#-8479368320182287357` |
| Coral Warrior Grey | `coral_39` | 待核查 | 待核查 | 波纹候选 · 1<br>`Coral Warrior Grey` · `Wake Roar 2`<br>`coral_39#3902` | 同 prefab · 1<br>`Corpse Coral Warrior Grey` · `Air`<br>`enemycorpses_assets_areacoral.bundle#-8730142199389172496` |
| Last Judge | `coral_judge_arena` | 候选 · 4<br>`Pt Antic` · `Intro Fall Antic`<br>`coral_judge_arena#4520` | 待核查 | 波纹候选 · 7<br>`Last Judge` · `Flame Roar 2`<br>`coral_judge_arena#4520` | 同 prefab · 1<br>`Corpse Last Judge` · `Death Start`<br>`localpoolprefabs_assets_areacoral.bundle#7829873654322043550` |
| Dock Foremen | `dock_09` | 候选 · 6<br>`Pt Slash Antic` · `Combo Antic`<br>`dock_09#5411` | 待核查 | 波纹候选 · 5<br>`Dock Guard Slasher` · `P2 Roar`<br>`dock_09#5411` | 同 prefab · 2<br>`Dock Guard Slasher` · `Death Hit`<br>`dock_09#5411` |
| Trobbio | `library_13` | 候选 · 2<br>`Pt Entry Antic` · `Enter Antic`<br>`library_13#13267` | 待核查 | 波纹候选 · 1<br>`Trobbio` · `Phase Roar`<br>`library_13#13267` | 同 prefab · 1<br>`Trobbio` · `Death Hit`<br>`library_13#13267` |
| Tormented Trobbio | `library_13` | 候选 · 2<br>`Pt Entry Antic` · `Enter Antic`<br>`library_13#13027` | 待核查 | 波纹候选 · 1<br>`Tormented Trobbio` · `Phase Roar`<br>`library_13#13027` | 同 prefab · 1<br>`Corpse Tormented Trobbio` · `Stagger`<br>`localpoolprefabs_assets_arealibrary.bundle#3076719018951453051` |
| Swamp Shaman | `shadow_18` | 候选 · 31<br>`Pt WaterAntic` · `Water Antic`<br>`shadow_18#6429` | 候选 · 2<br>`stake_trap_swing_repeater` · `Swing L to R`<br>`shadow_18#6510` | 波纹候选 · 3<br>`Swamp Shaman` · `Entry Roar`<br>`shadow_18#6955` | 同 prefab · 1<br>`Swamp Shaman` · `Death Hit`<br>`shadow_18#6955` |
| Splinter Queen | `shellwood_18` | 候选 · 10<br>`Pt Summon` · `Summon Antic`<br>`shellwood_18#10916` | 待核查 | 波纹候选 · 4<br>`Splinter Queen` · `Roar`<br>`shellwood_18#11094` | 同 prefab · 1<br>`Corpse Splinter Queen` · `Stagger`<br>`localpoolprefabs_assets_areashellwood.bundle#-5488666959369263835` |
| Seth | `shellwood_22` | 候选 · 1<br>`Pt Wake Antic` · `Wake Antic`<br>`shellwood_22#4406` | 待核查 | 波纹候选 · 3<br>`Seth` · `Rage Roar`<br>`shellwood_22#4406` | 同 prefab · 1<br>`Corpse Seth` · `Stagger`<br>`enemycorpses_assets_areashellwood.bundle#4576728887794932535` |
| Flower Queen | `shellwood_11b_memory` | 候选 · 1<br>`Pt Leap Antic` · `Leap Antic`<br>`shellwood_11b_memory#6514` | 候选 · 8<br>`Flower Queen Spike (3)` · `Fire`<br>`shellwood_11b_memory#6652` | 波纹候选 · 2<br>`Boss Scene` · `Scream`<br>`shellwood_11b_memory#6360` | 同 prefab · 2<br>`NPC` · `Pull Out`<br>`localpoolprefabs_assets_areashellwood.bundle#3176377293797074325` |
| First Weaver | `slab_10b` | 候选 · 1<br>`Pt HealAntic` · `Bind Antic`<br>`slab_10b#3644` | 候选 · 15<br>`FW Loose Pin (4)` · `Jostle`<br>`slab_10b#3752` | 波纹候选 · 4<br>`First Weaver` · `Final Bind Burst`<br>`slab_10b#3644` | 同 prefab · 3<br>`Corpse First Weaver` · `Stagger`<br>`localpoolprefabs_assets_areaslab.bundle#5432064662239066279` |
| Slab Fly Broodmother | `slab_16b` | 候选 · 1<br>`Pt EntryAntic` · `Entry Antic`<br>`slab_16b#3554` | 待核查 | 波纹候选 · 2<br>`Slab Fly Broodmother` · `Roar`<br>`slab_16b#3554` | 同 prefab · 1<br>`Corpse Slab Fly Broodmaster` · `Stagger`<br>`enemycorpses_assets_areaslab.bundle#531804680166928945` |
| Mossbone Mother (Tut 03) | `tut_03` | 候选 · 6<br>`Shake Drip` · `Entry Antic`<br>`tut_03#6290` | 待核查 | 波纹候选 · 3<br>`Mossbone Mother` · `Roar`<br>`tut_03#6290` | 同 prefab · 1<br>`Mossbone Mother Corpse` · `Stagger`<br>`enemycorpses_assets_areatutorial.bundle#2647215287043323691` |
| Mossbone Mother (Weave 03) | `weave_03` | 候选 · 12<br>`Shake Drip` · `Entry Antic`<br>`weave_03#14755` | 待核查 | 波纹候选 · 6<br>`Mossbone Mother A` · `Roar`<br>`weave_03#14755` | 同 prefab · 1<br>`Mossbone Mother Ambient Corpse` · `Stagger`<br>`enemycorpses_assets_areamoss.bundle#-1536671374337145487` |
| Hunter Queen | `memory_ant_queen` | 候选 · 100<br>`Pt Antic` · `Antic`<br>`memory_ant_queen#9443` | 待核查 | 波纹候选 · 5<br>`Hunter Queen Boss` · `Battle Roar`<br>`memory_ant_queen#9367` | 同 prefab · 2<br>`Corpse Hunter Queen` · `Stagger`<br>`enemycorpses_assets_areaantareamemory.bundle#-5918895558671306690` |
| Coral King | `memory_coral_tower` | 候选 · 24<br>`Pt Antic` · `Antic 1 `<br>`memory_coral_tower#60462` | 待核查 | 波纹候选 · 4<br>`Coral King` · `Air Roar`<br>`memory_coral_tower#60861` | 同 prefab · 1<br>`Coral King` · `Death Stagger`<br>`memory_coral_tower#60861` |
| Phantom | `organ_01` | 候选 · 1<br>`Pt Fog Out` · `Phase Antic`<br>`organ_01#20128` | 待核查 | 波纹待核查 · 1<br>`Phantom` · `Dragoon Roar`<br>`organ_01#20128` | 待核查 |
| Crawfather | `room_crowcourt_02` | 候选 · 6<br>`Pt Antic` · `Attack Antic 1`<br>`room_crowcourt_02#7063` | 待核查 | 波纹候选 · 6<br>`Battle Start` · `Crowd Roar`<br>`room_crowcourt_02#6797` | 同 prefab · 1<br>`Corpse Crawfather` · `Stagger`<br>`localpoolprefabs_assets_areadocks.bundle#2483279996589016069` |
| Roachkeeper Chef | `dust_chef` | 候选 · 2<br>`Pt DiveOutAntic` · `Dive Out Antic`<br>`dust_chef#6171` | 待核查 | 波纹候选 · 2<br>`Roachkeeper Chef (1)` · `Dive Antic 2`<br>`dust_chef#6171` | 同 prefab · 1<br>`Corpse Roachkeeper Chef` · `Stagger`<br>`enemycorpses_assets_areadust.bundle#-7615817116262759560` |
| Abyss Mass | `bone_steel_servant` | 候选 · 2<br>`Pt Antic` · `Antic`<br>`bone_steel_servant#3903` | 待核查 | 波纹候选 · 1<br>`Abyss Mass` · `Roar`<br>`bone_steel_servant#4027` | 待核查 |
| Blue Assistant | `crawl_10` | 待核查 | 待核查 | 波纹候选 · 1<br>`Blue Assistant` · `Roar`<br>`crawl_10#1687` | 待核查 |
| Lost Lace | `abyss_cocoon` | 候选 · 1<br>`Pt Antic` · `Antic`<br>`abyss_cocoon#13972` | 待核查 | 波纹候选 · 7<br>`Intro Control` · `Lace Roar`<br>`abyss_cocoon#13385` | 同 prefab · 2<br>`Lost Lace Boss` · `Mid Death Stagger`<br>`abyss_cocoon#15202` |
| Silk Boss | `cradle_03` | 待核查 | 待核查 | 波纹候选 · 4<br>`Silk Boss` · `Roar`<br>`cradle_03#11376` | 同 prefab · 2<br>`Silk Boss` · `Death Hit`<br>`cradle_03#11658` |
| Song Knight (Hang 07) | `hang_07` | 待核查 | 待核查 | 待核查 | 同 prefab · 1<br>`Corpse Song Knight` · `Death Hit`<br>`enemycorpses_assets_areasong.bundle#5901592400518891973` |
| Song Knight (Hang 17b) | `hang_17b` | 待核查 | 待核查 | 待核查 | 同 prefab · 1<br>`Corpse Song Knight` · `Death Hit`<br>`enemycorpses_assets_areasong.bundle#5901592400518891973` |
| Lace (Grotto) | `bone_east_12` | 待核查 | 待核查 | 待核查 | 同 prefab · 1<br>`Corpse Lace1` · `Start`<br>`localpoolprefabs_assets_areawilds.bundle#-8999349240251940777` |
| Bone Hunter Trapper | `bone_east_18b` | 候选 · 6<br>`Pt Antic` · `Antic`<br>`bone_east_18b#15593` | 待核查 | 波纹候选 · 3<br>`Bone Hunter Trapper` · `Intro Roar`<br>`bone_east_18b#16151` | 同 prefab · 1<br>`Corpse Bone Hunter Trapper` · `Stagger`<br>`enemycorpses_assets_areaboneareawilds.bundle#-2616554419207185340` |
| Lace (Tower) | `song_tower_01` | 待核查 | 待核查 | 波纹候选 · 2<br>`Lace Boss2 New` · `P2 Shift 2`<br>`song_tower_01#2750` | 同 prefab · 1<br>`Corpse Lace2` · `Stagger`<br>`localpoolprefabs_assets_areasong.bundle#-6617192964118776328` |
| Wisp Pyre Effigy | `belltown_08` | 待核查 | 待核查 | 待核查 | 待核查 |
