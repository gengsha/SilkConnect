<#
.SYNOPSIS
    Packages SilkConnect with the one-click Windows installer and bundled BepInEx 5.4.22.0.
.DESCRIPTION
    Enforces strict candidate binding:
    - By default requires a passing Test-Comprehensive.ps1 report.json (status == "passed", failed == 0).
    - The test channel also accepts -BuildOnly and records that the comprehensive suite was not run.
    - Verifies Release SilkConnect.dll SHA-256 matches report.candidate.pluginSha256 exactly.
    - Verifies SSMP 0.3.1 runtime files and BepInEx 5.4.22.0 x64 archive against scripts/game-target.json.
    - Builds Release SilkConnect.Installer (net472 WinExe: 一键安装.exe + SilkConnectInstaller.exe alias).
    - Never includes SilkConnect.TestHarness.dll, DebugMod, QuickWarp, PDBs, or personal saves.
    - Writes manifest.json, RELEASE-MANIFEST.json, SHA256SUMS.txt, installation guide, and third-party notices.
    - Re-opens the generated ZIP and verifies every archived entry against SHA256SUMS.txt.
.EXAMPLE
    pwsh -NoProfile -File scripts/Package-Release.ps1 -Version 0.1.0 -Channel test -ComprehensiveReport artifacts/comprehensive/run-.../report.json -Overwrite
#>
[CmdletBinding(DefaultParameterSetName = 'Verified')]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.1.0',
    [ValidateSet('test', 'rc', 'release')][string]$Channel = 'test',
    [Parameter(Mandatory, ParameterSetName = 'Verified')]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$ComprehensiveReport,
    [Parameter(Mandatory, ParameterSetName = 'BuildOnly')][switch]$BuildOnly,
    [string]$GamePath = $env:SILKSONG_PATH,
    [ValidatePattern('^[a-z0-9]+(?:-[a-z0-9]+)*$')][string]$PackageSuffix,
    [ValidateRange(1, 9999)][int]$TestNumber,
    [string]$CoopActionsRepo = '',
    [switch]$SkipCoopActions,
    [switch]$Overwrite
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if ($TestNumber -and $Channel -ne 'test') { throw '-TestNumber requires the test channel.' }
if ($BuildOnly -and $Channel -cne 'test') { throw '-BuildOnly is only supported for the test channel.' }

# Verify declared project version matches requested Version
$csprojText = Get-Content -LiteralPath (Join-Path $repo 'src\SilkConnect\SilkConnect.csproj') -Raw -Encoding UTF8
if ($csprojText -notmatch "<Version>$([regex]::Escape($Version))</Version>") {
    throw "SilkConnect.csproj <Version> does not match requested version '$Version'."
}

if ($BuildOnly) {
    if ($env:SILKCONNECT_SKIP_BUILD -match '^(?i:true|1|yes)$') {
        throw 'Disable SILKCONNECT_SKIP_BUILD before packaging with -BuildOnly.'
    }
    & (Join-Path $PSScriptRoot 'Build.ps1') -GamePath $GamePath -Configuration Release -WithSSMP -NoHarness | Out-Host
    $candidate = Get-CandidateIdentity $repo $GamePath
    $verification = [ordered]@{
        status = 'not-run'
        scope  = 'Release build, game target and archive integrity'
    }
} else {
    $reportPath = (Resolve-Path -LiteralPath $ComprehensiveReport).Path
    $reportHash = (Get-FileHash -LiteralPath $reportPath -Algorithm SHA256).Hash
    $report = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($report.status -cne 'passed' -or [int]$report.totals.failed -ne 0 -or [int]$report.totals.passed -lt 1) {
        throw "Refusing to package: comprehensive report '$reportPath' is not passed (status=$($report.status), passed=$($report.totals.passed), failed=$($report.totals.failed))."
    }
    $candidate = $report.candidate
    $verification = [ordered]@{
        comprehensiveReportPath   = Split-Path -Leaf $reportPath
        comprehensiveReportSha256 = $reportHash
        tier                      = $report.tier
        status                    = $report.status
        passedSuites              = [int]$report.totals.passed
        failedSuites              = [int]$report.totals.failed
        suites                    = @($report.suites | ForEach-Object { [ordered]@{ name = $_.name; stage = $_.stage; status = $_.status; seconds = $_.seconds } })
    }
}

$pluginDll = Join-Path $repo 'src\SilkConnect\bin\Release\netstandard2.1\SilkConnect.dll'
if (!$candidate -or !$candidate.pluginSha256 -or !(Test-Path -LiteralPath $pluginDll -PathType Leaf)) {
    throw "Missing Release plugin binary or candidate SHA-256 for '$pluginDll'."
}
$actualPluginHash = (Get-FileHash -LiteralPath $pluginDll -Algorithm SHA256).Hash
if ($actualPluginHash -cne $candidate.pluginSha256) {
    throw "Refusing to package: SilkConnect.dll SHA-256 ($actualPluginHash) differs from the candidate ($($candidate.pluginSha256))."
}

# Read RoomPlugin.Protocol from source
$roomPluginText = Get-Content -LiteralPath (Join-Path $repo 'src\SilkConnect\Room\RoomPlugin.cs') -Raw -Encoding UTF8
$protoMatch = [regex]::Match($roomPluginText, 'internal const string Protocol\s*=\s*"(\d+)"\s*;')
$protocol = if ($protoMatch.Success) { [int]$protoMatch.Groups[1].Value } else { 0 }
if ($protocol -le 0) { throw 'Could not parse RoomPlugin.Protocol from RoomPlugin.cs.' }

# Build Release one-click installer (net472 WinExe)
& (Join-Path $PSScriptRoot 'Build.ps1') -Installer -Configuration Release | Out-Null
$installerBinDir = Join-Path $repo 'src\SilkConnect.Installer\bin\Release\net472'
$installerExe = Join-Path $installerBinDir '一键安装.exe'
$installerCfg = Join-Path $installerBinDir '一键安装.exe.config'
foreach ($f in @($installerExe, $installerCfg)) {
    if (!(Test-Path -LiteralPath $f -PathType Leaf)) { throw "Missing built installer output: $f" }
}

# Optionally build & verify sibling SilkConnect.CoopActions expansion (off by default in installer)
$coopBundle = $null
if (!$SkipCoopActions) {
    $resolvedCoopRepo = if (![string]::IsNullOrWhiteSpace($CoopActionsRepo)) {
        (Resolve-Path -LiteralPath $CoopActionsRepo).Path
    } else {
        $siblingCoop = Join-Path (Split-Path -Parent $repo) 'SilkConnect.CoopActions'
        if (Test-Path -LiteralPath (Join-Path $siblingCoop 'scripts\Build.ps1') -PathType Leaf) {
            (Resolve-Path -LiteralPath $siblingCoop).Path
        } else { $null }
    }
    if ($resolvedCoopRepo) {
        $coopGitCommit = ''
        $coopGitTag = ''
        $coopGitDirty = $false
        try {
            $cHead = (& git -C $resolvedCoopRepo rev-parse HEAD 2>$null | Select-Object -First 1)
            if ($LASTEXITCODE -eq 0 -and $cHead) { $coopGitCommit = $cHead.Trim() }
            $cTag = (& git -C $resolvedCoopRepo describe --tags --exact-match 2>$null | Select-Object -First 1)
            if ($LASTEXITCODE -eq 0 -and $cTag) { $coopGitTag = $cTag.Trim() }
            $cStat = @(& git -C $resolvedCoopRepo status --porcelain 2>$null)
            if ($LASTEXITCODE -eq 0 -and $cStat.Count -gt 0) { $coopGitDirty = $true }
        } catch { }
        if ($Channel -eq 'release' -and $coopGitDirty) {
            throw "Refusing to package release with dirty SilkConnect.CoopActions working tree ($resolvedCoopRepo). Commit/stash changes or pass -SkipCoopActions."
        }

        $coopBuildScript = Join-Path $resolvedCoopRepo 'scripts\Build.ps1'
        $coopBuildParams = @{
            Configuration  = 'Release'
            SilkConnectDll = $pluginDll
            SkipInstaller  = $true
        }
        if (![string]::IsNullOrWhiteSpace($GamePath)) { $coopBuildParams['SilksongPath'] = $GamePath }
        & $coopBuildScript @coopBuildParams | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Optional SilkConnect.CoopActions build/rules check failed (exit=$LASTEXITCODE)." }

        $coopDll = Join-Path $resolvedCoopRepo 'src\SilkConnect.CoopActions\bin\Release\netstandard2.1\SilkConnect.CoopActions.dll'
        $coopLic = Join-Path $resolvedCoopRepo 'docs\licenses\JADEWITHININK-SSMP-LGPL-2.1.txt'
        $coopRulesPath = Join-Path $resolvedCoopRepo 'src\SilkConnect.CoopActions\CoopActionsRules.cs'
        foreach ($req in @($coopDll, $coopLic, $coopRulesPath)) {
            if (!(Test-Path -LiteralPath $req -PathType Leaf)) { throw "Missing CoopActions artifact: $req" }
        }
        $coopRulesText = Get-Content -LiteralPath $coopRulesPath -Raw -Encoding UTF8
        $readCoopMeta = {
            param([string]$constName)
            $m = [regex]::Match($coopRulesText, "public const (?:string|ushort|int)\s+$constName\s*=\s*""?([^"";]+)""?\s*;")
            if (!$m.Success) { throw "Could not parse CoopActionsMetadata.$constName from $coopRulesPath." }
            return $m.Groups[1].Value.Trim()
        }
        $coopBundle = [ordered]@{
            repo           = $resolvedCoopRepo
            version        = (& $readCoopMeta 'PluginVersion')
            protocol       = [int](& $readCoopMeta 'ProtocolVersion')
            gitCommit      = $coopGitCommit
            gitTag         = $coopGitTag
            upstreamRepo   = (& $readCoopMeta 'UpstreamSourceRepo')
            upstreamCommit = (& $readCoopMeta 'UpstreamReferenceCommit')
            dllPath        = $coopDll
            dllSha256      = (Get-FileHash -LiteralPath $coopDll -Algorithm SHA256).Hash
            licensePath    = $coopLic
        }
    } elseif (![string]::IsNullOrWhiteSpace($CoopActionsRepo)) {
        throw "Specified CoopActionsRepo was not found: $CoopActionsRepo"
    }
}

# Resolve & verify SSMP runtime dependencies + BepInEx 5.4.22.0 x64 archive via game-target.json
$ssmpDir = (& (Join-Path $PSScriptRoot 'Get-SSMP.ps1') -GamePath $GamePath) | Select-Object -Last 1
$bepZipSrc = (& (Join-Path $PSScriptRoot 'Get-BepInEx.ps1')) | Select-Object -Last 1
$target = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw -Encoding UTF8 | ConvertFrom-Json

$ssmpFiles = [ordered]@{}
foreach ($prop in $target.upstream.ssmpFiles.PSObject.Properties) {
    $srcPath = Join-Path $ssmpDir $prop.Name
    if (!(Test-Path -LiteralPath $srcPath -PathType Leaf)) {
        throw "Missing SSMP dependency: $srcPath"
    }
    $hash = (Get-FileHash -LiteralPath $srcPath -Algorithm SHA256).Hash
    if ($hash -cne $prop.Value) {
        throw "SSMP dependency checksum mismatch for $($prop.Name): expected $($prop.Value), actual $hash"
    }
    $ssmpFiles[$prop.Name] = [ordered]@{ path = $srcPath; sha256 = $hash; bytes = (Get-Item -LiteralPath $srcPath).Length }
}

$bepSpec = $target.upstream.bepinex
$bepZipHash = (Get-FileHash -LiteralPath $bepZipSrc -Algorithm SHA256).Hash
if ($bepZipHash -cne $bepSpec.archiveSha256) {
    throw "BepInEx archive checksum mismatch: expected $($bepSpec.archiveSha256), actual $bepZipHash"
}
# Verify critical inner entries of BepInEx archive before bundling
$bepZipCheck = [IO.Compression.ZipFile]::OpenRead($bepZipSrc)
try {
    $shaCheck = [Security.Cryptography.SHA256]::Create()
    try {
        $innerExpected = @{
            'BepInEx/core/BepInEx.dll'           = $bepSpec.coreDllSha256
            'BepInEx/core/BepInEx.Preloader.dll' = $bepSpec.preloaderDllSha256
            'winhttp.dll'                        = $bepSpec.winhttpSha256
        }
        foreach ($kv in $innerExpected.GetEnumerator()) {
            $ent = $bepZipCheck.GetEntry($kv.Key)
            if ($null -eq $ent) { throw "BepInEx archive missing expected entry: $($kv.Key)" }
            $s = $ent.Open()
            try { $h = ([BitConverter]::ToString($shaCheck.ComputeHash($s))).Replace('-', '') } finally { $s.Dispose() }
            if ($h -cne $kv.Value) { throw "BepInEx archive inner checksum mismatch for $($kv.Key): expected $($kv.Value), actual $h" }
        }
    } finally { $shaCheck.Dispose() }
} finally {
    $bepZipCheck.Dispose()
}

$label = if ($Channel -eq 'release') { "SilkConnect-$Version" } else { "SilkConnect-$Version-$Channel" }
$displayVersion = if ($Channel -eq 'release') { $Version } else { "$Version-$Channel" }
if ($TestNumber) {
    $label = "$label$TestNumber"
    $displayVersion = "$displayVersion$TestNumber"
}
if ($PackageSuffix) {
    $label = "$label-$PackageSuffix"
    $displayVersion = "$displayVersion-$PackageSuffix"
}
$releasesRoot = Join-Path $repo 'artifacts\releases'
$stageDir = Join-Path $releasesRoot $label
$zipPath = Join-Path $releasesRoot "$label-windows.zip"

foreach ($p in @($stageDir, $zipPath)) {
    if (Test-Path -LiteralPath $p) {
        if (!$Overwrite) { throw "Release destination already exists (use -Overwrite to replace): $p" }
        Remove-Item -LiteralPath $p -Recurse -Force
    }
}

$depsOutDir = Join-Path $stageDir 'dependencies'
$pluginsOutDir = Join-Path $stageDir 'payload\BepInEx\plugins'
$ssmpOutDir = Join-Path $pluginsOutDir 'SSMP'
$licOutDir = Join-Path $stageDir 'licenses'
[void](New-Item -ItemType Directory -Path $depsOutDir, $pluginsOutDir, $ssmpOutDir, $licOutDir -Force)

# Copy one-click installer EXE (+ English alias) and PowerShell 5.1 backend scripts
Copy-Item -LiteralPath $installerExe -Destination (Join-Path $stageDir '一键安装.exe') -Force
Copy-Item -LiteralPath $installerCfg -Destination (Join-Path $stageDir '一键安装.exe.config') -Force
Copy-Item -LiteralPath $installerExe -Destination (Join-Path $stageDir 'SilkConnectInstaller.exe') -Force
Copy-Item -LiteralPath $installerCfg -Destination (Join-Path $stageDir 'SilkConnectInstaller.exe.config') -Force
foreach ($scriptName in @('GamePath.ps1', 'Install.ps1', 'Uninstall.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Destination (Join-Path $stageDir $scriptName) -Force
}

# Copy bundled BepInEx 5.4.22.0 x64 archive and mod payload
$bepDestZip = Join-Path $depsOutDir $bepSpec.archiveName
Copy-Item -LiteralPath $bepZipSrc -Destination $bepDestZip -Force
Copy-Item -LiteralPath $pluginDll -Destination (Join-Path $pluginsOutDir 'SilkConnect.dll') -Force
foreach ($name in $ssmpFiles.Keys) {
    Copy-Item -LiteralPath $ssmpFiles[$name].path -Destination (Join-Path $ssmpOutDir $name) -Force
}

# Stage optional SilkConnect.CoopActions expansion (kept out of default payload/BepInEx/plugins)
$optionalPackagesManifest = @()
if ($coopBundle) {
    $optCoopDir = Join-Path $stageDir 'payload-optional\coop-actions\BepInEx\plugins'
    [void](New-Item -ItemType Directory -Path $optCoopDir -Force)
    Copy-Item -LiteralPath $coopBundle.dllPath -Destination (Join-Path $optCoopDir 'SilkConnect.CoopActions.dll') -Force
    Copy-Item -LiteralPath $coopBundle.licensePath -Destination (Join-Path $licOutDir 'JADEWITHININK-SSMP-LGPL-2.1.txt') -Force
    $optionalPackagesManifest = @(
        [ordered]@{
            id              = 'coop-actions'
            name            = 'SilkConnect.CoopActions'
            version         = $coopBundle.version
            protocol        = $coopBundle.protocol
            gitCommit       = $coopBundle.gitCommit
            gitTag          = $coopBundle.gitTag
            defaultSelected = $false
            upstreamRepo    = $coopBundle.upstreamRepo
            upstreamCommit  = $coopBundle.upstreamCommit
            upstreamLicense = 'LGPL-2.1-or-later'
            files           = @(
                [ordered]@{
                    path   = 'BepInEx/plugins/SilkConnect.CoopActions.dll'
                    source = 'payload-optional/coop-actions/BepInEx/plugins/SilkConnect.CoopActions.dll'
                    sha256 = $coopBundle.dllSha256
                }
            )
        }
    )
}

# Write installer manifest.json
$installerPayloadEntries = @(
    [ordered]@{ path = 'BepInEx/plugins/SilkConnect.dll'; sha256 = $actualPluginHash },
    [ordered]@{ path = 'BepInEx/plugins/SSMP/SSMP.dll'; sha256 = $ssmpFiles['SSMP.dll'].sha256 },
    [ordered]@{ path = 'BepInEx/plugins/SSMP/BouncyCastle.Cryptography.dll'; sha256 = $ssmpFiles['BouncyCastle.Cryptography.dll'].sha256 }
)
$installerManifest = [ordered]@{
    schemaVersion      = 1
    product            = 'SilkConnect'
    version            = $Version
    displayVersion     = $displayVersion
    protocol           = $protocol
    gameVersion        = $candidate.gameVersion
    steamBuild         = $candidate.steamBuild
    gameAssemblySha256 = $target.expectedHashes.'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
    bepinexVersion     = $bepSpec.version
    bepinexArchive     = $bepSpec.archiveName
    bepinexZipSha256   = $bepZipHash
    files              = $installerPayloadEntries
}
if ($optionalPackagesManifest.Count -gt 0) {
    $installerManifest['optionalPackages'] = $optionalPackagesManifest
}
$installerManifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $stageDir 'manifest.json') -Encoding UTF8

# Copy license files and third-party provenance notices
foreach ($licFile in @('BEPINEX-MIT.txt', 'SILKSONG-ARCHIPELAGO-MIT.txt', 'STEAM-BRIDGE-LGPL-2.1.txt')) {
    $srcLic = Join-Path $repo ("docs\licenses\$licFile")
    if (Test-Path -LiteralPath $srcLic -PathType Leaf) {
        Copy-Item -LiteralPath $srcLic -Destination (Join-Path $licOutDir $licFile) -Force
    }
}

$thirdParty = @"
SilkConnect $Version ($Channel) - Third-Party Provenance & License Notices
=========================================================================

1. HollowConnect (design reference, adapted subsystems & installer baseline v0.3.3,
   commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd)
   Nameplate presets: HollowConnect 0.3.4, commit cea887fdc88f9a132ce1bad31a38a73061316de2.
   License: GPL-3.0-only
   Note: Adapted designs/rules for dynamic health scaling, flexible targeting,
   teammate map pins, voluntary observation (/watch), rescue flow, skins
   manager, teammate visuals/UX, resource reconciliation, and the Windows
   one-click installer (src/SilkConnect.Installer, GamePath.ps1, Install.ps1,
   Uninstall.ps1).

2. BepInEx $($bepSpec.version) (Windows x64)
   License: MIT (see licenses/BEPINEX-MIT.txt)
   Bundled archive:
   - dependencies/$($bepSpec.archiveName)
     SHA-256: $bepZipHash
   Upstream release: $($bepSpec.downloadUrl)

3. SSMP v0.3.1 (Silksong Multiplayer transport & avatar framework; game death hook adapted for $($target.gameVersion))
   Bundled runtime files:
   - payload/BepInEx/plugins/SSMP/SSMP.dll
     SHA-256: $($ssmpFiles['SSMP.dll'].sha256)
   - payload/BepInEx/plugins/SSMP/BouncyCastle.Cryptography.dll
     SHA-256: $($ssmpFiles['BouncyCastle.Cryptography.dll'].sha256)
   Upstream release: https://github.com/Extremelyd1/SSMP/releases/tag/v0.3.1
   Upstream SSMP.dll SHA-256: $($target.upstream.ssmpBaseDllSha256)
   Compatibility patch source: scripts/Patch-SsmpDeathHook.ps1

4. Silksong.Archipelago (MIT)
   See licenses/SILKSONG-ARCHIPELAGO-MIT.txt for item/data attribution.

5. Steam UDP bridge (LGPL-2.1)
   Adapted via HollowConnect 0.3.4-rc5 from Muurrcc/AHK-asyncronus-hollow-knight,
   commit 622735cb788dc718c8de0ec5c0ab4522366bcf2f.
   See licenses/STEAM-BRIDGE-LGPL-2.1.txt and src/SilkConnect/Steam/Bridge/.
   Corresponding source and changes: docs/STEAM-MULTIPLAYER.md in the source tree.
"@
if ($coopBundle) {
    $thirdParty += @"

6. Optional expansion: SilkConnect.CoopActions $($coopBundle.version) (NOT installed by default)
   Bundled optional file:
   - payload-optional/coop-actions/BepInEx/plugins/SilkConnect.CoopActions.dll
     SHA-256: $($coopBundle.dllSha256)
   License: GPL-3.0-only (expansion repo: https://github.com/gengsha/SilkConnect.CoopActions)
   Gameplay design, rules, visuals & reference origin:
   - JadeWithinInk/SSMP ($($coopBundle.upstreamRepo), reference commit $($coopBundle.upstreamCommit))
   - Upstream license: LGPL-2.1-or-later (full copy in licenses/JADEWITHININK-SSMP-LGPL-2.1.txt)
   - Anti-harassment notice: Please report any issues with SilkConnect.CoopActions to the
     SilkConnect.CoopActions / SilkConnect repositories only — do NOT disturb JadeWithinInk,
     Candy-649, or Extremelyd1.
"@
}
Set-Content -LiteralPath (Join-Path $licOutDir 'THIRD-PARTY-NOTICES.txt') -Value $thirdParty -Encoding UTF8

$verificationSummary = if ($BuildOnly) {
    '已完成 Release 构建、目标游戏文件、依赖及压缩包完整性校验。综合测试套件未运行。'
} else {
    $passedSuiteNames = ($report.suites | Where-Object status -eq 'passed' | ForEach-Object name) -join ', '
    "当前插件版本已通过 $($report.totals.passed) 项测试套件（$passedSuiteNames）。"
}
$installGuide = @"
SilkConnect $displayVersion 安装与测试说明
====================================================================

[版本信息]
- 插件版本：$displayVersion
- 房间协议：v$protocol（所有联机玩家必须安装相同版本）
- 适配游戏：《Hollow Knight: Silksong》$($candidate.gameVersion)（Steam build $($candidate.steamBuild)）
- 前置框架：BepInEx $($bepSpec.version)（Windows x64，本包已内置）
- 本包已内置一键安装器、BepInEx $($bepSpec.version) 与 SSMP v0.3.1 联机依赖，不含测试探针或个人存档。

[推荐方式：一键安装 / 卸载（无需手动配置）]
1. 请先完整解压本压缩包到任意文件夹（不要在压缩包内直接双击），并先关闭正在运行的游戏。
2. 双击「一键安装.exe」（英文系统也可运行 SilkConnectInstaller.exe）：
   - 安装器会自动识别各盘 Steam 游戏库中的《空洞骑士：丝之歌》，也可手动选择 Hollow Knight Silksong.exe。
   - 自动检测 BepInEx 环境：
     * 若未安装 BepInEx：自动连带安装适配的 BepInEx $($bepSpec.version) + SilkConnect + SSMP。
     * 若已安装匹配的 BepInEx $($bepSpec.version)：保留现有 BepInEx 与其他模组，仅安装/更新 SilkConnect 与 SSMP。
     * 若检测到其他不兼容版本的 BepInEx（如 5.4.21、5.4.23+、BepInEx 6 或损坏配置）：
       默认报错中止，并弹出明确警告——若您确认强制继续安装，安装器会先完整备份原 BepInEx、原 Mod
       与当前存档到 <游戏目录>\.SilkConnectBackups\，再强制删除原版本 BepInEx 及其下的 Mod，
       重新安装适配的 BepInEx $($bepSpec.version) 与 SilkConnect。
3. 卸载与恢复：
   - 再次打开「一键安装.exe」，点击「卸载并恢复」即可：
     * 若 BepInEx 是本安装器自动装的：自动清理恢复到纯净游戏目录。
     * 若曾保留您原有的 BepInEx $($bepSpec.version)：仅卸载 SilkConnect 与 SSMP，保留原 BepInEx 与其他 Mod。
     * 若曾强制替换旧版 BepInEx：自动还原备份的原版本 BepInEx 与原有 Mod。
     * 卸载绝不会回滚您当前的个人游戏存档（安装前的存档备份保留在 .SilkConnectBackups 中）。
4. 可选拓展包（默认不安装）：
   - 安装器内置了可选的「SilkConnect.CoopActions（合作动作与双人灵丝组合技）」拓展包
     （玩法与参考实现源自 JadeWithinInk/SSMP，LGPL-2.1；问题请反馈至本拓展包仓库，勿扰原作者）。
   - 全新安装时默认不勾选，保持纯净 SilkConnect 体验；如需启用，在安装器中勾选该项再点击「安装 / 更新」即可
     （游戏内按 F8 进入「合作玩法拓展包」配置快捷键与房规）。
   - 若目录中已安装该拓展包，再次打开安装器会自动保持勾选以一并更新；取消勾选再点「安装 / 更新」可单独移除拓展包。
5. 命令行静默用法（可选）：
   - 自动查找：一键安装.exe --detect
   - 检查 BepInEx：一键安装.exe --inspect "<游戏目录>"
   - 默认纯净安装（不装拓展包）：一键安装.exe --install "<游戏目录>"
   - 附带安装合作动作拓展包：一键安装.exe --install "<游戏目录>" --with-coop-actions
   - 更新并单独移除合作动作拓展包：一键安装.exe --install "<游戏目录>" --without-coop-actions
   - 强制替换不兼容 BepInEx 并安装：一键安装.exe --install "<游戏目录>" --force-replace-bepinex
   - 卸载：一键安装.exe --uninstall "<游戏目录>"

[手动安装方式（仅限已自行安装 BepInEx $($bepSpec.version) 的玩家）]
将 payload\BepInEx\ 文件夹复制到游戏根目录，使结构为：
- <游戏目录>\BepInEx\plugins\SilkConnect.dll
- <游戏目录>\BepInEx\plugins\SSMP\SSMP.dll
- <游戏目录>\BepInEx\plugins\SSMP\BouncyCastle.Cryptography.dll

[基础联机玩法与常用按键/命令]
- 开房 / 加入：进入主菜单的联机入口开房或输入房主地址/端口加入；选档时会弹出
  「确认加入联机」提示并显示该档进度摘要（第几幕、关键能力数、血量、时长）。
- Steam 联机：从 Steam 启动后，在标题菜单浏览公开或好友房间。房主进游戏后按 F10 邀请好友。真实双账号联机仍待验证。
- 动态血量：开房前可分别开关 Boss 和普通敌人的血量加成，各自设置 0–400%。同步协议为 SilkConnectScaling v2，请全员更新。
- 设置面板：游戏内按 F8 打开 SilkConnect 设置面板（语言、动态血量、灵活索敌、
  救援/观战、队友透明度、轻量道具特效、皮肤管理等；联机时全局房规由房主同步锁定）。
- 伤害排行：F1 开关本地 Boss 伤害排行面板（需房主开启排行开关）。
- 队友快捷传送：联机中按 F3 遵循随机序列依次传送在线队友（仅有一名队友时直接传送该队友，按键可在 BepInEx 配置 RandomTeleportKey 中修改）。
- 常用聊天命令（支持 Tab 自动补全与历史记录）：
  /tp <队友名>          传送到队友当前房间与位置（不改写个人复活点）
  /watch <队友名>       进入主动观战（隐身无敌、自动跟随换房、不计入血量倍率与索敌）
  /unwatch              退出观战并安全返回个人最后重生点（不扣念珠）
  /scopacity <0|25|50|75|100>  调节队友不透明度
  /sctools <on|off>     开关轻量队友红道具特效
- 进度共享规则（已定型）：
  * 共享：唯一永久道具/工具、制造金属、简易钥匙、苍白油、忆境纪念盒、面具/线轴碎片、
    工具袋/制作匣（4+4）、地图、钟道/管道/长椅、30 跳蚤、可结算任务、丝之心、
    6 项丝技能、基础纹章、滑翔/飞针/二段跳/蓄力斩/针琴/高跳（附 StoryGateGuard
    与 TimePasses 副作用保护），以及 Boss 与多波连战击败状态（默认开启，房主开房前
    可在 F8 房主规则中关闭；自动排除记忆之心、结局与无斗篷抓捕等高危战）。
  * 保留本地：原生死亡茧（仅自己可见并由自己打破，不受队友攻击或联机同步影响）、念珠、
    甲壳碎片、升针、个人装备/开槽、纹章升级与额外槽、图钉/标记/羽毛笔、三选一 SilkShot
    修复分支、章节/世界版本开关、记忆之心 Boss/连战、结局 Boss 与主线转幕。

[本包验证范围]
- $verificationSummary
- 详细列表与校验信息见 RELEASE-MANIFEST.json。
- 测试反馈请附带 <游戏目录>\BepInEx\LogOutput.log（安装器问题请附带 %LOCALAPPDATA%\SilkConnect\Installer\ 日志）。
"@
Set-Content -LiteralPath (Join-Path $stageDir '安装说明.txt') -Value $installGuide -Encoding UTF8

# Write RELEASE-MANIFEST.json
$payloadFiles = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File | Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
$manifestFiles = [Collections.Generic.List[object]]::new()
foreach ($f in $payloadFiles) {
    $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
    if ($rel -imatch 'TestHarness|DebugMod|QuickWarp|\.pdb$|\.dat$') {
        throw "Forbidden file detected in release staging directory: $rel"
    }
    $manifestFiles.Add([ordered]@{
        path   = $rel
        sha256 = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
        bytes  = [long]$f.Length
    })
}

$installerExeHash = (Get-FileHash -LiteralPath (Join-Path $stageDir '一键安装.exe') -Algorithm SHA256).Hash
if ((Get-FileHash -LiteralPath (Join-Path $stageDir 'SilkConnectInstaller.exe') -Algorithm SHA256).Hash -cne $installerExeHash) {
    throw 'Installer EXE alias hash differs from 一键安装.exe.'
}

$releaseManifest = [ordered]@{
    schemaVersion = 2
    product       = 'SilkConnect'
    version       = $Version
    channel       = $Channel
    packageLabel  = $label
    protocol      = $protocol
    builtUtc      = [DateTime]::UtcNow.ToString('o')
    game          = [ordered]@{
        product          = $target.product
        gameVersion      = $candidate.gameVersion
        steamBuild       = $candidate.steamBuild
        gameAssemblyMvid = $candidate.gameAssemblyMvid
        assemblySha256   = $target.expectedHashes.'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
    }
    bepinex       = [ordered]@{
        version       = $bepSpec.version
        archiveName   = $bepSpec.archiveName
        archiveSha256 = $bepZipHash
    }
    installer     = [ordered]@{
        exeName   = '一键安装.exe'
        aliasName = 'SilkConnectInstaller.exe'
        exeSha256 = $installerExeHash
    }
    optionalPackages = $optionalPackagesManifest
    candidate     = [ordered]@{
        pluginSha256      = $actualPluginHash
        pluginMvid        = $candidate.pluginMvid
        sourceInputCount  = $candidate.sourceInputCount
        sourceInputDigest = $candidate.sourceInputDigest
    }
    verification  = $verification
    files         = @($manifestFiles)
}
$releaseManifestPath = Join-Path $stageDir 'RELEASE-MANIFEST.json'
$releaseManifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $releaseManifestPath -Encoding UTF8

# Write SHA256SUMS.txt covering every file except SHA256SUMS.txt itself
$allForSums = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File |
    Where-Object { $_.Name -cne 'SHA256SUMS.txt' } |
    Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
$sumLines = [Collections.Generic.List[string]]::new()
$expectedMap = @{}
foreach ($f in $allForSums) {
    $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
    $h = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    $expectedMap[$rel] = $h
    $sumLines.Add("$h  $rel")
}
$sumsPath = Join-Path $stageDir 'SHA256SUMS.txt'
$sumLines | Set-Content -LiteralPath $sumsPath -Encoding UTF8

# Build deterministic ZIP with forward-slash relative paths
$zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    $allZipFiles = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File | Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
    foreach ($f in $allZipFiles) {
        $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $rel, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally {
    $zip.Dispose()
}

# Re-open ZIP and verify every entry hash & absence of forbidden files
$verifyZip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $seen = @{}
        foreach ($entry in $verifyZip.Entries) {
            if ($entry.FullName -imatch 'TestHarness|DebugMod|QuickWarp|\.pdb$|\.dat$') {
                throw "Forbidden entry inside release ZIP: $($entry.FullName)"
            }
            if ($entry.FullName -ceq 'SHA256SUMS.txt') { continue }
            $stream = $entry.Open()
            try {
                $hashBytes = $sha.ComputeHash($stream)
                $entryHash = ([BitConverter]::ToString($hashBytes)).Replace('-', '')
            } finally { $stream.Dispose() }
            if (!$expectedMap.ContainsKey($entry.FullName)) {
                throw "Unexpected entry inside release ZIP: $($entry.FullName)"
            }
            if ($entryHash -cne $expectedMap[$entry.FullName]) {
                throw "Checksum mismatch inside ZIP for $($entry.FullName): expected $($expectedMap[$entry.FullName]), actual $entryHash"
            }
            $seen[$entry.FullName] = $true
        }
        if ($seen.Count -ne $expectedMap.Count) {
            throw "ZIP entry count mismatch: expected $($expectedMap.Count), verified $($seen.Count)."
        }
    } finally { $sha.Dispose() }
} finally {
    $verifyZip.Dispose()
}

$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$zipBytes = (Get-Item -LiteralPath $zipPath).Length
$zipShaPath = "$zipPath.sha256"
"$zipHash  $(Split-Path -Leaf $zipPath)" | Set-Content -LiteralPath $zipShaPath -Encoding UTF8

$out = [ordered]@{
    status          = 'packaged'
    label           = $label
    version         = $Version
    channel         = $Channel
    protocol        = $protocol
    stageDir        = $stageDir
    zipPath         = $zipPath
    zipSha256       = $zipHash
    zipBytes        = $zipBytes
    zipShaFile      = $zipShaPath
    pluginSha256      = $actualPluginHash
    installerSha256   = $installerExeHash
    bepinexSha256     = $bepZipHash
    coopActionsSha256 = if ($coopBundle) { $coopBundle.dllSha256 } else { $null }
    entries           = $expectedMap.Count + 1
}
Write-Output ($out | ConvertTo-Json -Depth 6)
