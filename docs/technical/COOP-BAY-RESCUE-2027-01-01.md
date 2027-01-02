# 急流救援、远端弹体与第三幕舞台 · 2027-01-01

反馈来自 `LogOutput (11).log`，第 16 行为插件 0.2.7 / MVID `39643004-c412-40e1-9bbd-3bf37d193537`，游戏 1.1.33502。仅有一端日志，不据此推断其他存档或丢包原因。

## 急流救援

- 原日志 3019–3042：`Bay_Armada` 倒地序号 4，`(494.02,4.95)` 原地成茧；紧随 `Surface Current In Tumble Loop`，劈茧恢复 1 HP 后三次传送 `RequesterBusy`。
- 本机 `Read-GameIL.ps1`：`HeroWaterController/<SwimBegin>d__126::MoveNext` 在 `IL_0054` 走 `TakeRushingWaterDamage → DoSpecialDamage → Die`，不经 `TakeDamage`。`IL_007a` 只检查原生死亡，继续会修改地形碰撞、压制重生触发器、写 `hazardDeath` 并进入另一套重生。沿用此处的原生退出分支，不伪造死亡、不清全局输入锁、不修改传送资格。急流回溯可向上回到 24 单位内的安全甲板，保留立足、路线和击打空间检查。
- `Test-NativeBayArmada.ps1 -WaterRescue -UsePrebuilt`。首次测试确认识别急流，但战斗中原先的高度带拒绝甲板，返回长椅。改完后主客机从 `bot2` 入场，B 船浮起后客机 1 HP 向左走落海。客机日志 411、417、425 行：从 `(387.14,4.83)` 回溯到 `(390.57,17.47)`；主机两次普通攻击后客机 1 HP 复活，向右走到 `X=397.99`，再 `/tp` 到 `X=392.96`。这是同场西甲板回归，未完整重跑三人追逐路线。
- Host `artifacts/profiles/cadence-world-a/runs/20270101-213658-866-7bed07cd/`；Guest `artifacts/profiles/cadence-world-b/runs/20270101-213725-232-d5fbd16f/`。见 `BepInEx.log` 及用例目录的 `fall.json`、`cocoon.json`、`moved.json`、`teleported.json`。

## 远端弹体

- 原日志 1729–1732 行显示 `Bay_Cave_11` 第三次尝试中，HP 492 时绑定三枚 `Bay Jelly Tiny Recycle Variant`。日志没有逐帧位置、实际碰撞或现场录像，不能唯一确认反馈者所指技能或卡住原因。保护只针对没有新位姿的冻结攻击副本，不根据速度判死，不回收原生实体。若模拟端一直发送静止坐标，该保护不会触发。
- `Test-NativeKelpPirateCrew.ps1 -ProjectileSilence -UsePrebuilt`。双方从 `Bay_Cave_02/right1` 走进 `Bay_Cave_11/left1`。满血等待未触发弹幕，改为客机正常攻击推进到低血量。原生预制体的飞行伤害来自 `Collider Attack` 子节点，不能用根受击框或蓄力动画代替。双端匹配弹幕后，客机延迟接收战斗及位姿，实测暂存 158 条；三枚弹体的攻击子碰撞全部由开转关，根渲染全部隐藏，主机战斗继续。只测了断流保护，未测恢复后的重新激活。
- Host `artifacts/profiles/native-bell-a/runs/20270101-215305-180-814aa23d/`；Guest `artifacts/profiles/native-bell-b/runs/20270101-215330-993-a1642b3f/`。客机 `BepInEx.log` 2100、2102、2132、2135–2136 行及 `flight-before-silence.json`、`flight-after-silence.json`。

## 初次回归（协议 77，历史构建）

游戏 1.1.33502 / Steam 27590378，协议 77。Release + SSMP，插件 SHA-256 `EA7406094B6AC5697899E07607E56521666BBD7B746C0339C9ECB3BCAEA1C180`，Harness `8EFC4FFEE3758F7D841DF5BDB05581BFAFE10D85DF57AA9916D895DCFB687C02`。五组规则 4137 项通过：`artifacts/rules/4642ddbad3f849f48ac1490fc0992a19/report.json`。两个双端用例最终退出码均为 0，可见、默认静音、隔离局域网，不覆盖 Steam 传输。各次正常退出，测试档按快照恢复并核验 SHA-256。

## 苦痛巡礼（协议 78）

原日志 8884–8886 行只证明玩家 0 在 `Song_Enclave` 接取。`Library_13` 中 `Grand Stage Scene/Control`（12834）按本地任务分支加载舞台，因此不能靠转发伤害解决。

- 只在该场景的 Visit / Member 消息附带一位开战资格，使用现有访问顺序与在线判断。第三幕未接、未完成且未击败的队友遇到同场可开战者时启用战斗舞台，无聊天提醒、无代接。资格按进场快照判断，不是全队任务同步。
- 助手不写遇见、击败、任务完成或奖励。战后沿用原版对白和开门流程，只在助手侧跳过 `Complete Quest`；未接取时也暂缓房间共享的击败与升级，不影响普通版工具。
- `Test-NativeTrobbio.ps1 -TormentedAssist -UsePrebuilt` 及加 `-HelperFirst` 各通过一次。主机先入，分别由客机、主机当助手。双方从 `Library_11/left1` 到 `Library_13/right2`，助手普通针击两端扣血；战后双端 `End Battle`、门开、镜头与输入恢复。仅接取者一件 `Dazzle Bind Upgraded` 掉落；助手无掉落、未入包，未接、未完成、未遇见、未击败。证据：`tormented-battle.json`、`tormented-end.json`、`stage-drops.json`、`aftermath-inventory.json`。
- 双端测试之后已补测三人（见下）。未实测战后新玩家入场或助手之后接取任务。测试不是对所有存档组合的保证。

## 冰水与滑坡冻死救援

- `Peak_06` 初次水下茧位 `(13.54,2.62)`，前来劈茧者游泳后无法连续攻击；`Peak_05` 坡中茧位会把救援者带走。仅游泳或滑行冻死时排除水域、滑坡，沿原有足迹寻找可站立且可劈茧的位置。没有证据要求全局恢复控制或修改传送限制。
- 只改落点后，坡上复活约 0.48 秒再次冻倒。联机倒地跳过原生 `HeroController/<Die>d__1202::MoveNext` 的 `IL_05AD` 清霜，`TickFrostEffect` 仍会结算冻伤。仅在冻死后成功获救时调用 `SetFrostAmount(0f)`。
- `Test-PeakRescue.ps1 -UsePrebuilt`：冰水 `(13.54,3.82)` 回溯至 `(11.20,6.62)`，两刀后 1 HP，移动超过 3 单位并传送至 X=9.04。此用例在清霜改动前通过。
- 同脚本加 `-Slide`：滑坡 `(178.23,94.48)` 回溯至 `(185.21,110.62)`，两刀后 1 HP，走到 X=189.34，传送到 X=187.46。再行走 1.82 秒仍有 1 HP，可输入、身体碰撞有效，无再次倒地。

## 第一位织者复战

- `Slab_10b` 的 `Pin Projectiles` 和 `Blasts` 由原生预置，子对象可能脱离父级。客机冻结副本连续 2 秒没有层级帧时同时隐藏画面并关闭碰撞和伤害，静止根的位姿不能续期；有效新层级可恢复，不销毁原物件。
- 附带复现：客机祭坛可卡在祈祷、落地或 `Roar Lock`。保留本地祭坛表现，仅匹配远端第一位织者开场怒吼和对应本地动作时推进原版流程。退出必须匹配同一怒吼、场景、存活角色；控制版本变化时仅允许祭坛处于 `Set Respawn` 且角色仍在 `Roar Lock` 的交接。未调用强制恢复控制。实测 `ROAR ENTER` 到 `ROAR EXIT` 之间版本 5 → 121。
- `Test-NativeFirstWeaver.ps1 -UsePrebuilt`：原生切场至 `Slab_10b/left1`，双方祭坛交互后能行走，主机 X=37.40 → 40.70、客机 X=39.30 → 42.60。延迟客机接收战斗与位姿共 71 条，主机 Boss 仍存活；客机 `FW Pin Projectile (5)/Damager` 节点仍活跃但碰撞从开转关，10 枚针全部隐藏。解除延迟后 10 枚针解除隐藏、`(9)/Damager` 有效。两组均记录 `silence-attack`，未捕获爆炸的有效伤害窗口。见 `released.json`、`authority.json`、`held.json`、`silent.json`、`restored.json` 和客机 `BepInEx.log` 328–334、578、581 行。

## 本轮构建与实机证据

Silksong 1.1.33502 / Steam 27590378 / 游戏 MVID `9e0890be-ad49-454a-a4b0-2f9409d521ae`，SilkConnect 0.2.7，协议 78，所有成员需一起更新。Release + SSMP，152 个脚本语法检查通过；ProgressRules 1127、RescueRules 125、RoomRules 2467，共 3719 项通过，见 `artifacts/rules/d8b069ae0de3489e957f245ecbd6d2fd/report.json`。

以下均为可见、默认静音的隔离双端局域网测试，退出码 0，按快照恢复并核验测试档。不覆盖 Steam 传输。各阶段使用不同构建，最后的 DLL 实测第一位织者及下方两组三人舞台。目录相对 `artifacts/profiles/`，历史目录按每个 profile 最多三次轮换；以 `run.json` 和用例快照为准。下列哈希顺序为插件、Harness（SHA-256）。

- 苦痛巡礼：`4E9B24824F05BC3F02886E3352A9392D40DAA92348EC89603956FF7775CAB782` / `E2D4A6332E8EB3A1ECCC725DDF95497DBB15959282CADC752D3A522A3349C8E6`
  - `native-bell-a/runs/20270102-004858-209-12b7a567/native-trobbio-28563-955bae02`
  - `native-bell-b/runs/20270102-004925-689-153c99a5/native-trobbio-28563-9bdee8d6`
  - `native-bell-a/runs/20270102-005442-150-b6009604/native-trobbio-28563-6f634d2c`
  - `native-bell-b/runs/20270102-005509-983-dcfee7b7/native-trobbio-28563-b08c65c3`

- 冰水：`BB7D66CC29A01DF03732A846926B805BCBADEED46D2918326D2EB172D16BF2CD` / `418B6430B95F3D962F0E9CC8E0C142A76401F50E3A174CEB365D7E87BDAD07C4`
  - `cadence-world-a/runs/20270102-010829-508-d4da7414/peak-rescue-28568-8b08a548`
  - `cadence-world-b/runs/20270102-010857-854-ab0619c1/peak-rescue-28568-9186a82e`

- 滑坡：`2DE724A6A2ECAFA1C74D32B8F9E676015F8FC79155F6A2FBD2EE5BC668195B2B` / `96E99ED303B1A12A0212F87C7B687FB7E401A3C71AC3A0187BD1ED07F92610A8`
  - `cadence-world-a/runs/20270102-011629-451-30621e05/peak-rescue-28568-aa0009da`
  - `cadence-world-b/runs/20270102-011657-026-1b0fcab4/peak-rescue-28568-76dee4b3`

- 第一位织者（最终）：`9B7DEDD8752049FFA7A4E93F62B88A23E6BD5AEC56F0DF50D6D847B639F4BD16` / `53ACB8364F68B3E21AFB88BDB744DD46717466FEC11531C397603C9FE7C792C8`
  - `cadence-t0-a/runs/20270102-014530-219-3b6256eb/weaver-silence-28568-f370f52c`
  - `cadence-t0-b/runs/20270102-014556-358-4f9831b0/weaver-silence-28568-29497b82`

## 三人苦痛巡礼追加回归 · 2027-01-02

沿用上方最终 DLL 与 Harness，游戏 1.1.33502 / Steam 27590378 / 协议 78，未修改游戏插件。三个可见、静音的隔离客户端 `comp3-a/b/c` 分别为主机 A、客机 B、客机 C。初次进房失败是两个客机默认重名 `SilkGuest`（`Username already in use`），未进入舞台；让测试第三端指定 `SilkGuest2` 后正常。所有有快照的存档按原路径恢复并核验。

复现：`Test-NativeTrobbio.ps1 -HostProfile comp3-a -GuestProfile comp3-b -ThirdProfile comp3-c -TormentedAssist -UsePrebuilt`，分别加以下一个选项。每次 A、B、C 顺序从 `Library_11/left1` 进入 `Library_13/right2`，A 负责模拟，三人到齐后正常走入开战区，均从东门实际走回 `Library_11/left1`。两次退出码均为 0。

- `-HelperFirst`：只有 C 接取。A、B 等待期间舞台未开战。C 入场后 A 出针三端 950 → 934，B 出针三端 934 → 918。仅 C 完成任务并生成一份升级掉落。
- `-TwoWishHolders`：A、B 接取，C 最后入场帮打，C 出针三端 950 → 934。A、B 分别完成并各自生成一份升级掉落，C 无奖励。
- 两组助手均未接、未完成、未遇见、未击败。所有人结算时背包仍为基础版，验证的是**掉落**而非主动拾取。`@inventory` 实际返回 `tools`，不是 `toolClaims`；修正脚本后在六份已保存快照上重放奖励断言全部通过，缺字段及助手误领两种反例均被拒绝。未重新启动客户端。
- 已知差异：两组中接任务的客机均为 `defeatedTormentedTrobbio=true`、`encounteredTormentedTrobbio=false`，第二组主机两者均 true。未验证后续影响，不能据此声称所有存档标记一致。三端未测开战中或战后才加入、断线重连及 Steam 传输。双端战斗中进图见下。

证据相对 `artifacts/profiles/`，各目录保留 `before-battle.json`、`tormented-end.json`、`stage-drops.json`、`aftermath-inventory.json`、`native-exit.json`；A 有 `tormented-battle.json`，第一组 A/B 另有 `before-holder.json`。

- `comp3-a/runs/20270102-135802-920-2cc54a94/native-trobbio-28563-9a21b75b`
- `comp3-b/runs/20270102-135827-842-22f02efd/native-trobbio-28563-eea6e119`
- `comp3-c/runs/20270102-135852-558-707929bc/native-trobbio-28563-942000de`
- `comp3-a/runs/20270102-140156-633-3b53802f/native-trobbio-28563-c91488e3`
- `comp3-b/runs/20270102-140233-525-418e5846/native-trobbio-28563-a523d0ce`
- `comp3-c/runs/20270102-140308-383-53f46a2f/native-trobbio-28563-1ff2ce1e`

## 任务分支排查与双端迟入 · 2027-01-02

继续使用上方最终 Release（插件 `9B7DEDD8…4BD16`、Harness `53ACB836…792C8`，完整哈希见上），协议 78，游戏 1.1.33502 / Steam 27590378。以下两次均为可见、默认静音的局域网隔离测试，正常退出且两档均按快照恢复核验。只改测试和记录，没有修改插件。路径相对 `artifacts/profiles/`。

### 苦痛巡礼：已在房间的助手战斗中进图，通过

`Test-NativeTrobbio.ps1 -TormentedAssist -LateHelper -UsePrebuilt -HostProfile cadence-t0-a -GuestProfile cadence-t0-b`，退出 0。主机持有任务，客机先停在 `Library_11`。主机两扇战斗门已有实体碰撞，首次命中 950 → 934 后客机才经原版入口入场。客机 X=121.86 → 84.72 → 77.79，实际走过 X=89.68 东门；其针击使双端 934 → 918。两端均正常结算并走回 `Library_11/left1`，助手没接取、没完成、未获升级。不是战斗中连接服务器或断线重连。

- `cadence-t0-a/runs/20270102-142850-321-5fda414c/native-trobbio-28563-b47666af`：`solo-hit.json`、`tormented-battle.json`。
- `cadence-t0-b/runs/20270102-142918-907-5f55c420/native-trobbio-28563-2958c422`：`before-battle.json`、`east-approach.json`、`first-meet-route.json`、`tormented-end.json`、`native-exit.json`。

### Beastfly Hunt：混合进度下的复战场景缺失，已复现，未修复

`Test-NativeFourthChorus.ps1 -BeastflyHunt -UsePrebuilt -HostProfile cadence-t0-a -GuestProfile cadence-t0-b`，退出 1。前置 `defeatedSongGolem` 与 `defeatedBoneFlyerGiant` 均为真，复战击败为假。仅主机接取，主客机依次由 `Bone_East_09/left2` 走入 `Bone_East_08/right1`。同场后观察 8 秒，计入未激活对象及附加场景。两端均有 `Boss Beastfly Loader`，但只有主机加载 650 HP 的 `Bone Flyer Giant`、`Summon Enemies`、复战 `Lava Plats`；主机普通平台关闭，客机普通平台开启。主机日志 `world-baseline` 对该客机记录 `live=3 snapshots=3`，不代表客机能绑定。未开战、未测试结算。此后加严为敌人、召唤组及平台互斥断言；复用快照得到主机 true、客机 false，并拒绝双平台同时激活的反例。

- `cadence-t0-a/runs/20270102-143517-474-e2f0d23d/native-fourth-chorus-28338-b79d2f87`：`native-entry.json`、`beastfly-stage.json`。
- `cadence-t0-b/runs/20270102-143543-905-b531836a/native-fourth-chorus-28338-f6e38b89`：同名快照。
- 本机资产 `Bone_East_08` 组件 8740：`SceneAdditiveLoadConditional` 对 `Beastfly Hunt` 要求已接、未达交付条件且未完成，另排斥 8694、8759 两个巨像加载器。`TryTestLoad` 先查任务，后查入口和互斥。主场景 8748 的 `Beastfly?` 另按任务处理普通熔岩平台。修复需同时考虑这两条路径，不能只补发敌人位置或强制叠加场景。`defeatedBoneFlyerGiantGolemScene` 还在 `BossOutcomeRules` 和 `EncounterDefeatCatalog` 两条共享路径中，助手的任务物品与击败归属需独立验证。

### 静态筛选范围

使用 `silksong_assets.open_scene_bundle` 读取本机 662 个场景包。109 个场景共 237 个 PlayMaker 状态含 `CheckQuestState` 或变体，不是 237 场战斗。另查 `SceneAdditiveLoadConditional` 的非空 `questTests`，仅见上述复战以及 `Greymoor_08` 的 `Greymoor_08_mapper`（`Shakra Final Quest` 已完成）。未覆盖全部脚本、外部预制体或其他判断方式。

- `Bone_18`，3115 `Pilgrim Stomper NPC/Quest Complete?` 可经 `CAN COMPLETE` → `Do Battle` 激活战斗，进度还取决于能否交付；目录 110 和 111 分属黑线与任务场景。优先对照，不把两个战斗根合并。
- `Peak_07`，8982 `Pinstress Battle` 会改变 NPC 战斗邀请或战后对白；`Dust_11`，11089 `State Check` 同时存在农场战斗标记和送货任务判断。两者均未证实是不同步，不能仅按状态名套用苦痛巡礼逻辑。

## 野兽蝇复战协助 · 2027-01-02 修复并双向验证

本节更新上面的首次复现结论。游戏 1.1.33502 / Steam 27590378，Assembly-CSharp MVID `9e0890be-ad49-454a-a4b0-2f9409d521ae`。Release / SSMP，房间协议 **79**（`Bone_East_08` 的 Visit/Member 增加场景资格位，所有客户端需同步更新）。

- SilkConnect SHA-256 `76D6FD9DFE63203F0D0D3873449D037906B0ABBD9C0331739E7BD074D41B6FAD`
- TestHarness SHA-256 `5561BF781F73032D57F928268DA402CD928930A89F95E5D9E1453BE17724D92D`
- `artifacts/rules/73b6f5e5c6b3488897da0dce141ed8df/report.json`：RoomRules 2469、ProgressRules 1128、RescueRules 125，合计 3722 通过。

### 范围和实现

只在同场在线成员持有未完成、未达交付条件的 `Beastfly Hunt` 时开放。双方都需已击败第四圣咏、未击败复战，助手未接且未完成任务。资格沿用苦痛巡礼的房间访问版本控制，不同步整个任务列表。普通巨像战与其他场景不启用此加载逻辑。

原版 `SceneLoad.BeginRoutine` 在 `ShouldLoadBoss=false` 时跳过 `LoadAll`，`LoadInSequence` 可以仍为真，此时再调用 `Start` 无效。`BeastflyHunt` 仅在本次检查期间略过指定实例的单条任务测试，恢复后通过原版加载表和 `LoadRoutine` 管理附加场景。加载完成直接检查该场景中的复战平台，再撤普通平台，不依赖战斗对象缓存刚好已更新。两端播放原生死亡演出，只有任务持有者可获得本场击败和拾取物；未接时也阻止共享进度重试提前补发击败与面具奖励。

### 双端证据

`Test-NativeFourthChorus.ps1 -BeastflyHunt -UsePrebuilt -HostProfile cadence-t0-a -GuestProfile cadence-t0-b`，第二轮再加 `-HelperFirst`。两轮均退出 0，可见且启动静音。由 `Bone_East_09/left2` 原生走入 `Bone_East_08/right1`，使用隔离测试的无敌与四级针，射线核实复战平台后放置角色，向左走入唤醒范围，由未接任务者使用 `@combat-attack` 针击至击败。不是全程手动跑图。

| 顺序 | 双端命中 | 主机：击败 / 可拾取 | 客机：击败 / 可拾取 |
| --- | --- | --- | --- |
| 主机持有，客机协助 | 650 → 633 | 是 / 1 | 否 / 0 |
| 主机先到协助，客机持有 | 650 → 633 | 否 / 0 | 是 / 1 |

两端均只有一只复战 Boss、召唤组和复战平台启用、普通平台关闭。战后 7 秒两端无存活 Boss，均可输入；持有者仍为已接未完成，唯一激活的 `Beastfly Remains` 为 ready，助手仍未接、未完成，双方物品持有量均为 0。未验证实际拾取后交付、掉线重连、战斗中途入场或平台计时逐帧一致性。四个进程均正常退出，两轮各自从 `before-test.dat` 恢复并核验 SHA-256。

以下相对 `artifacts/profiles/`，运行目录含 `run.json`、`BepInEx.log`、`events.jsonl`，用例子目录含 `native-entry.json`、`beastfly-stage.json`、`beastfly-placement.json`、`beastfly-approach.json`、`beastfly-hit.json`、`beastfly-combat.json`、`beastfly-end.json`。早期失败日志受每个隔离档三次留存限制。

- `cadence-t0-a/runs/20270102-150525-333-d0babd6b/native-fourth-chorus-28338-9a6802c2`
- `cadence-t0-b/runs/20270102-150551-084-f7fc5360/native-fourth-chorus-28338-777bc325`
- `cadence-t0-a/runs/20270102-150824-332-484c1934/native-fourth-chorus-28338-8efce83b`
- `cadence-t0-b/runs/20270102-150851-235-08e84843/native-fourth-chorus-28338-62775714`

### Bone_18：静态复核，未套用任务协助

本机包中 `Quest Scene/Pilgrim Stomper NPC`（690，FSM 3115）初始关闭，`Quest` 变量为空，未找到其他场景 MonoBehaviour 直接引用其对象或 Transform 来开启它。`Final Encounter` 初始开启。仅凭旧 NPC 的 `CanEndQuest` 不能判定当前战斗需要队友接同一任务。

- 目录 111 的 `Battle Scene`（232）受 2979 `DeactivateIfPlayerdataTrue(blackThreadWorld)` 和 2980 `DeactivateIfPlayerdataFalse(hasWalljump)` 控制；目录 110 的黑线分支由 3346 根据 `blackThreadWorld` 切换。
- 两个实际战斗 NPC（723 / 722，FSM 3328 / 3329）均从 `Pause → Init → Refight Ready` 有路径进入范围或受击触发的 `Start Battle`；`Init` 的任务引用为空。两处是不同的战斗根，虽然波次相同，进度目录只用一个 `ArenaBone18`（`Bone_18/Battle Scene`）。
- 若继续排查，优先对照黑线世界、蹬墙和该持久标记，不合并战斗根，也不代接任务。本次没有对 Bone_18 做实机验证或改动。

## Bone_18 跨章节与蛛攀术迟到 · 2027-01-02

上节的静态疑点已完成双端复现。问题在章节分支和进图时的能力判断，不依赖旧 NPC 的任务。

- **跨章节**：协议 79 下普通主机和黑线客机各自取得 111、110 的战斗控制权，同时发布 Fighting，首波敌人的动作和位置也不同。初次探针出针过早，未用其血量作为命中证据。现在只在 `Bone_18` 的两份目录定义通过兼容检查（含波次、按序敌人和基础 HP、幸存阈值、触发名及门数）时共用网络 ID 111。各端仍绑定本章原生控制器及敌人路径，不切换章节；目录不匹配则保留独立定义。黑线后两波实机预置 HP 可为 80，普通为 20，开战后以战斗控制端为准。房间协议 **80**，所有成员需一起更新。
- **蛛攀术迟到**：客机进图时没有蛛攀术，原生 `DeactivateIfPlayerdataFalse` 关闭普通战斗根。共享后 `hasWalljump` 已从 false 变 true，原先等了 16 秒仍未重新启用。现在只在共享授予 `ClingGrip` 成功后，确认普通世界、本地已有能力、未开战也未完成、父节点正常且有原生条件组件，才重新启用该根。开战仍由原版触发，不代接任务、不提前结算。

静态对照范围为当前生成目录里有多个战斗定义的 8 张地图，不是全游戏。只有 `Bone_18` 的两套三波、5 个敌人槽位顺序及基础 HP 完全匹配。`Ant_04_mid`、`Greymoor_04`、`Hang_04` 波次和人数不同，`Dust_11` 基础总 HP 与标记不同；`Ant_21` 初战/追加、`Slab_16` 披风条件和 `Memory_Coral_Tower` 四房也保持独立。未对这些地图作实机故障判定。

### 最终构建与复测

Silksong `1.1.33502` / Steam `27590378`，Release + SSMP，构建 0 警告、0 错误。四份 `run.json` 的版本和二进制一致：

- SilkConnect SHA-256 `4F9D058CF21D08CC3034723B9073B47822CDC44702BA9F9550C55F582A52CCCD`
- TestHarness SHA-256 `3F998F8B826C27D97D3352E933CEF99A3B54AF03686DB8A566D7C3E233F16A59`
- `RoomRules` 2472 + `ProgressRules` 1128 = 3600 通过，报告 `artifacts/rules/8da19fb02e764ac1adbd796d14a6d600/report.json`。`Test-NativeBone18.ps1` 通过 PowerShell 5.1 / 7 语法检查。

`Test-NativeBone18.ps1 -HostProfile cadence-t0-a -GuestProfile cadence-t0-b -UsePrebuilt` 分两轮运行。经 `Bone_06/right1 → Bone_18/left1` 原版转场，隔离测试定位到触发区外再走入，由客机用测试针击打完三波。

1. 加 `-GripMismatch`，双方普通世界。客机先无能力进图，收到主机共享后在入口 X=4.985 已有蛛攀术，战斗恢复待战，未提前开战或通关。
2. 默认参数，普通主机、黑线客机，双方已有蛛攀术。只有一场战斗，结束后双方章节不变。

两轮各只分配一次控制权（主机、111）。客机首击后双方首敌 HP 均从 30 降至 9，后两波各两敌、每只 20 HP。每轮主机均记录客机 5 次针击击杀。双端原生 `completed`、`Bone_18/Battle Scene` 持久标记均成立，无活敌、门已开、可输入。四个窗口可见且启动静音，进程退出码均为 0，两轮均已从 `before-test.dat` 恢复隔离存档并核验 SHA-256。未覆盖黑线端先开战、战中控制权转移、实际拾取能力或三人局。

以下相对 `artifacts/profiles/`。运行目录有 `run.json`、`BepInEx.log`、`events.jsonl`，优先使用用例目录的 `after-hit.json`、`wave-1/2/3.json`（每波一份）、`end.json`、主机 `remote-kills.json` 和能力迟到客机的 `no-grip.json`、`after-grip.json`。旧运行受每档三轮留存限制。

| 用例 | 端 | 用例目录 |
| --- | --- | --- |
| 蛛攀术迟到 | 主 | `cadence-t0-a/runs/20270102-153008-168-91f1d5f0/bone18-28368-4bb1ee67` |
| 蛛攀术迟到 | 客 | `cadence-t0-b/runs/20270102-153034-735-df77f0e6/bone18-28368-7b7a3e6c` |
| 跨章节 | 主 | `cadence-t0-a/runs/20270102-153215-066-13ca739b/bone18-28368-650a4705` |
| 跨章节 | 客 | `cadence-t0-b/runs/20270102-153241-040-6668fbe4/bone18-28368-e8a135d9` |

## Greymoor_04 和 Ant_04_mid：跨章节双端实测 · 2027-01-02

**两图均复现各打各的，未复现永久锁门或失去输入。** 这是分支行为诊断，不是共享战斗通过。未调整正式插件、协议或玩家进度规则。

`Test-NativeWorldBranches.ps1 -Scene <地图> -HostProfile cadence-t0-a -GuestProfile cadence-t0-b -UsePrebuilt`。沿用上节协议 80、Release + SSMP 的两个 SHA-256，四份最终 `run.json` 核对一致（游戏 `1.1.33502`、Steam `27590378`）。测试脚本通过 PowerShell 5.1 / 7 语法检查。隔离档启用无敌和四级针，普通主机先触发、黑线客机后触发；客机用 `@encounter-strike` 先清场，主机不出手，取证后再让主机清场。两端均用原版输入经相邻地图切入、走到触发区；最后客机按原路走出。

| 地图 / 入口 | 主机 / 客机战斗 ID | 客机首个击杀 | 同名主机首敌：开战 → 客机击杀 → 客机清场 | 主机 / 客机波次与本地击杀 |
| --- | --- | --- | --- | --- |
| `Greymoor_05/right1 → Greymoor_04/left3` | 127 / 126 | `Farmer Catcher (1)` 73 → -7 | 21 → 21 → 21 | 2 波 3 敌 / 3 波 6 敌 |
| `Ant_04/left1 → Ant_04_mid/right1` | 102 / 101 | `Bone Hunter` 150 → -18 | 75 → 75 → 75 | 5 波 9 敌 / 3 波 6 敌 |

- 两图各有两条不同玩家、不同 ID 的控制权分配，四份 `combat-events.json` 在目标场景均无 `owner=remote:` 伤害。客机开门时主机仍在第一波，门口仍有 2 个阻挡碰撞体；主机自己打完后，双方 `completed=true`、通路无阻挡、能输入，章节未变化。部分后续波次敌人开战前就处于 active，不能用 active 数当场上人数。
- 首次 `Greymoor_04` 在图内检查黑线持久值为 false，脚本退出 1。原版 `BattleScene.Awake` 将 `completed` 接入 `PersistentBoolItem.OnGetSaveState`，并非击杀当帧就写入 `SceneData`。改为实际走出关卡后检查，最终两张图用例均退出 0。客机离图后黑线持久值与普通通关值均为 true；客机日志分别可见接收并应用 `ArenaGreymoor04` 或 `ArenaAnt04`，然后与对应黑线标记一起提交。**共享通关进度不代表共享战斗。** 未验证重新读档、主客互换、同章节或三人局。
- 所有运行均可见、启动静音，正常关窗并从 `before-test.dat` 恢复、核验两端隔离档 SHA-256。下列路径相对 `artifacts/profiles/`，父目录为 `run.json` 和 `BepInEx.log`；用例内对照 `entry.json`、`approach.json`、`opened.json`、`guest-hit.json`、`guest-clear.json`、`end.json`、`combat-events.json` 和客机 `guest-first.json`、`exit.json`、`after-exit.json`。

| 地图 | 端 | 最终用例目录 |
| --- | --- | --- |
| Greymoor_04 | 主 | `cadence-t0-a/runs/20270102-160217-665-7130d711/branch-Greymoor_04-28369-d45e095a` |
| Greymoor_04 | 客 | `cadence-t0-b/runs/20270102-160243-363-652f87d5/branch-Greymoor_04-28369-b529a963` |
| Ant_04_mid | 主 | `cadence-t0-a/runs/20270102-155934-081-1720dc5d/branch-Ant_04_mid-28369-e6c521de` |
| Ant_04_mid | 客 | `cadence-t0-b/runs/20270102-155959-486-c9f9b630/branch-Ant_04_mid-28369-f2598655` |

## Greymoor_04 和 Ant_04_mid：跨章节共享波次修复 · 2027-01-02

协议 **81**，所有成员需更新。只配对 `Greymoor_04` 的 126/127 和 `Ant_04_mid` 的 101/102。服务器在另一分支已有控制者且处于 Opening/Fighting 时回送该战斗基线，避免两人同时申请时各开一场；不将已结束的分支当作新战斗。两套目录和原版通关条件仍然独立。

后到者须先通过自己的原版进场触发，且本地控制器尚未开战、未完成。只交换同一场景两个控制器下直接挂载的 `BattleWave` 子节点，按本地路径重新核对敌人和波次，绑定失败还原。保留本地门、相机、音乐、NPC、结算事件和持久化组件，未切换 `blackThreadWorld`，不新写任务或奖励。交换限本次加载的场景实例；原有进度共享仍会在符合条件时应用普通分支通关值。

### 验证

- 游戏 `1.1.33502` / Steam `27590378`，Release + SSMP，0 警告、0 错误。四个最终进程 `run.json` 均核验插件 SHA-256 `63903CE747B13A8C8BFDE0649E69A48EE8AEBAEB27223AE51AA40550E46CD05B`、Harness `A58E4BA035DE8BE98B98773D6F6B59C20D98787D23A709E8C1D26DB920B0306F`。
- `RoomRules` 2485、`ProgressRules` 1128，共 3613 项通过（`artifacts/rules/b41adf36374b437ea7cccdf7fabd1ae2/report.json`）。规则覆盖两个方向的目录映射、同时进场的分支选择、退出释放和其他地图隔离。脚本语法检查 PowerShell 5.1 / 7 通过。
- `Test-NativeWorldBranches.ps1` 已从分战斗诊断改为共享回归，参数与上节相同。普通主机先开战且全程不出手，黑线客机后入并出针。两图均核对一条控制权分配、两端本地控制器路径、每波原版状态、敌人及 HP、首敌同步清除、关门与开门、原生完成、角色可输入、章节不变和客机实际离图后黑线持久标记。不以图内即时 `SceneData` 判定存档失败。

| 场景 | 客机本地 ID → 共享 ID | 双端每波人数 | 主机记录的远程针击击杀 | 离图 |
| --- | --- | --- | --- | --- |
| Greymoor_04 | 126 → 127 | 2、1 | 3 / 3 | Greymoor_05，黑线标记 true |
| Ant_04_mid | 101 → 102 | 1、2、2、2、2 | 9 / 9 | Ant_04，黑线标记 true |

初版灰沼测试主机未启用伤害探针；初版蚁区有 8 次客机击杀、1 次原版 `Shakra Fighter/Stomp Blast` 击杀。最终脚本在主机开战前启用探针，逐个核对敌人路径，只允许远程针击与蚁区指定友军的致死记录。最终两轮命令与四个进程均退出 0。蚁区 5 波快照中 `Shakra Fighter` 和 `Mapper NPC` 仅在普通端激活。蚁区客机 `Player.log` 末段有一次 SSMP `DtlsClient.SocketReceiveLoop` 空引用，未见战斗绑定异常，未排查该网络线程。全部窗口可见、启动静音，已恢复并校验双方隔离档。黑线先开战、同时入场、战中换控制者、同章节和三人局未作实机验证。

下列路径相对 `artifacts/profiles/`。父目录有 `run.json`、`BepInEx.log` 和 `Player.log`，用例子目录查看 `before.json`、`wave-*.json`、`guest-hit.json`、`end.json`、`combat-events.json` 和客机 `after-exit.json`。每档仅留最近三轮，早期证据可能已轮转。

| 地图 | 端 | 最终用例目录 |
| --- | --- | --- |
| Greymoor_04 | 主 | `cadence-t0-a/runs/20270102-162323-976-dda0b29e/branch-Greymoor_04-28369-0fd408e6` |
| Greymoor_04 | 客 | `cadence-t0-b/runs/20270102-162350-850-5ab26459/branch-Greymoor_04-28369-d4f31119` |
| Ant_04_mid | 主 | `cadence-t0-a/runs/20270102-162512-898-f8e5971c/branch-Ant_04_mid-28369-edb351e0` |
| Ant_04_mid | 客 | `cadence-t0-b/runs/20270102-162538-742-d9b5cf4e/branch-Ant_04_mid-28369-f2291b4e` |

## Greymoor_04 和 Ant_04_mid：黑线客机先开战 · 2027-01-02

`Test-NativeWorldBranches.ps1 -Scene <地图> -ThreadFirst -HostProfile cadence-t0-a -GuestProfile cadence-t0-b -UsePrebuilt`。本轮只改测试脚本，复用上节协议 81 的 Release + SSMP（Silksong `1.1.33502` / Steam `27590378`；四份 `run.json` 的插件与 Harness SHA-256 分别与上节 `63903CE7…CD05B`、`A58E4BA0…0306F` 全值一致）。PowerShell 5.1 / 7 语法检查通过。保持房主普通、客机黑线，先后经相同原版入口进图，客机先走进触发区、主机后进入且独自出针。未交换房主、存档或玩家章节。

| 地图 | 服务器唯一控制者 / 主机分支切换 | 双方每波开战 HP | 客机确认主机针击击杀 |
| --- | --- | --- | --- |
| Greymoor_04 | 玩家 1 / 127 → 126 | 73、73 / 140、73 / 150、150 | 6 / 6 |
| Ant_04_mid | 玩家 1 / 102 → 101 | 150、90 / 150、150 / 150、150 | 6 / 6 |

- 主机在入口（X=2.305 / 232.695）时未被提前拉入或封门，能输入。激活的每波敌人数量、名字和 HP 一致，且与客机开战前该波的强化值相符。尚未轮到的休眠对象在普通端可暂为基础 HP，不作为当前波的敌人计数。
- 两图均通过首杀同步、双端清场开门、可输入、普通端通关值、章节保持及黑线端原路离图后持久标记检查。两轮命令与四个可见、启动静音的进程退出码均为 0，隔离存档已恢复并核验。未复现上节的 SSMP 空引用。
- 蚁区普通端的 `Shakra Fighter` 在三波及结算采样时均为 `Away`，而普通先开的五波包含 `Wave 2 - Call Ally`。黑线三波没有该波，客机没有激活普通端 NPC。不能据此断言普通端的战后对话或商店交互正常，未测试这些交互、重进、三人、掉线或同时触发。

以下路径相对 `artifacts/profiles/`，用例内查看主机 `waiting.json`、两端 `wave-1.json` 至 `wave-3.json`、`host-hit.json`、`end.json`、`combat-events.json` 和客机 `after-exit.json`。上层为 `run.json`、`BepInEx.log`、`Player.log`，每档仅保留最近三轮。

| 地图 | 端 | 用例目录 |
| --- | --- | --- |
| Greymoor_04 | 主 | `cadence-t0-a/runs/20270102-163128-624-497fde49/branch-Greymoor_04-28369-722bc030` |
| Greymoor_04 | 客 | `cadence-t0-b/runs/20270102-163154-465-ab9f0201/branch-Greymoor_04-28369-2c923504` |
| Ant_04_mid | 主 | `cadence-t0-a/runs/20270102-163339-944-37b8c141/branch-Ant_04_mid-28369-74bca3b5` |
| Ant_04_mid | 客 | `cadence-t0-b/runs/20270102-163405-613-8e45389a/branch-Ant_04_mid-28369-7865545a` |

## 2027-01-02 蚁区夏克拉：战后对话、商店和重进

**原因与修复。** 本机 `Ant_04_mid` 的 `Wave 2 - Call Ally/Call Ally` 只有 PlayMaker 逻辑，没有 `HealthManager`。`BattleWave.WaveStarted` 对有 FSM 的子对象发送 `BATTLE START`，只对带血量组件的对象增加敌人数。原版 `Call?` 检查 `visitedGreymoor`、`visitedBellhart`、`visitedShellwood`，决定是否向同一控制器下的夏克拉发送 `ENTER FORUM`。借黑线三波时，本地邀请原本随普通五波一起休眠，战后即使开门也唤不醒 `Away` 的夏克拉。

`BattleEncounter.TryJoinWorldFight` 在绑定成功、初始化借来的波次前，将这一子对象换到另一组第二波，保证它始终留在普通世界。反向借普通五波时，邀请留在未激活的普通根下。没有直接发邀请、改 FSM 状态、写进度、发奖励或改协议。这里 `Shakra Fighter` 的商人引用指向 `Mapper NPC`，验证的是该商店，而非备用的 `Victory NPC`。

**验证。** Silksong `1.1.33502` / Steam `27590378`，协议 `81`。Release + SSMP 构建 0 警告、0 错误，RoomRules + ProgressRules 3613 项通过（`artifacts/rules/71feb14f0fa342329c6e52be54dab600/report.json`）。插件 SHA-256 `7B52E978FC227FE3A4117B2166158EB19E799EA7B11AD825005EE3D2EF97F6C2`，Harness `A687012FA1F310FE3E636B6F849D4D8D42345F011F3ECCE6A10BBB087D8258CF`。脚本通过 PowerShell 5.1/7 语法检查。

`Test-NativeWorldBranches.ps1 -Scene Ant_04_mid -UsePrebuilt -CheckShakra`，第二轮另加 `-ThreadFirst`。两轮均由普通主机、黑线客机从 `Ant_04` 原生入场，只有后入场玩家用针攻击。

| 开战顺序 | 战斗结果 | 普通端夏克拉（第一波 → 第二波） | 战后 / 重进 |
| --- | --- | --- | --- |
| 普通先开 | 102，5 波，客机击杀 8、原版夏克拉击杀 1 | `Away` → `Entry Tele` | 两次均可对话、开店、取消、恢复移动 |
| 黑线先开 | 101，3 波，主机击杀 6 | `Away` → `Battle Cry 1` | 同上，重进没有重新开战 |

- 普通端战中 `mapperMetInAnt04=false`。战后商人落位后 `mapperMetInAnt04` 和 `SeenMapperHuntersNest` 为真，首次对话前 `metMapper` 仍为假。走近出现提示，按上触发 `Meet Brief 1`，推进至 `Shop Up`，商品列表 `Idle` 且有商品。取消并完成后续对话，`metMapper=true`，商店及对话归 `Idle`、角色恢复输入。走出右门再原路返回，实测 `Mentor 1` 并再次开关商店。没有购买商品。
- 黑线端未激活邀请、战斗夏克拉或商人，离场后两个夏克拉区域标记仍为假；黑线场景通关标记为真。两端开门，逐波在场敌人和 HP 一致。两轮脚本与四个可见、默认静音进程均退出 0，隔离档恢复并核验。普通先开这一轮客机 `Player.log` 末段再次出现 SSMP `DtlsClient.SocketReceiveLoop` 空引用，未纳入本次 NPC 修复。未覆盖不符合邀请条件的存档、三人局、断线及旧档补救。

证据相对 `artifacts/profiles/`，各用例目录上层有 `run.json`、`BepInEx.log`、`Player.log`，按每档最近三轮轮转。查看 `wave-1.json`、`wave-2.json`、主机 `postfight-*.json` / `revisit-*.json`、`revisited.json`、客机 `postfight.json` / `after-exit.json`。

| 先开 | 端 | 用例目录 |
| --- | --- | --- |
| 普通 | 主 | `cadence-t0-a/runs/20270102-164454-961-4d247830/branch-Ant_04_mid-28369-bcedffa5` |
| 普通 | 客 | `cadence-t0-b/runs/20270102-164521-156-a5981633/branch-Ant_04_mid-28369-613f5c1f` |
| 黑线 | 主 | `cadence-t0-a/runs/20270102-164804-860-4c275373/branch-Ant_04_mid-28369-0a6a3a8b` |
| 黑线 | 客 | `cadence-t0-b/runs/20270102-164830-793-4139a2a8/branch-Ant_04_mid-28369-9e6cdea0` |
