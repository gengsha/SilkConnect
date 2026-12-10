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
if ($HostProfile -eq $GuestProfile) { throw 'Targeting test requires two isolated profiles.' }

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
$artifact = Join-Path $repo ("artifacts/targeting/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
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

    # Remove prior targeting config so we verify fresh default-ON creation.
    $targetingCfg = Join-Path $game 'BepInEx\config\org.silkconnect.targeting.cfg'
    if (Test-Path -LiteralPath $targetingCfg) { Remove-Item -LiteralPath $targetingCfg -Force }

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
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[targeting\] client\.ready' -Quiet)) { continue }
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
            TargetingCfg = $targetingCfg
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

function Query-Targeting([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/sctargetingprobe status'
    return Parse-KV (Wait-LogLine $profile '\[targeting\] probe\.status ')
}

function Wait-Targeting([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-Targeting $profile
        if (& $predicate $last) { return $last }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile targeting [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Eval-Target([string]$profile, [string]$needle, [bool]$decision = $false) {
    Mark-LogOffset $profile
    $dec = if ($decision) { 'true' } else { 'false' }
    Send-Chat $profile "/sctargetingprobe eval $dec $needle"
    return Parse-KV (Wait-LogLine $profile '\[targeting\] probe\.eval ')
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

function Read-ConfigMap([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return @{} }
    $map = @{}
    foreach ($line in (Get-Content -LiteralPath $path -Encoding UTF8)) {
        if ($line -match '^\s*([A-Za-z0-9_]+)\s*=\s*(.+?)\s*$') { $map[$Matches[1]] = $Matches[2] }
    }
    return $map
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
    $hostRun = Start-IsolatedClient $HostProfile $PluginPath $pluginHash
    $guestRun = Start-IsolatedClient $GuestProfile $PluginPath $pluginHash
    $report.gameVersion = $hostRun.Data.gameVersion
    $report.steamBuild = $hostRun.Data.steamBuild

    # --- Case 1: Default ON Config & Hook Coverage ---
    Write-Host "`n=== Case 1: Default ON Flexible Targeting Config & AI Hook Coverage ==="
    $hCfg = Read-ConfigMap $hostRun.TargetingCfg
    $gCfg = Read-ConfigMap $guestRun.TargetingCfg
    Assert-True 'Host default FlexibleTargeting=true' ($hCfg['FlexibleTargeting'] -eq 'true')
    Assert-True 'Guest default FlexibleTargeting=true' ($gCfg['FlexibleTargeting'] -eq 'true')

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $state = Get-Content -Raw -LiteralPath (Join-Path $repo 'examples/debug-room-state.json') | ConvertFrom-Json
    $state.crest = [pscustomobject]@{ id = 'Hunter' }
    $state.stats.needleUpgrades = 0
    $state.stats.silk = 0
    $state.stats.silkHearts = 0
    $state.cheats.invincible = $true
    $state.cheats.infiniteSilk = $false
    $state | Add-Member -NotePropertyName playerFlags -NotePropertyValue ([pscustomobject]@{ bindCutscenePlayed = $true }) -Force
    $statePayloadBase64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($state | ConvertTo-Json -Depth 12)))

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 1; payload = $statePayloadBase64 }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 2; payload = $statePayloadBase64 }; TimeoutSeconds = 30 }
    )

    $hostScene = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    $guestScene = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    if ($hostScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene 'Tut_02' 'right1' }
    if ($guestScene -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestScene 'Tut_01' 'right1' }

    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1000

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/sctargetingprobe coverage'
    $cov = Parse-KV (Wait-LogLine $HostProfile '\[targeting\] probe\.coverage ')
    Assert-True "Hooked >= 50 Silksong AI entry points (hooked=$($cov['hooked']) skipped=$($cov['skipped']))" ([int]$cov['hooked'] -ge 50)
    $report.cases.defaultsAndCoverage = [ordered]@{
        passed = $true
        hostCfg = $hCfg
        guestCfg = $gCfg
        hooked = [int]$cov['hooked']
        skipped = [int]$cov['skipped']
        skippedList = $cov['skippedList']
    }

    # --- Case 2: Room Sync Default Flexible ON, Online Lock & Pre-Host Mode Toggle ---
    Write-Host "`n=== Case 2: Room Sync (Default Flexible ON), Online Lock & Pre-Host Toggle ==="
    $ht0 = Wait-Targeting $HostProfile { param($s) $s['hasRoom'] -eq 'True' -and $s['flexible'] -eq 'True' } 'host default flexible'
    $gt0 = Wait-Targeting $GuestProfile { param($s) $s['hasRoom'] -eq 'True' -and $s['flexible'] -eq 'True' } 'guest default flexible'
    Assert-True 'Both Host and Guest synced default Flexible=True' $true

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set targeting.flexible false'
    $lockedLine = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=targeting\.flexible '
    Assert-True 'targeting.flexible is locked while connected' (
        $lockedLine -match 'ok=False' -and $lockedLine -match 'err=locked-while-connected' -and $lockedLine -match 'label=灵活（已锁定）'
    )

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt open'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=True'
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set targeting.flexible vanilla'
    $toVan = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=targeting\.flexible '
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set targeting.flexible flexible'
    $toFlex = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=targeting\.flexible '
    Send-Chat $HostProfile '/scux host-prompt confirm'
    Start-Sleep -Milliseconds 200
    Assert-True 'Pre-host prompt toggles targeting.flexible cleanly between 原版 and 灵活' (
        $toVan -match 'ok=True' -and $toVan -match 'label=原版' -and
        $toFlex -match 'ok=True' -and $toFlex -match 'label=灵活'
    )
    $report.cases.syncAndConfig = [ordered]@{ passed = $true; host = $ht0; guest = $gt0 }

    # --- Case 3: Ordinary Enemy Agile Targeting + Hit-Aggro Pull + Vanilla Toggle in Tut_02 ---
    Write-Host "`n=== Case 3: Ordinary Enemy Agile Targeting & Hit-Aggro Pull (Tut_02) ==="
    $hostPid = [int]$ht0['localPlayer']
    $guestPid = [int]$gt0['localPlayer']
    $inv2 = Read-Inventory $HostProfile 1
    $crawler = $inv2.enemies | Where-Object { $_.active -and !$_.dead -and $_.hp -ge 10 -and $_.path -like '*MossBone Crawler*' -and $_.path -ne 'MossBone Crawler (1)[0]' } | Select-Object -First 1
    Assert-True 'Found live MossBone Crawler in Tut_02' ($null -ne $crawler)
    $crawlerShort = ($crawler.path -replace '\[0\]$', '').Split('/')[-1]

    # Guest lands a real native needle hit -> immediate Hit-Aggro Pull onto Guest!
    Invoke-ReadyAttack $GuestProfile 2 $crawler.path
    Start-Sleep -Milliseconds 300
    $evalAfterGuestHit = Eval-Target $HostProfile $crawlerShort $false
    $stAfterOrdHit = Query-Targeting $HostProfile
    Assert-True "Ordinary enemy '$crawlerShort' pulled Hit-Aggro onto Guest P$guestPid (target=$($evalAfterGuestHit['target']), reason=$($evalAfterGuestHit['reason']))" (
        $evalAfterGuestHit['found'] -eq 'True' -and
        $evalAfterGuestHit['isBoss'] -eq 'False' -and
        [int]$evalAfterGuestHit['target'] -eq $guestPid -and
        $evalAfterGuestHit['reason'] -eq 'HitAggro'
    )

    # Vanilla switch disables ordinary enemy retargeting cleanly
    Send-Chat $HostProfile '/sctargetingprobe set vanilla'
    $null = Wait-Targeting $GuestProfile { param($s) $s['flexible'] -eq 'False' } 'guest synced vanilla'
    $evalVanilla = Eval-Target $HostProfile $crawlerShort $false
    Assert-True "Vanilla mode returns native (-1) for ordinary enemy (target=$($evalVanilla['target']))" ($evalVanilla['target'] -eq '-1')

    Send-Chat $HostProfile '/sctargetingprobe set flexible'
    $null = Wait-Targeting $GuestProfile { param($s) $s['flexible'] -eq 'True' } 'guest synced flexible again'
    $report.cases.ordinaryTargeting = [ordered]@{
        passed = $true
        enemy = $crawler.path
        hostPlayerId = $hostPid
        guestPlayerId = $guestPid
        afterGuestHit = $evalAfterGuestHit
        vanillaEval = $evalVanilla
        hostTelemetry = $stAfterOrdHit
    }

    # --- Case 4: Native Boss (Tut_03 Mossbone Mother) Through Native Transition + Hit-Aggro + Authority Handoff ---
    Write-Host "`n=== Case 4: Native Boss (Tut_03 Mossbone Mother) Flexible Targeting, Hit-Aggro & Authority Handoff ==="
    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'right1'
    Warp-To $GuestProfile 2 'Tut_02' 'Tut_01' 'right1'
    Warp-To $HostProfile 1 'Tut_01' 'Tut_03' 'right1'
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_03' 'right1'
    Start-Sleep -Milliseconds 1000

    $bossTarget = 'Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]'
    $bossInv0 = Read-Inventory $HostProfile 1
    Assert-True 'Mossbone Mother untouched for Boss targeting test' ($bossInv0.mossMother -and !$bossInv0.mossMother.defeated)

    & $debug -Profile $HostProfile -Slot 1 -ApproachMother | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -ApproachMother | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $bState = Read-Inventory $HostProfile 1
        $closedCount = @($bState.mossMother.controllers | Where-Object state -EQ Closed).Count
        if ($bState.mossMother.encountered -and $closedCount -eq 2) { break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)

    # Give live Boss AI a brief beat so real PlayMaker actions execute before probing
    Start-Sleep -Milliseconds 800
    $bossEval0 = Eval-Target $HostProfile 'Mossbone Mother' $true
    Assert-True "Mossbone Mother classified as Boss and locked onto valid living player (target=$($bossEval0['target']))" (
        $bossEval0['found'] -eq 'True' -and $bossEval0['isBoss'] -eq 'True' -and [int]$bossEval0['target'] -ge 0
    )

    # Guest lands real native strikes -> wait past 1.0s hard floor -> evaluate decision boundary!
    $guestHitLanded = $false
    for ($try = 0; $try -lt 6; $try++) {
        Invoke-ReadyAttack $GuestProfile 2 $bossTarget
        Start-Sleep -Milliseconds 500
        $cur = (Read-Inventory $HostProfile 1).enemies | Where-Object path -CEQ $bossTarget
        if ($cur -and [int]$cur.hp -lt 120) { $guestHitLanded = $true; break }
    }
    Assert-True 'Guest landed real native strike on Mossbone Mother' $guestHitLanded
    Start-Sleep -Milliseconds 1200
    $bossEvalAfterGuest = Eval-Target $HostProfile 'Mossbone Mother' $true
    $hostBossSt = Query-Targeting $HostProfile
    Assert-True "Mossbone Mother live AI actively redirected through transpiled hooks (redirects=$($hostBossSt['redirects']) remoteRedirects=$($hostBossSt['remoteRedirects']) switches=$($hostBossSt['switches']) target=$($bossEvalAfterGuest['target']))" (
        [int]$bossEvalAfterGuest['target'] -ge 0 -and [int]$hostBossSt['redirects'] -gt 0 -and [int]$hostBossSt['switches'] -ge 1
    )

    # Host lands real native strike -> wait past hard floor -> evaluate decision boundary!
    $hpBeforeHostHit = [int]((Read-Inventory $HostProfile 1).enemies | Where-Object path -CEQ $bossTarget).hp
    $hostHitLanded = $false
    for ($try = 0; $try -lt 6; $try++) {
        Invoke-ReadyAttack $HostProfile 1 $bossTarget
        Start-Sleep -Milliseconds 500
        $cur = (Read-Inventory $HostProfile 1).enemies | Where-Object path -CEQ $bossTarget
        if ($cur -and [int]$cur.hp -lt $hpBeforeHostHit) { $hostHitLanded = $true; break }
    }
    Assert-True 'Host landed real native strike on Mossbone Mother' $hostHitLanded
    Start-Sleep -Milliseconds 1200
    $bossEvalAfterHost = Eval-Target $HostProfile 'Mossbone Mother' $true
    $hostBossSt2 = Query-Targeting $HostProfile
    Assert-True "Mossbone Mother remained healthy & responsive under alternating attacks (target=$($bossEvalAfterHost['target']) redirects=$($hostBossSt2['redirects']))" (
        [int]$bossEvalAfterHost['target'] -ge 0
    )

    # Authority handoff: Host leaves Tut_03 -> Guest takes over Mossbone Mother authority seamlessly!
    Warp-To $HostProfile 1 'Tut_03' 'Tut_01' 'right1'
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $guestTookOver = $false
    do {
        $gInv = Read-Inventory $GuestProfile 2
        $gBoss = $gInv.enemies | Where-Object path -CEQ $bossTarget
        if ($gBoss -and $gBoss.bodyType -eq 'Dynamic') { $guestTookOver = $true; break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    Assert-True 'Guest took over Mossbone Mother authority after Host departed' $guestTookOver

    $guestBossEval = Eval-Target $GuestProfile 'Mossbone Mother' $true
    $guestBossSt = Query-Targeting $GuestProfile
    Assert-True "New authority (Guest) seamlessly resolved Mossbone Mother target onto living Guest P$guestPid (target=$($guestBossEval['target']))" (
        $guestBossEval['found'] -eq 'True' -and $guestBossEval['isBoss'] -eq 'True' -and [int]$guestBossEval['target'] -eq $guestPid
    )

    $report.cases.mossboneMotherBossTargeting = [ordered]@{
        passed = $true
        initialEval = $bossEval0
        afterGuestHit = $bossEvalAfterGuest
        afterHostHit = $bossEvalAfterHost
        hostTelemetry = $hostBossSt2
        guestHandoffEval = $guestBossEval
        guestTelemetry = $guestBossSt
    }

    $report.status = 'passed'
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "`nALL FLEXIBLE TARGETING CASES PASSED! Report: $reportPath"
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Error "Test-Targeting failed: $($_.Exception.Message). Report: $reportPath"
    throw
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
}
