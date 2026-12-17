# 队友透明度与红道具轻量特效实施记录（2026-12-01）

本记录覆盖两项新增且彼此联动的本机视觉与表现功能，全部独立实现在 `src/SilkConnect/Visuals/*` 并接入 `src/SilkConnect/Ux/*` 的 F8 设置面板与聊天命令补全，不触碰 `Combat/*`、`Room/*`、`Progress/*`、`Rescue/*` 与个人存档。

## 运行环境与构建身份

- 目标游戏：`Hollow Knight: Silksong 1.0.30000`（Steam build `22479045`，Unity `6000.0.50f1`，`Assembly-CSharp` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- SSMP：`0.3.1.0`（MVID `fe22fb50-e31d-4908-b219-74ddb9b086d0`）
- 隔离 Release 构建（`TreatWarningsAsErrors=true`）：
  - 非 SSMP Release：**0 警告、0 错误**
  - `WITH_SSMP` Release：**0 警告、0 错误**，`SilkConnect.dll` SHA-256 `7D2848F00D2BF4287D8BA0DEFD7223430D4842F369B5B927AB6FDFCD60146A84`

## 参考来源与许可说明

- 队友透明度预设（`100% / 75% / 50% / 25% / 0%`）、`RemoteVisualOpacity` 帧前恢复原色 + 帧末乘算透明度及 `100%` 零开销停用机制，参考同级仓库 `E:/projects/hollowConnect`（tag `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，`GPL-3.0-only`）中的 `src/HollowConnect/CoopMod.cs` 与 `src/HKMP/Animation/RemotePlayerVisuals.cs`。
- 其余轻量红道具同步、对象池与不可靠 SSMP Addon 均为针对《丝之歌》与 SSMP 0.3.1 原生接口的新增实现。

## 现状核查与功能范围

### 1. SSMP 0.3.1 原生已同步的道具（自动去重 + 接入统一透明度）
SSMP 0.3.1 已内置以下 12 项道具/触发特效：`Straight Pin`、`Tri Pin`、`Harpoon`（Longpin）、`Tack`、`Flea Brew`、`Brolly Spike`（Sawtooth Circlet）、`Fractured Mask`、`Lava Charm`（Magma Bell）、`Magnetite Dice`、`Bell Bind`、`Dazzle Bind`、`Dazzle Bind Upgraded`（以及 6 个丝技能）。
- 本模块对上述道具**不重复发包**，仅通过 `TeammateOpacityManager` 对 SSMP 队友本体与脱父特效统一应用透明度。

### 2. 新增轻量同步的队友红道具（19+ 项）
通过独立不可靠 SSMP Addon（`SilkConnectVisuals`，`IsReliable = false`）覆盖 SSMP 0.3.1 注释/未同步的红道具，并在收端使用轻量池化视觉替代重型原生预制体：
- 投掷类（读取 `ToolItem.Usage.ThrowPrefab` 只读精灵，零 FSM/零刚体）：`Sting Shard`、`Curve Claws`、`Curve Claws Upgraded`、`Shakra Ring`、`Pimpilo`、`Dustpilo`、`Conch Drill`、`Cogwork Saw`、`Cogwork Flier`（及未来/模组红道具自动回退）。
- FSM 驱动类（精简光束/光环/符印）：`WebShot Weaver`、`WebShot Architect`、`WebShot Forge`、`Screw Attack`、`Rosary Cannon`、`Lightning Rod`、`Flintstone`、`Silk Snare`、`Lifeblood Syringe`、`Extractor`。
- 自动同步毒囊（`Poison Pouch`）与电击附魔（`Zap Imbuement`）染色标记。

### 3. 防卡顿与零伤害安全边界
- **不可靠小包 + 同房过滤 + 双向限流**：仅在同房间有队友时发包（单人零流量；含 `RoomClient.Teammates()` 回退，规避 SSMP 0.3.1 `AlreadyInScene` 偶发缺人）；发端限流 ≤12 次/秒（最小间隔 55ms），服务端单发送者限流 ≤16 次/秒并仅同场景中继。
- **收端裁剪与硬上限**：距离超过 `32` 单位不生成；本地队友透明度为 `0%` 或关闭开关时直接跳过生成；每名队友最多 `10` 个、全局最多 `28` 个活跃轻量对象，全部对象池复用。
- **零物理/零 FSM/零伤害**：所有轻量槽位均带有 `RemoteCombatObject` 标记，**0 个 `Collider2D`、0 个 `Rigidbody2D`、0 个 `PlayMakerFSM`、0 个 `DamageEnemies`/`DamageHero`**，不调用 `ObjectPool.Spawn`（绝不干扰 `WorldCombat`），且仅在生成瞬间做一次地形射线测距，飞行期纯数学更新。

### 4. 统一队友透明度（本机设置）
- 接入 `F8` 设置面板（`visuals.teammateOpacity`、`visuals.toolEffects`，支持中/英/日三语）及聊天命令 `/scopacity [100|75|50|25|0]`、`/sctools [on|off|toggle]`（支持 Tab 补全）。
- 仅挂载到队友 `"Player Prefab"` 子节点及 SSMP 脱父特效上，**保持 `"Username"` 名字清晰不淡出**；`100%` 时 `RemoteVisualOpacity` 与 `RemoteOpacityPreUpdate` 自动 `enabled = false`（零每帧开销）。

## 自动化验证证据

1. **纯 C# 规则单测**
   - `tests/VisualRules`：**141 / 141** 通过（SSMP 去重、19+ 红道具分类与回退、透明度解析/乘算、32u 距离与 0% 透明度跳过、纯数学轨迹与撞墙截断、滑动窗口限流）。
   - `tests/UxRules`：**182 / 182** 通过（含新增两项 F8 设置的三语本地化、预设索引与 `/scopacity`、`/sctools` Tab 补全）。
2. **PowerShell 脚本语法检查**
   - `scripts/Test-ScriptSyntax.ps1 -Path scripts/Test-Visuals.ps1`：通过。
3. **双端隔离实机验证（`scripts/Test-Visuals.ps1`）**
   - 报告：`artifacts/visuals/20261201-220605-498-bc908615/report.json`（状态：`passed`）
   - 实测项全部通过：
     - `100%` 透明度下远端大黄蜂 `remoteAlpha=1` 且 `RemoteVisualOpacity.enabled=False`（零开销快路径）；
     - 经 F8 设置面板改为 `50%` 后即时生效，`remoteAlpha=0.5`；经 `/scopacity 0` 改为 `0%` 后 `remoteAlpha=0`；恢复 `100%` 后组件自动停用且原色完整恢复；
     - `Straight Pin` 在发端自动跳过（`skippedSsmp=1`，不与 SSMP 重复）；
     - `Curve Claws`、毒化 `Pimpilo`、`Flintstone` 经不可靠通道中继至同房客机并成功池化生成，透明度精确跟随 `50%` 设定（`alpha=0.5` / `0.475`）；
     - 全部池化槽位实测 `nonDamaging=True colliders=0 bodies=0 fsms=0 damagers=0`；
     - `0%` 透明度下 `Shakra Ring` 与 `/sctools off` 下 `Conch Drill` 均直接跳过生成。
