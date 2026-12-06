param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile = 'probe',
    [string]$GamePath = $env:SILKSONG_PATH,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateRange(5, 120)][int]$StartupTimeout = 45,
    [switch]$EnableWarp,
    [switch]$Silent,
    [switch]$Visible,
    [switch]$QuickWarp,
    [switch]$DebugMod,
    [switch]$WithSSMP,
    [switch]$RoomTest,
    [switch]$RoomTestAudio,
    [switch]$TrustGuestProgress,
    [switch]$BossRanking,
    [switch]$TeammateStatus,
    [switch]$ForceFullCopy,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PrebuiltPluginSha256,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PrebuiltHarnessSha256
)

$ErrorActionPreference = 'Stop'
if (($BossRanking -or $TeammateStatus) -and !$RoomTest) { throw 'The cooperation test switches require -RoomTest.' }
if ($Visible -and ($Silent -or $RoomTest)) { throw '-Visible cannot be combined with -Silent or -RoomTest.' }
if ($RoomTestAudio -and !$RoomTest) { throw '-RoomTestAudio requires -RoomTest.' }
$Silent = !$Visible
if ($RoomTest) { $WithSSMP = $true }
if ($Silent -or $QuickWarp -or $DebugMod) { $EnableWarp = $true }
if (-not $GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
$source = (Resolve-Path -LiteralPath $GamePath).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path

$targetConfig = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw | ConvertFrom-Json
$product = $targetConfig.product
$exe = "$product.exe"
$data = "${product}_Data"
$metadata = "$data\globalgamemanagers"
$bootConfig = "$data\boot.config"
$gameAssembly = "$data\Managed\Assembly-CSharp.dll"
$originalCompany = 'Team Cherry'

$expectedHashes = @{}
foreach ($prop in $targetConfig.expectedHashes.PSObject.Properties) {
    $expectedHashes[$prop.Name] = [string]$prop.Value
}
foreach ($file in $expectedHashes.Keys) {
    if ((Get-FileHash -LiteralPath (Join-Path $source $file)).Hash -ne $expectedHashes[$file]) {
        throw "Unsupported game build for isolated launch ($file). See docs/DEVELOPMENT.md."
    }
}

if (!$PrebuiltPluginSha256) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -GamePath $source -Configuration $Configuration -WithSSMP:$WithSSMP -NoHarness:(!$EnableWarp)
}
$plugin = Join-Path $repo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll"
$pluginSha256 = (Get-FileHash -LiteralPath $plugin).Hash
if ($PrebuiltPluginSha256 -and $pluginSha256 -ne $PrebuiltPluginSha256) {
    throw "The prebuilt plugin changed: expected $PrebuiltPluginSha256, found $pluginSha256."
}
$harness = Join-Path $repo "src\SilkConnect.TestHarness\bin\$Configuration\netstandard2.1\SilkConnect.TestHarness.dll"
$harnessSha256 = $null
if ($EnableWarp) {
    if (!(Test-Path -LiteralPath $harness -PathType Leaf)) {
        throw "Missing test harness build at $harness. Run Build.ps1 without -NoHarness."
    }
    $harnessSha256 = (Get-FileHash -LiteralPath $harness).Hash
    if ($PrebuiltHarnessSha256 -and $harnessSha256 -ne $PrebuiltHarnessSha256) {
        throw "The prebuilt test harness changed: expected $PrebuiltHarnessSha256, found $harnessSha256."
    }
}

function Copy-ReadOnlyAssetsWithHardLinks([string]$SourceDir, [string]$DestDir, [bool]$AllowHardLinks) {
    if (!(Test-Path -LiteralPath $SourceDir)) { return 'none' }
    $srcRoot = [IO.Path]::GetPathRoot($SourceDir)
    $dstRoot = [IO.Path]::GetPathRoot($DestDir)
    $useHardLinks = $false
    if ($AllowHardLinks -and $srcRoot -and $dstRoot -and ($srcRoot -ieq $dstRoot)) {
        try {
            $driveLetter = $srcRoot.TrimEnd('\', ':')
            $vol = Get-Volume -DriveLetter $driveLetter -ErrorAction SilentlyContinue
            if ($vol -and $vol.FileSystem -eq 'NTFS') { $useHardLinks = $true }
        } catch { $useHardLinks = $false }
    }

    if ($useHardLinks) {
        if (!('SilkConnectNativeLink' -as [type])) {
            Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SilkConnectNativeLink {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
"@
        }
        [void](New-Item -ItemType Directory -Path $DestDir -Force)
        $prefixLen = $SourceDir.TrimEnd('\').Length + 1
        foreach ($sub in (Get-ChildItem -LiteralPath $SourceDir -Recurse -Directory)) {
            $rel = $sub.FullName.Substring($prefixLen)
            [void](New-Item -ItemType Directory -Path (Join-Path $DestDir $rel) -Force)
        }
        foreach ($file in (Get-ChildItem -LiteralPath $SourceDir -Recurse -File)) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            $rel = $file.FullName.Substring($prefixLen)
            $targetPath = Join-Path $DestDir $rel
            # Native Win32 needs extended paths for the longer profile staging paths.
            $linkPath = '\\?\' + $targetPath
            $assetPath = '\\?\' + $file.FullName
            if (![SilkConnectNativeLink]::CreateHardLinkW($linkPath, $assetPath, [IntPtr]::Zero)) {
                $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
                throw "CreateHardLinkW failed for '$rel' (Win32 error $err)."
            }
        }
        return 'hardlink'
    }

    [void](New-Item -ItemType Directory -Path $DestDir -Force)
    $copyArgs = @($SourceDir, $DestDir, '/E', '/XJ', '/R:0', '/W:0', '/NJH', '/NJS', '/NP', '/NFL', '/NDL')
    & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'robocopy' -Arguments $copyArgs -SuccessExitCodes (0..7)
    return 'copy'
}

$profileRoot = Join-Path $repo "artifacts\profiles\$Profile"
foreach ($directory in @((Join-Path $repo 'artifacts'), (Join-Path $repo 'artifacts\profiles'), $profileRoot)) {
    [void](New-Item -ItemType Directory -Path $directory -Force)
    if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Profile directories must be local directories: $directory"
    }
}

# Keep setup and launch mutually exclusive for a profile. The live-process check also covers a previous invocation.
$lease = [IO.File]::Open((Join-Path $profileRoot 'launch.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $game = Join-Path $profileRoot 'game'
    $launchExe = Join-Path $game $exe
    if (Get-Process -Name $product -ErrorAction SilentlyContinue | Where-Object Path -eq $launchExe) {
        throw "Profile '$Profile' is already running."
    }

    $profileFile = Join-Path $profileRoot 'profile.json'
    if (Test-Path -LiteralPath $profileFile) {
        $identity = Get-Content -LiteralPath $profileFile -Raw | ConvertFrom-Json
        if ($identity.company -cnotmatch '^SC[0-9a-f]{9}$') { throw "Invalid profile identity: $profileFile" }
    } else {
        $identity = [pscustomobject]@{ company = 'SC' + [guid]::NewGuid().ToString('N').Substring(0, 9) }
        $identity | ConvertTo-Json | Set-Content -LiteralPath $profileFile -Encoding UTF8
    }

    $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow\$($identity.company)\$product"
    $streamingAssetsMode = 'existing'
    # Prepare a fresh staging directory on first launch so a failed copy cannot become a runnable profile.
    $readyMarker = Join-Path $game '.silkconnect-profile'
    if (-not (Test-Path -LiteralPath $readyMarker)) {
        if (Test-Path -LiteralPath $game) { throw "An unrecognized game directory already exists: $game" }
        $stage = Join-Path $profileRoot ('staging-' + [guid]::NewGuid().ToString('N'))
        [void](New-Item -ItemType Directory -Path $stage)
        try {
            $fileList = @($exe, 'UnityPlayer.dll', 'UnityCrashHandler64.exe', 'winhttp.dll', 'doorstop_config.ini')
            foreach ($file in $fileList) { Copy-Item -LiteralPath (Join-Path $source $file) -Destination $stage }
            # Copy everything except the 7.7 GB read-only StreamingAssets directory, which is hardlinked on NTFS.
            $stageData = Join-Path $stage $data
            [void](New-Item -ItemType Directory -Path $stageData -Force)
            $dataCopyArgs = @((Join-Path $source $data), $stageData, '/E', '/XJ', '/XD', (Join-Path $source "$data\StreamingAssets"), '/XF', 'steam_api64.dll', '/R:0', '/W:0', '/NJH', '/NJS', '/NP', '/NFL', '/NDL')
            & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'robocopy' -Arguments $dataCopyArgs -SuccessExitCodes (0..7)
            $streamingAssetsMode = Copy-ReadOnlyAssetsWithHardLinks (Join-Path $source "$data\StreamingAssets") (Join-Path $stageData 'StreamingAssets') (!$ForceFullCopy)

            foreach ($dir in @('MonoBleedingEdge', 'D3D12', 'BepInEx\core')) {
                $destination = Join-Path $stage $dir
                [void](New-Item -ItemType Directory -Path $destination -Force)
                $copyArgs = @((Join-Path $source $dir), $destination, '/E', '/XJ', '/XF', 'steam_api64.dll', '/R:0', '/W:0', '/NJH', '/NJS', '/NP', '/NFL', '/NDL')
                try { & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'robocopy' -Arguments $copyArgs -SuccessExitCodes (0..7) }
                catch { throw "Could not copy $dir to the isolated profile. $($_.Exception.Message)" }
            }

            # Unity's serialized company string is length-prefixed. Preserve its width and all file offsets.
            $path = Join-Path $stage $metadata
            $bytes = [IO.File]::ReadAllBytes($path)
            $companyBytes = [Text.Encoding]::ASCII.GetBytes($identity.company)
            $view = [Text.Encoding]::ASCII.GetString($bytes)
            $offset = $view.IndexOf($originalCompany, [StringComparison]::Ordinal)
            if ($offset -lt 4 -or $view.LastIndexOf($originalCompany, [StringComparison]::Ordinal) -ne $offset -or
                [BitConverter]::ToInt32($bytes, $offset - 4) -ne $companyBytes.Length) {
                throw 'The copied Unity PlayerSettings company field did not match the verified layout.'
            }
            [Array]::Copy($companyBytes, 0, $bytes, $offset, $companyBytes.Length)
            [IO.File]::WriteAllBytes($path, $bytes)
            $identity.company | Set-Content -LiteralPath (Join-Path $stage '.silkconnect-profile') -Encoding ASCII
            Move-Item -LiteralPath $stage -Destination $game
        } catch {
            if (Test-Path -LiteralPath $stage) {
                try { [IO.Directory]::Delete($stage, $true) } catch { }
            }
            throw
        }
    }

    # Unity otherwise forwards the launch to the already running instance. Use the
    # verified config and remove the standalone single-instance key only in the copy.
    $profileBoot = Join-Path $game $bootConfig
    $originalBoot = [IO.File]::ReadAllText((Join-Path $source $bootConfig))
    $isolatedBoot = $originalBoot -replace '(?m)^single-instance=\r?\n', ''
    $copiedBoot = [IO.File]::ReadAllText($profileBoot)
    if ($copiedBoot -ceq $originalBoot) {
        [IO.File]::WriteAllText($profileBoot, $isolatedBoot)
    } elseif ($copiedBoot -cne $isolatedBoot) {
        throw 'Profile boot config changed. Use a fresh profile.'
    }

    $profileMetadata = Join-Path $game $metadata
    $profileBytes = [IO.File]::ReadAllBytes($profileMetadata)
    $profileView = [Text.Encoding]::ASCII.GetString($profileBytes)
    $companyOffset = $profileView.IndexOf($identity.company, [StringComparison]::Ordinal)
    if ($companyOffset -lt 4 -or [BitConverter]::ToInt32($profileBytes, $companyOffset - 4) -ne $originalCompany.Length -or
        (Get-Content -LiteralPath $readyMarker) -cne $identity.company) {
        throw 'Profile identity does not match its copied PlayerSettings.'
    }
    # Check the entire patched file by reversing the one expected difference in memory.
    [Array]::Copy([Text.Encoding]::ASCII.GetBytes($originalCompany), 0, $profileBytes, $companyOffset, $originalCompany.Length)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $restoredHash = [BitConverter]::ToString($algorithm.ComputeHash($profileBytes)).Replace('-', '') }
    finally { $algorithm.Dispose() }
    if ($restoredHash -ne $expectedHashes[$metadata]) { throw 'Profile PlayerSettings changed. Use a fresh profile.' }
    foreach ($file in @($gameAssembly, 'UnityPlayer.dll')) {
        if ((Get-FileHash -LiteralPath (Join-Path $game $file)).Hash -ne $expectedHashes[$file]) {
            throw "Profile runtime changed ($file). Use a fresh profile."
        }
    }
    if (Test-Path -LiteralPath (Join-Path $game "$data\Plugins\x86_64\steam_api64.dll")) {
        throw 'Steam integration was found in the test profile. Use a fresh offline profile.'
    }

    $plugins = Join-Path $game 'BepInEx\plugins'
    [void](New-Item -ItemType Directory -Path $plugins -Force)
    if (Get-ChildItem -LiteralPath $plugins -Force | Where-Object Name -notin @('SilkConnect.dll', 'SilkConnect.TestHarness.dll', 'QuickWarp.dll', 'DebugMod', 'Silksong.Modlist', 'SSMP', 'SilkConnect')) {
        throw "Unexpected plugin entries in $plugins. Use a fresh profile."
    }
    $silkDataDir = Join-Path $plugins 'SilkConnect'
    if (Test-Path -LiteralPath $silkDataDir) {
        if ((Get-Item -LiteralPath $silkDataDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected plugin path $silkDataDir" }
        foreach ($entry in (Get-ChildItem -LiteralPath $silkDataDir -Recurse -Force)) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected plugin path $($entry.FullName)" }
            if (!$entry.PSIsContainer -and $entry.Extension -in @('.dll', '.exe')) { throw "Unexpected binary in SilkConnect data directory: $($entry.FullName)" }
        }
    }
    $debugModSha256 = $null
    $debugModFiles = @{}
    foreach ($prop in $targetConfig.upstream.debugModFiles.PSObject.Properties) { $debugModFiles[$prop.Name] = [string]$prop.Value }
    # Installed DebugMod files are pinned and checked even when this launch disables it.
    foreach ($dir in @('DebugMod', 'Silksong.Modlist')) {
        $dirPath = Join-Path $plugins $dir
        if (!(Test-Path -LiteralPath $dirPath)) { continue }
        if ((Get-Item -LiteralPath $dirPath).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected plugin path $dirPath" }
        foreach ($entry in (Get-ChildItem -LiteralPath $dirPath -Recurse -Force)) {
            $key = $entry.FullName.Substring($plugins.Length + 1).Replace('\', '/')
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (!$entry.PSIsContainer -and (!$debugModFiles.ContainsKey($key) -or (Get-FileHash -LiteralPath $entry.FullName).Hash -ne $debugModFiles[$key]))) {
                throw "Unexpected plugin file $($entry.FullName)"
            }
        }
    }
    if ($DebugMod) {
        $archive = & (Join-Path $PSScriptRoot 'Get-DebugMod.ps1')
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            foreach ($key in $debugModFiles.Keys) {
                $file = Join-Path $plugins $key
                [void](New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force)
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($key), $file, $true)
                if ((Get-FileHash -LiteralPath $file).Hash -ne $debugModFiles[$key]) { throw "DebugMod file checksum mismatch: $key" }
            }
        } finally { $zip.Dispose() }
        $debugModSha256 = $debugModFiles['DebugMod/DebugMod.dll']
    } else {
        foreach ($key in $debugModFiles.Keys) {
            $file = Join-Path $plugins $key
            if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
        }
    }
    $ssmpDir = Join-Path $plugins 'SSMP'
    $ssmpHashes = @{}
    foreach ($prop in $targetConfig.upstream.ssmpFiles.PSObject.Properties) { $ssmpHashes[$prop.Name] = [string]$prop.Value }
    if (Test-Path -LiteralPath $ssmpDir) {
        $ssmpEntry = Get-Item -LiteralPath $ssmpDir
        if (!$ssmpEntry.PSIsContainer -or ($ssmpEntry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected plugin path $ssmpDir"
        }
        foreach ($entry in (Get-ChildItem -LiteralPath $ssmpDir -Force)) {
            if (!$entry.PSIsContainer -and !($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                $entry.Name -in @('key.pem', 'cert.cer', 'authorized.json', 'banned.json', 'whitelist.json') -and $entry.Length -le 16384) { continue }
            if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                !$ssmpHashes.ContainsKey($entry.Name) -or (Get-FileHash -LiteralPath $entry.FullName).Hash -ne $ssmpHashes[$entry.Name]) {
                throw "Unexpected plugin file $($entry.FullName)"
            }
        }
    }
    $ssmpSha256 = $null
    if ($WithSSMP) {
        $ssmpSource = & (Join-Path $PSScriptRoot 'Get-SSMP.ps1')
        [void](New-Item -ItemType Directory -Path $ssmpDir -Force)
        foreach ($name in $ssmpHashes.Keys) { Copy-Item -LiteralPath (Join-Path $ssmpSource $name) -Destination $ssmpDir -Force }
        $ssmpSha256 = $ssmpHashes['SSMP.dll']
    } else {
        foreach ($name in $ssmpHashes.Keys) {
            $file = Join-Path $ssmpDir $name
            if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
        }
    }
    $quickWarpSha256 = $null
    $installedQuickWarp = Join-Path $plugins 'QuickWarp.dll'
    if ($QuickWarp) {
        $upstream = & (Join-Path $PSScriptRoot 'Get-QuickWarp.ps1')
        $quickWarpSha256 = (Get-FileHash -LiteralPath $upstream).Hash
        Copy-Item -LiteralPath $upstream -Destination $installedQuickWarp -Force
    } elseif (Test-Path -LiteralPath $installedQuickWarp) {
        if ((Get-FileHash -LiteralPath $installedQuickWarp).Hash -ne $targetConfig.upstream.quickWarpDllSha256) {
            throw 'Unexpected QuickWarp.dll in the profile.'
        }
        Move-Item -LiteralPath $installedQuickWarp -Destination (Join-Path $profileRoot 'QuickWarp.dll.disabled') -Force
    }
    $installedPlugin = Join-Path $plugins 'SilkConnect.dll'
    Copy-Item -LiteralPath $plugin -Destination $installedPlugin -Force
    if ((Get-FileHash -LiteralPath $installedPlugin).Hash -ne $pluginSha256) {
        throw "Copied plugin does not match the selected build ($pluginSha256)."
    }
    $installedHarness = Join-Path $plugins 'SilkConnect.TestHarness.dll'
    if ($EnableWarp) {
        Copy-Item -LiteralPath $harness -Destination $installedHarness -Force
        if ((Get-FileHash -LiteralPath $installedHarness).Hash -ne $harnessSha256) {
            throw "Copied test harness does not match the selected build ($harnessSha256)."
        }
    } elseif (Test-Path -LiteralPath $installedHarness -PathType Leaf) {
        Remove-Item -LiteralPath $installedHarness -Force
    }

    $runsRoot = Join-Path $profileRoot 'runs'
    [void](New-Item -ItemType Directory -Path $runsRoot -Force)
    # Closed runs retain a copy of the log before the next launch replaces it.
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    $run = Join-Path $runsRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    [void](New-Item -ItemType Directory -Path $run)
    $unityLog = Join-Path $run 'Player.log'
    $eventLog = Join-Path $run 'events.jsonl'
    $bepinexLog = Join-Path $game 'BepInEx\LogOutput.log'
    if (Test-Path -LiteralPath $bepinexLog) {
        if (!$previousRun) { throw 'Found an existing BepInEx log without a run directory.' }
        Move-Item -LiteralPath $bepinexLog -Destination (Join-Path $previousRun.FullName 'BepInEx.log') -Force
    }
    $manifest = [ordered]@{
        profile = $Profile
        warpEnabled = [bool]$EnableWarp
        roomTest = [bool]$RoomTest
        roomTestAudio = [bool]$RoomTestAudio
        trustGuestProgress = [bool]$TrustGuestProgress
        silent = [bool]$Silent
        streamingAssetsMode = $streamingAssetsMode
        quickWarpSha256 = $quickWarpSha256
        debugModSha256 = $debugModSha256
        ssmpSha256 = $ssmpSha256
        gameVersion = $targetConfig.gameVersion
        steamBuild = $targetConfig.steamBuild
        gameAssemblySha256 = $expectedHashes[$gameAssembly]
        unityPlayerSha256 = $expectedHashes['UnityPlayer.dll']
        bepinexSha256 = (Get-FileHash -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.dll')).Hash
        pluginSha256 = $pluginSha256
        testHarnessSha256 = $harnessSha256
        storage = $storage
        unityLog = $unityLog
        eventLog = $eventLog
        liveBepInExLog = $bepinexLog
        archivedBepInExLog = Join-Path $run 'BepInEx.log'
        startedUtc = [DateTime]::UtcNow.ToString('o')
    }
    $runFile = Join-Path $run 'run.json'
    $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
    if ($EnableWarp) {
        $pendingRequest = Join-Path $game 'BepInEx\SilkConnect.warp.request'
        if (Test-Path -LiteralPath $pendingRequest -PathType Leaf) { Remove-Item -LiteralPath $pendingRequest }
    }
    if ($TrustGuestProgress) {
        if (!$RoomTest) { throw '-TrustGuestProgress is only allowed for isolated room tests.' }
        $roomConfig = Join-Path $game 'BepInEx\config\org.silkconnect.room.cfg'
        if (!(Test-Path -LiteralPath $roomConfig -PathType Leaf)) {
            [void](New-Item -ItemType Directory -Path (Split-Path -Parent $roomConfig) -Force)
            [IO.File]::WriteAllText($roomConfig, "[Cooperation]`r`nTrustGuestProgress = true`r`n", [Text.UTF8Encoding]::new($false))
        } else {
            $configText = [IO.File]::ReadAllText($roomConfig)
            if ($configText -match '(?m)^\s*TrustGuestProgress\s*=') {
                $configText = [regex]::Replace($configText, '(?m)^\s*TrustGuestProgress\s*=\s*(?:true|false)\s*$', 'TrustGuestProgress = true')
            } elseif ($configText -match '(?m)^\[Cooperation\]\s*$') {
                $configText = [regex]::Replace($configText, '(?m)^\[Cooperation\]\s*$', "[Cooperation]`r`nTrustGuestProgress = true")
            } else { $configText += "`r`n[Cooperation]`r`nTrustGuestProgress = true`r`n" }
            [IO.File]::WriteAllText($roomConfig, $configText, [Text.UTF8Encoding]::new($false))
        }
        if (!(Select-String -LiteralPath $roomConfig -Pattern '^\s*TrustGuestProgress\s*=\s*true\s*$' -Quiet)) {
            throw 'Could not verify TrustGuestProgress test configuration.'
        }
    }
    $launchArguments = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`""
    if ($EnableWarp) { $launchArguments += ' --silkconnect-debug-warp' }
    if ($RoomTest) { $launchArguments += ' --silkconnect-room-test' }
    if ($BossRanking) { $launchArguments += ' --silkconnect-boss-ranking' }
    if ($TeammateStatus) { $launchArguments += ' --silkconnect-teammate-status' }
    $windowStyle = 'Normal'
    if ($QuickWarp) { $launchArguments += ' --silkconnect-quickwarp' }
    if ($Silent) {
        $windowStyle = 'Hidden'
        $launchArguments += ' --silkconnect-silent'
        if ($RoomTestAudio) { $launchArguments += ' --silkconnect-room-test-audio' }
        else { $launchArguments += ' -noaudio' }
    }
    $process = Start-Process -FilePath $launchExe -WorkingDirectory $game -WindowStyle $windowStyle -PassThru `
        -ArgumentList $launchArguments

    try {
        $manifest.pid = $process.Id
        $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
        $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeout)
        do {
            Start-Sleep -Milliseconds 150
            if ($process.HasExited) { throw "Game exited during startup ($($process.ExitCode)). Logs: $run" }
            if (-not (Test-Path -LiteralPath $bepinexLog)) { continue }
            $line = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=probe\.storage .+ persistentPath="([^"]+)"' |
                Select-Object -First 1
            if (!$line) { continue }

            $actual = $line.Matches[0].Groups[1].Value.Replace('/', '\')
            if ($actual -ne $storage) {
                throw "Unexpected Unity storage path: $actual (expected $storage)."
            }
            if ($line.Line -notmatch (' company="' + [regex]::Escape($identity.company) + '"')) {
                throw 'Unity company did not match the test profile.'
            }
            if ($EnableWarp) {
                if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.menuReady ' -Quiet)) { continue }
                $warpLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=warp\.enabled run=([0-9a-f]{32}) ' | Select-Object -Last 1
                if (!$warpLine) { continue }
                $manifest.run = $warpLine.Matches[0].Groups[1].Value
                $rpcLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=rpc\.ready .+ port=(\d+)' | Select-Object -Last 1
                if ($rpcLine) { $manifest.rpcPort = [int]$rpcLine.Matches[0].Groups[1].Value }
            }
            if ($WithSSMP -and !(Select-String -LiteralPath $bepinexLog -Pattern '\[room\] client\.ready' -Quiet)) { continue }
            if ($Silent) {
                $process.Refresh()
                if ($process.MainWindowHandle -ne [IntPtr]::Zero) { throw "Silent profile has a visible main window. Logs: $run" }
                $expectedMute = ([string](-not $RoomTestAudio)).ToLowerInvariant()
                $silentLine = Select-String -LiteralPath $bepinexLog -Pattern ('\[probe\] event=debug\.silent .*muted=' + $expectedMute) | Select-Object -First 1
                if (!$silentLine) {
                    throw "Silent profile did not confirm the requested Unity audio configuration. Logs: $run"
                }
                $manifest.windowHiddenAtStartup = $true
                $manifest.audioMutedAtStartup = !$RoomTestAudio
                if ($silentLine.Line -match 'vSync=0 targetFps=60') {
                    $manifest.fpsCappedAtStartup = $true
                }
            }
            $manifest.storageVerified = $true
            $manifest.readyUtc = [DateTime]::UtcNow.ToString('o')
            $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
            Write-Output "Profile $Profile (PID $($process.Id)) is running."
            Write-Output "Run manifest: $runFile"
            Write-Output "Probe log: $bepinexLog"
            if ($manifest.rpcPort) { Write-Output "RPC endpoint: http://127.0.0.1:$($manifest.rpcPort)/rpc" }
            return
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "SilkConnect startup was not verified in ${StartupTimeout}s. Logs: $run"
    } catch {
        if (!$process.HasExited) {
            # This is the process we just launched. Hidden clients have no main window to close.
            Stop-Process -InputObject $process -ErrorAction SilentlyContinue
        }
        throw
    }
} finally {
    $lease.Dispose()
}
