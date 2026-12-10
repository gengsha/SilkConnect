[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Visuals test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/visuals/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if ($PluginPath) {
    $PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
    $pluginHash = (Get-FileHash -LiteralPath $PluginPath).Hash
} else {
    if (!$UsePrebuilt) {
        & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
    }
    $pluginHash = Get-RoomTestPluginHash
}
$harnessHash = Get-RoomTestHarnessHash

function Start-IsolatedWithCustomPlugin([string]$profile, [string]$customPlugin, [string]$expectedHash) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1 before using -PluginPath." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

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
    $launchArgs = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`" --silkconnect-debug-warp --silkconnect-room-test --silkconnect-silent"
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
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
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
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[visuals\] client\.ready' -Quiet)) { continue }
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
        return [pscustomobject]@{ File = $runFile; Data = ($manifest | ConvertTo-Json | ConvertFrom-Json) }
    } while ([DateTime]::UtcNow -lt $deadline)
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "Timed out waiting for custom launch of $profile."
}

function Start-Isolated([string]$profile) {
    if ($PluginPath) {
        $run = Start-IsolatedWithCustomPlugin $profile $PluginPath $pluginHash
    } else {
        & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
            -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
        $run = Get-RoomTestRun $profile $pluginHash $harnessHash
    }
    $runs[$profile] = $run
    $logOffsets[$profile] = 0
    return $run
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $dest = Join-Path $saveDir "user$slot.dat"
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $fixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) {
            [IO.File]::Replace($staged, $dest, [NullString]::Value)
        } else {
            [IO.File]::Move($staged, $dest)
        }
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

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 25) {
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

function Parse-KV([string]$line) {
    $map = @{}
    foreach ($m in [regex]::Matches($line, '([a-zA-Z0-9_]+)=([^\s]+)')) {
        $map[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    return $map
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
    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile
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

    # Have Guest enter Tut_02 so SSMP spawns the live remote PlayerContainer cleanly
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1500

    # --- Case 1: Opacity hooks, F8 settings binding, and live teammate sprite fading ---
    Write-Host "`n=== Case 1: Unified Teammate Opacity (Body + 0ms Fast-Path + F8 Settings) ==="
    Send-Chat $GuestProfile '/sctools on'
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 300
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $s1 = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'Guest sees remote host container in Tut_02' ($s1['remoteFound'] -eq 'True')
    Assert-True 'At 100% opacity, RemoteVisualOpacity is disabled (0ms fast-path)' ($s1['remoteCompEnabled'] -eq 'False')
    Assert-True 'At 100% opacity, remote Hornet sprite alpha == 1' ([Math]::Abs([double]$s1['remoteAlpha'] - 1.0) -lt 0.05)

    # Change opacity to 50% via F8 SettingsOverlay API
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set visuals.teammateOpacity 50'
    $f8Set = Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=visuals\.teammateOpacity '
    Assert-True 'F8 setting visuals.teammateOpacity updated cleanly' ($f8Set -match 'ok=True')
    Start-Sleep -Milliseconds 400

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $s50 = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'At 50% opacity, RemoteVisualOpacity is enabled' ($s50['remoteCompEnabled'] -eq 'True')
    Assert-True 'At 50% opacity, remote Hornet sprite alpha ~0.50' ([Math]::Abs([double]$s50['remoteAlpha'] - 0.50) -lt 0.08)

    # Change opacity to 0% via /scopacity 0
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 0'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0 '
    Start-Sleep -Milliseconds 400
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $s0 = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'At 0% opacity, remote Hornet sprite alpha ~0.00' ([double]$s0['remoteAlpha'] -lt 0.05)

    $report.cases.teammateOpacity = [ordered]@{
        passed = $true
        alpha100 = $s1['remoteAlpha']
        compEnabled100 = $s1['remoteCompEnabled']
        alpha50 = $s50['remoteAlpha']
        compEnabled50 = $s50['remoteCompEnabled']
        alpha0 = $s0['remoteAlpha']
    }

    # --- Case 2: Lightweight Teammate Tool Effects + SSMP Dedup + Opacity Coupling + Non-Damaging Audit ---
    Write-Host "`n=== Case 2: Lightweight Tool Effects Sync, Dedup, Opacity Coupling & Safety ==="
    # Set Guest opacity to 50%
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 50'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0\.5 '
    Start-Sleep -Milliseconds 250

    # 2a. Verify SSMP-handled Straight Pin is NOT double-sent on our channel
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scvisualprobe emit Straight_Pin'
    $emitSsmp = Parse-KV (Wait-LogLine $HostProfile '\[visuals\] probe\.emit ')
    Assert-True 'Straight Pin skipped (handled by SSMP)' ($emitSsmp['emitted'] -eq 'False' -and [int]$emitSsmp['skippedSsmp'] -ge 1)

    # 2b. Host emits Curve Claws (BoomerangArc, ThrowPrefab tool omitted by SSMP)
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scvisualprobe emit Curve_Claws'
    $emitCurve = Parse-KV (Wait-LogLine $HostProfile '\[visuals\] probe\.emit ')
    Assert-True 'Host emitted Curve Claws cue' ($emitCurve['emitted'] -eq 'True')
    $recvCurve = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] tool\.recv .*tool=Curve Claws ')
    Assert-True 'Guest spawned lightweight Curve Claws visual' ($recvCurve['spawned'] -eq 'True')
    Assert-True 'Curve Claws alpha follows 50% teammate opacity' ([double]$recvCurve['alpha'] -gt 0.25 -and [double]$recvCurve['alpha'] -le 0.55)

    # 2c. Host emits poisoned Pimpilo (BallisticArc + end burst + poison tint)
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scvisualprobe emit Pimpilo poison'
    $recvBomb = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] tool\.recv .*tool=Pimpilo ')
    Assert-True 'Guest spawned poisoned Pimpilo visual' ($recvBomb['spawned'] -eq 'True')

    # 2d. Host emits Flintstone (FSM-driven SelfBuffAura attached to teammate)
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scvisualprobe emit Flintstone'
    $recvFlint = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] tool\.recv .*tool=Flintstone ')
    Assert-True 'Guest spawned Flintstone aura visual' ($recvFlint['spawned'] -eq 'True')

    # 2e. Verify all pooled visual slots have 0 colliders, 0 rigidbodies, 0 FSMs, 0 damagers
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $sTools = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'All pooled visuals strictly non-damaging & zero-physics' (
        $sTools['nonDamaging'] -eq 'True' -and
        $sTools['colliders'] -eq '0' -and
        $sTools['bodies'] -eq '0' -and
        $sTools['fsms'] -eq '0' -and
        $sTools['damagers'] -eq '0'
    )
    Assert-True 'Pool size stays bounded (<= 28)' ([int]$sTools['poolSize'] -ge 1 -and [int]$sTools['poolSize'] -le 28)

    # 2f. Verify 0% opacity fast-skips spawning completely
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 0'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0 '
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scvisualprobe emit Shakra_Ring'
    $recvHidden = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] tool\.recv .*tool=Shakra Ring ')
    Assert-True 'At 0% opacity, remote tool spawn is fast-skipped' ($recvHidden['spawned'] -eq 'False' -and $recvHidden['active'] -eq '0')

    # 2g. Verify /sctools off disables tool effects while keeping teammate opacity functional
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 75'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0\.75 '
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/sctools off'
    $null = Wait-LogLine $GuestProfile '\[visuals\] tools\.set enabled=False'
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scvisualprobe emit Conch_Drill'
    $recvOff = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] tool\.recv .*tool=Conch Drill ')
    Assert-True 'When /sctools off, remote tool spawn is suppressed' ($recvOff['spawned'] -eq 'False')

    # Restore clean defaults on guest
    Send-Chat $GuestProfile '/sctools on'
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 300
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $sRestore = Parse-KV (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'Restored 100% opacity disables RemoteVisualOpacity cleanly' ($sRestore['remoteCompEnabled'] -eq 'False' -and [Math]::Abs([double]$sRestore['remoteAlpha'] - 1.0) -lt 0.05)

    $report.cases.lightweightToolEffects = [ordered]@{
        passed = $true
        ssmpDedupSkipped = $emitSsmp['skippedSsmp']
        curveClawsAlphaAt50 = $recvCurve['alpha']
        pimpiloSpawned = $recvBomb['spawned']
        flintstoneSpawned = $recvFlint['spawned']
        nonDamaging = $sTools['nonDamaging']
        poolSize = $sTools['poolSize']
        hiddenOpacitySkipped = ($recvHidden['spawned'] -eq 'False')
        toggleOffSkipped = ($recvOff['spawned'] -eq 'False')
        restoredAlpha = $sRestore['remoteAlpha']
    }

    $report.status = 'passed'
    Write-Host "`n=== ALL VISUALS VERIFICATION CASES PASSED ==="
} finally {
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    foreach ($p in @($HostProfile, $GuestProfile)) {
        if ($runs.ContainsKey($p)) { continue }
    }
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Visuals test report written to: $reportPath"
}
if ($report.status -ne 'passed') { exit 1 }
