# Hotfix51 联机帧时间复测

2026 年 12 月 3 日（北京时间）。游戏 `1.0.30000`，Steam build `22479045`，SSMP `0.3.1`，房间协议 `51`。测试用同一台 Windows 主机、独立 profile 与一次性存档，通过 `127.0.0.1` 联机。

## 源码与构建

- SSMP 容器 checkout 和 recycle 驱动队友皮肤与透明度。皮肤继续按名称和指纹匹配，原版恢复只处理已经绑定的自定义材质。自定义皮肤保留 2 秒补查 body、动画库、Idle collection 和首个代表性材质。透明度按子节点和池化生成标脏，开启透明度调整时才运行低频补查，姓名标签独立保留。
- 地图关闭时停更标记，打开后首个刷新使用当前 Presence。HUD 比对可见字段，跨房列表仅在输入变化时重新排序和排版。屏外箭头继续逐帧投影。
- 救援缓存 `BattleScene`，在 `Awake`、切场和增量场景变化时更新。原生 `HealthManager` 活体列表提供候选，每 0.25 秒检查缓存组件的完成状态。直接死亡事件继续报告胜利。
- 战斗队列复用合并缓冲，减少副本的重复渲染字段写入。生成快照夹带早到的命中表现时共用解码结果，保留命中前的初始表现和命中后的接触状态应用顺序。
- 约 2 ms 的主线程软预算跨 `Update` 和 `LateUpdate` 累计，只计算 `WorldAudio` 和 `ToolCue` 的完整回放项。每路保证至少一项进度，入队等待超过 250 ms 的表现会过期。可靠结算与生成基线保留现有处理顺序。`WorldVisual` 同步动画与接触判定，继续使用原有条数限额。SSMP 派发维持原顺序。

预算思路参考 HollowConnect `v0.3.3` (`ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd`) 的 `src/HKMP/Util/ThreadUtil.cs`，引入提交为 `d19766006c964206e2105dcff258fdb8b56e1bc2`。HKMP 部分适用 `LGPL-2.1-or-later`，HollowConnect 自有部分适用 `GPL-3.0-only`。本轮在 SilkConnect 的表现队列中独立实现预算，无上游代码复制。现有 HUD 和地图移植保留原有署名。

`scripts/Build.ps1 -WithSSMP -Configuration Release` 通过，0 警告、0 错误。

| 构建 | SHA-256 |
| --- | --- |
| Hotfix51 发布 DLL | `A35FBAEF66D1D95C886506EB3AD5C29E0E74B658C9F6161069C76B8C0C68E402` |
| 本轮 SilkConnect DLL | `C834E60140C8BC38EB055B1ED80C84420C087F5D638994F020EAD6C3F744A62E` |
| 本轮测试 Harness DLL | `8C4E78CF1B21316BA4CE142E2FD134A1343C32167A26475FE63BF69C73C6BFF5` |

## Bone_03 同场景对照

`Measure-FrameStudy47.ps1 -Scene Bone_03 -Gate bot1 -Seconds 10`。双端隐藏、静音、60 FPS 限帧。同房两轮窗口各约 10 秒，百分位按单帧间隔最近秩计算。基线为之前同机同脚本的 Hotfix51 记录。

| 构建 | 同房窗口 | P95 ms | P99 ms | 最长 ms | >33 / >50 / >100 ms 帧数 | GC 计数增量 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Hotfix51 | 房主 1 | 22.14 | 33.53 | 265.61 | 6 / 1 / 1 | 1 |
| Hotfix51 | 客机 1 | 22.33 | 29.41 | 31.85 | 0 / 0 / 0 | 0 |
| Hotfix51 | 房主 2 | 21.86 | 29.95 | 32.80 | 0 / 0 / 0 | 0 |
| Hotfix51 | 客机 2 | 22.90 | 33.41 | 255.66 | 7 / 1 / 1 | 1 |
| 本轮 | 房主 1 | 18.34 | 24.76 | 171.07 | 1 / 1 / 1 | 1 |
| 本轮 | 客机 1 | 19.08 | 24.91 | 27.85 | 0 / 0 / 0 | 0 |
| 本轮 | 房主 2 | 18.29 | 25.84 | 29.34 | 0 / 0 / 0 | 0 |
| 本轮 | 客机 2 | 18.57 | 23.46 | 171.98 | 1 / 1 / 1 | 1 |

- 救援巡检频率相近，每窗 38–40 次。精确 Hotfix51 巡检均值为 3.25–3.42 ms，峰值为 3.99–4.52 ms。本轮均值为 0.03–0.05 ms，峰值为 0.06–0.11 ms。早期独立诊断构建记录的 4.931 ms 保留在原调查中。
- 本轮双端使用原版皮肤，两个完整启动日志均有 0 条 `remote.applied` 或 `remote.restoredDefault`。原调查的独立诊断构建在长窗口分别记录 113 和 114 次原版恢复。
- 客机 `WorldCombat.ApplyQueued` 两窗峰值为 2.766 / 3.543 ms，基线为 8.524 / 3.357 ms。`ReplicaPresentation.Apply` 为 1.718 / 1.966 ms，基线为 2.411 / 2.510 ms。本轮客机解码和层级重建分别最高 0.324 和 1.499 ms。稳态同房窗无有效音效或工具积压样本。
- 双端仍各有一帧超过 170 ms，相应窗口记录到 GC 计数增加。离线和房主单在线窗口的百分位也下降，跨轮环境差异可能影响整帧结果。玩家现场报告的固定节奏微卡尚未稳定复现。

[Hotfix51 原始轨迹](/E:/projects/SilkConnect/artifacts/frame-study-hotfix51-zip-20261203-155957-827) · [本轮轨迹与启动清单](/E:/projects/SilkConnect/artifacts/frame-study-pacing-final-20261203-184519-902/manifests.txt) · [房主日志](/E:/projects/SilkConnect/artifacts/profiles/perf46-a/runs/20261203-184521-305-116cfa7f/BepInEx.log) · [客机日志](/E:/projects/SilkConnect/artifacts/profiles/perf46-b/runs/20261203-184545-472-488f4769/BepInEx.log)

## 隔离回归

| 项目 | 结果与证据 |
| --- | --- |
| 规则 | 936 项通过，含 Room 665、Skin 45、Visual 141、Rescue 85。[报告](/E:/projects/SilkConnect/artifacts/rules/18044f0b21bc4c48a4f377094f7904c7/report.json) |
| 皮肤与透明度 | 跨语言指纹、热换、缺包、原版恢复、50% 透明度共存通过。客机晚入房，在跨场时收到既有通告，进场显示皮肤，退房后同场重连恢复正确。测试未锁定同一 Unity 对象实例，也未直接替换同一 collection 内的材质。[皮肤](/E:/projects/SilkConnect/artifacts/skins/20261203-184319-786-30204362/report.json) · [晚入与重连](/E:/projects/SilkConnect/artifacts/skin-rejoin/20261203-185616-285-7286a469/report.json) |
| 地图、HUD 与定位 | 新 profile 覆盖状态行、血量和 RTT、暂停及聊天显隐、原生地图开关与重开。跨房列表、屏外箭头和诊断导出通过。复用旧 profile 的整套 UI/TP 在初始排名设置断言处退出，地图和 HUD 用新 profile 专项重跑。[地图与 HUD](/E:/projects/SilkConnect/artifacts/profiles/pacing-map-a/runs/20261203-190221-898-f1fd725d/ui-and-tp-28375-3fc16b1c/pacing-map-hud.json) · [定位与 UX](/E:/projects/SilkConnect/artifacts/ux/20261203-184832-477-57aeeec8/report.json) |
| 工具回放 | 通过去重、不透明度、池上限、无碰撞和无伤害检查。30 个连续回放的队列峰值为 1，最老等待 18.766 ms。每项均值 0.799 ms，最慢一项 17.170 ms。本次未形成持续积压，单项峰值尚未细分到池初始化、资源解析等阶段。[工具测试](/E:/projects/SilkConnect/artifacts/visuals/20261203-184723-680-d7c0a132/report.json) · [回放轨迹](/E:/projects/SilkConnect/artifacts/skin-rejoin/20261203-185616-285-7286a469/tool-trace.json) |
| 救援结算 | 通过入场保护、针击救援、丝奖励、回椅、限次、团灭和钢魂。胜利消息注入用例确认 1 格血复活且不消耗次数。[报告](/E:/projects/SilkConnect/artifacts/rescue/20261203-184952-617-0d775c7d/report.json) |
| 原生 Boss 入场与命中 | 读测试存档，双端在 `Bone_05` 穿过原生入口触发 Bell Beast，客机针击令权威 HP 从 150 降至 115，客机倒地记录 `inBoss=True`。客机音效两窗均观测到峰值 2，最老等待最高 6.901 ms，单项最高 0.071 ms。首次连击探针在 Boss 尚余 25 HP 时超时。改用短连击后，原生 `HealthManager.SendDeathEvent` 触发胜利救援，倒地客机以 1 格血复活且累计用量保持 5。探针原先假设累计用量为 0，日志复核确认此前连击恰好救起附近队友 5 次。[原生胜利救援证据](/E:/projects/SilkConnect/artifacts/profiles/native-bell-a/runs/20261203-190352-723-968f5079/native-bell-28559-ae08e427/native-rescue-verified.json) · [命中](/E:/projects/SilkConnect/artifacts/profiles/native-bell-b/runs/20261203-185952-995-af9e4347/native-bell-28559-d1c8429b/001-native-needle.json) · [倒地和音效日志](/E:/projects/SilkConnect/artifacts/profiles/native-bell-b/runs/20261203-185952-995-af9e4347/BepInEx.log) · [音效轨迹](/E:/projects/SilkConnect/artifacts/profiles/native-bell-b/runs/20261203-185452-290-d03614b2/native-bell-28559-29d2935a/bone-motion.json) |

隔离启动日志仍有 BepInEx Unity 日志写入器与 SSMP Steam API 缺失提示，回环联机握手、入场和场景同步均通过。SSMP 延迟生成的脱离角色 Rune Rage 特效未单独实测。Hotfix51 轨迹未记录队列深度与最老等待，本轮队列值为绝对观测。
