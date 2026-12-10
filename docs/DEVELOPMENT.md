# 静默房间调试

2026-12-02：当前主房间协议为 **45**，以 `src/SilkConnect/Room/RoomPlugin.cs` 为准。收尾已完成，可启动综合测试。候选构建和准确验证范围见 [收尾交接](PRE-INTEGRATION-20261202.md)。本文带日期的旧结果仅属于其原构建；不据此宣称当前 DLL 全游戏通过。

战斗协议 28 的当前实现、扫描来源、原生攻击回丝探针和实机范围见
[2026-12-01 实施记录](COMBAT-IMPLEMENTATION-20261201.md)。定向复跑普通敌人与回丝使用
`scripts/Test-HitSilk.ps1`，只对隔离测试档运行；双方使用相同 Release 插件身份。

在 Windows 上运行 [Test-DebugRoom.ps1](../scripts/Test-DebugRoom.ps1)。脚本从本机 Steam 安装准备离线测试副本，等待标题菜单，读档，按场景名和入口名转场，保存 PNG，然后退出。默认从锁定版本的 QuickWarp 发行包安装转场插件。传入 `-Native` 可直接用游戏的 `GameManager.BeginSceneTransition`。

```powershell
& E:/projects/SilkConnect/scripts/Test-DebugRoom.ps1 `
    -Profile warp-smoke -Slot 1 -FromScene Tut_01 -Scene Tut_02 -Gate right1
```

- 首次运行加 `-NewGame`，使用空档位。等原生开场结束后，脚本会先保存测试档以供下次复用。已有的档位用 `-Load`，或直接运行上面的命令。
- `-FromScene` 核对起点。到达后再核对活动场景、角色实际使用的入口对象和档位。结果 `arrived` 包含角色坐标。`-SettleSeconds` 可在到达后增加截图前的等待时间。
- 每个 Profile 使用独立的游戏副本和存档目录。启动时会校验运行版本和游戏报告的存档目录。游戏副本、上游插件和运行记录保存在 Git 忽略的 `artifacts` 目录下。存档实际位置见 `run.json` 的 `storage`。
- 测试模式默认打开**可见普通窗口**（默认 `1280x720`），不再隐藏窗口、不再传 Unity `-noaudio`；改为进程内默认将 `AudioListener.volume` 设为 `0` 静音，用户点击聚焦任意测试窗口后按 **`F7`** 可仅对该窗口开关实时声音（未聚焦的同机窗口保持静音）。`DebugWarp` 在转场、重置会话和应用 `bindCutscenePlayed=true` 时会清零 `Tut_01` 开场残留的 `CameraBlurPlane` 模糊与 FOV 偏移，确保画面清晰。截图依赖图形设备，RPC 截图按当前窗口分辨率从游戏相机渲染到纹理并回读，遇到纯色图会返回 `blankCapture`。画面包含场景相机与 SilkConnect 的队友状态和榜单 Canvas。
- 针对 Boss 的复现按 `AGENTS.md` 使用符合进度条件的测试档和原生入口。通用房间跳转只验证场景和入口，到达日志不能证明 Boss 的开场触发或战斗进度。

## 携带状态进房间

`-StateFile` 会为隔离副本安装 DebugMod。脚本读档后应用 JSON，进房后再回读同一组字段。字段不符会中止测试并归档差异。日常调试可用默认 QuickWarp，Boss 开场测试使用具备剧情前置条件的测试档和 `-Native`。

```powershell
& E:/projects/SilkConnect/scripts/Test-DebugRoom.ps1 `
    -Profile warp-smoke -Slot 2 -FromScene Tut_01 -Scene Tut_02 -Gate right2 `
    -Native -StateFile E:/projects/SilkConnect/examples/debug-room-state.json -ProbeAbilities
```

全新 Profile 在空档位加 `-NewGame`。脚本会在应用配置前保存初始测试档。游戏的原生自动保存可能写入该隔离档，`-Save` 可显式保存当前状态。

| JSON 字段 | 用法 |
|---|---|
| `abilities` | 按名称设为 `true` 或 `false`。支持 Clawline（飞针）、Faydown Cloak（二段跳）、Swift Step、Drifter's Cloak、Cling Grip、Silk Soar、Needolin、Beastling Call、Elegy of the Deep、Needle Strike、Hunter's Journal、Quill。启用 Beastling Call 或 Elegy 会一并启用 Needolin。 |
| `silkSkills` | 解锁 Silkspear、Thread Storm、Cross Stitch、Sharpdart、Rune Rage、Pale Nails。要使用其中一项，在纹章的 `Skill` 槽配上相应工具 ID，例如 `Silk Spear`。 |
| `keys` | Simple Key、Architect's Key、Bellhome Key、Craw Summons、Diving Bell Key、Surgeon's Key、White Key、Key of the Indolent、Key of the Heretic、Key of the Apostate。Simple Key 可指定多把，其余各 `1`。三把监牢钥匙各有独立进度位，共用一个库存条目。其他资产可以通过 `collectables` 发放，例如 `Dock Demo Key`。 |
| `unlockCrests`、`crest` | 批量解锁或指定当前纹章 `id`。按零起始索引用 `openSlots` 开孔，或用 `openSlotCount` 指定相对默认布局的额外开孔总数。降低孔数需要读更早的测试档。`tools` 按索引填写工具 ID，`vesticrest` 支持 `Blue`、`Yellow`。空字符串清空该槽，省略的槽沿用档内装备。 |
| `tools`、`collectables`、`relics`、`materium` | 按原生 ID 解锁工具、发放收集品、遗物和素材。收集品和钥匙数量是持有下限，重复应用不会累加。样例含记忆锁、工艺金属、苍白油、灵浆腺、铃铛零件和任务材料。 |
| `quests`、`fillActiveQuestItems` | 任务可设为 `unseen`、`seen`、`accepted` 或 `completed`。完成使用游戏的 `SilentlyComplete()`，可能一并完成前置任务。`fillActiveQuestItems: true` 使用 DebugMod 补当前活动任务中可收集的材料。 |
| `stats` | `masks` 最大面具、`health` 当前血量、`extraSilk` 基础 9 格之外的容量、`silk` 当前灵丝、`maskShards` 面具碎片、`spoolFragments` 线轴碎片、`silkHearts` 丝心。另有 `rosaries`、`shellShards`、`needleUpgrades`、`toolPouchUpgrades`、`toolKitUpgrades`。 |
| `craftTools`、`toolAmmo` | 补满已装备的计数工具，或单独指定工具的弹药数。指定数值优先，补弹保留配置的甲壳碎片。 |
| `cheats` | `invincible`、`infiniteHealth`、`infiniteSilk`、`infiniteTools`、`infiniteJump`、`freeEquip`。动作探针需要关闭 `infiniteJump`。 |
| `playerFlags`、`sceneBools`、`sceneInts` | 设置原生 `PlayerData` 布尔字段，或按场景名和游戏持久化 ID 设置布尔与整数。 |

`-ProbeAbilities` 在截图后送入原生输入，归档二段跳事件、飞针状态和横向位移。选择有安全落脚点和跳跃净空的入口。

## 分步命令

`Start-Debug.ps1` 默认启动**可见、默认静音（聚焦按 `F7` 开关声音）、清晰分辨率（默认 `1280x720`）**的隔离测试窗口，`-Visible` / `-Silent` / `-RoomTest` 可自由组合。`Test-Song04.ps1` 为两端构建一次 Release，再用 `-PrebuiltPluginSha256` 启动。启动器校验复制前后的插件 SHA-256，并在 `run.json` 写入 `startedUtc`、`readyUtc`、`windowVisibleAtStartup`、`audioMutedAtStartup` 和 `audioToggleKey`。单独启动默认仍执行构建。

```powershell
$run = 'E:/projects/SilkConnect/scripts/Start-Debug.ps1'
$debug = 'E:/projects/SilkConnect/scripts/Invoke-DebugWarp.ps1'
& $run -Profile warp-smoke -Configuration Release -Silent -QuickWarp
& $debug -Profile warp-smoke -Load -Slot 1
& $debug -Profile warp-smoke -ListGates -Scene Tut_02
& $debug -Profile warp-smoke -Scene Tut_02 -Gate right1 -FromScene Tut_01 -Slot 1
& $debug -Profile warp-smoke -Screenshot
& $debug -Profile warp-smoke -Quit
```

`Invoke-DebugWarp.ps1` 也支持 `-NewGame -Slot <档位>` 与 `-Save`。命令和应答通过隔离副本中的本地文件交换。传送到当前所在场景会返回 `alreadyInScene`。若要在同一场景测不同入口，可以先退出并重新读起点档，再传入另一个入口。

用 `Start-Debug.ps1 -Silent -DebugMod -QuickWarp` 启动并读档后，可以列出场景和资产 ID、查看库存，或在同一次运行里单独应用和回读配置。

```powershell
& $debug -Profile warp-smoke -Slot 2 -Catalog
& $debug -Profile warp-smoke -Slot 2 -Inventory
& $debug -Profile warp-smoke -Slot 2 -StateFile E:/projects/SilkConnect/examples/debug-room-state.json
& $debug -Profile warp-smoke -Slot 2 -VerifyState
```

## AI 调试总入口、Loopback RPC 与故障诊断

调试探针与驱动已从生产 `SilkConnect.dll` 拆分为独立的 `SilkConnect.TestHarness.dll`（仅在测试启动时部署到隔离 Profile）。核心目标哈希与上游插件校验值集中在 [game-target.json](../scripts/game-target.json)。

- **磁盘与性能**：[Start-Debug.ps1](../scripts/Start-Debug.ps1) 在同卷 NTFS 上自动对只读 `StreamingAssets` 建立硬链接（单 Profile 从 ~7.8 GB 降至 ~80 MB），隔离测试模式同时设置 `QualitySettings.vSyncCount = 0` 与 `Application.targetFrameRate = 60` 防止双端可见运行抢占 GPU，且默认静音（聚焦窗口按 `F7` 切换声音）。可用 [Clean-DebugProfiles.ps1](../scripts/Clean-DebugProfiles.ps1) 查看或按 `GameCopies` / `OldRuns` / `Full` 模式安全回收空间。
- **Loopback HTTP JSON-RPC**：测试插件在 `127.0.0.1:0` 暴露带 `X-SilkConnect-Run` 令牌校验的本机 RPC，启动时把 `run`、`rpcPort` 和 `eventLog` 写入 `run.json`。`ProbePlugin` 每帧轮询命令队列，[Invoke-DebugWarp.ps1](../scripts/Invoke-DebugWarp.ps1) 自动优先走 HTTP RPC（支持 `-Label`、`-NoArchive`、`-InputRouteFile`、`-ResetSession`），也可通过 [Invoke-DebugRpc.ps1](../scripts/Invoke-DebugRpc.ps1) 直接调用通用原语：
  - `debug.capabilities`：自描述运行时信息、插件版本与全部 RPC Schema。
  - `scene.query`：按路径、名称正则、组件列表（`HealthManager`、`PlayMakerFSM`、`Collider2D`、`TransitionPoint`、`BattleScene` 等）、任意 `PlayerData` 字段与场景持久标记通用查询。
  - `fsm.act`：通用驱动指定对象 FSM（`sendEvent` / `setState` / `getVars` / `setBool` / `setInt` / `pickupInstant` / `setActive`）。
  - `wait.until`：在游戏主循环内按帧等待条件达成，减少外部轮询与磁盘文件堆积。
  - `input.route`：按步驱动原生 `InControl.HeroActions`（含 `Attack`/`Cast`/`QuickCast` 与 `stopWhen` 提前终止）。
  - `fault.inject` / `fault.clear` / `fault.status`：通用 `SaveGame` 故障注入（`failOnce` / `failAlways` / `delayMs` / `hold` / `release`）与 SSMP 网络包故障注入（`drop` / `delayMs` / `duplicate` / `capture` / `replay`）。
  - `session.reset`：原子释放活动探针、清空故障注入与临时无敌、断网停服并退回标题界面。
- **UTC 时间线与自动失败诊断包**：所有 `[probe]`/`[room]`/`[encounter]`/`[progress]` 日志均附带高精度 UTC 毫秒时间，并同步写入 `<runDir>/events.jsonl`。[Test-RoomSuite.ps1](../scripts/Test-RoomSuite.ps1) 默认使用 `artifacts/fixtures/` 下的固化夹具、`-Port 0` 自动分配空闲端口、支持 `-Tag smoke|room|progress|combat|all`，并在任何用例失败时自动导出 `failure-bundle.json`（含双端按 UTC 归并的 `merged-timeline.jsonl`、异常日志扫描、`failureKind` 分类、现场快照与补拍截图）。
- **静态查询增强**：[Read-GameIL.ps1](../scripts/Read-GameIL.ps1) 新增 `-Callers`、`-FieldRefs`、`-Decompile`（自动探测 `ilspycmd`）与 `-Json`；[silksong_assets.py](../scripts/silksong_assets.py) 新增 `--find-name`/`--find-script`/`--find-fsm`/`--find-flag` 及跨场景 SQLite 索引（`--build-index` / `--query-index`）；[Find-Source.ps1](../scripts/Find-Source.ps1) 在缺少 `rg` 时自动回退到 PowerShell 搜索。
- **统一 CLI 与本机 MCP**：可用 [SilkDebug.ps1](../scripts/SilkDebug.ps1)（全命令固定输出紧凑 JSON）或零依赖的本机 stdio MCP 服务 [silkconnect_mcp.py](../scripts/silkconnect_mcp.py) 驱动构建、规则仿真、常驻会话、RPC、套件和静态查询：

```powershell
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 build
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 suite -Tag smoke -KeepRunning
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 rpc -Profile p22-song04-a -Method debug.capabilities
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 static-il -FieldRefs hasSuperJump -Limit 10
& E:/projects/SilkConnect/scripts/SilkDebug.ps1 profiles -CleanMode Status
```

## AI 常驻双端回归

```powershell
& E:/projects/SilkConnect/scripts/Test-RoomSuite.ps1 -KeepRunning
& E:/projects/SilkConnect/scripts/Test-RoomSuite.ps1 -ReuseClients -Case Song04,Flea
```

默认顺序为 `Wanderer,Song04,Flea`。冷启动并行打开两个可见、默认静音（聚焦窗口按 `F7` 切换声音）的隔离客户端并加载同一份 Release。复用时校验进程、可见窗口、构建 SHA-256 和隔离目录。每个用例以本机原生退标题、恢复夹具、读档、建立新房间开始。可用 `-HostFixture` 和 `-GuestFixture` 换成显式夹具。批次开始时冻结两份夹具，并在 `suite.json` 记录 SHA-256。

标准输出是一行 JSON，含状态、耗时、两个 PID、用例结果和 `evidence`。失败时先从 `evidence` 找该用例的日志和探针文件。单项失败后仍尝试运行后续用例，`-FailFast` 可停在第一项失败。进程退出码非零表示本批存在失败。

`-ReuseClients` 保留进程。冷启动默认在套件后退出两端，成功且使用 `-KeepRunning` 时两端继续运行。`Invoke-DebugWarp.ps1 -Profile <profile> -TestStatus` 可查询连接和场景状态，`-Quit` 可正常结束对应测试客户端。脚本和测试数据修改可在下一批直接应用。已经加载的插件 DLL 需要通过一次新启动来验证新构建。

## PowerShell 开发命令

给 `Find-Source.ps1` 传目录或实际文件路径，以 `-Glob '*.cs','*.csproj'` 筛选文件。搜索无匹配时返回空结果和退出码 0。无效路径、正则错误和其他真实失败仍报告错误。使用 `Read-JsonLines.ps1` 逐行解码 JSON Lines，保留每行的数组边界，坏记录会报告路径和行号。

```powershell
& ./scripts/Find-Source.ps1 'Bellway|Bench' src/SilkConnect -Glob '*.cs'
& ./scripts/Read-GameIL.ps1 BellBench Open,Opened -Verbose
& ./scripts/Test-DevTools.ps1 -WithGameAssets
```

`Read-GameIL.ps1` 直接检查所选 Steam 安装中的游戏程序集。`-SignaturesOnly` 只列签名，`-Verbose` 会显示程序集 MVID。多步探针保存为脚本，PowerShell 脚本先过 `Test-ScriptSyntax.ps1` 再执行。

构建、下载和隔离复制通过 `Invoke-DevTool.ps1` 检查子进程退出码。用 `-Arguments` 传参数数组。已接受的退出码（例如 Robocopy 的 0–7）在调用层统一返回 0。`Test-DevTools.ps1 -WithGameAssets` 在 PowerShell 7.6.9 和 Windows PowerShell 5.1 均通过。覆盖 34 个脚本的语法、无匹配和真实搜索错误、Robocopy、JSON Lines、带空格的工作目录，以及空参数、引号、反斜杠和百分号原样传递。测试还核对成功命令的诊断不会混入标准输出，以及下游提早结束时会清理直接启动的工具进程。另外检查本机程序集的 `BellBench.Open/Opened`、`Bone_01c` 的收费机 FSM 及无效对象 ID 的错误退出码。

隔离客户端正常退出后，`Invoke-DebugWarp.ps1 -Quit` 在 `run.json` 记录 `exitCode` 和 `exitedUtc`。`p21-tools-smoke` 的运行 `20261130-120132-841-5ec70861` 使用 Windows PowerShell 5.1 验证了 Release 构建、插件到达标题菜单、隔离存储、隐藏窗口、静音和退出码 0。

## 静态检查本机游戏资源

可选反编译工具用 `Get-OptionalTool.ps1` 查询。只有 `Available` 为真时才执行 `Path` 指向的程序。找不到工具时返回 `Available = False`，批量检查可以继续执行。

```powershell
$tool = & .\scripts\Get-OptionalTool.ps1 ilspycmd
$tool
python .\scripts\silksong_assets.py Dock_12 --object-id 3106 --object-id 3255
$probeArgs = @('./scripts/silksong_assets.py', 'Bone_01c', '--object-id', '5110', '--typetree')
$scene = & ./scripts/Invoke-DevTool.ps1 -Tool python -Arguments $probeArgs | ConvertFrom-Json
$scene.objects[0].data.fsm.name
```

场景命令使用 UnityPy。已验证的版本为 `1.25.4`，缺少时可用 `python -m pip install UnityPy==1.25.4` 安装。游戏目录按 `--game-path`、`SILKSONG_PATH`、项目默认 Steam 路径的顺序取值。脚本从同一安装的 `globalgamemanagers` 读取 Unity 版本，在资源包缺少版本时自动使用该值。省略 `--object-id` 时列出对象类型和数量。使用 `--typetree` 输出单份 JSON，需指定至少一个对象 ID。较复杂的 Python 探针也可以从 `scripts.silksong_assets` 导入 `open_scene_bundle`，在 `with open_scene_bundle("Dock_12") as (bundle, unity_version):` 内读取对象和类型树。

`python E:/projects/SilkConnect/scripts/silksong_pickups.py --output E:/projects/SilkConnect/artifacts/pickup-scan-22479045.json` 扫描所选 Steam 安装中的场景，输出 `CollectableItemPickup` 的遍历路径、道具资产和原生持久标记。协议 12 的固定来源来自 Steam build `22479045` 的 590 个场景，采用可持久化且无额外任务回调的拾取。本次目录增补以游戏资产为依据。

## 上游来源

- [hk-speedrunning/Silksong.QuickWarp v1.1.2](https://github.com/hk-speedrunning/Silksong.QuickWarp/releases/tag/v1.1.2)，标签提交 `a3922c4f62bbfe931b99e37f00e9bf7c044beee0`，MIT，© 2025 Hollow Knight Speedrunning Community。使用上游发行的 `QuickWarp.dll`，在游戏进程内部调用 `QuickWarp.Warp.TryWarp(sceneName, transitionName)`。下载脚本固定了发行包和 DLL 的 SHA-256。
- 实际安装 DebugMod `v1.2.1`，提交 `7a1284158799f80fad574300d5c73bc833571501`，MIT，© 2025 Debug Mod Authors。发行包附带 Silksong.Modlist `0.3.1`。安装脚本核验归档和插件文件的 SHA-256。通过上游插件调用能力开关、面具和灵丝容量操作、HUD 刷新及任务物品补给。[DebugMod 发行包](https://github.com/hk-speedrunning/Silksong.DebugMod/releases/tag/v1.2.1) · [Silksong.Modlist](https://github.com/silksong-modding/Silksong.Modlist)
- ItemChanger.Silksong 提交 `04609c20bb4601078ccea75b8aad7f21e17ac916`，LGPL-2.1，用于核对游戏 ID、原生 API，以及协议 14 丝技能和基础纹章的场景定位。协议 17 也核对了 `RawData/BaseLocationList/SkillsAbilitiesCrests.cs`、`RawData/BaseLanguageStrings/Abilities.cs` 和 `RawData/BaseAtlasSprites/Abilities.cs` 中的疾风步与蛛攀术定位和资产名。共享调用和记录逻辑由本项目实现。[ItemChanger.Silksong 源码](https://github.com/homothetyhk/ItemChanger.Silksong/tree/04609c20bb4601078ccea75b8aad7f21e17ac916)
- `NativeInventoryAtlas.cs`（原 `FragmentPopup.cs`）的 Addressables 图集位置查找参考并改写了 Silksong Archipelago Randomizer `src/SilksongRandomizer/BellhomeItems.cs` 中的 `LoadIcons`。提交 `dae86f93274557572f5c3961bfdbfff67705616c`，MIT，© 2026 Moriko。游戏图集和本地化字符串均由本机安装在运行时提供。[MIT 许可](licenses/SILKSONG-ARCHIPELAGO-MIT.txt)
- [18217265596/silksong-tas](https://github.com/18217265596/silksong-tas/tree/532039453e65612b06bcaf69e8a83f89fd20c8c7) 的本地命令和原生读档作为参考。HollowConnect `v0.3.3` 的 `tests/Smoke/Run-Two.ps1` 和 `Probe.cs` 提供隔离运行及进程内静音的设计参考。SilkConnect 的启动和命令代码独立实现。

- 协议 19 的 `ShopMapProgress.cs` 和 `ProgressRuntime.cs` 参考 HollowConnect `v0.3.3` 的 `src/HollowConnect/MapPurchaseService.cs`（`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，该提交作者 `gengsha`，上游项目 GPL-3.0-only）。参考范围为将免付费用限定于同源购买并保留原生收尾的设计。SilkConnect 针对自身 `ShopItem.SetPurchased`、本机保存门控和回调队列独立实现。

- 协议 20 钟道站参考 HollowConnect `v0.3.3` 提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` 的 `src/HollowConnect.Core/StagStations.cs`、`src/HollowConnect/StagTravel.cs` 和 `src/HollowConnect/MapPurchaseService.cs`。提交作者为 `gengsha`，上游 HC 自有代码采用 GPL-3.0-only。参考范围是逐站所有权、保持玩家各自的旅行权限和状态，以及让原生确认正常收尾。收费机和原生确认回调由本项目独立实现，协议 21 中归入 `FacilityProgress.cs`。长椅沿用同一确认匹配逻辑，持久化和启用行为依据本机 `BellBench` 与收费机资产独立实现。

- 协议 22 的 `Song_04` 入场和结算参考 HollowConnect `v0.3.3` 提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` 的 `docs/technical/BOSS-SYNCHRONIZATION.md`、`ColosseumEntrance.cs`、`LocalBattleStart.cs` 和 `LocalBattleCompletion.cs`，以及同一工作区的 `SILKSONG-COOP-PORT.md` 第 6 节。上游提交作者为 `gengsha`，HC 自有代码采用 `GPL-3.0-only`，修改版 HKMP 采用 `LGPL-2.1-or-later`。SilkConnect 依据本机 `BattleScene`、`BattleWave` 与唤醒盒资产独立实现协议及控制器接线。

- 协议 23 的 `EncounterCatalog`、`EncounterLedger`、`EncounterRuntime` 和 `BattleEncounter` 延续对 HollowConnect `v0.3.3` 提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` 的 `docs/technical/SILKSONG-COOP-PORT.md` 第 6 节和 `docs/technical/BOSS-SYNCHRONIZATION.md` 的设计参考。参考内容为本机入场门控、权威接手时恢复快照和原生结算。上游提交作者 `gengsha`，HC 自有代码许可 `GPL-3.0-only`，修改版 HKMP 许可 `LGPL-2.1-or-later`。通用接线依据本机程序集和场景数据独立实现。

## 本机验证记录

以下运行均使用游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1`、BepInEx `5.4.22.0`。SilkConnect Release 构建无警告、无错误，SHA-256 为 `99DB87E283A77AE2394E3AD2B72AB12E7843B40364D6B3C336C00CFAFABAD2FB`。日志、截图、状态和构建身份归档在 `artifacts/profiles/warp-smoke/runs/<运行编号>`。BepInEx 记录了 `Unable to start Unity log writer`，Unity 日志由启动参数独立写入 `Player.log`。DebugMod 提示可选的 I18N 未安装，已测试的状态操作通过。

| 运行编号 | 验证 |
|---|---|
| `20261128-155216-647-9421c0e0` | QuickWarp 与 DebugMod 共存，样例连续应用两次的回读一致。无效钥匙、错色槽、重复装备、超量弹药和减少已开孔数均在写入前被拒绝。进 `Tut_02/right2` 后回读无差异，捕获一次二段跳，飞针进入 `Dash` 并横移约 `0.36` 游戏单位。 |
| `20261128-155308-219-a00c9b15` | 一键脚本走原生转场，从测试档 2 的 `Tut_01` 到 `Tut_02/right2`。十种钥匙、六种技能、纹章装备和资源等字段全部回读通过。二段跳事件一次，飞针进入 `Dash` 并横移约 `0.32` 游戏单位。截图已归档，进程正常退出。 |
| `20261128-155339-305-3c41d879` | 省略状态配置，默认 QuickWarp 进入 `Tut_02/right1`，截图并正常退出。 |
| `20261128-155441-873-8a46ddd0`、`20261128-155528-651-12df8918` | 用测试档 3 按索引开孔并配装，进房后回读场景布尔值和整数。保存退出再读档，开孔和装备保留，按额外孔总数应用样例也通过。 |
| `20261128-155744-000-ff5eb516` | 从空库存开始，接受 `Fine Pins` 和 `Mossberry Collection 1` 并调用 DebugMod 补任务物品，得到 `Fine Pin` 12 个和 `Mossberry` 3 个。 |

本轮的钥匙验收覆盖库存和进度位。具体门锁、NPC 和 Boss 的触发行为按对应原生入口和剧情前置条件单独复现。

2026-12-01 checkpoint continuation: protocol 34 p35 Cog phase-two handoff, native terminal/late-entry continuation and both floor exits passed on the recorded build. Protocol 35 BattleScene reliable native checkpoint baselines are under development, not yet runtime accepted. Library dual-controller native gameplay and broader Boss/projectile coverage remain open; see [implementation evidence](COMBAT-IMPLEMENTATION-20261201.md) and [coverage data](combat-runtime-coverage.json). Modules 1–3 remain in progress; no full regression was run.

### 协议 44 定向复跑

使用两端匹配的 Release 构建和隐藏静音隔离 profile；`-ReuseClients` 会校验插件及 harness 哈希。Boss 脚本经测试档的原生转场与入口进入。下列是分模块入口，不自动运行全套：

```powershell
& E:/projects/SilkConnect/scripts/Build.ps1 -Configuration Release -WithSSMP
& E:/projects/SilkConnect/scripts/Test-HitSilk.ps1 -HostProfile p36-library-a -GuestProfile p36-library-b -Modes -CrestId Hunter_v2 -ReuseClients -Port 28416
& E:/projects/SilkConnect/scripts/Test-Motion.ps1 -ReuseClients -Jitter -Port 28405
& E:/projects/SilkConnect/scripts/Test-Motion.ps1 -ReuseClients -Projectiles -Dense -Port 28406
& E:/projects/SilkConnect/scripts/Test-LibraryEncounters.ps1 -HostProfile p36-library-a -GuestProfile p36-library-b -ApproachFixture -MotionEvidence -ReuseClients -Port 28410
```

`Test-HitSilk` 关闭 fixture 自动回丝，选择中央安全目标并保留失败现场；不强行清理原生攻击/水面状态。`debug.motion` 是 opt-in 10s/24000 行有界采样，记录坐标、最新样本、动画片段/时间/序号/校正次数；停止后才生成 JSON。完整日志、游戏版本、构建哈希与原始时序保留 `artifacts/`。计数为序列化工作量（可能含 host 转发），不能当作链路抓包字节。片段/重播序号与实际包间移动一起分析，区域标题遮挡截图不能单独证明观感。

## 统一规则验证（2026-12-02）

`SilkDebug.ps1 build` 默认发现 `tests/*/*.csproj` 并运行全部规则套件，RoomRules 显式带本机固定 SSMP 引用。`Test-Rules.ps1` 可独立运行，报告列明 available/selected/skipped、每套原始日志、检查数量和失败。任一子进程失败、摘要缺失或零检查都会失败；不把漏跑显示成全部通过。

```powershell
.\scripts\SilkDebug.ps1 build
.\scripts\SilkDebug.ps1 build -RuleSuite RoomRules,TargetingRules
.\scripts\SilkDebug.ps1 build -RuleFilter NativeBossLifecycle
.\scripts\Test-Rules.ps1 -Suite All -OutputPath artifacts/rules/current/report.json
.\scripts\SilkDebug.ps1 build -NoRules
```

`-RuleFilter` 保留旧调用方式，仅选择 RoomRules 并报告局部范围；其他套件不支持组过滤，选择它们时运行整套。`-NoRules` 输出 `rules.status=skipped`。MCP `build_and_rules.ruleSuites` 支持套件数组。`Test-DevTools.ps1 -WithGameAssets` 含真实命令失败传播与隔离规则入口集成检查。
