# SilkConnect

《空洞骑士：丝之歌》的协作联机模组。本机双人房间使用 SSMP 传输、角色表现和聊天。SilkConnect 跟踪成员连接代数和场景访问。

## 本机开发入口

| 资料 | 路径 |
|---|---|
| Windows Steam 安装 | `E:\SteamLibrary\steamapps\common\Hollow Knight Silksong` |
| HollowConnect 参考仓库 | `E:\projects\hollowConnect` |
| Legacy 0.3.3 源码基线 | `v0.3.3` · `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` |
| 迁移交接 | [Legacy 0.3.3 → 丝之歌联机](../hollowConnect/docs/technical/SILKSONG-COOP-PORT.md) |

Steam 安装已具备 BepInEx 5.4.22.0 和 Unity 6000.0.50 的运行记录。开发构建可从游戏目录解析本机引用。实机调试使用独立启动环境和测试档位。闭源旧插件及专用配置已移到 Steam 安装目录旁的备份。

当前开发候选使用协议 56，包含紧凑的敌人恢复状态和远端玩家动画。房间、进度、战斗及救援仍在进行双端回归。协议 45 的候选和专项记录见 [历史收尾交接](docs/PRE-INTEGRATION-20261202.md)。Boss 测试使用隔离档及原生场景入口。

## 原生菜单测试版

历史测试包 `0.1.0-test` 已打包到 `artifacts/releases/SilkConnect-0.1.0-test-windows.zip`。两端均使用协议 45，适配 Steam 版 `1.0.30000`（build `22479045`）。主菜单的「局域网联机」、游戏「选项」中的 SilkConnect 设置、皮肤管理器、开房前配置和加入确认复用丝之歌原生菜单控件。

`Test-NativeUi.ps1` 检查菜单导航并保留实机截图。该包的 UI 定向门禁为 `artifacts/comprehensive/run-20261202-204255-918-d5e85afc/report.json`（预检、联机 UX、皮肤管理器）。同构建的真实选档回归见 `artifacts/save-join/20261202-203732-560/report.json`，正常局域网入口的确认截图见 `artifacts/native-ui-check/real-lan-join.png`。

## 双端联机调试

`Build.ps1 -WithSSMP` 构建联机版。`Test-Room.ps1` 用两个隔离档验证房间、聊天、原生转场和重连。`Test-Combat.ps1` 验证普通敌人的原生扣血、迟入和权威交接，加 `-Gloomfly` 可验证原生茧孵化，配合 `-Retirement` 可验证退役和旧消息处理。`Test-Projectiles.ps1` 验证池化弹丸的伤害、实例复用、权威交接和旧消息处理。加 `-NativeTrajectory` 可让弹丸沿原生弹道飞行并验证实际物理回调。主房间协议 56 需要两端同时更新。游戏构建不受支持或战斗初始化失败时，客户端会提示原因，且无法登记 SilkConnect 场景访问或担任战斗权威。房间默认接受客机提交的共享进度。房主可以在 BepInEx 配置的 `[Cooperation]` 下设置 `TrustGuestProgress = false` 来限制客机上报。旧版配置若已写入 `false`，可将其改为 `true` 以使用新版默认行为。披风与针技仅共享资格，能力由各存档的原生流程授予。`Test-Progress.ps1` 验证按来源记账和按档保存。`Test-Fragments.ps1` 验证固定碎片并集、合成、原生提示和重启回读。`Test-SaveJoin.ps1` 验证客机选档确认。`Test-MossboneMother.ps1` 验证 Boss 开场、权威交接和原生退出。`Test-Room.ps1 -Hud -Pose` 通过隐藏、无声的实例验证队友状态、HUD 显示条件、位置和朝向。复现步骤、运行记录和移植阶段见 [联机移植验收](docs/COOP-VERIFICATION.md)。

## 静默房间调试

使用 [Test-DebugRoom.ps1](scripts/Test-DebugRoom.ps1) 一键启动隐藏、静音的隔离副本，读档、按指定房间和入口转场、截图并退出。默认安装并调用 QuickWarp。传入 `-StateFile` 可用 DebugMod 和游戏原生接口携带钥匙、能力、任务进度、资源及纹章装备进房。可直接使用 [状态样例](examples/debug-room-state.json)，参数、上游来源和实测记录见 [开发说明](docs/DEVELOPMENT.md)。

日常构建与规则统一入口：`./scripts/SilkDebug.ps1 build` 默认执行全部九套规则。按范围使用 `-RuleSuite RoomRules,TargetingRules`；`-RuleFilter` 仅用于 RoomRules 的局部组。`-NoRules` 会明确标记规则为 skipped，规则数量不代表玩法覆盖率。详见 [开发说明](docs/DEVELOPMENT.md)。
