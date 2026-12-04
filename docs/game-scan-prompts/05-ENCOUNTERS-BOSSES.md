# 05 · 遭遇战、阶段 Boss、战斗门与特殊事件扫描

你在 `E:/projects/SilkConnect`。先读根 `AGENTS.md`、本目录 `00-COMMON.md` 和最新 TODO。只做静态扫描，job-id 为 `05-encounters-bosses`。

## 要解决的问题

建立超出当前样本的战斗目录，为多控制器路由、晚入门控、阶段切换、跨房连战、战斗奖励和单场伤害榜边界提供原生证据。

## 已有入口

- `scripts/silksong_encounters.py`：`--game-path`、可重复 `--scene`、必需的 `--output`。该扫描器只枚举序列化 BattleScene，不代表全部战斗。
- `Combat/EncounterCatalog.cs`、`EncounterRuntime.cs`、`BattleEncounter.cs`、`EncounterLedger.cs`、`CombatCatalog.cs`、`SceneCombatLedger.cs`、`DamageRanking.cs`。
- 已有样本 `Song_04`、`Chapel_Wanderer`、Mossbone Mother，以及已登记但需继续验收的 `Library_02` 两个控制器。
- 历史静态计数是 590 个场景包、59 个 BattleScene 控制器，其中 45 个多波；必须重新测量覆盖范围。

## 机械扫描步骤

1. 先复用扫描器枚举当前序列化控制器；再独立从 FSM、Boss 管理脚本、动态生成和跨房流程发现非 BattleScene 候选。分别报告这两类覆盖率。
2. 对每个控制器记录全部波次、进入条件、推进阈值、敌人/道具/舞台道具身份、生成来源和结束信号。`remainingEnemyToEnd` 不一定为 0；不能把无 HealthManager 的舞台对象漏掉。
3. 定位入口 TransitionPoint、原生 Entry Detect/唤醒范围及 Collider2D 实际阻挡对象，连同门、活动墙和相机锁的事件发送者、接收者、FSM 状态、开关碰撞条件一起列出。
4. 特别处理同场多控制器：列出对象归属、共享门/信号、重复广播和阶段切换，不因场景名相同就合并为一场。
5. 为 Boss 区分中间阶段结束、换形/换体、最终胜利、原生死亡/离场、发奖和永久地形/交通变化。跨房连战记录上下房间控制器及原生转场，不把每次换场都认定为新 Boss。
6. 为需要本机挑战/交互的特殊事件列出请求者和接收者条件；不能只看到 CLOSE/OPEN 事件名就给出通用过滤结论。
7. 输出推荐实现顺序及少量待实机样本，优先 Library_02 多控制器、有实际奖励的普通场地、阶段 Boss、跨房连战、特殊挑战各一类。只列原生入场路线，不运行 Boss 测试。

## 每条记录字段

`encounter_key`、分类、场景/变体、控制器身份、波次和阈值、敌人身份、入口及可达路线、触发盒、门/碰撞/镜头对象、事件发送/接收关系、阶段与终局区分、持久完成字段、奖励引用、跨房续接、榜单边界候选、现有目录项、证据、未知项。

## 范围边界

你负责战斗生命周期、门的物理对象和终局信号；任务效果引用 `01-quests`，剧情前置引用 `06-story-gates`，奖励来源详表引用 `08-rewards-shops-crafting`。纯静态路径不是“玩家实际可通行”的验收。

## 输出

交付 `report.md`、`result.json`、`encounters.csv`、`gates.csv`。标出扫描器未覆盖的纯 FSM、动态对象、跨房和 Boss 项，不能只重交已有 59 控制器清单。
