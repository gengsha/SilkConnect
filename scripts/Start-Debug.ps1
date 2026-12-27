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
    [switch]$LegacyGuestProgressDisabled,
    [switch]$BossRanking,
    [switch]$TeammateStatus,
    [switch]$ForceFullCopy,
    [ValidateSet('Host', 'Guest', 'ThirdClient')][string]$RuntimeSlot,
    [ValidateRange(640, 3840)][int]$ScreenWidth = 1280,
    [ValidateRange(360, 2160)][int]$ScreenHeight = 720,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PrebuiltPluginSha256,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PrebuiltHarnessSha256,
    [hashtable]$BenchPackTest,
    [string]$ExtensionPluginDll,
    [string]$SkinRoots,
    [ValidateRange(1,4096)][int]$SkinBudgetMiB,
    [string]$PrebuiltPluginPath
)

$ErrorActionPreference = 'Stop'
if (($BossRanking -or $TeammateStatus) -and !$RoomTest) { throw 'The cooperation test switches require -RoomTest.' }
if ($RoomTestAudio -and !$RoomTest) { throw '-RoomTestAudio requires -RoomTest.' }
if ($LegacyGuestProgressDisabled -and !$RoomTest) { throw '-LegacyGuestProgressDisabled requires -RoomTest.' }
if ($PrebuiltPluginPath -and (!$RoomTest -or !$PrebuiltPluginSha256)) { throw '-PrebuiltPluginPath requires -RoomTest and -PrebuiltPluginSha256.' }
if ($SkinBudgetMiB -and !$RoomTest) { throw '-SkinBudgetMiB requires -RoomTest.' }
if ($SkinRoots) {
    if (!$RoomTest) { throw '-SkinRoots requires -RoomTest.' }
    $SkinRoots = ($SkinRoots.Split(';') | ForEach-Object {
        $path = (Resolve-Path -LiteralPath $_.Trim()).ProviderPath
        if ($path -match '[";\r\n]' -or $path.EndsWith('\')) { throw "Invalid skin root: $path" }
        $path
    }) -join ';'
}
# Global test policy: always launch visible normal windows, default-muted in-process (press F7 while focused to toggle audio).
$Silent = $true
if ($RoomTest) { $WithSSMP = $true }
if ($Silent -or $QuickWarp -or $DebugMod -or $RoomTest) { $EnableWarp = $true }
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

$skipBuildFromEnvironment = $env:SILKCONNECT_SKIP_BUILD -match '^(?i:true|1|yes)$'
if (!$PrebuiltPluginSha256 -and !$skipBuildFromEnvironment) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -GamePath $source -Configuration $Configuration -WithSSMP:$WithSSMP -NoHarness:(!$EnableWarp)
}
$plugin = Join-Path $repo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll"
if ($PrebuiltPluginPath) { $plugin = (Resolve-Path -LiteralPath $PrebuiltPluginPath).Path }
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
$runtimeRoot = Join-Path $repo 'test-runtime'
if (!$RuntimeSlot) {
    if ($env:SILKCONNECT_RUNTIME_SLOT) {
        if ($env:SILKCONNECT_RUNTIME_SLOT -notin @('Host', 'Guest', 'ThirdClient')) { throw 'SILKCONNECT_RUNTIME_SLOT must be Host, Guest or ThirdClient.' }
        $RuntimeSlot = $env:SILKCONNECT_RUNTIME_SLOT
    }
    elseif ($Profile -match '(?i)(?:third|client3|side-c)|(?:^|[-_])c\d*$') { $RuntimeSlot = 'ThirdClient' }
    elseif ($Profile -match '(?i)(?:^|[-_])a\d*$') { $RuntimeSlot = 'Host' }
    elseif ($Profile -match '(?i)(?:guest|client2|side-b)|(?:^|[-_])b\d*$') { $RuntimeSlot = 'Guest' }
    else { $RuntimeSlot = 'Host' }
}
if ($ForceFullCopy) { throw '-ForceFullCopy is disabled; use one of the fixed runtime slots.' }
foreach ($directory in @((Join-Path $repo 'artifacts'), (Join-Path $repo 'artifacts\profiles'), $profileRoot)) {
    [void](New-Item -ItemType Directory -Path $directory -Force)
    if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Profile directories must be local directories: $directory" }
}
$game = Join-Path $runtimeRoot $RuntimeSlot
$slotMarker = Join-Path $game '.silkconnect-test-slot'
if (!(Test-Path -LiteralPath $slotMarker -PathType Leaf)) { throw "Prepared runtime slot is missing: $game. Run Prepare-TestRuntime.ps1." }
$launchExe = Join-Path $game $exe
# A slot lock protects both its physical mutable directories and profile junctions.
$lease = [IO.File]::Open((Join-Path $runtimeRoot ($RuntimeSlot + '.lock')), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $profileGameLink = Join-Path $profileRoot 'game'
    if (Test-Path -LiteralPath $profileGameLink) {
        $existingGame = Get-Item -LiteralPath $profileGameLink -Force
        if (!($existingGame.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Refusing to replace an existing physical profile game copy: $profileGameLink" }
        $existingTarget = (Resolve-Path -LiteralPath $profileGameLink).Path
        if ($existingTarget -ine [IO.Path]::GetFullPath($game)) { [IO.Directory]::Delete($profileGameLink, $false) }
    }
    if (!(Test-Path -LiteralPath $profileGameLink)) { New-Item -ItemType Junction -Path $profileGameLink -Target $game | Out-Null }
    if (Get-Process -Name $product -ErrorAction SilentlyContinue | Where-Object Path -eq $launchExe) { throw "Runtime slot '$RuntimeSlot' is already running (profile '$Profile' cannot share it)." }

    # Steam replaces bundles on update: existing hard links can still point at an older build.
    # Check before changing any junctions. PlayerSettings and boot.config are isolated below.
    foreach ($file in $expectedHashes.Keys) {
        if ($file -in @($metadata, $bootConfig)) { continue }
        $copy = Join-Path $game $file
        if (!(Test-Path -LiteralPath $copy -PathType Leaf) -or (Get-FileHash -LiteralPath $copy).Hash -ne $expectedHashes[$file]) {
            throw "Stale runtime slot '$RuntimeSlot' ($file). Run Prepare-TestRuntime.ps1 -RefreshGameData -Slots $RuntimeSlot."
        }
    }

    foreach ($mutableName in @('config', 'plugins')) {
        $slotPath = Join-Path $game "BepInEx\$mutableName"
        $profilePath = Join-Path $profileRoot "BepInEx\$mutableName"
        [void](New-Item -ItemType Directory -Path $profilePath -Force)
        if (Test-Path -LiteralPath $slotPath) {
            $slotItem = Get-Item -LiteralPath $slotPath -Force
            if (!($slotItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                $entries = @(Get-ChildItem -LiteralPath $slotPath -Force)
                if ($entries.Count -gt 0) { throw "Unexpected shared runtime state blocks profile isolation: $slotPath" }
                Remove-Item -LiteralPath $slotPath -Force
            } else {
                $currentTarget = (Resolve-Path -LiteralPath $slotPath).Path
                if ($currentTarget -ine [IO.Path]::GetFullPath($profilePath)) { [IO.Directory]::Delete($slotPath, $false) }
            }
        }
        if (!(Test-Path -LiteralPath $slotPath)) { New-Item -ItemType Junction -Path $slotPath -Target $profilePath | Out-Null }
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
    $readyMarker = Join-Path $game '.silkconnect-profile'
    $slotCompany = if (Test-Path -LiteralPath $readyMarker -PathType Leaf) { (Get-Content -LiteralPath $readyMarker -Raw).Trim() } else { $originalCompany }
    $profileMetadata = Join-Path $game $metadata
    $profileBytes = [IO.File]::ReadAllBytes($profileMetadata)
    $profileView = [Text.Encoding]::ASCII.GetString($profileBytes)
    $companyOffset = $profileView.IndexOf($slotCompany, [StringComparison]::Ordinal)
    if ($companyOffset -lt 4 -or [BitConverter]::ToInt32($profileBytes, $companyOffset - 4) -ne $slotCompany.Length) { throw "Runtime slot PlayerSettings company field was not recognized: $profileMetadata" }
    if ($slotCompany.Length -ne $identity.company.Length) { throw 'Runtime slot and profile company names must have equal length.' }
    if ($slotCompany -cne $identity.company) {
        [Array]::Copy([Text.Encoding]::ASCII.GetBytes($identity.company), 0, $profileBytes, $companyOffset, $identity.company.Length)
        [IO.File]::WriteAllBytes($profileMetadata, $profileBytes)
        $identity.company | Set-Content -LiteralPath $readyMarker -Encoding ASCII
    }
    $streamingAssetsMode = 'fixed-slot-hardlink'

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
    if (Test-Path -LiteralPath (Join-Path $game "$data\Plugins\x86_64\steam_api64.dll")) {
        throw 'Steam integration was found in the test profile. Use a fresh offline profile.'
    }

    $plugins = Join-Path $game 'BepInEx\plugins'
    [void](New-Item -ItemType Directory -Path $plugins -Force)
    if (Get-ChildItem -LiteralPath $plugins -Force | Where-Object Name -notin @('SilkConnect.dll', 'SilkConnect.TestHarness.dll', 'SilkConnect.CoopActions.dll', 'QuickWarp.dll', 'DebugMod', 'Silksong.Modlist', 'SSMP', 'SilkConnect')) {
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
    foreach ($dir in @('DebugMod', 'Silksong.Modlist')) {
        $dirPath = Join-Path $plugins $dir
        if (!(Test-Path -LiteralPath $dirPath)) { continue }
        if ((Get-Item -LiteralPath $dirPath).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected plugin path $dirPath" }
        foreach ($entry in (Get-ChildItem -LiteralPath $dirPath -Recurse -Force)) {
            $key = $entry.FullName.Substring($plugins.Length + 1).Replace('\', '/')
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected plugin path $($entry.FullName)" }
            if ($entry.PSIsContainer) { continue }
            if (!$debugModFiles.ContainsKey($key)) { throw "Unexpected plugin file $($entry.FullName)" }
            $fileHash = (Get-FileHash -LiteralPath $entry.FullName).Hash
            if ($fileHash -cne $debugModFiles[$key]) {
                throw "Unexpected plugin checksum for $($entry.FullName)"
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
                !$ssmpHashes.ContainsKey($entry.Name)) {
                throw "Unexpected plugin file $($entry.FullName)"
            }
            $hash = (Get-FileHash -LiteralPath $entry.FullName).Hash
            if ($hash -cne $ssmpHashes[$entry.Name] -and
                !($entry.Name -ceq 'SSMP.dll' -and $hash -ceq $targetConfig.upstream.ssmpBaseDllSha256)) {
                throw "Unexpected plugin checksum for $($entry.FullName)"
            }
        }
    }
    $ssmpSha256 = $null
    if ($WithSSMP) {
        $ssmpSource = & (Join-Path $PSScriptRoot 'Get-SSMP.ps1') -GamePath $source
        [void](New-Item -ItemType Directory -Path $ssmpDir -Force)
        foreach ($name in $ssmpHashes.Keys) { Copy-Item -LiteralPath (Join-Path $ssmpSource $name) -Destination $ssmpDir -Force }
        $ssmpSha256 = (Get-FileHash -LiteralPath (Join-Path $ssmpDir 'SSMP.dll')).Hash
        if ($ssmpSha256 -cne $ssmpHashes['SSMP.dll']) { throw 'Installed SSMP runtime checksum mismatch.' }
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
    $extensionPluginSha256 = $null
    $installedExtension = Join-Path $plugins 'SilkConnect.CoopActions.dll'
    if ($ExtensionPluginDll) {
        $resolvedExtension = (Resolve-Path -LiteralPath $ExtensionPluginDll).Path
        $extensionPluginSha256 = (Get-FileHash -LiteralPath $resolvedExtension).Hash
        Copy-Item -LiteralPath $resolvedExtension -Destination $installedExtension -Force
        if ((Get-FileHash -LiteralPath $installedExtension).Hash -ne $extensionPluginSha256) {
            throw "Copied extension plugin does not match the selected build ($extensionPluginSha256)."
        }
    } elseif (Test-Path -LiteralPath $installedExtension -PathType Leaf) {
        Remove-Item -LiteralPath $installedExtension -Force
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
        if ($previousRun) {
            Move-Item -LiteralPath $bepinexLog -Destination (Join-Path $previousRun.FullName 'BepInEx.log') -Force
        } else {
            # Fixed runtime slots are shared by short-lived profile identities. An orphaned
            # BepInEx log is disposable slot state, not evidence for this new profile.
            Remove-Item -LiteralPath $bepinexLog -Force
        }
    }
    $closedRuns = @(Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name)
    if ($closedRuns.Count -gt 2) {
        foreach ($oldRun in ($closedRuns | Select-Object -First ($closedRuns.Count - 2))) { [IO.Directory]::Delete($oldRun.FullName, $true) }
    }
    if ($LegacyGuestProgressDisabled) {
        # Seed an old config to verify that the current plugin ignores this key.
        $roomConfig = Join-Path $game 'BepInEx\config\org.silkconnect.room.cfg'
        $trustPattern = '(?mi)^[ \t]*TrustGuestProgress[ \t]*=[^\r\n]*'
        $configText = if (Test-Path -LiteralPath $roomConfig -PathType Leaf) { [IO.File]::ReadAllText($roomConfig) } else { '' }
        $setting = 'TrustGuestProgress = false'
        if ($configText -match $trustPattern) {
            $configText = [regex]::Replace($configText, $trustPattern, $setting)
        } elseif ($configText -match '(?m)^\[Cooperation\][ \t]*(?=\r?$)') {
            $configText = [regex]::Replace($configText, '(?m)^\[Cooperation\][ \t]*(?=\r?$)', "[Cooperation]`r`n$setting")
        } else {
            $configText += "`r`n[Cooperation]`r`n$setting`r`n"
        }
        [IO.File]::WriteAllText($roomConfig, $configText, [Text.UTF8Encoding]::new($false))
    }
    $manifest = [ordered]@{
        profile = $Profile
        runtimeSlot = $RuntimeSlot
        warpEnabled = [bool]$EnableWarp
        roomTest = [bool]$RoomTest
        roomTestAudio = [bool]$RoomTestAudio
        silent = [bool]$Silent
        streamingAssetsMode = $streamingAssetsMode
        quickWarpSha256 = $quickWarpSha256
        debugModSha256 = $debugModSha256
        ssmpSha256 = $ssmpSha256
        gameVersion = $targetConfig.gameVersion
        steamBuild = $targetConfig.steamBuild
        gameAssemblySha256 = $expectedHashes[$gameAssembly]
        catalogSha256 = $expectedHashes["$data\StreamingAssets\aa\catalog.bin"]
        unityPlayerSha256 = $expectedHashes['UnityPlayer.dll']
        bepinexSha256 = (Get-FileHash -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.dll')).Hash
        pluginSha256 = $pluginSha256
        testHarnessSha256 = $harnessSha256
        extensionPluginSha256 = $extensionPluginSha256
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
    $launchArguments = "-screen-fullscreen 0 -screen-width $ScreenWidth -screen-height $ScreenHeight -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`""
    if ($EnableWarp) { $launchArguments += ' --silkconnect-debug-warp' }
    if ($RoomTest) { $launchArguments += ' --silkconnect-room-test' }
    if ($SkinRoots) { $launchArguments += " --silkconnect-skin-roots `"$SkinRoots`"" }
    if ($SkinBudgetMiB) { $launchArguments += " --silkconnect-skin-budget-mib $SkinBudgetMiB" }
    if ($BossRanking) { $launchArguments += ' --silkconnect-boss-ranking' }
    if ($TeammateStatus) { $launchArguments += ' --silkconnect-teammate-status' }
    $windowStyle = 'Normal'
    if ($QuickWarp) { $launchArguments += ' --silkconnect-quickwarp' }
    if ($Silent) {
        $launchArguments += ' --silkconnect-silent'
        if ($RoomTestAudio) { $launchArguments += ' --silkconnect-room-test-audio' }
    }
    if ($BenchPackTest) {
        if (!$RoomTest) { throw 'Bench pack requires an isolated room test.' }
        # Only the reviewed archive; never accept arbitrary extra plugins or change the slot allowlist.
        $expectedPack = '619EA41A3D276554F9B100041F883062F1555F8D1867CEF7A3A8BB240DB3BDEB'
        $packFile = [IO.File]::OpenRead($BenchPackTest.Path)
        try {
            if ((Get-FileHash -InputStream $packFile).Hash -ne $expectedPack) { throw 'Unexpected bench pack checksum.' }
            $packDir = Join-Path $run 'BenchPack'
            Expand-Archive -LiteralPath $BenchPackTest.Path -DestinationPath $packDir
        } finally { $packFile.Dispose() }
        $manifest.benchPackSha256 = $expectedPack
        $link = Join-Path $profileRoot 'BepInEx\plugins\BenchPack'
        $targetDir = Join-Path $packDir 'plugins'
        New-Item -ItemType Junction -Path $link -Target $targetDir | Out-Null
        $BenchPackTest.Links[$link] = $targetDir
    }
    $previousKeyboardOnly = $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY
    if ($RoomTest) { $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY = "1" }
    try {
        $process = Start-Process -FilePath $launchExe -WorkingDirectory $game -WindowStyle $windowStyle -PassThru `
            -ArgumentList $launchArguments
    } finally {
        if ($null -eq $previousKeyboardOnly) { Remove-Item Env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY -ErrorAction SilentlyContinue } else { $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY = $previousKeyboardOnly }
    }
    $logLimitMarker = Join-Path $run 'log-limit-exceeded.txt'
    $watchConfig = [ordered]@{ processId = $process.Id; paths = @($unityLog, $eventLog, $bepinexLog); maxBytes = 64MB; marker = $logLimitMarker } | ConvertTo-Json -Compress
    $watchConfigBase64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($watchConfig))
    # $PSHOME points at Windows PowerShell when launched by powershell.exe.
    # Resolve PowerShell 7 explicitly for the bounded log watcher.
    $pwshCommand = Get-Command -Name 'pwsh.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pwshCommand) { $pwshPath = $pwshCommand.Source }
    elseif ((Split-Path -Leaf $PSHOME) -ieq 'PowerShell' -and (Test-Path -LiteralPath (Join-Path $PSHOME 'pwsh.exe') -PathType Leaf)) { $pwshPath = Join-Path $PSHOME 'pwsh.exe' }
    else { throw 'The test log monitor requires pwsh.exe (PowerShell 7), but it was not found on PATH.' }
    $monitor = Start-Process -FilePath $pwshPath -WindowStyle Hidden -PassThru -ArgumentList @(
        '-NoProfile', '-File', (Join-Path $PSScriptRoot 'Monitor-TestLogs.ps1'), '-Config', $watchConfigBase64
    )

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
                if ($process.MainWindowHandle -eq [IntPtr]::Zero) { continue }
                $expectedMute = ([string](-not $RoomTestAudio)).ToLowerInvariant()
                $silentLine = Select-String -LiteralPath $bepinexLog -Pattern ('\[probe\] event=debug\.silent .*muted=' + $expectedMute) | Select-Object -First 1
                if (!$silentLine) {
                    throw "Test profile did not confirm the requested Unity audio configuration. Logs: $run"
                }
                $manifest.windowVisibleAtStartup = $true
                $manifest.windowHiddenAtStartup = $false
                $manifest.audioMutedAtStartup = !$RoomTestAudio
                if ($silentLine.Line -match 'audioToggleKey=([A-Za-z0-9_]+)') {
                    $manifest.audioToggleKey = $Matches[1]
                }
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

