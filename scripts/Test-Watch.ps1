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
if ($HostProfile -eq $GuestProfile) { throw 'Watch test requires two isolated profiles.' }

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
$artifact = Join-Path $repo ("artifacts/spectate/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

function Start-IsolatedClient([string]$profile, [string]$customPlugin, [string]$expectedHash) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

    # Keep the joining test client from advertising stale disabled ordinary scaling and overwriting the host's test setting.
    $scalingConfig = Join-Path $game 'BepInEx\config\org.silkconnect.scaling.cfg'
    if (!(Test-Path -LiteralPath $scalingConfig -PathType Leaf)) {
        throw "Scaling config is missing from provisioned profile '$profile': $scalingConfig"
    }
    $scalingText = [IO.File]::ReadAllText($scalingConfig)
    foreach ($key in @('DynamicBossHealth', 'DynamicOrdinaryEnemyHealth')) {
        $pattern = '(?m)^\s*' + [regex]::Escape($key) + '\s*=\s*(?:true|false)\s*$'
        if (![regex]::IsMatch($scalingText, $pattern)) { throw "Scaling config key $key is missing in '$profile'." }
        $scalingText = [regex]::Replace($scalingText, $pattern, "$key = true")
    }
    [IO.File]::WriteAllText($scalingConfig, $scalingText, [Text.UTF8Encoding]::new($false))
    if (!(Select-String -LiteralPath $scalingConfig -Pattern '^\s*DynamicOrdinaryEnemyHealth\s*=\s*true\s*$' -Quiet)) {
        throw "Could not verify ordinary scaling test setup for '$profile'."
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

function Query-Watch([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/scwatchprobe status'
    return Parse-KV (Wait-LogLine $profile '\[spectate\] probe\.status ')
}

function Wait-Watch([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 30) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        try {
            $last = Query-Watch $profile
            if (& $predicate $last) { return $last }
        } catch {
            # During active scene transitions (/unwatch, cross-scene /watch, auto-follow),
            # @room-chat temporarily returns roomUnavailable until the new scene finishes loading.
            if ($_.Exception.Message -notmatch 'roomUnavailable|Timed out waiting') { throw }
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile watch [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Eval-Target([string]$profile, [string]$needle) {
    Mark-LogOffset $profile
    Send-Chat $profile "/sctargetingprobe eval true $needle"
    return Parse-KV (Wait-LogLine $profile '\[targeting\] probe\.eval ')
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
    $hostState.cheats.invincible = $true
    $hostState | Add-Member -NotePropertyName playerFlags -NotePropertyValue ([pscustomobject]@{ bindCutscenePlayed = $true }) -Force
    $hostStateB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($hostState | ConvertTo-Json -Depth 12)))

    # Keep Guest non-invincible so `/scwatchprobe damage` proves SpectateRuntime.BeforeTakeDamage genuinely blocks damage!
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

    $hostScene = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    $guestScene = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    if ($hostScene -cne 'Tut_01') { Warp-To $HostProfile 1 $hostScene 'Tut_01' 'right1' }
    if ($guestScene -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestScene 'Tut_01' 'right1' }

    # Host starts server; BOTH Host and Guest join the room.
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )

    # Enable Dynamic Health (Boss + Ordinary) on Host to verify observer exclusion!
    Send-Chat $HostProfile '/scscalingprobe set on on 60'
    Start-Sleep -Milliseconds 700

    # Record Guest's initial personal respawn point & rosaries in Tut_01 before moving anywhere.
    $guestInitial = Query-Watch $GuestProfile
    $initialRespawnScene = $guestInitial.respawnScene
    $initialRespawnMarker = $guestInitial.respawnMarker
    $initialRosaries = [int]$guestInitial.rosaries
    Write-Host "Guest initial save anchor: scene=$initialRespawnScene marker='$initialRespawnMarker' rosaries=$initialRosaries"
    if ($initialRespawnScene -ne 'Tut_01') { throw "Expected guest initial respawnScene=Tut_01, got '$initialRespawnScene'" }

    # Move both Host and Guest into Tut_02 (so Guest's current scene is Tut_02 while personal respawn point stays Tut_01!).
    Warp-To $HostProfile 1 'Tut_01' 'Tut_02' 'right1'
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1000

    # Wait until Host Dynamic Health sees both active players in Tut_02 (players=2, mult=1.60).
    $hostBeforeWatch = Wait-Watch $HostProfile { param($s) $s.bossPlayers -eq '2' -and $s.bossMult -eq '1.60' } 'host sees 2 active players before watch'

    # ------------------------------------------------------------------
    # Case 1: Command validation + Chat Tab completion for /watch
    # ------------------------------------------------------------------
    Write-Host "=== Case 1: Command validation & Tab completion ==="
    Send-Chat $GuestProfile '/unwatch'
    $sUnwatchIdle = Query-Watch $GuestProfile
    if ($sUnwatchIdle.lastStatus -ne 'unwatch:NotWatching') { throw "Expected unwatch:NotWatching, got $($sUnwatchIdle.lastStatus)" }

    Send-Chat $GuestProfile '/watch'
    $sNoArg = Query-Watch $GuestProfile
    if ($sNoArg.lastStatus -ne 'parse:MissingTarget') { throw "Expected parse:MissingTarget, got $($sNoArg.lastStatus)" }

    Send-Chat $GuestProfile '/watch SilkGuest'
    $sSelf = Query-Watch $GuestProfile
    if ($sSelf.lastStatus -ne 'resolve:SelfTarget') { throw "Expected resolve:SelfTarget, got $($sSelf.lastStatus)" }

    Send-Chat $GuestProfile '/watch NobodyExists'
    $sMissing = Query-Watch $GuestProfile
    if ($sMissing.lastStatus -ne 'resolve:NotFound') { throw "Expected resolve:NotFound, got $($sMissing.lastStatus)" }

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat set /watch SilkH'
    $null = Wait-LogLine $GuestProfile '\[ux\] probe\.chat action=set '
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat tab'
    $tabLine = Wait-LogLine $GuestProfile '\[ux\] probe\.chat action=tab '
    if ($tabLine -notmatch "input='/watch SilkHost'") { throw "Expected /watch Tab completion to SilkHost, got: $tabLine" }

    $results.case1_validationAndTab = [ordered]@{
        passed = $true
        unwatchIdle = $sUnwatchIdle.lastStatus
        missingArg = $sNoArg.lastStatus
        selfWatch = $sSelf.lastStatus
        unknownTarget = $sMissing.lastStatus
        tabCompletion = '/watch SilkHost'
    }

    # ------------------------------------------------------------------
    # Case 2: Same-scene /watch SilkH (prefix match) + Isolation + Camera + Scaling/Targeting Exclusion
    # ------------------------------------------------------------------
    Write-Host "=== Case 2: Same-scene /watch SilkH (prefix), isolation, scaling & targeting exclusion ==="
    Send-Chat $GuestProfile '/watch SilkH'
    $guestObserving = Wait-Watch $GuestProfile {
        param($s) $s.phase -eq 'Observing' -and $s.observing -eq 'True' -and $s.targetName -eq 'SilkHost'
    } 'guest enters same-scene Observing on SilkHost'

    if ($guestObserving.hiddenLocal -ne 'True') { throw "Expected hiddenLocal=True, got $($guestObserving.hiddenLocal)" }
    if ($guestObserving.boxInactive -ne 'True') { throw "Expected boxInactive=True, got $($guestObserving.boxInactive)" }
    if ($guestObserving.bodySim -ne 'False') { throw "Expected bodySim=False, got $($guestObserving.bodySim)" }
    if ($guestObserving.canInput -ne 'False') { throw "Expected canInput=False, got $($guestObserving.canInput)" }
    if ($guestObserving.camMode -ne 'FROZEN') { throw "Expected camMode=FROZEN, got $($guestObserving.camMode)" }
    if ($guestObserving.anchorScene -ne 'Tut_01') { throw "Expected anchorScene=Tut_01, got $($guestObserving.anchorScene)" }

    # Verify observer takes zero damage
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scwatchprobe damage'
    $dmgLine = Wait-LogLine $GuestProfile '\[spectate\] probe\.damage '
    $dmgKv = Parse-KV $dmgLine
    if ($dmgKv.blocked -ne 'True') { throw "Expected observer damage blocked=True, got $dmgLine" }

    # Verify duplicate /watch SilkHost rejects cleanly without leaving Observing
    Send-Chat $GuestProfile '/watch SilkHost'
    $sSameAgain = Query-Watch $GuestProfile
    if ($sSameAgain.lastStatus -ne 'target:AlreadyWatchingTarget' -or $sSameAgain.phase -ne 'Observing') {
        throw "Expected AlreadyWatchingTarget while staying Observing, got $($sSameAgain | ConvertTo-Json -Compress)"
    }

    # Verify Host hides Guest avatar, excludes Guest from Dynamic Health (1.00x), and excludes Guest from Flexible Targeting
    $hostDuringWatch = Wait-Watch $HostProfile {
        param($s) ([int]$s.hiddenRemoteCount -ge 1) -and $s.bossPlayers -eq '1' -and $s.bossMult -eq '1.00' -and $s.ordPlayers -eq '1' -and $s.ordMult -eq '1.00'
    } 'host hides remote observer and drops Dynamic Health to 1.00x'

    $evalHost = Eval-Target $HostProfile 'MossBone Crawler'
    $hostChosenTarget = [int]$evalHost.target
    if ($evalHost.found -ne 'True' -or $hostChosenTarget -ne 0) {
        throw "Expected Flexible Targeting on Host to target Host (player 0, excluding observing Guest 1), got $($evalHost | ConvertTo-Json -Compress)"
    }

    $results.case2_sameSceneWatch = [ordered]@{
        passed = $true
        guestPhase = $guestObserving.phase
        targetName = $guestObserving.targetName
        hiddenLocal = $guestObserving.hiddenLocal
        boxInactive = $guestObserving.boxInactive
        bodySim = $guestObserving.bodySim
        canInput = $guestObserving.canInput
        camMode = $guestObserving.camMode
        camPos = $guestObserving.camPos
        damageBlocked = $dmgKv.blocked
        anchorScene = $guestObserving.anchorScene
        hostBeforeBossMult = $hostBeforeWatch.bossMult
        hostDuringBossPlayers = $hostDuringWatch.bossPlayers
        hostDuringBossMult = $hostDuringWatch.bossMult
        hostDuringOrdMult = $hostDuringWatch.ordMult
        hostHiddenRemoteCount = $hostDuringWatch.hiddenRemoteCount
        hostTargetingChosen = $hostChosenTarget
        hostTargetingReason = $evalHost.reason
    }

    # ------------------------------------------------------------------
    # Case 3: /unwatch returns Guest natively to Guest's own last respawn point (Tut_01)
    # ------------------------------------------------------------------
    Write-Host "=== Case 3: /unwatch returns Guest to personal last respawn point (Tut_01) ==="
    Send-Chat $GuestProfile '/unwatch'
    $guestReturned1 = Wait-Watch $GuestProfile {
        param($s) $s.phase -eq 'Inactive' -and $s.scene -eq 'Tut_01' -and $s.canInput -eq 'True' -and $s.heroInPos -eq 'True'
    } 'guest returns cleanly to Tut_01 after /unwatch' 30

    if ($guestReturned1.hiddenLocal -ne 'False') { throw "Expected hiddenLocal=False after /unwatch, got $($guestReturned1.hiddenLocal)" }
    if ($guestReturned1.boxInactive -ne 'False') { throw "Expected boxInactive=False after /unwatch, got $($guestReturned1.boxInactive)" }
    if ($guestReturned1.bodySim -ne 'True') { throw "Expected bodySim=True after /unwatch, got $($guestReturned1.bodySim)" }
    if ([int]$guestReturned1.rosaries -ne $initialRosaries) {
        throw "Expected rosaries preserved ($initialRosaries), got $($guestReturned1.rosaries)"
    }

    $hostAfterUnwatch1 = Wait-Watch $HostProfile {
        param($s) $s.hiddenRemoteCount -eq '0' -and $s.observingPeers -eq ''
    } 'host clears observer peer state after /unwatch'

    $results.case3_unwatchToRespawn = [ordered]@{
        passed = $true
        returnedScene = $guestReturned1.scene
        phase = $guestReturned1.phase
        canInput = $guestReturned1.canInput
        hiddenLocal = $guestReturned1.hiddenLocal
        boxInactive = $guestReturned1.boxInactive
        bodySim = $guestReturned1.bodySim
        rosariesBefore = $initialRosaries
        rosariesAfter = [int]$guestReturned1.rosaries
        hostObservingPeers = $hostAfterUnwatch1.observingPeers
    }

    # ------------------------------------------------------------------
    # Case 4: Cross-scene /watch SilkHost (Guest in Tut_01 -> Host in Tut_02)
    #         + Case 5: Auto-follow Host into Tut_03 -> /unwatch back to Tut_01!
    # ------------------------------------------------------------------
    Write-Host "=== Case 4: Cross-scene /watch SilkHost (Tut_01 -> Tut_02) ==="
    Send-Chat $GuestProfile '/watch SilkHost'
    $guestCross = Wait-Watch $GuestProfile {
        param($s) $s.phase -eq 'Observing' -and $s.scene -eq 'Tut_02' -and $s.targetName -eq 'SilkHost'
    } 'guest cross-scene enters Tut_02 as hidden observer' 30

    if ($guestCross.hiddenLocal -ne 'True' -or $guestCross.boxInactive -ne 'True' -or $guestCross.bodySim -ne 'False') {
        throw "Cross-scene observer isolation check failed: $($guestCross | ConvertTo-Json -Compress)"
    }
    if ($guestCross.anchorScene -ne 'Tut_01' -or $guestCross.respawnScene -ne 'Tut_01') {
        throw "Cross-scene watch altered personal respawn anchor: $($guestCross | ConvertTo-Json -Compress)"
    }

    $hostDuringCross = Wait-Watch $HostProfile {
        param($s) ([int]$s.hiddenRemoteCount -ge 1) -and $s.bossPlayers -eq '1' -and $s.bossMult -eq '1.00'
    } 'host hides cross-scene observer and keeps Dynamic Health 1.00x'

    $results.case4_crossSceneWatch = [ordered]@{
        passed = $true
        scene = $guestCross.scene
        phase = $guestCross.phase
        anchorScene = $guestCross.anchorScene
        respawnScene = $guestCross.respawnScene
        hiddenLocal = $guestCross.hiddenLocal
        hostHiddenRemoteCount = $hostDuringCross.hiddenRemoteCount
        hostBossMult = $hostDuringCross.bossMult
    }

    Write-Host "=== Case 5: Auto-follow watched Host from Tut_02 into Tut_03, then /unwatch back to Tut_01 ==="
    Warp-To $HostProfile 1 'Tut_02' 'Tut_03' 'right1'
    $guestFollowed = Wait-Watch $GuestProfile {
        param($s) $s.phase -eq 'Observing' -and $s.scene -eq 'Tut_03' -and $s.targetName -eq 'SilkHost'
    } 'guest auto-follows SilkHost into Tut_03' 30

    if ($guestFollowed.anchorScene -ne 'Tut_01' -or $guestFollowed.respawnScene -ne 'Tut_01') {
        throw "Auto-follow altered personal respawn anchor: $($guestFollowed | ConvertTo-Json -Compress)"
    }

    Send-Chat $GuestProfile '/unwatch'
    $guestReturned2 = Wait-Watch $GuestProfile {
        param($s) $s.phase -eq 'Inactive' -and $s.scene -eq 'Tut_01' -and $s.canInput -eq 'True' -and $s.heroInPos -eq 'True'
    } 'guest returns from Tut_03 straight back to personal respawn Tut_01' 30

    if ($guestReturned2.hiddenLocal -ne 'False' -or $guestReturned2.boxInactive -ne 'False' -or $guestReturned2.bodySim -ne 'True') {
        throw "Final /unwatch did not cleanly restore hero: $($guestReturned2 | ConvertTo-Json -Compress)"
    }
    if ([int]$guestReturned2.rosaries -ne $initialRosaries) {
        throw "Final /unwatch lost rosaries ($initialRosaries -> $($guestReturned2.rosaries))"
    }

    $results.case5_autoFollowAndReturn = [ordered]@{
        passed = $true
        followedScene = $guestFollowed.scene
        anchorPreserved = $guestFollowed.anchorScene
        returnedScene = $guestReturned2.scene
        canInput = $guestReturned2.canInput
        hiddenLocal = $guestReturned2.hiddenLocal
        rosariesPreserved = ([int]$guestReturned2.rosaries -eq $initialRosaries)
    }

    # ------------------------------------------------------------------
    # Case 6: Host (SSMP PlayerId=0) watches Guest (cross-scene Tut_03 -> Tut_01) and /unwatch
    # Verifies 0-based PlayerId=0 observer broadcast & remote avatar hiding on Guest!
    # ------------------------------------------------------------------
    Write-Host "=== Case 6: Host (PlayerId=0) cross-scene /watch SilkGuest (Tut_03 -> Tut_01) & /unwatch ==="
    Send-Chat $HostProfile '/watch SilkGuest'
    $hostCross = Wait-Watch $HostProfile {
        param($s) $s.phase -eq 'Observing' -and $s.scene -eq 'Tut_01' -and $s.targetName -eq 'SilkGuest'
    } 'host (player 0) cross-scene watches SilkGuest in Tut_01' 35

    $guestSeesHostHidden = Wait-Watch $GuestProfile {
        param($s) ([int]$s.hiddenRemoteCount -ge 1) -and $s.observingPeers -eq '0'
    } 'guest sees Host (player 0) observing and hides Host avatar' 20

    Send-Chat $HostProfile '/unwatch'
    $hostReturned = Wait-Watch $HostProfile {
        param($s) $s.phase -eq 'Inactive' -and $s.scene -eq 'Tut_01' -and $s.canInput -eq 'True' -and $s.hiddenLocal -eq 'False' -and $s.camMode -ne 'FROZEN'
    } 'host returns cleanly to personal respawn Tut_01 after /unwatch with live camera' 35

    $guestAfterHostUnwatch = Wait-Watch $GuestProfile {
        param($s) $s.hiddenRemoteCount -eq '0' -and $s.observingPeers -eq ''
    } 'guest clears Host observer state after /unwatch' 20

    $results.case6_hostZeroIdWatch = [ordered]@{
        passed = $true
        hostObservingScene = $hostCross.scene
        guestObservedPeers = $guestSeesHostHidden.observingPeers
        guestHiddenRemoteCount = $guestSeesHostHidden.hiddenRemoteCount
        hostReturnedScene = $hostReturned.scene
        hostCanInput = $hostReturned.canInput
        guestClearedPeers = $guestAfterHostUnwatch.observingPeers
    }

    Write-Host "=== ALL 6 VOLUNTARY WATCH LIVE CASES PASSED ==="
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
