[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [ValidateRange(0, 65534)][int]$Port = 0
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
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
$artifact = Join-Path $repo ("artifacts/rescue-watch/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

function Start-IsolatedClient([string]$profile, [string]$customPlugin, [string]$expectedHash) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

    $installedPlugin = Join-Path $game 'BepInEx\plugins\SilkConnect.dll'
    Copy-Item -LiteralPath $customPlugin -Destination $installedPlugin -Force
    if ((Get-FileHash -LiteralPath $installedPlugin).Hash -ne $expectedHash) {
        throw "Custom plugin hash mismatch on '$profile'."
    }

    # Remove prior rescue config so we verify fresh defaults (Limit=0, DeathSpectate=false) and linkage.
    $rescueCfg = Join-Path $game 'BepInEx\config\org.silkconnect.rescue.cfg'
    if (Test-Path -LiteralPath $rescueCfg) { Remove-Item -LiteralPath $rescueCfg -Force }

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
    $deadline = [DateTime]::UtcNow.AddSeconds(55)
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
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[rescue\] client\.ready' -Quiet)) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[spectate\] client\.ready' -Quiet)) { continue }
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
        $obj = [pscustomobject]@{
            File = $runFile
            Game = $game
            RescueCfg = $rescueCfg
            Data = ($manifest | ConvertTo-Json | ConvertFrom-Json)
        }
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
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Parse-KV([string]$line) {
    $map = @{}
    foreach ($m in [regex]::Matches($line, '([a-zA-Z0-9_]+)=(?:"([^"]*)"|([^\s]+))')) {
        $map[$m.Groups[1].Value] = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $m.Groups[3].Value }
    }
    return $map
}

function Read-ConfigMap([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return @{} }
    $map = @{}
    foreach ($line in (Get-Content -LiteralPath $path -Encoding UTF8)) {
        if ($line -match '^\s*([A-Za-z0-9_]+)\s*=\s*(.+?)\s*$') { $map[$Matches[1]] = $Matches[2] }
    }
    return $map
}

function Query-Rescue([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/screscue status'
    return Parse-KV (Wait-LogLine $profile '\[rescue\] status ')
}

function Wait-Rescue([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 25) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        try {
            $last = Query-Rescue $profile
            if (& $predicate $last) { return $last }
        } catch {
            if ($_.Exception.Message -notmatch 'roomUnavailable|Timed out waiting') { throw }
        }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile rescue [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Deal-LethalDamage([string]$profile, [int]$timeoutSec = 10) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    do {
        Mark-LogOffset $profile
        Send-Chat $profile '/screscue probe damage 20 1'
        $line = Wait-LogLine $profile '\[rescue\] probe\.damage ' 10
        if ($line -match 'down=True') { return $line }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out dealing lethal damage to $profile (invulnerability did not expire)."
}

function Query-Scene([string]$profile) {
    return (Invoke-RoomRpc $runs[$profile].Data 'scene.query' @{ playerDataFields = @('health', 'geo', 'respawnScene') } 20).data
}

function Read-Inventory([string]$profile, [int]$slot) {
    return ((& $debug -Profile $profile -Slot $slot -CombatInventory -NoArchive) | ConvertFrom-Json)
}

function Invoke-ReadyAttack([string]$profile, [int]$slot, [string]$targetPath) {
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while ($true) {
        try {
            & $debug -Profile $profile -Slot $slot -CombatAttack $targetPath | Out-Null
            return
        } catch {
            if ($_.Exception.Message -notmatch 'The hero cannot attack yet' -or [DateTime]::UtcNow -ge $deadline) {
                throw
            }
            Start-Sleep -Milliseconds 150
        }
    }
}

function Stop-Isolated([string]$profile) {
    if (!$runs.ContainsKey($profile)) { return }
    $r = $runs[$profile].Data
    try { Stop-Process -Id $r.pid -Force -ErrorAction SilentlyContinue } catch {}
    Start-Sleep -Milliseconds 300
    if (Test-Path -LiteralPath $r.liveBepInExLog) {
        Copy-Item -LiteralPath $r.liveBepInExLog -Destination (Join-Path $artifact "$profile-BepInEx.log") -Force
    }
    if (Test-Path -LiteralPath $r.unityLog) {
        Copy-Item -LiteralPath $r.unityLog -Destination (Join-Path $artifact "$profile-Player.log") -Force
    }
}

$results = [ordered]@{}
$failed = $false

try {
    Write-Host "=== Launching isolated pair ($HostProfile / $GuestProfile) on UDP $Port ==="
    $hostRun = Start-IsolatedClient $HostProfile $PluginPath $pluginHash
    $guestRun = Start-IsolatedClient $GuestProfile $PluginPath $pluginHash

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $hostState = Get-Content -Raw -LiteralPath (Join-Path $repo 'examples/debug-room-state.json') | ConvertFrom-Json
    $hostState.crest = [pscustomobject]@{ id = 'Hunter' }
    $hostState.stats.needleUpgrades = 4 # Strong needle so Host defeats Mossbone Mother cleanly & quickly
    $hostState.cheats.invincible = $true
    $hostState | Add-Member -NotePropertyName playerFlags -NotePropertyValue ([pscustomobject]@{ bindCutscenePlayed = $true }) -Force
    $hostStateB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($hostState | ConvertTo-Json -Depth 12)))

    $guestState = Get-Content -Raw -LiteralPath (Join-Path $repo 'examples/debug-room-state.json') | ConvertFrom-Json
    $guestState.crest = [pscustomobject]@{ id = 'Hunter' }
    $guestState.cheats.invincible = $false
    $guestState | Add-Member -NotePropertyName playerFlags -NotePropertyValue ([pscustomobject]@{ bindCutscenePlayed = $true }) -Force
    $guestStateB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($guestState | ConvertTo-Json -Depth 12)))

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 1; payload = $hostStateB64 }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 2; payload = $guestStateB64 }; TimeoutSeconds = 30 }
    )

    # ------------------------------------------------------------------
    # Case 1: Limit <-> DeathSpectate Auto-Default Linkage (via Host Pre-Game Config) + Hot-Read on Room Start
    # ------------------------------------------------------------------
    Write-Host "=== Case 1: RescueLimit <-> DeathSpectate auto-default linkage & hot-read on room start ==="
    $cfg0 = Read-ConfigMap $hostRun.RescueCfg
    if ($cfg0['Limit'] -ne '0' -or $cfg0['DeathSpectate'] -ne 'false') {
        throw "Expected fresh defaults Limit=0, DeathSpectate=false, got Limit=$($cfg0['Limit']) DeathSpectate=$($cfg0['DeathSpectate'])"
    }

    $hostScene = (Query-Scene $HostProfile).scene
    $guestScene = (Query-Scene $GuestProfile).scene
    if ($hostScene -cne 'Tut_01') { Warp-To $HostProfile 1 $hostScene 'Tut_01' 'right1' }
    if ($guestScene -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestScene 'Tut_01' 'right1' }

    # Connect briefly so @room-chat can drive the Host Pre-Game Config Prompt (exact host save-select UI).
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt open'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=True'

    # Change 0 -> 1: DeathSpectate must auto-enable to true!
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set rescue.limit 1'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=rescue\.limit '
    $cfg1 = Read-ConfigMap $hostRun.RescueCfg
    if ($cfg1['Limit'] -ne '1' -or $cfg1['DeathSpectate'] -ne 'true') {
        throw "Expected 0->1 to auto-enable DeathSpectate=true, got Limit=$($cfg1['Limit']) DeathSpectate=$($cfg1['DeathSpectate'])"
    }

    # Manual OFF override must still be respected when changing 1 -> 2
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set rescue.deathSpectate false'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=rescue\.deathSpectate '
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set rescue.limit 2'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=rescue\.limit '
    $cfg2 = Read-ConfigMap $hostRun.RescueCfg
    if ($cfg2['Limit'] -ne '2' -or $cfg2['DeathSpectate'] -ne 'false') {
        throw "Expected manual OFF preserved across 1->2, got Limit=$($cfg2['Limit']) DeathSpectate=$($cfg2['DeathSpectate'])"
    }

    # Back to 0 then 1 -> auto-enables DeathSpectate=true again, then confirm host-prompt!
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set rescue.limit 0'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=rescue\.limit '
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set rescue.limit 1'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=rescue\.limit '
    $cfg3 = Read-ConfigMap $hostRun.RescueCfg
    if ($cfg3['Limit'] -ne '1' -or $cfg3['DeathSpectate'] -ne 'true') {
        throw "Expected 0->1 to re-enable DeathSpectate=true, got Limit=$($cfg3['Limit']) DeathSpectate=$($cfg3['DeathSpectate'])"
    }
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt confirm'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=False'

    # Restart room cleanly (leave clients first so SSMP stays in Tut_01 instead of quitting to menu)
    # so RescueServer hot-reads Limit=1 and DeathSpectate=true directly from saved config!
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-leave' } 15
    Start-Sleep -Milliseconds 300
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-stop' } 20
    Start-Sleep -Milliseconds 700
    $Port2 = Get-FreeUdpPort
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port2 } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port2 }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port2 }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )

    $guestWelcomeStatus = Wait-Rescue $GuestProfile {
        param($s) $s.connected -eq 'True' -and $s.limit -eq '1' -and $s.spectate -eq 'True' -and $s.boss -eq 'True'
    } 'guest receives limit=1 spectate=True boss=True from fresh host room start'

    $results.case1_limitSpectateLinkage = [ordered]@{
        passed = $true
        freshDefaults = "$($cfg0['Limit'])/$($cfg0['DeathSpectate'])"
        afterZeroToOne = "$($cfg1['Limit'])/$($cfg1['DeathSpectate'])"
        manualOffPreservedOneToTwo = "$($cfg2['Limit'])/$($cfg2['DeathSpectate'])"
        roomSyncedLimit = $guestWelcomeStatus.limit
        roomSyncedSpectate = $guestWelcomeStatus.spectate
    }

    # ------------------------------------------------------------------
    # Case 2: Open-World Same-Room Exhaustion Spectating (Tut_02) + Teammate Cross-Room Bench Rest In-Place Revival
    # ------------------------------------------------------------------
    Write-Host "=== Case 2: Open-world (Tut_02) exhaustion spectate + teammate bench rest in-place revive ==="
    Warp-To $HostProfile 1 'Tut_01' 'Tut_02' 'right1'
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1800 # let entry protection expire

    # Down #1 (budget 0/1 -> cocoon!)
    $null = Deal-LethalDamage $GuestProfile
    $guestDown1 = Wait-Rescue $GuestProfile { param($s) $s.down -eq 'True' -and $s.spectating -eq 'False' -and $s.cocoons -eq '1' } 'guest downed as cocoon #1'
    # Host needle-rescues Guest -> budget becomes 1/1 (exhausted!)
    $null = Wait-Rescue $HostProfile { param($s) $s.cocoons -eq '1' } 'host sees cocoon #1'
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/screscue probe slash'
    $null = Wait-LogLine $HostProfile '\[rescue\] server\.cocoonStruck .*serial=1'
    Start-Sleep -Milliseconds 350
    Send-Chat $HostProfile '/screscue probe slash'
    $guestRevived1 = Wait-Rescue $GuestProfile { param($s) $s.down -eq 'False' -and $s.used -eq '1' } 'guest needle-revived -> budget 1/1 exhausted'

    # Down #2 in Tut_02 (non-Boss exploration room!) with Host alive in Tut_02 -> must enter exhaustion Spectating!
    Start-Sleep -Milliseconds 1500
    $null = Deal-LethalDamage $GuestProfile
    $guestExhaustedSpec = Wait-Rescue $GuestProfile {
        param($s) $s.down -eq 'True' -and $s.spectating -eq 'True' -and $s.cocoons -eq '0'
    } 'guest enters exhaustion spectating in non-boss Tut_02'

    # Host leaves Tut_02 -> goes to Tut_01 and sits on bench (bench-rest):
    # Guest MUST NOT be kicked when Host leaves Tut_02, and MUST revive IN PLACE right in Tut_02!
    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'right1'
    Start-Sleep -Milliseconds 600
    $guestStillSpec = Query-Rescue $GuestProfile
    if ($guestStillSpec.down -ne 'True' -or $guestStillSpec.spectating -ne 'True') {
        throw "Guest exhaustion spectating in non-boss Tut_02 was wrongly aborted when Host left for bench: $($guestStillSpec | ConvertTo-Json -Compress)"
    }

    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/screscue probe bench-rest'
    $benchReviveLog = Wait-LogLine $GuestProfile '\[rescue\] client\.revived kind=bench ' 20
    $guestAfterBench = Wait-Rescue $GuestProfile { param($s) $s.down -eq 'False' -and $s.spectating -eq 'False' } 'guest revived in place by teammate bench rest'
    $guestAfterBenchScene = Query-Scene $GuestProfile
    if ($guestAfterBenchScene.scene -ne 'Tut_02') {
        throw "Expected in-place revival in Tut_02, got scene=$($guestAfterBenchScene.scene)"
    }
    if (-not $guestAfterBenchScene.hero.canInput) {
        throw "Expected Guest hero.canInput=true after bench in-place revival; got $($guestAfterBenchScene.hero | ConvertTo-Json -Compress)"
    }

    $results.case2_openWorldSpectateAndBenchRevive = [ordered]@{
        passed = $true
        cocoon1Used = $guestRevived1.used
        openWorldSpectating = $guestExhaustedSpec.spectating
        stayedSpectatingWhileTeammateWentToBench = $true
        benchRevivedInScene = $guestAfterBenchScene.scene
        benchRevivedHp = $guestAfterBenchScene.playerData.health
        benchRevivedCanInput = $guestAfterBenchScene.hero.canInput
        benchReviveLog = $benchReviveLog
    }

    # ------------------------------------------------------------------
    # Case 3: /unwatch exits rescue death-spectating cleanly back to personal respawn point
    # ------------------------------------------------------------------
    Write-Host "=== Case 3: /unwatch exits rescue death-spectating back to Tut_01 ==="
    Warp-To $HostProfile 1 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 700
    # Guest is still at used=1/1 -> Down #3 enters exhaustion spectating again
    Start-Sleep -Milliseconds 1500
    $null = Deal-LethalDamage $GuestProfile
    $null = Wait-Rescue $GuestProfile { param($s) $s.down -eq 'True' -and $s.spectating -eq 'True' } 'guest re-enters exhaustion spectating'

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/unwatch'
    $unwatchDelegateLog = Wait-LogLine $GuestProfile '\[spectate\] unwatch\.delegatedToRescueDeathSpectate' 15
    $guestAfterUnwatch = Wait-Rescue $GuestProfile {
        param($s) $s.down -eq 'False' -and $s.spectating -eq 'False' -and $s.returning -eq 'False'
    } 'guest exits death spectating via /unwatch and returns to personal bench' 35
    $guestReturnScene = Query-Scene $GuestProfile
    if ($guestReturnScene.scene -ne 'Tut_01') {
        throw "Expected /unwatch from death spectating to return to Tut_01, got $($guestReturnScene.scene)"
    }

    $results.case3_unwatchExitsDeathSpectate = [ordered]@{
        passed = $true
        delegatedLog = $unwatchDelegateLog
        returnedScene = $guestReturnScene.scene
        canInput = $guestReturnScene.hero.canInput
        down = $guestAfterUnwatch.down
        spectating = $guestAfterUnwatch.spectating
    }

    # ------------------------------------------------------------------
    # Case 4: Real Boss Death Event (Tut_03 Mossbone Mother) Revives Cocooned Teammate + Cutscene-Safe Restore
    # ------------------------------------------------------------------
    Write-Host "=== Case 4: Real Mossbone Mother death event revives cocooned teammate with cutscene protection ==="
    # Refill Guest's rescue budget via bench-rest in Tut_01 so Guest becomes a real cocoon in Tut_03!
    Send-Chat $GuestProfile '/screscue probe bench-rest'
    $null = Wait-Rescue $GuestProfile { param($s) $s.used -eq '0' } 'guest refilled budget to 0/1'

    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'right1'
    Warp-To $HostProfile 1 'Tut_01' 'Tut_03' 'right1'
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_03' 'right1'
    Start-Sleep -Milliseconds 1800

    $bossTarget = 'Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]'
    # Only Host approaches Mossbone Mother so Guest stays in Tut_03 well clear of Host's needle swings
    # (preventing accidental needle-rescue on the killing blow and ensuring Boss death event performs the revival!).
    & $debug -Profile $HostProfile -Slot 1 -ApproachMother | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $bState = Read-Inventory $HostProfile 1
        $closedCount = @($bState.mossMother.controllers | Where-Object state -EQ Closed).Count
        if ($bState.mossMother.encountered -and $closedCount -eq 2) { break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)

    # Guest dies in Tut_03 -> turns into a real silk cocoon (Down=True, cocoons=1)!
    $null = Deal-LethalDamage $GuestProfile
    $guestBossCocoon = Wait-Rescue $GuestProfile { param($s) $s.down -eq 'True' -and $s.spectating -eq 'False' -and $s.cocoons -eq '1' } 'guest cocooned in Mossbone Mother arena'

    # Simulate a native Boss death cutscene holding RelinquishControl on Guest!
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe cutscene-lock on'
    $null = Wait-LogLine $GuestProfile '\[rescue\] probe\.cutsceneLock lockOn=True externalHeld=True' 10

    # Host kills REAL Mossbone Mother via native needle strikes -> triggers real HealthManager.SendDeathEvent / ReceiveDeathEvent!
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    $bossKilled = $false
    for ($try = 0; $try -lt 25; $try++) {
        $inv = Read-Inventory $HostProfile 1
        $mother = $inv.enemies | Where-Object path -CEQ $bossTarget
        if (!$mother -or $mother.dead -or [int]$mother.hp -le 0 -or ($inv.mossMother -and $inv.mossMother.defeated)) {
            $bossKilled = $true
            break
        }
        Invoke-ReadyAttack $HostProfile 1 $bossTarget
        Start-Sleep -Milliseconds 250
    }
    if (!$bossKilled) { throw "Host did not finish killing Mossbone Mother within 25 strikes." }

    $bossDeathReport = Wait-LogLine $HostProfile '\[rescue\] client\.bossDefeated .*source="BossDeath:' 20
    $guestBossRevivedLog = Wait-LogLine $GuestProfile '\[rescue\] client\.revived kind=boss ' 20
    $revKv = Parse-KV $guestBossRevivedLog
    if ($revKv.restoreControl -ne 'False' -or $revKv.restoreCam -ne 'False' -or $revKv.deferWatch -ne 'True') {
        throw "Expected cutscene-safe Boss revival (restoreControl=False restoreCam=False deferWatch=True), got: $guestBossRevivedLog"
    }

    # Wait 1.2s without releasing lock manually: post-cutscene safety watchdog MUST auto-restore control once cutscene signals clear,
    # or release lock cleanly via RegainControl (simulate cutscene ending!).
    Send-Chat $GuestProfile '/screscue probe cutscene-lock off'
    Start-Sleep -Milliseconds 400
    $guestFinal = Query-Rescue $GuestProfile
    $guestFinalScene = Query-Scene $GuestProfile
    if ($guestFinal.down -ne 'False' -or $guestFinal.cocoons -ne '0' -or (-not $guestFinalScene.hero.canInput)) {
        throw "Expected Guest cleanly revived and controllable after Boss death cutscene ended; rescue=$($guestFinal | ConvertTo-Json -Compress) scene=$($guestFinalScene | ConvertTo-Json -Compress)"
    }

    $results.case4_bossDeathEventAndCutsceneSafety = [ordered]@{
        passed = $true
        guestWasCocooned = ($guestBossCocoon.cocoons -eq '1')
        bossDeathReport = $bossDeathReport
        guestRevivedLog = $guestBossRevivedLog
        preservedCutsceneControl = ($revKv.restoreControl -eq 'False')
        preservedCutsceneCamera = ($revKv.restoreCam -eq 'False')
        deferredWatchArmed = ($revKv.deferWatch -eq 'True')
        finalDown = $guestFinal.down
        finalCocoons = $guestFinal.cocoons
        finalCanInput = $guestFinalScene.hero.canInput
        finalHp = $guestFinalScene.playerData.health
    }

    Write-Host "=== ALL 4 RESCUE + WATCH LINKAGE LIVE CASES PASSED ==="
} catch {
    $failed = $true
    $results.error = $_.Exception.Message
    Write-Error $_
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile

    $report = [ordered]@{
        timestampUtc = [DateTime]::UtcNow.ToString('o')
        pluginPath = $PluginPath
        pluginSha256 = $pluginHash
        testHarnessSha256 = $harnessHash
        gameVersion = if ($runs.ContainsKey($HostProfile)) { $runs[$HostProfile].Data.gameVersion } else { 'unknown' }
        steamBuild = if ($runs.ContainsKey($HostProfile)) { $runs[$HostProfile].Data.steamBuild } else { 'unknown' }
        port = $Port
        passed = (-not $failed)
        cases = $results
    }
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Report written to: $reportPath"
}

if ($failed) { exit 1 }
