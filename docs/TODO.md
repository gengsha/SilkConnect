# SilkConnect 开发待办

> 当前运行目标以 [scripts/game-target.json](../scripts/game-target.json)（`Silksong 1.1.33404` / Steam build `27374781`）为准；早期 `1.0.30000` / 协议 10–65 的历史验证日志与交接记录已归档至 [docs/archive/](archive/README.md)。

## 近期已完成里程碑

- **Sea of Sorrow DLC（`1.1.33404`）全面适配**：场景/资产、DLC Boss（蓝天使、海藻海盗、巨鸥、海湾袭击等）、DLC 地图/工具/任务与全部 9 套单元测试规则（3,702 项断言）已对齐并全绿通过。
- **Boss 与连战击败进度同步（`0.1.8`，Protocol 70）**：新增 80 个 Boss / `BattleScene` 击败进度 ID（含 `LastJudgeGate` 统一纳入），配套房主联机规则开关 `SyncEncounterDefeats`（默认开启）、离场写入、第三幕隔离与 `StartAct3` 护栏。
- **联机手感与体验修补（Protocol 71）**：世界敌人念珠/甲壳碎片同步掉落、失落蕾丝阶段/终局音乐本机隔离、丝茧救援原生复活点判定优化、海湾蛤蜊上升气流本机穿梭、手柄振动限定本机。

## 后续待办

- 收集最新测试包在多玩家实机联机中的反馈，按需发布下一测试版（如 `0.1.9-test`）。
- 视需要逐步归档 `scripts/` 下早期一次性排查脚本（需先核对 `Test-Comprehensive.ps1` 与 MCP 白名单引用）。
- 清理本地不再需要的历史一次性隔离 profile 与旧版本解压 staging 目录（见 `scripts/Clean-DebugProfiles.ps1`）。
