# Steam 联机大厅

适用：Windows Steam 版《空洞骑士：丝之歌》，当前开发目标见 [`scripts/game-target.json`](../scripts/game-target.json)。双方需要在线、安装相同游戏版本和同一份 SilkConnect 构建，并保留游戏原装 Steamworks DLL。Steam 功能包含在启用 SSMP 的 `SilkConnect.dll`，不需要额外安装 Steam 插件。本大厅与之前仅支持好友邀请的 Steam 预览版不互通，请同时更新两端。

## 使用

1. 从 Steam 启动游戏，在标题菜单选择 **局域网联机** 下方的 **Steam 联机**。**公开大厅**列出就绪的公开房间；**好友房间**列出正在开房的 Steam 好友。点 **刷新** 重新查询。满员或版本不兼容的房间可见，但不能加入。
2. 开房：点 **创建房间** 展开表单，填写房名和可选密码，再选 **创建公开房间** 或 **创建好友房间**，继续原有的房主选档和配置流程。公开房间可以被非好友搜索；好友房间不出现在公开列表。密码留空则无需密码。
3. 进房：点可加入的房间；带密码的房间会先弹出密码框，输错可以重试。验证通过后继续原有的访客选档和进度确认流程。
4. 邀请：房主进入游戏后按 `F10` 打开大厅，再点 **邀请 Steam 好友**；也可以用 Steam 好友列表邀请。访客接受邀请或在 Steam 好友列表选择 **加入游戏** 后，在标题菜单的 Steam 大厅点 **加入受邀房间**。游戏未启动时，启动参数里的邀请会等到标题菜单就绪；已经在另一局时，邀请会暂存，不会强制切换。房主重新开房后，请使用新邀请。

Steam 联机统一使用 SilkConnect 大厅，无需填写公网 IP 或手动映射端口。旧配置 `Experimental.ShowSsmpSteamLobbyEntry` 已失效，无需手动修改。局域网联机和 IP 直连仍可使用。

## 卡顿排查

双方保留同一局的 `BepInEx/LogOutput.log`，注明卡顿场景和大致时间。搜索 `[steam-net]`：每条连接每 250 ms 采样，约每 5 秒汇总一次，断开时输出最后一个窗口。`peer` 是本机临时编号，可对应桥接连接日志，不是跨机标识。

- `pingMinMs/MaxMs` 是 Steam RTT 采样范围，`qualityLocalMin/RemoteMin` 是两端报告的最低连接质量，不是精确丢包率。`-1` 表示不可用。`queueMaxUs` 和 `pendingMaxBytes` 是本端发送队列的采样峰值，可能漏掉短尖峰。
- `tx/rx` 是本窗口成功提交到 Steam、从 Steam 读到的有效数据报数。`steamSendFailed` 和 `udpSendFailed` 分别记录 Steam 提交失败和本机 UDP 转发失败。两端窗口边界不同，不能直接相减计算丢包率。
- `pumpGapMaxMs` 是桥接线程轮询最大间隔，`rxGapMaxMs` 是实际收包最大间隔（含对端静默）。`gameTickGapMs` 单独记录游戏更新间隔达到 100 ms 的事件，每秒至多一条，切图时也可能触发。

## 实现与来源

参考本地 HollowConnect `0.3.4-rc5` 工作树（基线 `873bf0530e1fd6cf5392f0e88483d8188d2dffbd`，参考 `SteamRoomCanvasUi.cs`、`SteamRoomRuntime.cs` 和 `docs/STEAM-MULTIPLAYER.md`）。大厅沿用 rc5 的交互层次：居中深色窗口、公开与好友分页、可滚动的房间表格、当前页内展开的建房表单，以及独立的密码弹窗。界面在丝之歌原生菜单上重做，保留原生返回、暂停和输入行为，并提供中、英、日文。

游戏数据不走第二套协议：Steam 大厅负责发现与加入，消息通过 Steam Networking Sockets 转接到同一个 SSMP UDP 房间和选档流程。房主的 Steam 专用 SSMP socket 只绑定 IPv4 回环，LAN 未改用该 socket。房主服务器、玩家本机连接和 Steam 监听同时就绪后才发布可加入状态。大厅元数据只标记是否需要密码，不发布密码本身；密码仅在 Steam P2P 桥接握手里由房主校验。桥接的会话标识用于区分房间轮次，不能代替密码。

`src/SilkConnect/Steam/Bridge/` 的桥接实现经 HollowConnect 改编，最初来自 Muurrcc/AHK-asyncronus-hollow-knight `622735cb788dc718c8de0ec5c0ab4522366bcf2f`，版权归原作者及贡献者。该目录的移植部分保留 LGPL 2.1 许可，见 [`STEAM-BRIDGE-LGPL-2.1.txt`](licenses/STEAM-BRIDGE-LGPL-2.1.txt)。本项目其余 Steam 对接代码按项目 GPL-3.0 发布。Steam API 由游戏提供；发布包不替换或分发游戏的 Steamworks DLL。

## 验证

```powershell
./scripts/Build.ps1 -Configuration Release -WithSSMP
./scripts/Test-Rules.ps1 -Suite SteamRules,UxRules
./scripts/Test-NativeUi.ps1 -Profile Host -UsePrebuilt
```

`SteamRules` 用内存消息通道和真实环回 UDP 检查握手、旧会话拒绝及多访客路由，不会访问 Steam。`Test-NativeUi` 在可见、默认静音的隔离游戏中，用离线夹具检查列表滚动、满房及版本限制、建房表单和密码弹窗。真实 Steam 搜索、邀请和跨网连接尚未实测。实机验收使用两台机器、两个拥有游戏的 Steam 账号、同一个 DLL SHA-256 和不同网络（至少一端使用不同家庭网络或手机热点）：

| 场景 | 通过条件 |
| --- | --- |
| 公开房间 | 非好友刷新后能找到并加入；两端进入同一场景，双向可见、移动和交互。 |
| 好友房间 | 好友能从好友页和 Steam 邀请加入；房间不出现在公开列表。 |
| 密码房间 | 从列表和邀请加入均要求密码；错误密码进不去，同一房间重试正确密码后可选档。 |
| 游戏未启动 / 已在另一局时接受邀请 | 未启动时在标题菜单显示待加入邀请；已连接时不强行断开。 |
| 房主退出再建 | 旧连接结束；旧邀请不进入新房间，新邀请可用。 |
| Steam 离线 | 创建和加入不可用；返回后仍可走原来的 IP 直连。 |

记录游戏版本、构建 SHA-256、两端 BepInEx 日志和可观察的结果。跨网连接成功本身不证明实际使用了中继。
