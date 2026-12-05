# HC 与 SC 普通场景 UDP 对照

对照使用 HC `v0.3.3` / `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` 的 Unity 6 发行包和本机 Steam 游戏副本。HC 入口接受两份已经装好兼容 Modding API 的隔离游戏目录、发行包的 `payload/HKMP` 目录、测试插件 DLL 和尚不存在的证据目录。它在退出时恢复替换过的插件和配置。`WireProbe.cs` 是 SilkConnect 的测试夹具，通过本机 HC/HKMP 二进制的接口驱动原生转场和移动。它以 HC v0.3.3 的隔离测试为设计参考。

SC 入口接受两个可用于调试的存档副本和证据目录。测试只将副本写入 `Start-Debug.ps1` 校验过的隔离 profile 档位 1 和 2。默认场景 `Bone_03/right1` 的移动路线依赖该入口坐标。HC 从 Town 原生过渡进入 `Crossroads_01/left1`。顺序运行两款游戏可减少额外客户端对采样的干扰。

```powershell
$tools = './scripts/udp-budget'
dotnet build "$tools/HcWire.csproj" -c Release "-p:HcReferences=$hcUnity6References"
& "$tools/Run-HollowConnect.ps1" -HostGame $hcHostCopy -GuestGame $hcGuestCopy `
    -Payload $hcUnity6Payload -Probe "$tools/bin/Release/net472/HollowConnect.Smoke.dll" `
    -OutputDirectory $hcOutput -WindowSeconds 10
./scripts/Build.ps1 -Configuration Release -WithSSMP
& "$tools/Run-SilkConnect.ps1" -HostSave $hostFixture -GuestSave $guestFixture `
    -OutputDirectory $scOutput -WindowSeconds 10
python "$tools/summarize.py" $hcOutput $scOutput --out $summaryFile
```

两端运行器接受 `WindowSeconds`（5–13 秒）、`DelayMs`、`JitterMs`、`Loss` 和 `Seed`。默认参数为每向 40 ms、均匀 ±10 ms、0.01 和 410581。正常回环可以设置前三项为 0。移动量通过各自脚本中的游戏内位置核验。

`udp.csv` 记录到达中继的每次发送尝试。`udp-disposition.csv` 附加丢包和转发信息。四向之和是房间总量。UDP 载荷已包含实际网络协议数据，另一列额外计入 IPv4 和 UDP 的 28 字节头。迟入窗口包含加载和稳定等待，按总字节报告。普通站立和移动窗口按实际 UTC 时长报告字节/秒。

## Boss 原生流程

`hc-native-boss-capture.patch` 是测试夹具。补丁含 HollowConnect `ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd` 的 `tests/Smoke/BossProbe.cs` 和 `tests/Smoke/BossReentryProbe.cs` 源码上下文，版权所有 Copyright (c) 2026 HollowConnect contributors，采用 GPL-3.0-only。完整许可来自同一提交的根目录 `LICENSE`，副本见 [HollowConnect GPL-3.0](../../docs/licenses/HOLLOWCONNECT-GPL-3.0.txt)。补丁将两个已有测试接入回环采集并打阶段时间戳。SC 生产插件不加载此夹具。

在独立目录构建 HC 测试插件。`$hcSource` 是尚不存在的隔离源码目录，`$hcArchive` 是本地临时 TAR 路径。解包后按 HC 源码要求配置本地 Unity 6 引用 `vendor/references-unity6`。

```powershell
$hcRev = 'ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd'
git -C $hcRepo archive -o $hcArchive $hcRev
New-Item -ItemType Directory -Path $hcSource
tar -xf $hcArchive -C $hcSource
git -C $hcSource apply $hcPatch
dotnet build (Join-Path $hcSource 'tests/Smoke/HollowConnect.Smoke.csproj') -c Release -p:HollowGameVersion=Unity6
& "$tools/Run-HollowConnect.ps1" -HostGame $hcHostCopy -GuestGame $hcGuestCopy -Payload $hcUnity6Payload `
    -Probe $hcBossSmokeDll -Mode boss -OutputDirectory $hcBossOutput -DelayMs 0 -JitterMs 0 -Loss 0
./scripts/Test-NativeBoss.ps1 -HostFixture $hostFixture -GuestFixture $guestFixture -Finish -MidPhaseHandoff `
    -MotionEvidence -UdpCaptureDirectory $scBossOutput -DelayMs 0 -JitterMs 0 -Loss 0
python "$tools/summarize.py" $hcBossOutput $scBossOutput --out $summaryFile
```

`$hcPatch` 是此目录下补丁的绝对路径。`$hcBossSmokeDll` 指向上述构建输出。`-Mode boss` 测假骑士入场、伤害、权威交接和返回。`-Mode boss-reentry` 测毛里克结算、退出与完成态重进，使用单独的输出目录。SC 此脚本测 Cog，重新连接会单列为 `native-reconnect`，验证连接和房间基线就绪后才测结算。SC 的弱网例为 `-DelayMs 40 -JitterMs 10 -Loss 0.01 -Seed 410581`。

分析表包含阶段实际时长、总字节和四向字节。原生 Boss 阶段按速率对照时，同时核对时长和用例中执行的动作。`udp.csv` 中每次发送尝试在结束后都对应 `udp-disposition.csv` 中的一条结果。
