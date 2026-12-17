# 体验与工具链增强四模块（`SilkConnect.Ux`）实现、溯源与验证记录（2026-12-01）

本记录描述 2026-12-01 时的四个独立模块：**① 多语言本地化 + 游戏内设置面板（`F8`）**、**② 聊天历史与命令/队友名 Tab 补全**、**③ 同房屏外队友方位箭头与跨房间队友位置提示**、**④ 本地诊断面板（`F9`）与紧急回椅（`Ctrl+Alt+F12`）**。

> 2026-12-08 更新：已移除左下角跨房间队友地点列表与对应设置，保留同场景屏外方向箭头。`/tp` 也不再检查已访问场景或安全落点；用户承担目标地点风险。

所有代码严格隔离在 `src/SilkConnect/Ux/*`、`tests/UxRules/*`、`scripts/Test-Ux.ps1` 与本文档内，采用独立 BepInEx 入口 `org.silkconnect.ux` 与无需服务端协议扩展的 `ClientAddon`（`SilkConnectUx`，`NeedsNetwork = false`），**未修改** `Combat/*`、`Room/*`、`Progress/*`、`Rescue/*`、`SilkConnect.TestHarness/*`、`SilkConnect.csproj`、`tests/RoomRules/*`、`docs/TODO.md`、`docs/COOP-VERIFICATION.md` 或仓库 `src/SilkConnect/bin|obj`。

## 目标运行环境与构建身份

- 游戏版本：`Hollow Knight: Silksong` `1.0.30000`（Steam build `22479045`）
- Unity 版本：`6000.0.50f1-uum-100966-branch1`
- 目标程序集：`Assembly-CSharp.dll`（SHA-256 `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`，MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- BepInEx：`5.4.22.0`
- SSMP：`0.3.1.0`（SHA-256 `AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8`，MVID `fe22fb50-e31d-4908-b219-74ddb9b086d0`）
- 实测插件构建（独立 scratch Release + `WITH_SSMP`）：`SilkConnect.dll` SHA-256 `FDE9353D3CF848845A601B582248EDEE96662D7A65794466116C5A4408E4904C`（MVID `b6e6a915-7508-4ce1-ad5a-b0767ec3c885`）
- 实测探针构建：`SilkConnect.TestHarness.dll` SHA-256 `5AA6A2A49F643F46A0176372E3CBDA6C918356300C46FBFE07783EEB7839B4E1`
- 严格模式独立编译检查（`TreatWarningsAsErrors=true`，无任何警告豁免，隔离 `obj`/`bin`）：
  - `Release`（非 SSMP）：**0 警告、0 错误**
  - `Release` + `WITH_SSMP`：**0 警告、0 错误**

## 设计溯源与许可记录

设计参考同级仓库 `E:/projects/hollowConnect`（基线 tag `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`），按《丝之歌》与 SSMP 0.3.1 原生接口重写适配；各源码文件顶部均保留版权与许可声明（HollowConnect 自有部分为 `GPL-3.0-only`，HKMP 上游聊天/命令部分为 `LGPL-2.1-or-later`）：

| SilkConnect 文件 | 参考 HC v0.3.3 来源 | 许可归属 |
| --- | --- | --- |
| [UxLocalization.cs](../src/SilkConnect/Ux/UxLocalization.cs)、[UxLocalizationRuntime.cs](../src/SilkConnect/Ux/UxLocalizationRuntime.cs) | `src/Shared/Translation.cs`、`Translations.tsv` | `GPL-3.0-only` |
| [SettingsModel.cs](../src/SilkConnect/Ux/SettingsModel.cs)、[SettingsOverlay.cs](../src/SilkConnect/Ux/SettingsOverlay.cs) | `src/HollowConnect/CoopMenu.cs`、`CoopMod.cs` | `GPL-3.0-only` |
| [ChatCompletionRules.cs](../src/SilkConnect/Ux/ChatCompletionRules.cs)、[ChatEnhancer.cs](../src/SilkConnect/Ux/ChatEnhancer.cs) | `src/HKMP/Ui/Component/ChatInputComponent.cs`、`ChatKeyboardField.cs`、`ClientCommandManager.cs` | `LGPL-2.1-or-later` / `GPL-3.0-only` |
| [LocatorRules.cs](../src/SilkConnect/Ux/LocatorRules.cs)、[TeammateLocatorOverlay.cs](../src/SilkConnect/Ux/TeammateLocatorOverlay.cs) | `src/HollowConnect.Core/Geometry.cs`、`src/HollowConnect/MapService.cs` | `GPL-3.0-only` |
| [DiagnosticsModel.cs](../src/SilkConnect/Ux/DiagnosticsModel.cs)、[DiagnosticsAndRecovery.cs](../src/SilkConnect/Ux/DiagnosticsAndRecovery.cs) | `src/HollowConnect.Core/DebugDiagnostics.cs`、`src/HollowConnect/CoopRuntime.cs`、`CoopDebugCommand.cs`、`EmergencyBenchRecovery.cs` | `GPL-3.0-only` |
| [UxPlugin.cs](../src/SilkConnect/Ux/UxPlugin.cs) | SilkConnect 独立插件入口与非网络 `ClientAddon` | `GPL-3.0-only` |

## 四大模块核心实现与《丝之歌》原生适配

1. **多语言本地化 + 游戏内设置面板（[UxLocalization.cs](../src/SilkConnect/Ux/UxLocalization.cs)、[UxLocalizationRuntime.cs](../src/SilkConnect/Ux/UxLocalizationRuntime.cs)、[SettingsModel.cs](../src/SilkConnect/Ux/SettingsModel.cs)、[SettingsOverlay.cs](../src/SilkConnect/Ux/SettingsOverlay.cs)）**
   - 内置简体中文 / English / 日本語词典与占位符模板引擎（不透明捕获玩家名、场景名、路径与错误码）；默认 `Auto` 跟随 `TeamCherry.Localization.Language.CurrentLanguage()`，并自动加载原生 `NotoSerifCJK` 字体。
   - `F8`（或聊天命令 `/scsettings [show|lang auto|lang zh|lang en|lang ja]`、暂停/主菜单右下角快捷按钮）打开设置面板，采用底部独立说明区避免行高溢出。
   - 通过 `Chainloader.PluginInfos` 动态发现并绑定 `org.silkconnect.ux`、`org.silkconnect.room`、`org.silkconnect.rescue` 共 **12 项配置**，无需修改既有插件；本机选项即时修改保存，房主联机规则在已连接/开房状态下自动锁定并提示原因。

2. **聊天历史与命令/队友名 Tab 补全（[ChatCompletionRules.cs](../src/SilkConnect/Ux/ChatCompletionRules.cs)、[ChatEnhancer.cs](../src/SilkConnect/Ux/ChatEnhancer.cs)）**
   - 仅挂载 `SSMP.Ui.Chat.ChatBox` 的 `CreateChatInput` / `OnChatSubmit` / `ShowChatInput` / `HideChatInput`，**刻意不触碰 `ChatInputComponent.<.ctor>b__4_0`**，与 [ChatComposition.cs](../src/SilkConnect/Room/ChatComposition.cs) 的 IME 组字补丁完全兼容。
   - 支持最多 100 条去重会话历史、`↑ / ↓` 切换并保留草稿、`/` 命令与子命令（`/schud`、`/screscue`、`/scdebug`、`/scsettings`）及 `/tp` 在线队友名（含空格自动加引号）的 `Tab` 循环补全，以及输入框行内半透明预览。

3. **同房屏外队友方位指示 + 跨房间队友位置提示（[LocatorRules.cs](../src/SilkConnect/Ux/LocatorRules.cs)、[TeammateLocatorOverlay.cs](../src/SilkConnect/Ux/TeammateLocatorOverlay.cs)）**
   - 同房屏外箭头按视口边缘投影（支持相机背面方向翻转与同侧多箭头垂直防重叠），沿用 `TeammateMapService.PeerColor` 同色系，显示方向箭头、姓名、救援状态标签与距离；同时结合 `SSMP` 容器坐标、`RoomClient.Teammates()` Presence 坐标与 `RescueClient.Peers` 坐标三级回退。
   - 跨房间队友列表锚定在左下角（避开左上血量/灵丝 HUD 与右上队友状态/伤害榜），调用原生 `GameMap.GetMapZoneFromSceneName` 与 `GameManager.GetFormattedMapZoneString` 显示本地化区域名与房间名；在菜单、暂停、转场、聊天、开地图与打开设置时自动隐藏。

4. **本地诊断面板（`F9`）+ 紧急回椅（`Ctrl+Alt+F12`）（[DiagnosticsModel.cs](../src/SilkConnect/Ux/DiagnosticsModel.cs)、[DiagnosticsAndRecovery.cs](../src/SilkConnect/Ux/DiagnosticsAndRecovery.cs)）**
   - `F9` / `/scdebug [show|export|recover confirm]` 提供只读状态快照、128 条有界事件环、7 类临时锁风险检测、自动脱敏（IP / 玩家名 / token）JSON 导出，以及不修改存档进度的两步受控临时状态恢复。
   - `Ctrl+Alt+F12` 紧急回椅绕过暂停/聊天门控，先断开联机并等待在途原生 `SceneLoad` 结束，清理残留协程与加载标记，通过 `EmergencyBenchTargetResolver` 依据 `blackThreadWorld`、`skullKingInvaded`、`skullKingBenchMended` 选择安全长椅（常态优先 `Bonetown / RestBench`，骷髅王破坏未修或第三幕回退至无条件免费的 `Bone_04 / RestBench`），调用原生 `PlayerData.ResetTempRespawn()` 并置 `nonLethalRespawnType = -1`，经原生 `GameManager.ReadyForRespawn(false)` 核验坐椅到位后再调用 `GameManager.SaveGame`，全程不触发死亡、不扣念珠。

## 实机联调中发现并修复的运行时差异

1. **BepInEx 5 `ConfigFile.TryGetEntry<T>` 泛型强转异常**：当键存在但实际配置项为枚举/整型而非 `bool` 时，BepInEx 5 会直接抛 `InvalidCastException` 而非返回 `false`。已改为通过 `IDictionary<ConfigDefinition, ConfigEntryBase>.TryGetValue` 进行非泛型查找，12 项跨插件配置全部稳定绑定。
2. **SSMP 0.3.1 `AlreadyInScene` 后进场景容器缺失**：当后进房玩家进入已有队友的房间时，SSMP 0.3.1 可能日志告警 `Could not find player data for player '1' entering scene` 导致 `PlayerContainer` 缺失。已将 `RoomClient.Teammates()` 的实时 `PresencePacket` 坐标与 `RescueClient.Peers` 纳入同房屏外定位回退链，双端实测均稳定输出准确方向箭头。
3. **《丝之歌》`HeroController.Respawn` 的 `tempRespawnType == 0` 跳过坐椅分支**：通过 `Read-GameIL` 核对 `HeroController/<Respawn>d__983::MoveNext` 与 `PlayerData.ResetTempRespawn()`，发现《丝之歌》中若 `tempRespawnType == 0` 会在 `IL_02ca` 跳过整个坐上长椅逻辑，原生清除方法是将 `tempRespawnType` 置为 `-1`（`nonLethalRespawnType` 同为 `-1`），且长椅静坐期在 `Resting` 与 `Idle Anim` 间切换。改用原生 `pd.ResetTempRespawn()` 后，客机 4.1 秒内准确坐上 `Bonetown / RestBench` 并完成原生保存。

## 验证结果

### 1. 纯规则单元测试（零回归）

- `dotnet run --project tests/UxRules/UxRules.csproj -c Release`：**159 项断言全部通过**（覆盖多语言目录完整度/占位符/多行、12 项设置唯一性与联机锁定、聊天历史与草稿恢复、命令/子命令/空格引号队友名 Tab 补全与预览、屏外投影/背面翻转/防重叠、跨房排序与溢出、事件环、风险检测、脱敏 JSON 与安全长椅目标解析）。
- `dotnet run --project tests/RescueRules/RescueRules.csproj -c Release`：**70 项断言全部通过**。
- `dotnet run --project tests/ProgressRules/ProgressRules.csproj -c Release`：**340 项断言全部通过**。
- `scripts/Test-ScriptSyntax.ps1 -Path scripts/Test-Ux.ps1`：**PowerShell syntax OK**。

### 2. 隔离双端实机联机回归（`scripts/Test-Ux.ps1`）

- 测试脚本：[Test-Ux.ps1](../scripts/Test-Ux.ps1)
- 运行证据：[report.json](../artifacts/ux/20261201-203554-918-3e3a6389/report.json)（`status = "passed"`，端口 `59580`，隔离档位 `ux-a` 槽 1 与 `ux-b` 槽 2，隐藏窗口且静音）
- 归档日志：[host-bepinex.log](../artifacts/ux/20261201-203554-918-3e3a6389/host-bepinex.log)、[guest-bepinex.log](../artifacts/ux/20261201-203554-918-3e3a6389/guest-bepinex.log)、[guest-diagnostic.json](../artifacts/ux/20261201-203554-918-3e3a6389/guest-diagnostic.json)（双端 `SilkConnect UX` 警告与错误均为 `0`）

通过的 4 组实机用例：

1. **Case 1 — 本地化与设置面板**：客机打开设置面板绑定全部 `bound=12` 项；联机态修改房主项 `rescue.limit` 被拦截（`ok=False err=locked-while-connected label=不限（已锁定）`）；`/scsettings lang en / ja / zh` 实时生效（`On` / `オン` / `开启`）；联机态修改跨插件本机项 `room.teammateStatus` 成功写入并生效。
2. **Case 2 — 聊天历史与 Tab 补全**：记录 2 条历史后输入草稿 `my draft`，`↑/↑/↓/↓` 依次回到 `/schud on` -> `hello world` -> `/schud on` -> `my draft`；输入 `/scde` 预览 `bug `、`Tab` 补全为 `/scdebug ` 且继续预览 `export`；输入 `/tp SilkH` 预览 `ost`、`Tab` 补全为真实在线队友 `/tp SilkHost`；`/schud o` 连续 `Tab` 在 `/schud off` 与 `/schud on` 间循环。
3. **Case 3 — 跨房间与同房屏外定位**：房主在 `Tut_02`、客机在 `Tut_01` 时双端均显示 `offscreen=0, crossRoom=1`（分别为 `SilkGuest:Tut_01` 与 `SilkHost:Tut_02`）；房主转场至 `Tut_01/right1` 与客机（`Tut_01/left1`）同房分处两端后，双端均切换为 `crossRoom=0, offscreen=1` 且方向精确相对（房主 `◀ 1@112,291`，客机 `▶ 0@1168,441`）。
4. **Case 4 — 诊断导出、临时锁恢复与紧急回椅**：`/scdebug show` 正常开关面板；诊断 JSON 导出落盘并通过结构校验（`scene=Tut_01, connected=True, hasTransientLockRisk=False`）；注入控制锁与受击盒禁用后识别 `hero-control-lock,hero-box-left-inactive`，执行受控恢复后风险归零且 `canInput=True`；触发紧急回椅后客机断开联机，4.1 秒内原生抵达 `Bonetown / RestBench`（`atBench=True, saved=True, tempRespawnScene=""`），念珠 `123` 完整保留，房主留在 `Tut_01` 未受任何影响。

## 未验证边界（留待后续人工/全套回归）

- 可见窗口下的实体按键交互（`F8`、`F9`、`Ctrl+Alt+F12`、物理键盘 `↑/↓/Tab` 与暂停菜单右下角按钮）与 UI 视觉排版复查；
- 离线态经游戏内界面直接修改房主规则并重新开房的交互链路（纯规则单测已覆盖）；
- 骷髅王入侵未修复（`skullKingInvaded=true, skullKingBenchMended=false`）及第三幕（`blackThreadWorld=true`）存档触发紧急回椅后落位至 `Bone_04 / RestBench` 的实机回归（纯规则与场景资产已核验）。
