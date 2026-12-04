# 皮肤管理器（`SilkConnect.Skins`）实现与实机验证记录（2026-12-01）

本模块独立实现在 `src/SilkConnect/Skins/*`（独立 BepInEx 插件 `org.silkconnect.skins` + 独立 SSMP Addon `SilkConnectSkins`），并接入 `src/SilkConnect/Ux/*` 的 F8 设置快捷入口与命令补全，不触碰 `Combat/*`、`Room/*`、`Progress/*`、`Rescue/*` 与个人存档。

## 运行环境与构建身份

- 目标游戏：`Hollow Knight: Silksong 1.0.30000`（Steam build `22479045`，Unity `6000.0.50f1`，`Assembly-CSharp` MVID `d16b7df8-836a-4f56-9471-1c32983a4eee`）
- SSMP：`0.3.1.0`（MVID `fe22fb50-e31d-4908-b219-74ddb9b086d0`）
- 隔离严格 Release 构建（`TreatWarningsAsErrors=true`）：
  - 非 SSMP Release：**0 警告、0 错误**
  - `WITH_SSMP` Release：**0 警告、0 错误**，`SilkConnect.dll` SHA-256 `2CC18465EA06916A9174B8322B3E8A54724556D64D61C376F4B58B3C64EF69BB`

## 参考来源与许可说明

- 数据扫描、PNG IHDR 尺寸校验、原生材质备份可逆还原、多人按名匹配以及模组配置内嵌皮肤管理器（横向 `< >` 切换、`显示队友皮肤` 开关、打开皮肤目录、重新扫描与返回导航），参考同级仓库 `E:/projects/hollowConnect`（tag `v0.3.3`，提交 `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`，`GPL-3.0-only`）中的 `AtlasSkinPacks.cs`、`LocalAtlasSkin.cs`、`SkinManager.cs` 与 `SkinLibraryMenu.cs`。
- 《丝之歌》`SSCustomizer` / `CustomizerT2D` 社区包解析（含 `.zip` 直读、多层包装目录穿透、集合前缀图集、作者废稿拦截、`sactx` 跨版本哈希标准化、核心图集 SHA-256 内容指纹跨语言匹配、分帧解码与 LRU 显存回收）均为目标专属新增实现。

## 核心能力清单

1. **免解压智能扫描（[SkinCatalogRules.cs](../src/SilkConnect/Skins/SkinCatalogRules.cs)）**
   - 默认扫描 `BepInEx/plugins/SilkConnect/Skins/`（自动创建目录并写入说明）及既有 `Customizer/Skins`、`SSCustomizer/Skins`、`SilksongCustomizer/Skins`，支持配置额外路径 `ExtraScanPaths`。
   - 同时支持**松散文件夹**与 **`.zip` 压缩包直读**，自动穿透最多 3 层下载外包目录（例如 `丝之歌x星见雅皮肤2.0/XJY-Zycl_dhth`）。
   - 严格图集命名优先级：`atlas{N}.png` > `{Collection}_atlas{N}.png`（如 `First Weaver Cln_atlas0.png`），明确拦截作者备份废稿（如 `1atlas0.png`、`2atlas0.png`）。
   - `Texture2D/` 下 `sactx-*` 去除末尾 8 位构建哈希并校验 PNG IHDR 宽高，跨版本兼容。
   - 对核心图集（`Knight/atlas0..3`）计算 16 位 SHA-256 内容指纹，实现中英文改名包自动识别为同一套皮肤。
2. **分帧加载、可逆热切换与显存控制（[SkinRuntimeEngine.cs](../src/SilkConnect/Skins/SkinRuntimeEngine.cs)）**
   - **角色核心层（默认，即时可逆）**：替换大黄蜂本体 `Knight/atlas0..3`、全部 6 种 `Hornet CrestWeapon *`、无披风、针琴、斩击、工具与受击特效等角色图集；每帧最多解码 1 张 PNG 并 `markNonReadable: true` 释放 CPU 副本，未引用皮肤按 LRU（上限 4 套）释放显存；随时可不重启切回原版。
   - **完整主题层（本机可选开关 `FullThemeEnabled`，默认关闭）**：仅对本机按场景懒加载替换 `HUD`、`Texture2D/` 及世界/Boss 改模，绝不污染联机队友。
   - **远端队友独立隔离**：基于 SSMP `CopyUtil.SmartCopySpriteAnimation` 为每名队友深拷贝的独立 `tk2dSpriteCollectionData` 材质槽，独立替换/还原各队友皮肤，绝不与本机或其他队友串皮，且与 `TeammateOpacityManager` 完全正交兼容。
3. **联机多人皮肤同步与模组配置内嵌 HC 风格界面（[SkinSyncNetwork.cs](../src/SilkConnect/Skins/SkinSyncNetwork.cs)、[SkinManagerOverlay.cs](../src/SilkConnect/Skins/SkinManagerOverlay.cs)、[SettingsOverlay.cs](../src/SilkConnect/Ux/SettingsOverlay.cs)、[SkinsPlugin.cs](../src/SilkConnect/Skins/SkinsPlugin.cs)）**
   - 独立可靠频道 `SilkConnectSkins` 仅同步皮肤名与 16 位核心指纹（~40–80 字节，不传输贴图）；按「内容指纹 → 精确名 → 去序号规范名」匹配，本机未安装时优雅回退原版大黄蜂。
   - **不动任何原有快捷键**（不额外占用全局 `F7`）：直接放在 **`F8` / 暂停与主菜单「SilkConnect 设置」面板顶部最显眼的大黄蜂绯红丝光横幅**，点击后在同一窗口切入 `hollowConnect` `SkinLibraryMenu` 风格子页面（横向 `‹ ›` 切换本机皮肤并自动跳过坏包、点皮肤名可展开直选列表、**默认开启的「显示队友皮肤」开关**、本机完整主题开关、「打开皮肤目录」「重新扫描」「恢复原版」及底部「返回」；`Esc` 逐层返回），同时保留 `/scskin [show|list|default|set <皮肤名>|rescan|teammates on|off|fulltheme on|off]`（支持 Tab 补全）。
   - **《丝之歌》原生视觉与音效整合（[SilksongUiTheme.cs](../src/SilkConnect/Ux/SilksongUiTheme.cs)、[UxLocalizationRuntime.cs](../src/SilkConnect/Ux/UxLocalizationRuntime.cs)）**：按语种自动匹配原生常规体字体（简中 `NotoSerifCJKsc-Regular`、英文 `TrajanPro` + `Perpetua`、日文 `Hannari`，去假粗体），直接复用运行时 `UIManager` 常驻原版 `TopFleur` 花丝、`CursorLeft`/`main_menu_pointer` 双侧悬停光标、`Button_flash` 柔光与 `MenuAudioController` 菜单音效（悬停/切换/确认/返回）。

## 验证证据（全部使用 4 套真实社区样品只读验收）

实测样品（只读挂载，未改动原文件）：
- `05.吸血鬼.zip`（指纹 `b0fdb8db9576beb3`）
- `Vampire Hornet Skin 1.1-856-1-1-1766003069.zip`（指纹 `b0fdb8db9576beb3`，与前者完全一致）
- `丝之歌x星见雅皮肤2.0`（嵌套目录 `XJY-Zycl_dhth`，指纹 `b8d799d2019a8758`）
- `Fiendlords PureVessle.zip`（指纹 `dc45e6458c052020`，含 `First Weaver Cln_atlas0..1.png` 与 `1atlas0.png`/`2atlas0.png` 废稿）

1. **单元测试**
   - `tests/SkinRules`：**37 / 37** 通过（含 4 套真实样品只读扫描、跨语言指纹一致、废稿拒绝、sactx 归一化、ZIP 与目录真实字节读取）。
   - `tests/VisualRules`：**141 / 141** 通过；`tests/UxRules`：**185 / 185** 通过。
2. **双端隔离实机验证（[Test-Skins.ps1](../scripts/Test-Skins.ps1)）**
   - 报告：[report.json](../artifacts/skins/20261202-000743-957-be1d4279/report.json)（`status = "passed"`）
   - 实机遥测确认原生 UI 资源就位：`nativeFleur=True`、`nativeCursor=True`、`nativeAudio=True`、`titleFont="NotoSerifCJKsc-Regular"`、`bodyFont="NotoSerifCJKsc-Regular"`。
   - 6 组实机用例全通：
     1. 房主识别 3 套样品、客机识别 2 套样品，双端 `ShowTeammateSkins` 默认开启（`True`），模组配置内嵌皮肤管理器子页面开合正常；
     2. 房主穿 `05.吸血鬼`、客机穿 `星见雅`，客机同时渲染自身 `scskin:b8d799d2019a8758:Knight:atlas0` 与远端房主 `scskin:b0fdb8db9576beb3:Knight:atlas0`（经指纹跨中英文自动匹配至 `Vampire Hornet Skin 1.1`），互不串皮；
     3. 客机关闭 `显示队友皮肤` 后，远端房主立刻热回退至原版 `atlas0` 且自身保持星见雅；重新开启后远端房主立刻恢复吸血鬼皮肤；
     4. 客机切换 `50%` 队友透明度后，远端房主同时保持 `remoteAlpha=0.5` 与吸血鬼皮肤贴图；
     5. 房主热切 `Fiendlords PureVessle`，未装该包的客机优雅将远端房主回退至原版 `atlas0` 且自身保持星见雅；
     6. 双端执行恢复原版后，均不重启即还原原生 `atlas0`。
