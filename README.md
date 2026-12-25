# SilkConnect

《空洞骑士：丝之歌》（Hollow Knight: Silksong，含 Sea of Sorrow DLC）的协作联机模组。基于 [SSMP](https://github.com/Extremelyd1/SSMP) 传输、角色表现与聊天，提供房间访问同步、世界与 Boss 联机战斗、动态血量、灵活索敌、丝茧救援与主动观战、进度共享、皮肤与轻量特效同步，以及原生风格菜单与 Windows 一键安装包。

## 适配基线

| 项 | 说明 |
|---|---|
| 目标游戏版本 | 以 [scripts/game-target.json](scripts/game-target.json) 为准（当前：`Silksong 1.1.33502` / Steam build `27590378` / Unity `6000.0.61f1`） |
| 插件版本与协议 | 以 [SilkConnect.csproj](src/SilkConnect/SilkConnect.csproj) 与 [RoomPlugin.cs](src/SilkConnect/Room/RoomPlugin.cs) 为准（当前：`0.2.6` / 房间协议 `v76`，联机双方需保持相同版本） |
| 前置依赖 | BepInEx `5.4.22.0`（Windows x64）+ SSMP `0.3.1`（随一键安装包内置） |
| 开源协议 | GNU GPL v3.0（见 [LICENSE](LICENSE) 与 [docs/licenses/](docs/licenses/)） |

## 核心联机能力

- **Steam 联机大厅（待双账号实测）**：在标题菜单选择「局域网联机」下方的「Steam 联机」，可浏览公开大厅和好友房间，也可创建有密码的房间。房主进游戏后按 `F10` 打开大厅邀请好友。不用填 IP，原 IP 直连入口仍保留。见 [Steam 联机大厅](docs/STEAM-MULTIPLAYER.md)。

- **房间与菜单**：复用丝之歌原生菜单控件的「局域网联机」、`F8` 设置面板（房主规则开房后同步锁定）、皮肤管理器、开房前配置与进房选档摘要确认。
- **动态血量**：房主开房前可在 `F8` 设置或开房配置中分别开关 Boss 和普通敌人动态血量，并各自输入 0–400% 的加成。两项默认关闭，新配置的加成均为 60%。例如设为 Boss 60%、普通敌人 20%，同场双人时分别为 1.6 倍和 1.2 倍。升级旧配置时，`ExtraHealthPerPlayer` 保留给 Boss，新增的 `OrdinaryExtraHealthPerPlayer` 首次继承旧值，之后互不影响。联机双方须使用支持 `SilkConnectScaling v2` 的构建。
- **战斗与遭遇战**：普通世界敌人（含念珠/甲壳碎片同步掉落）、多波 `BattleScene` 与原生 Boss 的权威同步、迟入续接、动态血量（房主规则）、灵活索敌（房主规则）、Boss 伤害占比榜（`F1` 开关）及本机手柄振动隔离。
- **救援、观战与传送**：
  - 倒地**丝茧救援**与原生复活点避让、Boss 击败自动救起；原生**死亡茧**保持纯本地隔离（仅本地玩家可见并打破，不受队友技能或联机同步影响）。
  - 主动观战 `/watch <队友名>` 与退出观战 `/unwatch`。
  - 队友传送：按 `F3` 遵循随机序列依次传送在线队友（仅有一名队友时直接传送该队友），或使用 `/tp <队友名>` 指定传送，不改写个人复活点。
- **进度同步**：
  - 共享：唯一永久工具/道具、地图、钟道/管道/长椅、跳蚤、丝技能、基础纹章、关键能力（含 `StoryGateGuard` / `TimePasses` 护栏）、丝之心、可结算愿望任务，以及可由房主开关控制的 **Boss 与连战击败进度同步**（默认开启，自动排除记忆之心、结局与无斗篷抓捕等高危剧情战）。
  - 保留本地：原生死亡茧、念珠、甲壳碎片、升针、个人装备/开槽、纹章升级与额外槽、图钉/标记/羽毛笔、三选一 SilkShot 修复分支、章节/世界版本开关、记忆之心 Boss/连战、结局 Boss 与主线转幕。

## 安装与使用（玩家）

1. 从 [Releases](https://github.com/gengsha/SilkConnect/releases/latest) 下载对应版本的 `SilkConnect-<version>-windows.zip` 并**完整解压**（不要在压缩包内直接双击），同时关闭正在运行的游戏。
2. 双击运行「`一键安装.exe`」（或 `SilkConnectInstaller.exe`），按提示选择或自动识别 Steam 游戏目录即可完成安装（内置 BepInEx `5.4.22.0` 与 SSMP `0.3.1`）；卸载与恢复同样通过该程序一键完成。
3. 常用快捷键与聊天命令：
   - `F8`：打开 SilkConnect 设置面板（语言、房规、救援/观战、皮肤等）
   - `F3`：按随机序列传送到在线队友（可在 BepInEx 配置 `RandomTeleportKey` 中修改）
   - `F1`：开关本地 Boss 伤害排行面板（需房主开启排行开关；Configuration Manager 18.3 占用 `F1` 时改用 `F4`）
   - `/tp <队友名>`、`/watch <队友名>`、`/unwatch`、`/scopacity <0|25|50|75|100>`、`/sctools <on|off>`

## 构建、规则测试与实机调试（开发者）

- **环境要求**：.NET SDK、PowerShell 7（`pwsh`）、本地安装目标版本的《Hollow Knight: Silksong》与 BepInEx `5.4.22.0`（可通过 `SILKSONG_PATH` 环境变量或 `-GamePath` 指定游戏路径）。
- **统一构建与 11 套规则单测**：
  ```powershell
  pwsh -NoProfile -File scripts/SilkDebug.ps1 build
  ```
  默认检查 PowerShell 语法、构建 Release 插件与测试工具并运行全部 11 套规则套件（`ApiRules`、`ProgressRules`、`RescueRules`、`RoomRules`、`ScalingRules`、`SkinRules`、`SpectateRules`、`SteamRules`、`TargetingRules`、`UxRules`、`VisualRules`）。按需可用 `-RuleSuite` 筛选套件。
- **双机可见实机测试**：所有隔离实机测试使用 `test-runtime/Host`、`Guest`、`ThirdClient` 固定槽位，以**可见普通窗口（默认 `1280×720`）+ 进程内默认静音（聚焦窗口按 `F7` 单独切换声音）**运行；规范见 [双机玩法测试规范](docs/DUAL-CLIENT-GAMEPLAY-TESTING.md) 与 [测试运行环境](docs/TEST-RUNTIME.md)。
- **打包发布**：
  ```powershell
  pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Preflight -FailFast
  # 将路径替换为上一步通过的 report.json
  pwsh -NoProfile -File scripts/Package-Release.ps1 -Version 0.2.6 -Channel release -ComprehensiveReport "artifacts/comprehensive/<run>/report.json"
  ```
- **文档索引**：版本更新见 [CHANGELOG.md](CHANGELOG.md)，日常开发见 [开发说明](docs/DEVELOPMENT.md)，核心帧同步设计见 [FRAME-FIRST-SYNC.md](docs/technical/FRAME-FIRST-SYNC.md)。

## 开源许可与致谢

本项目基于 **GNU GPL v3.0** 协议开源（见 [LICENSE](LICENSE)）。

- **HollowConnect**（GPL-3.0-only，基线 `v0.3.3` · `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`）：参考并适配了动态血量、灵活索敌、队友地图标点、主动观战、丝茧救援、皮肤管理、队友视觉/交互及 Windows 一键安装器设计。
- **SSMP**（v0.3.1，[Extremelyd1/SSMP](https://github.com/Extremelyd1/SSMP)）：底层联机传输、角色同步与聊天框架（针对目标游戏版本做了死亡钩子兼容补丁）。
- **BepInEx**（MIT，v5.4.22.0）：Unity 插件加载框架。
- **Silksong.Archipelago**（MIT）：部分物品与进度数据参考。
