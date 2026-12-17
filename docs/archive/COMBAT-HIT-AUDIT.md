# 受击无敌帧、命中回丝与动态 Boss 血量核查

当前状态（2026-12-01 夜间，协议 44）：下文是初始静态核查基线。命中许可与回丝、HC 短历史插值/动画连续播放、低频独立检查点及压缩字节透传均已实现；已验案例、构建身份、性能尖峰和未验范围以 [实施记录](COMBAT-IMPLEMENTATION-20261201.md#协议-44模块-23-与快照性能收口) 和 [TODO](TODO.md) 为准。初始“尚无确认/直接写坐标”不再描述当前代码，不能从专项通过推导全游戏通过。

核查日期：2026-12-01。范围为当前源码、本机游戏程序集的静态 CIL 与 HC `v0.3.3`；本次未修改生产代码、未构建或启动游戏，结论不代替双端实机验收。

## 游戏与参考基线

- 游戏：`1.0.30000`，Steam build `22479045`，Unity `6000.0.50f1`。
- `Assembly-CSharp.dll` SHA-256：`70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`；MVID：`d16b7df8-836a-4f56-9471-1c32983a4eee`，与 `scripts/game-target.json` 一致。
- REA 程序集身份记录：`ev_15e357d7ddbb70b2118e57a1779b905af9b53e30f044d5541da15e370a208d12`。方法结论来自 `scripts/Read-GameIL.ps1` 输出的 CIL；本机未安装 `ilspycmd`，没有使用反编译 C# 作为证据。
- HC：`E:/projects/hollowConnect` 的 `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`。核对了 `IndependentHitEvasion.cs`、`BossHealthScale.cs`、`BossDamageScaling.cs`、`Component/HealthManagerComponent.cs`、`CoopRuntime.cs`、`CoopMod.cs` 和 `BossHealthParameterRow.cs`；这些工作区文件与该标签无差异。实现时保留 HC 自有代码的 `GPL-3.0-only` 与修改版 HKMP 的 `LGPL-2.1-or-later` 来源记录。

## 短暂受击无敌帧

HC 的已修复问题是：权威端同一个敌人的正数 `evasionByHitRemaining` 挡掉另一玩家的近同时攻击。它按攻击者保存各自的短暂窗口，保持阶段无敌、方向格挡与原生直接伤害规则。

当前《丝之歌》的 `HealthManager.Hit` 也在 `IL_0010` 读取该字段，并在大于零时提前返回。但对整个 `Assembly-CSharp.dll` 的字段引用扫描共得到 6 处引用，未被截断；其中全部 4 个写入点如下。

| 写入者 | 位置 | 写入行为 |
| --- | --- | --- |
| `HealthManager.OnStart` | `IL_001E` | 初始化为 `-1` |
| `HealthManager.Update` | `IL_0046` | 原值减去 `Time.deltaTime` |
| `HealthManager.Invincible` | `IL_04F5` | 写为 `0` |
| `HealthManager.NonFatalHit` | `IL_0031` | 常规分支写为 `0`；其他分支不建立正数窗口 |

因此，在锁定构建与当前普通针击转发路径中，未发现 HC 那种由原生正数短暂窗口导致的跨玩家挡伤害。当前生产代码也未写入该字段。本次未增加清零计时器或绕过无敌的补丁，Boss 原生阶段无敌和方向格挡继续保留。

限制：这是静态结论，未验证所有 Boss、所有攻击种类或其他插件的反射/运行时修改。`rapidBulletTimer` / `rapidBombTimer` / `rapidStormTimer` 及其计数仍是敌人级字段，它们属于特殊攻击的连续命中减伤，不能当作已通过的多人独立受击验收；后续工具/特殊攻击接入时另查。游戏版本更新若恢复正数短暂窗口，应按 HC 的攻击者隔离方案适配，而非清除阶段无敌。

## 命中回丝存在明确缺口

- [CombatRuntime](../src/SilkConnect/Combat/CombatRuntime.cs) 的 `BeforeHit` 在副本端转发针击后返回 `false`，跳过本机原生 `HealthManager.Hit` / `TakeDamage`。
- [BattleEncounter](../src/SilkConnect/Combat/BattleEncounter.cs) 的 `BeforeHit` 在副本端采用相同处理。
- 两处权威重放均显式使用 `HitSilkGeneration.None`，避免远端攻击给权威玩家错误加丝；当前 [CombatPacket](../src/SilkConnect/Combat/CombatPacket.cs) 与接收路径没有返回实际攻击者的回丝许可和确认。
- 原生 `HealthManager.TakeDamage` 的 `IL_0501` 检查 `DoNotGiveSilk`，`IL_0514` 调用本机 `HeroController.SilkGain(HitInstance)`；后者的 `None` 分支直接返回。

这些路径表明非权威攻击者缺少本机原生命中回丝路径，不能把已有扣血/伤害占比测试视为回丝已通过。具体装备、纹章和每击资源量尚未实测。已在 [TODO](TODO.md#受击独立性与命中回丝待修复验收) 登记：以权威认可的命中及其回丝条件给实际攻击者结算一次，保留禁丝、首击、容量、纹章与工具规则；重复、失效或被挡命中不补发。

动态血量可能使有效命中本次整数扣血为零，回丝许可必须与原生命中语义一致，不能仅凭 HP 差值判断；否则会再次出现伤害总量正确但部分玩家无法回丝的问题。

## HC 动态 Boss 血量规则

- `CoopMod` 默认 `BossHealthScaling = false`，参数 `BossExtraHealthPerPlayer = 0.6`，房主开房前确定。参数界面接受 `0–400%`，拒绝无效数值。
- `BossHealthScale.Multiplier` 使用 `M(N,p) = min(10, 1 + p + p² + … + p^(N−1))`，人数至多迭代 256；无有效额外人数时仍为 1 倍。默认两人 `1.6` 倍、三人 `1.96` 倍，参数 `80%` 时三人 `2.44` 倍。
- `CurrentBossHealthMultiplier` 按当前场景且最近在线状态未过期（HC 为 2 秒）的队员计数，排除个人返回、主动观战与观战返回。倒地和死亡观战按该实现仍计入，不能擅自改成只数站立玩家。重置或本人返回期间回到 1 倍。
- `BossDamageScaling` 在原生命中修正/护甲判定后缩放实际 HP 扣减；`BossDamageBudget` 计算 `damage / M + remainder`，取整后保存小数余量。倍率回到 1 倍时清余量。直接泛型/脚本终结伤害保留原生语义，副本不得在权威绝对 HP 快照之外再扣一次。
- 保留原生 HP、阶段阈值、复位与脚本击杀；人数变化影响后续伤害预算，不重建满血 Boss。适配到《丝之歌》时仍需逐个核对原生扣血入口、阶段与终局。

已在 [TODO](TODO.md#移植-hollowconnect-的动态-boss-血量待实现) 登记上述默认值、房间规则、人数口径、扣血预算与回丝联动。当前没有生产实现。

## 可复查材料

原始 CIL、完整字段引用和机器可读结论保留在 Git 忽略目录 `artifacts/independent-hit-20261201/`，包含 `Read-HitEvidence.ps1`、`health-manager-il.json`、`health-start-il.json`、`hero-silk-il.json`、`evasion-field-refs.json` 与 `audit-facts.json`。未把游戏二进制或完整游戏反编译源码放入 Git。
