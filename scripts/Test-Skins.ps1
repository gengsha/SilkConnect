[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [string]$HostSkinRoots = $env:SILKCONNECT_HOST_SKIN_ROOTS,
    [string]$GuestSkinRoots = $env:SILKCONNECT_GUEST_SKIN_ROOTS,
    [ValidateRange(0, 65534)][int]$Port = 0
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Skins test requires two isolated profiles.' }
if ([string]::IsNullOrWhiteSpace($HostSkinRoots) -or [string]::IsNullOrWhiteSpace($GuestSkinRoots)) {
    throw 'Pass -HostSkinRoots and -GuestSkinRoots (or set SILKCONNECT_HOST_SKIN_ROOTS / SILKCONNECT_GUEST_SKIN_ROOTS).'
}

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

if (!$PluginPath) {
    $PluginPath = (Resolve-Path -LiteralPath (Join-Path $repo 'src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll')).Path
} else {
    $PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
}
$pluginHash = (Get-FileHash -LiteralPath $PluginPath).Hash
$harnessHash = Get-RoomTestHarnessHash

$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/skins/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

function Start-IsolatedSkinClient([string]$profile, [string]$customPlugin, [string]$expectedHash, [string]$skinRoots) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

    $installedHarness = Join-Path $game 'BepInEx\plugins\SilkConnect.TestHarness.dll'
    $prebuiltHarness = Join-Path $repo 'src\SilkConnect.TestHarness\bin\Release\netstandard2.1\SilkConnect.TestHarness.dll'
    Copy-Item -LiteralPath $prebuiltHarness -Destination $installedHarness -Force
    if ((Get-FileHash -LiteralPath $installedHarness).Hash -ne $harnessHash) {
        throw "Test harness hash mismatch on '$profile'."
    }
    $installedPlugin = Join-Path $game 'BepInEx\plugins\SilkConnect.dll'
    Copy-Item -LiteralPath $customPlugin -Destination $installedPlugin -Force
    if ((Get-FileHash -LiteralPath $installedPlugin).Hash -ne $expectedHash) {
        throw "Custom plugin hash mismatch on '$profile'."
    }

    $bepinexLog = Join-Path $game 'BepInEx\LogOutput.log'
    if (Test-Path -LiteralPath $bepinexLog) {
        Move-Item -LiteralPath $bepinexLog -Destination (Join-Path $previousRun.FullName 'BepInEx.log') -Force
    }

    $run = Join-Path $runsRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    [void](New-Item -ItemType Directory -Path $run)
    $unityLog = Join-Path $run 'Player.log'
    $eventLog = Join-Path $run 'events.jsonl'
    $launchExe = Join-Path $game 'Hollow Knight Silksong.exe'
    $launchArgs = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`" --silkconnect-debug-warp --silkconnect-room-test --silkconnect-silent --silkconnect-skin-roots `"$skinRoots`""
    $proc = Start-Process -FilePath $launchExe -WorkingDirectory $game -WindowStyle Normal -PassThru -ArgumentList $launchArgs

    $manifest = [ordered]@{
        profile = $profile
        warpEnabled = $true
        roomTest = $true
        silent = $true
        gameVersion = $prevManifest.gameVersion
        steamBuild = $prevManifest.steamBuild
        gameAssemblySha256 = $prevManifest.gameAssemblySha256
        pluginSha256 = $expectedHash
        testHarnessSha256 = $prevManifest.testHarnessSha256
        storage = $prevManifest.storage
        unityLog = $unityLog
        eventLog = $eventLog
        liveBepInExLog = $bepinexLog
        archivedBepInExLog = Join-Path $run 'BepInEx.log'
        pid = $proc.Id
        startedUtc = [DateTime]::UtcNow.ToString('o')
    }
    $runFile = Join-Path $run 'run.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(50)
    do {
        Start-Sleep -Milliseconds 150
        if ($proc.HasExited) { throw "Custom launch exited early ($($proc.ExitCode)). Logs: $run" }
        if (!(Test-Path -LiteralPath $bepinexLog)) { continue }
        $storageLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=probe\.storage .+ persistentPath="([^"]+)"' | Select-Object -First 1
        if (!$storageLine) { continue }
        if ($storageLine.Matches[0].Groups[1].Value.Replace('/', '\') -ne $manifest.storage) {
            throw "Storage isolation mismatch on $profile."
        }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.menuReady ' -Quiet)) { continue }
        $warpLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=warp\.enabled run=([0-9a-f]{32}) ' | Select-Object -Last 1
        $rpcLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=rpc\.ready .+ port=(\d+)' | Select-Object -Last 1
        if (!$warpLine -or !$rpcLine) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[skins\] client\.ready' -Quiet)) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[room\] client\.ready' -Quiet)) { continue }
        $silentLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.silent .*muted=true' | Select-Object -First 1
        if (!$silentLine) { continue }
        $proc.Refresh()
        if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { continue }
        $manifest.run = $warpLine.Matches[0].Groups[1].Value
        $manifest.rpcPort = [int]$rpcLine.Matches[0].Groups[1].Value
        $manifest.windowVisibleAtStartup = $true
        $manifest.windowHiddenAtStartup = $false
        $manifest.audioMutedAtStartup = $true
        $manifest.audioToggleKey = 'F7'
        $manifest.storageVerified = $true
        $manifest.readyUtc = [DateTime]::UtcNow.ToString('o')
        $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
        Write-Host "Profile $profile (PID $($proc.Id)) is running [custom plugin $expectedHash]."
        $obj = [pscustomobject]@{ File = $runFile; Data = ($manifest | ConvertTo-Json | ConvertFrom-Json) }
        $runs[$profile] = $obj
        $logOffsets[$profile] = 0
        return $obj
    } while ([DateTime]::UtcNow -lt $deadline)
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "Timed out waiting for custom launch of $profile."
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $dest = Join-Path $saveDir "user$slot.dat"
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $fixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) { [IO.File]::Replace($staged, $dest, [NullString]::Value) }
        else { [IO.File]::Move($staged, $dest) }
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }
}

function Send-Chat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
}

function Mark-LogOffset([string]$profile) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $logOffsets[$profile] = @(Get-Content -LiteralPath $logPath -Encoding UTF8).Count
}

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 35) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $offset = [int]$logOffsets[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    do {
        if (!(Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue)) {
            throw "$profile exited early while waiting for '$pattern'."
        }
        $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $pattern) {
                Write-Host "[$profile L$($i + 1)] $($lines[$i])"
                return $lines[$i]
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Stop-Isolated([string]$profile) {
    if (!$runs.ContainsKey($profile)) { return }
    try { $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@quit' } 15 }
    catch {
        $proc = Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue
        if ($proc) { Stop-Process -Id $proc.Id -Force }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (!(Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 200
    }
    [void]$runs.Remove($profile)
}

function Parse-SkinStatus([string]$line) {
    $map = @{}
    foreach ($m in [regex]::Matches($line, '([a-zA-Z0-9_]+)=(?:"([^"]*)"|([^\s]+))')) {
        $map[$m.Groups[1].Value] = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $m.Groups[3].Value }
    }
    return $map
}

function Query-SkinStatus([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/scskinprobe status'
    return Parse-SkinStatus (Wait-LogLine $profile '\[skins\] probe\.status ')
}

function Wait-SkinTexture([string]$profile, [string]$field, [string]$expectedPattern, [int]$timeoutSec = 25) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-SkinStatus $profile
        if ($last['loading'] -eq 'False' -and $last[$field] -match $expectedPattern) {
            return $last
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile $field matching '$expectedPattern'; last=$($last | ConvertTo-Json -Compress)"
}

function Assert-True([string]$label, [bool]$condition) {
    if (!$condition) { throw "Assertion failed [$label]." }
    Write-Host "  [PASS] $label"
}

$report = [ordered]@{
    status = 'failed'
    startedUtc = (Get-Date).ToUniversalTime().ToString('o')
    port = $Port
    pluginSha256 = $pluginHash
    harnessSha256 = $harnessHash
    hostProfile = $HostProfile
    guestProfile = $GuestProfile
    cases = [ordered]@{}
}

try {
    Write-Host "=== Launching isolated clients ($HostProfile, $GuestProfile) on port $Port ==="
    $hostRun = Start-IsolatedSkinClient $HostProfile $PluginPath $pluginHash $HostSkinRoots
    $guestRun = Start-IsolatedSkinClient $GuestProfile $PluginPath $pluginHash $GuestSkinRoots
    $report.gameVersion = $hostRun.Data.gameVersion
    $report.steamBuild = $hostRun.Data.steamBuild

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 }
    )

    $hostStart = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    $guestStart = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    if ($hostStart -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStart 'Tut_02' 'right1' }
    if ($guestStart -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestStart 'Tut_01' 'left1' }

    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    Start-Sleep -Milliseconds 1000
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1500

    # Ensure clean default baseline on both peers
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scskinprobe teammates on'
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 500

    # --- Case 1: Discovery across all 4 real samples + Mod Config Embedded Skin Manager UI ---
    Write-Host "`n=== Case 1: Real Sample Discovery & Embedded Skin Manager UI (ShowTeammateSkins Default ON) ==="
    $h0 = Query-SkinStatus $HostProfile
    $g0 = Query-SkinStatus $GuestProfile
    Assert-True 'Host discovered 3 real samples (Vampire ZH, Miyabi DIR, PureVessel ZIP)' ($h0['packs'] -eq '3')
    Assert-True 'Guest discovered 2 real samples (Vampire EN, Miyabi DIR)' ($g0['packs'] -eq '2')
    Assert-True 'ShowTeammateSkins defaults to True on both clients' ($h0['showTeammates'] -eq 'True' -and $g0['showTeammates'] -eq 'True')

    $skinScreen = 'SilkConnectSkinsMenuScreen'
    foreach ($attempt in 1..2) {
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'skins-open' } 20
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $state = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
            if ($state.error) { throw $state.error }
            if ($skinScreen -in $state.screens.name -and !$state.fading -and $state.cursorVisible) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        Assert-True "Live gameplay skin menu takes mouse input (open $attempt)" ($state.gameState -eq 'PLAYING' -and $skinScreen -in $state.screens.name -and !$state.fading -and $state.cursorVisible)
        $closed = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'click:BackButton' } 20).data
        if ($closed.error) { throw $closed.error }
        Assert-True "Mouse Back deactivates the skin screen immediately (close $attempt)" (!$closed.settingsOpen -and $skinScreen -notin $closed.screens.name)
    }
    Start-Sleep -Milliseconds 300
    $state = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
    Assert-True 'Gameplay takes back the cursor with no leftover skin panel' (!$state.cursorVisible -and $skinScreen -notin $state.screens.name)

    $report.cases.discoveryAndUi = [ordered]@{
        passed = $true
        hostPacks = $h0['packs']
        guestPacks = $g0['packs']
        showTeammatesDefault = $g0['showTeammates']
    }

    # --- Case 2: Independent Multi-Skin + Cross-Language Fingerprint Matching ---
    Write-Host "`n=== Case 2: Host=05.吸血鬼 (ZH) vs Guest=星见雅 (DIR) + Cross-Language Fingerprint Match ==="
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe select 05.吸血鬼'
    $hSel = Wait-LogLine $HostProfile '\[skins\] probe\.select '
    Assert-True 'Host selected 05.吸血鬼 (fp=b0fdb8db9576beb3)' ($hSel -match 'ok=True' -and $hSel -match 'fp=b0fdb8db9576beb3')

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe select 星见雅'
    $gSel = Wait-LogLine $GuestProfile '\[skins\] probe\.select '
    Assert-True 'Guest selected 星见雅 (fp=b8d799d2019a8758)' ($gSel -match 'ok=True' -and $gSel -match 'fp=b8d799d2019a8758')

    $hAfter = Wait-SkinTexture $HostProfile 'localTex' '^scskin:b0fdb8db9576beb3:'
    Assert-True 'Host local Hornet rendered with Vampire texture' ($hAfter['localTex'] -match '^scskin:b0fdb8db9576beb3:')

    $gAfterLocal = Wait-SkinTexture $GuestProfile 'localTex' '^scskin:b8d799d2019a8758:'
    Assert-True 'Guest local Hornet rendered with Miyabi texture' ($gAfterLocal['localTex'] -match '^scskin:b8d799d2019a8758:')

    $gAfterRemote = Wait-SkinTexture $GuestProfile 'remoteTex' '^scskin:b0fdb8db9576beb3:'
    Assert-True 'Guest remote Host Hornet matched 05.吸血鬼 -> Vampire Hornet Skin 1.1 by fingerprint' (
        $gAfterRemote['remoteTex'] -match '^scskin:b0fdb8db9576beb3:' -and
        $gAfterRemote['localTex'] -match '^scskin:b8d799d2019a8758:' -and
        $gAfterRemote['peer'] -match 'Vampire Hornet Skin 1\.1'
    )

    $report.cases.multiSkinAndFingerprint = [ordered]@{
        passed = $true
        hostLocalTex = $hAfter['localTex']
        guestLocalTex = $gAfterRemote['localTex']
        guestRemoteTex = $gAfterRemote['remoteTex']
        guestPeerMatch = $gAfterRemote['peer']
    }

    # --- Case 2.5: ShowTeammateSkins OFF -> Native Hornet, ON -> Restores Vampire ---
    Write-Host "`n=== Case 2.5: ShowTeammateSkins Toggle (OFF Reverts Remote, ON Restores) ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe teammates off'
    $null = Wait-LogLine $GuestProfile '\[skins\] probe\.teammates show=False'
    $gHidden = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True 'Turning ShowTeammateSkins OFF reverts remote Host to native Hornet while keeping local Miyabi' (
        $gHidden['showTeammates'] -eq 'False' -and
        $gHidden['localTex'] -match '^scskin:b8d799d2019a8758:' -and
        !($gHidden['remoteTex'] -match '^scskin:')
    )

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe teammates on'
    $null = Wait-LogLine $GuestProfile '\[skins\] probe\.teammates show=True'
    $gShown = Wait-SkinTexture $GuestProfile 'remoteTex' '^scskin:b0fdb8db9576beb3:'
    Assert-True 'Turning ShowTeammateSkins back ON immediately restores remote Host Vampire skin' (
        $gShown['showTeammates'] -eq 'True' -and
        $gShown['remoteTex'] -match '^scskin:b0fdb8db9576beb3:'
    )

    $report.cases.teammateVisibilityToggle = [ordered]@{
        passed = $true
        remoteTexWhenOff = $gHidden['remoteTex']
        remoteTexWhenOn = $gShown['remoteTex']
    }

    # --- Case 3: Teammate Opacity Compatibility With Custom Skins ---
    Write-Host "`n=== Case 3: Teammate Opacity 50% While Wearing Independent Skins ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 50'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0\.5 '
    Start-Sleep -Milliseconds 400
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $vStat = Wait-LogLine $GuestProfile '\[visuals\] probe\.status '
    $gCheck = Query-SkinStatus $GuestProfile
    Assert-True 'Remote Hornet is 50% translucent while retaining Vampire skin' (
        $vStat -match 'remoteAlpha=0\.5' -and $gCheck['remoteTex'] -match '^scskin:b0fdb8db9576beb3:'
    )
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 250

    $report.cases.opacityCompatibility = [ordered]@{
        passed = $true
        remoteTexWithOpacity50 = $gCheck['remoteTex']
    }

    # --- Case 4: Graceful Fallback For Uninstalled Remote Skin (Pure Vessel) ---
    Write-Host "`n=== Case 4: Host Switches to Fiendlords PureVessle (Not Installed on Guest) ==="
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe select PureVessle'
    $hPureSel = Wait-LogLine $HostProfile '\[skins\] probe\.select '
    Assert-True 'Host selected Fiendlords PureVessle (fp=dc45e6458c052020)' ($hPureSel -match 'ok=True' -and $hPureSel -match 'fp=dc45e6458c052020')

    $hPure = Wait-SkinTexture $HostProfile 'localTex' '^scskin:dc45e6458c052020:'
    Assert-True 'Host local Hornet hot-swapped to Pure Vessel' ($hPure['localTex'] -match '^scskin:dc45e6458c052020:')

    $gFallback = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True 'Guest gracefully reverted remote Host to native Hornet while keeping own Miyabi skin' (
        $gFallback['peer'] -match 'Fiendlords PureVessle:dc45e6458c052020->Default' -and
        $gFallback['localTex'] -match '^scskin:b8d799d2019a8758:' -and
        !($gFallback['remoteTex'] -match '^scskin:')
    )

    $report.cases.uninstalledFallback = [ordered]@{
        passed = $true
        hostLocalTex = $hPure['localTex']
        guestLocalTex = $gFallback['localTex']
        guestRemoteTex = $gFallback['remoteTex']
        guestPeer = $gFallback['peer']
    }

    $skinnedFrames = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'skin-frames' } 20).data
    if ($skinnedFrames.error) { throw $skinnedFrames.error }
    Assert-True 'Multiple animation materials were sampled with the skin on' ($skinnedFrames.skinFrames.Count -gt 1 -and @($skinnedFrames.skinFrames | Where-Object texture -Match '^scskin:b8d799d2019a8758:').Count -gt 0)

    # --- Case 5: Reversible Hot Reset to Native Default (Zero Restart) ---
    Write-Host "`n=== Case 5: Reversible Reset to Native Default Without Restart ==="
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scskinprobe default'
    $hDef = Wait-SkinTexture $HostProfile 'localTex' '^(?!scskin:).+'
    $gDef = Wait-SkinTexture $GuestProfile 'localTex' '^(?!scskin:).+'
    Assert-True 'Host restored native Hornet without restart' (!($hDef['localTex'] -match '^scskin:'))
    Assert-True 'Guest restored native Hornet without restart' (!($gDef['localTex'] -match '^scskin:'))
    $restoredFrames = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'skin-frames' } 20).data
    if ($restoredFrames.error) { throw $restoredFrames.error }
    Assert-True 'Changing animation frames after reset renders native textures' ($restoredFrames.skinFrames.Count -eq $skinnedFrames.skinFrames.Count -and @($restoredFrames.skinFrames | Where-Object { !$_.texture -or $_.texture -match '^scskin:' }).Count -eq 0)

    $report.cases.reversibleReset = [ordered]@{
        passed = $true
        hostRestoredTex = $hDef['localTex']
        guestRestoredTex = $gDef['localTex']
        guestSkinnedFrames = $skinnedFrames.skinFrames
        guestRestoredFrames = $restoredFrames.skinFrames
    }

    $report.status = 'passed'
    Write-Host "`n=== ALL 5 SKIN MANAGER VERIFICATION CASES PASSED ==="
} finally {
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Skins test report written to: $reportPath"
}
if ($report.status -ne 'passed') { exit 1 }
