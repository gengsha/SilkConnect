[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'rescue-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'rescue-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt,
    [switch]$DisconnectWhileDown,
    [switch]$HostCrashWhileDown,
    [switch]$ReconnectBudget,
    [switch]$AllowAudio
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Rescue test requires two isolated profiles.' }
if (@($DisconnectWhileDown, $HostCrashWhileDown, $ReconnectBudget).Where({ $_ }).Count -gt 1) { throw 'Select only one disconnect regression mode.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/rescue/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash
$audioCheck = if ($AllowAudio) { ' audioPlayed=True' } else { '' }

function Start-Isolated([string]$profile) {
    & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -RoomTestAudio:$AllowAudio -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
    $run = Get-RoomTestRun $profile $pluginHash $harnessHash ([bool]$AllowAudio)
    $runs[$profile] = $run
    $logOffsets[$profile] = 0
    return $run
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    foreach ($p in @((Split-Path -Parent $storage), $storage, $saveDir)) {
        if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to seed a linked save directory '$p'."
        }
    }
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

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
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

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 30) {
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

function Count-LogMatches([string]$profile, [string]$pattern, [int]$fromOffset = 0) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8)
    $count = 0
    for ($i = $fromOffset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $count++ }
    }
    return $count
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

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) {
        throw "Assertion failed [$label]: expected '$expected', actual '$actual'."
    }
    Write-Host "  [PASS] $label = $actual"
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
    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile
    $report.gameVersion = $hostRun.Data.gameVersion
    $report.steamBuild = $hostRun.Data.steamBuild
    $report.hostRun = $hostRun.File
    $report.guestRun = $guestRun.File
    if ($hostRun.Data.storage -eq $guestRun.Data.storage) { throw 'Profiles must use isolated storage.' }

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 }
    )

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

    # Mark Tut_01 opening bind tutorial completed so native death respawns to Tut_01 regain control
    # immediately instead of re-entering the opening Hornet Down cutscene FSM.
    Apply-State $HostProfile 1 @{ playerFlags = @{ bindCutscenePlayed = $true } }
    Apply-State $GuestProfile 2 @{ playerFlags = @{ bindCutscenePlayed = $true } }

    $hostStart = (Query-Scene $HostProfile @{ playerDataFields = @('respawnScene', 'health', 'silk') })
    $guestStart = (Query-Scene $GuestProfile @{ playerDataFields = @('respawnScene', 'health', 'silk') })
    $hostRespawn = [string]$hostStart.playerData.respawnScene
    $guestRespawn = [string]$guestStart.playerData.respawnScene
    Write-Host "Host start=$($hostStart.scene) respawn=$hostRespawn; Guest start=$($guestStart.scene) respawn=$guestRespawn"

    if ($hostStart.scene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStart.scene 'Tut_02' 'right1' }

    # Connect room while Guest is still at start scene so we can test Entry Protection on arrival to Tut_02
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )
    [void](Wait-LogLine $HostProfile '\[rescue\] client\.welcome .*enabled=True limit=0 boss=True spectate=False entry=True')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.welcome .*enabled=True limit=0 boss=True spectate=False entry=True')

    # =========================================================================
    # CASE 1: Default HC rules + 1.5s Entry Protection on scene arrival
    # =========================================================================
    Write-Host "`n=== Case 1: Entry Protection (1.5s) on Tut_02 arrival ==="
    if ($guestStart.scene -ceq 'Tut_02') {
        Warp-To $GuestProfile 2 'Tut_02' 'Tut_01' 'left1'
        $guestCur = 'Tut_01'
    } else {
        $guestCur = $guestStart.scene
    }
    Mark-LogOffset $GuestProfile
    Warp-To $GuestProfile 2 $guestCur 'Tut_02' 'right1'
    $hpBefore = [int](Query-Scene $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    Send-Chat $GuestProfile '/screscue probe damage 1 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] entryProtection\.blocked hazard=ENEMY damage=1')
    $hpBlocked = [int](Query-Scene $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    Assert-Eq 'Case1.entryProtectionBlockedEnemyHit' $hpBlocked $hpBefore

    # Wait past 1.5s entry grace -> enemy damage now applies normally
    Start-Sleep -Milliseconds 2200
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 1 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] probe\.damage amount=1 hazard=ENEMY')
    $hpAfterGrace = [int](Query-Scene $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    Assert-Eq 'Case1.enemyDamageAppliesAfterGrace' $hpAfterGrace ($hpBefore - 1)
    $report.cases.case1_entryProtectionAndDefaults = 'passed'

    # =========================================================================
    # CASE 2: Non-lethal SPIKES hazard passthrough + Lethal Down -> Rescue Cocoon
    #         -> Real Native Needle Slash Rescue (1 mask + Rescuer Silk reward)
    # =========================================================================
    Write-Host "`n=== Case 2: Non-lethal hazard vs Lethal Down & Real Needle Slash Rescue ==="
    Start-Sleep -Milliseconds 1800
    $downsBeforeHazard = Count-LogMatches $GuestProfile '\[rescue\] client\.down '
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 1 2'
    [void](Wait-LogLine $GuestProfile '\[rescue\] probe\.damage amount=1 hazard=SPIKES')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 15000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 20
    Assert-Eq 'Case2.nonLethalHazardDidNotTriggerRescueDown' (Count-LogMatches $GuestProfile '\[rescue\] client\.down ') $downsBeforeHazard

    # Wait for post-hazard invul to clear, then deal lethal damage -> Guest enters Down + Cocoon spawns
    Start-Sleep -Milliseconds 2000
    Apply-State $HostProfile 1 @{ stats = @{ silk = 0 } }
    $hostSilkBefore = [int](Query-Scene $HostProfile @{ playerDataFields = @('silk') }).playerData.silk
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=1 scene=Tut_02')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.down .*serial=1 scene=Tut_02 life=Down')

    if ($DisconnectWhileDown -or $HostCrashWhileDown) {
        $fields = @{ playerDataFields = @('health', 'HeroCorpseScene', 'respawnScene') }
        $report.beforeDisconnect = Query-Scene $GuestProfile $fields
        $destination = [string]$report.beforeDisconnect.playerData.respawnScene
        Assert-True 'Case2.personalCheckpointRecorded' ($destination.Length -gt 0 -and $destination -ne 'Tut_02')
        Mark-LogOffset $GuestProfile
        if ($HostCrashWhileDown) {
            $verified = Get-RoomTestRun $HostProfile $pluginHash $harnessHash ([bool]$AllowAudio)
            if ($verified.Data.run -ne $hostRun.Data.run -or $verified.Data.pid -ne $hostRun.Data.pid) {
                throw 'The host process no longer belongs to this test run.'
            }
            $process = Get-Process -Id $verified.Data.pid
            Stop-Process -InputObject $process -Force
            if (!$process.WaitForExit(10000)) { throw 'The isolated host process did not stop.' }
            $report.hostProcessTerminated = $true
        } else {
            $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
        }
        $report.disconnectDeathLog = Wait-LogLine $GuestProfile '\[rescue\] client\.disconnectDeath' 70
        $report.disconnectLog = Wait-LogLine $GuestProfile '\[rescue\] client\.disconnected' 10
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{
            timeoutMs = 25000; scene = $destination; heroCanInput = $true; connected = $false
        } 30
        $report.afterDisconnect = Query-Scene $GuestProfile $fields
        Assert-Eq 'Case2.nativeDeathResolvedAtPersonalCheckpoint' $report.afterDisconnect.scene $destination
        Assert-Eq 'Case2.nativeDeathCreatedCorpseInDownScene' $report.afterDisconnect.playerData.HeroCorpseScene 'Tut_02'
        $key = if ($HostCrashWhileDown) { 'case2_hostCrashWhileDown' } else { 'case2_disconnectWhileDown' }
        $report.cases[$key] = 'passed'
        $report.status = 'passed'
        Write-Host "Rescue disconnect regression passed. Report: $(Join-Path $artifact 'report.json')"
        return
    }

    # Verify RescueCocoonView spawned on Host and native HeroCorpseScene stayed untouched on Guest
    Start-Sleep -Milliseconds 500
    $hostCocoonQ = Query-Scene $HostProfile @{ nameRegex = '^SilkConnectRescueCocoon_'; includeInactive = $true }
    $guestCorpseQ = Query-Scene $GuestProfile @{ playerDataFields = @('HeroCorpseScene', 'health') }
    Assert-True 'Case2.cocoonSpawnedOnHost' (@($hostCocoonQ.objects).Count -ge 1)
    $cocoonVisual = Query-Scene $HostProfile @{ pathContains = 'RescueCocoonVisual'; includeInactive = $true }
    Assert-True 'Case2.nativeSilkCocoonVisual' (@($cocoonVisual.objects | Where-Object { $_.name -eq 'Normal' }).Count -eq 1)
    Assert-True 'Case2.nativeCocoonBackThread' (@($cocoonVisual.objects | Where-Object { $_.name -eq 'Back_Thread' }).Count -eq 1)
    Assert-True 'Case2.noBlackHornetSprite' (@($cocoonVisual.objects | Where-Object { $_.name -eq 'Hornet' }).Count -eq 0)
    Assert-Eq 'Case2.nativeHeroCorpseUntouched' ([string]$guestCorpseQ.playerData.HeroCorpseScene) ''

    # Host swings real native needle to rescue Guest!
    Send-Chat $HostProfile '/screscue probe slash'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.cocoonStruck .*serial=1')
    [void](Wait-LogLine $HostProfile ('\[rescue\] client\.cocoonHitFx serial=1 effect=.+ audio=\S+' + $audioCheck))
    Assert-Eq 'Case2.firstHitNoSilk' ([int](Query-Scene $HostProfile @{ playerDataFields = @('silk') }).playerData.silk) $hostSilkBefore
    Assert-Eq 'Case2.firstHitNoRevive' (Count-LogMatches $GuestProfile '\[rescue\] client\.revived kind=needle' $logOffsets[$GuestProfile]) 0
    Assert-True 'Case2.firstHitCocoonStillPresent' (@((Query-Scene $HostProfile @{ nameRegex = '^SilkConnectRescueCocoon_' }).objects).Count -eq 1)
    Start-Sleep -Milliseconds 350
    Send-Chat $HostProfile '/screscue probe slash'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.revived .*serial=1 used=1/0')
    [void](Wait-LogLine $HostProfile ('\[rescue\] client\.cocoonBreakFx serial=1 particles=True audio=\S+' + $audioCheck))
    [void](Wait-LogLine $HostProfile '\[rescue\] client\.rescuerReward ')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.revived kind=needle serial=1 .*hp=1')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 15

    $guestAfterRevive = Query-Scene $GuestProfile @{ playerDataFields = @('health', 'HeroCorpseScene') }
    $hostSilkAfter = [int](Query-Scene $HostProfile @{ playerDataFields = @('silk') }).playerData.silk
    Assert-Eq 'Case2.guestRevivedAt1Mask' ([int]$guestAfterRevive.playerData.health) 1
    Assert-Eq 'Case2.guestNativeCorpseStillEmpty' ([string]$guestAfterRevive.playerData.HeroCorpseScene) ''
    Assert-True 'Case2.hostReceivedSilkReward' ($hostSilkAfter -gt $hostSilkBefore)

    # Repeat with the remote guest swinging at the host's cocoon.
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.down .*serial=1 scene=Tut_02 life=Down')
    Start-Sleep -Milliseconds 500
    Assert-True 'Case2.cocoonSpawnedOnGuest' (@((Query-Scene $GuestProfile @{ pathContains = 'RescueCocoonVisual' }).objects | Where-Object { $_.name -eq 'Normal' }).Count -eq 1)
    Send-Chat $GuestProfile '/screscue probe slash'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.cocoonStruck rescuer=1 target=0 serial=1')
    [void](Wait-LogLine $GuestProfile ('\[rescue\] client\.cocoonHitFx serial=1 effect=.+ audio=\S+' + $audioCheck))
    Start-Sleep -Milliseconds 350
    Send-Chat $GuestProfile '/screscue probe slash'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.revived rescuer=1 target=0 serial=1 used=1/0')
    [void](Wait-LogLine $GuestProfile ('\[rescue\] client\.cocoonBreakFx serial=1 particles=True audio=\S+' + $audioCheck))
    [void](Wait-LogLine $HostProfile '\[rescue\] client\.revived kind=needle serial=1 .*hp=1')
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 15
    Assert-Eq 'Case2.hostRevivedAt1Mask' ([int](Query-Scene $HostProfile @{ playerDataFields = @('health') }).playerData.health) 1
    $report.cases.case2_cocoonAndNeedleRescue = 'passed'

    # =========================================================================
    # CASE 3: Rescue Limit (limit=1), Bench Rest Refill (atBench), & Exhaustion Return
    # =========================================================================
    Write-Host "`n=== Case 3: Rescue Limit=1, Bench Rest Refill & Exhaustion Personal Return ==="
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/screscue probe config limit=1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.status used=1 limit=1')

    # Bench rest while alive refills budget to 0/1
    Apply-State $GuestProfile 2 @{ playerFlags = @{ atBench = $true } }
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.status used=0 limit=1 restSerial=1')
    Apply-State $GuestProfile 2 @{ playerFlags = @{ atBench = $false } }

    # Down #2 -> rescued -> used=1/1 (exhausted)
    Start-Sleep -Milliseconds 1800
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=2')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.down .*serial=2')
    Start-Sleep -Milliseconds 400
    Send-Chat $HostProfile '/screscue probe slash'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.cocoonStruck .*serial=2')
    Start-Sleep -Milliseconds 350
    Send-Chat $HostProfile '/screscue probe slash'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.revived kind=needle serial=2')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.status used=1 limit=1')

    if ($ReconnectBudget) {
        Mark-LogOffset $GuestProfile
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
        [void](Wait-LogLine $GuestProfile '\[rescue\] client\.disconnected')
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 15000; connected = $false } 20
        Mark-LogOffset $GuestProfile
        Mark-LogOffset $HostProfile
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
        $report.rejoinedServer = Wait-LogLine $HostProfile '\[rescue\] server\.hello .*used=1/1'
        $report.rejoinedClient = Wait-LogLine $GuestProfile '\[rescue\] client\.status used=1 limit=1 restSerial=0'
        $report.cases.case3_reconnectRetainsBudget = 'passed'
        $report.status = 'passed'
        Write-Host "Rescue budget reconnect passed. Report: $(Join-Path $artifact 'report.json')"
        return
    }

    # Down #3 while exhausted -> server automatically returns Guest to personal bench (Host stays in Tut_02!)
    Start-Sleep -Milliseconds 2000
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.returnWithoutRescue .*used=1/1')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.returning serial=3 reason=exhausted')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.returned serial=3')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; ready = $true; heroCanInput = $true } 25
    $hostStillInTut02 = (Query-Scene $HostProfile @{}).scene
    $guestReturnedScene = (Query-Scene $GuestProfile @{}).scene
    Assert-Eq 'Case3.hostUninterruptedInTut02' $hostStillInTut02 'Tut_02'
    Assert-Eq 'Case3.guestReturnedToPersonalBenchScene' $guestReturnedScene $guestRespawn
    $report.cases.case3_limitBenchRefillAndExhaustionReturn = 'passed'

    # =========================================================================
    # CASE 4: Voluntary Abandon (/screscue giveup == F6) Personal Return
    # =========================================================================
    Write-Host "`n=== Case 4: Voluntary Give Up (F6) Personal Return ==="
    Send-Chat $HostProfile '/screscue probe config limit=0'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.welcome .*limit=0')
    Warp-To $GuestProfile 2 $guestReturnedScene 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 2200

    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=4')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.down .*serial=4')
    Send-Chat $GuestProfile '/screscue giveup'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.giveUp .*serial=4')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.returning serial=4 reason=give-up')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.returned serial=4')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; ready = $true; heroCanInput = $true } 25
    Assert-Eq 'Case4.hostStillInTut02' ((Query-Scene $HostProfile @{}).scene) 'Tut_02'
    Assert-Eq 'Case4.guestReturnedToPersonalBench' ((Query-Scene $GuestProfile @{}).scene) $guestRespawn
    $report.cases.case4_voluntaryGiveUpReturn = 'passed'

    # =========================================================================
    # CASE 5: Boss Victory Rescue (1-HP revival beside living Host, 0 budget cost)
    # =========================================================================
    Write-Host "`n=== Case 5: Boss Victory Rescue (no rescue budget consumed) ==="
    Send-Chat $HostProfile '/screscue probe config limit=2'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.status used=1 limit=2')
    Warp-To $GuestProfile 2 $guestRespawn 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 2200

    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=5')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.down .*serial=5')
    Send-Chat $HostProfile '/screscue probe boss-victory'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.bossVictoryOpened ')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.bossRecoverySent .*recover=True')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.bossRevived .*serial=5 .*used=1')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.revived kind=boss serial=5 .*hp=1')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 15
    $guestBossRevivedHp = [int](Query-Scene $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    Assert-Eq 'Case5.guestRevivedAt1MaskByBossVictory' $guestBossRevivedHp 1
    $report.cases.case5_bossVictoryRescue = 'passed'

    # =========================================================================
    # CASE 6: Whole-Party Wipe (Wipe -> Ready -> Release) & Stale Round Rejection
    # =========================================================================
    Write-Host "`n=== Case 6: Whole-Party Wipe Barrier & Old-Round Replay Rejection ==="
    Start-Sleep -Milliseconds 2000
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=6')
    Send-Chat $HostProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.wipe round=1')
    [void](Wait-LogLine $HostProfile '\[rescue\] client\.wipe round=1')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.wipe round=1')
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.release round=1')
    [void](Wait-LogLine $HostProfile '\[rescue\] client\.released round=1')
    [void](Wait-LogLine $GuestProfile '\[rescue\] client\.released round=1')

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; ready = $true; heroCanInput = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; ready = $true; heroCanInput = $true }; TimeoutSeconds = 25 }
    )
    Assert-Eq 'Case6.hostAtPersonalBench' ((Query-Scene $HostProfile @{}).scene) $hostRespawn
    Assert-Eq 'Case6.guestAtPersonalBench' ((Query-Scene $GuestProfile @{}).scene) $guestRespawn

    # Replay stale round-0 packet -> Server rejects!
    Mark-LogOffset $HostProfile
    Send-Chat $GuestProfile '/screscue probe stale-replay'
    [void](Wait-LogLine $HostProfile '\[rescue\] server\.staleRejected .*packetRound=0 activeRound=1')
    $report.cases.case6_partyWipeAndStaleRoundRejection = 'passed'

    # =========================================================================
    # CASE 7: Steel Soul (permadeathMode = On) Native Death Passthrough
    # =========================================================================
    Write-Host "`n=== Case 7: Steel Soul Native Passthrough ==="
    Start-Sleep -Milliseconds 2200
    Mark-LogOffset $GuestProfile
    $downsBeforeSteel = Count-LogMatches $GuestProfile '\[rescue\] client\.down '
    Send-Chat $GuestProfile '/screscue probe steelsoul'
    [void](Wait-LogLine $GuestProfile '\[rescue\] probe\.steelsoul mode=On')
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    [void](Wait-LogLine $GuestProfile '\[rescue\] steelSoul\.passthrough permadeathMode=On')
    Start-Sleep -Milliseconds 1000
    Assert-Eq 'Case7.steelSoulDidNotSpawnRescueDown' (Count-LogMatches $GuestProfile '\[rescue\] client\.down ') $downsBeforeSteel
    $report.cases.case7_steelSoulPassthrough = 'passed'

    $hostLog = $runs[$HostProfile].Data.liveBepInExLog
    $guestLog = $runs[$GuestProfile].Data.liveBepInExLog
    Copy-Item -LiteralPath $hostLog -Destination (Join-Path $artifact 'host-bepinex.log') -Force
    Copy-Item -LiteralPath $guestLog -Destination (Join-Path $artifact 'guest-bepinex.log') -Force

    $hostErrs = @(Select-String -LiteralPath $hostLog -Pattern '\[(Error|Warning)\s*:.*SilkConnect|\[rescue\] warning:')
    $guestErrs = @(Select-String -LiteralPath $guestLog -Pattern '\[(Error|Warning)\s*:.*SilkConnect|\[rescue\] warning:')
    $report.hostErrors = $hostErrs.Count
    $report.guestErrors = $guestErrs.Count
    Assert-Eq 'Logs.hostZeroWarningsOrErrors' $hostErrs.Count 0
    Assert-Eq 'Logs.guestZeroWarningsOrErrors' $guestErrs.Count 0

    $report.status = 'passed'
    Write-Host "`nALL RESCUE CASES PASSED! Report: $(Join-Path $artifact 'report.json')"
}
finally {
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    Stop-Isolated $GuestProfile
    if ($runs.ContainsKey($HostProfile) -and (Get-Process -Id $runs[$HostProfile].Data.pid -ErrorAction SilentlyContinue)) {
        Stop-Isolated $HostProfile
    }
}
