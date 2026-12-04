[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'qsync-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'qsync-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Quest sync test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/quest-sync/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash

function Start-Isolated([string]$profile) {
    & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
    $run = Get-RoomTestRun $profile $pluginHash $harnessHash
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

function Get-Inventory([string]$profile, [int]$slot) {
    (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@inventory'; slot = $slot } 25).data
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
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
        Start-Sleep -Milliseconds 200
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

function Get-Prop($obj, [string]$name, $default = $null) {
    if ($null -eq $obj) { return $default }
    $p = $obj.PSObject.Properties[$name]
    if ($null -eq $p) { return $default }
    return $p.Value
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
    if ($hostRun.Data.storage -eq $guestRun.Data.storage) { throw 'Profiles must use isolated storage.' }

    # Wait for title menu before seeding disposable saves and loading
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

    $hostStart = (Query-Scene $HostProfile @{}).scene
    $guestStart = (Query-Scene $GuestProfile @{}).scene
    if ($hostStart -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStart 'Tut_02' 'right1' }
    if ($guestStart -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestStart 'Tut_02' 'right1' }

    # Capture initial guest inventory baseline
    $guestInit = Get-Inventory $GuestProfile 2
    $initMasks = [int]$guestInit.stats.masks
    $initShards = [int]$guestInit.stats.maskShards
    $initRosaryMed = [int](Get-Prop $guestInit.collectables 'Rosary_Set_Medium' 0)
    $initRosaryLarge = [int](Get-Prop $guestInit.collectables 'Rosary_Set_Large' 0)
    Write-Host "Guest baseline: masks=$initMasks shards=$initShards rosaryMed=$initRosaryMed rosaryLarge=$initRosaryLarge"

    # Connect room
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    # =========================================================================
    # CASE 1: Room already completed BEFORE Guest accepts (Ant Trapper)
    # Verifies unaccepted stays unaccepted + shared Mask Shard dedup (no double grant!)
    # =========================================================================
    Write-Host "`n=== Case 1: Room completed before guest accepts (Ant Trapper) ==="
    Apply-State $HostProfile 1 @{ quests = @{ 'Ant Trapper' = 'completed' } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=QuestAntTrapper')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestAntTrapper')
    [void](Wait-LogLine $GuestProfile '\[progress\] applied fragment slot=2 fact=MaskQuestAntTrapper')

    $gAfterHostAnt = Get-Inventory $GuestProfile 2
    $expectedMaskTotalAfterAnt = ($initMasks * 4) + $initShards + 1
    $actualMaskTotal1 = ([int]$gAfterHostAnt.stats.masks * 4) + [int]$gAfterHostAnt.stats.maskShards
    Assert-Eq 'Case1.guestAntUnacceptedBeforeAccept' (Get-Prop $gAfterHostAnt.quests 'Ant Trapper' 'unseen') 'unseen'
    Assert-Eq 'Case1.guestMaskShardSharedOnce' $actualMaskTotal1 $expectedMaskTotalAfterAnt

    # Now Guest accepts Ant Trapper -> settles immediately with rewardGranted=False (already claimed via Fragment receipt!)
    Apply-State $GuestProfile 2 @{ quests = @{ 'Ant Trapper' = 'accepted' } }
    [void](Wait-LogLine $GuestProfile '\[progress\] quest\.settled slot=2 id=QuestAntTrapper quest="Ant Trapper" mode=ReadyToSettle rewardGranted=False')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*QuestAntTrapper(?:,|$)')

    $gAfterAntSettle = Get-Inventory $GuestProfile 2
    $actualMaskTotal2 = ([int]$gAfterAntSettle.stats.masks * 4) + [int]$gAfterAntSettle.stats.maskShards
    Assert-Eq 'Case1.guestAntCompletedAfterAccept' (Get-Prop $gAfterAntSettle.quests 'Ant Trapper' 'unseen') 'completed'
    Assert-Eq 'Case1.guestAntNoDoubleMaskShard' $actualMaskTotal2 $expectedMaskTotalAfterAnt
    $report.cases.case1_acceptAfterRoomComplete = 'passed'

    # =========================================================================
    # CASE 2: Guest accepts FIRST, then Host completes while connected
    # (Pilgrim Rags -> local Rosary_Set_Medium + temp drop cleanup;
    #  Shakra Final Quest -> shared ToolShakraRing + postBoolFlag shakraAidForumBattle)
    # =========================================================================
    Write-Host "`n=== Case 2: Guest accepts first, Host completes while connected (Pilgrim Rags + Shakra Final Quest) ==="
    Apply-State $GuestProfile 2 @{
        quests = @{
            'Pilgrim Rags' = 'accepted'
            'Shakra Final Quest' = 'accepted'
        }
    }
    # Give Guest 2 temporary Pilgrim Rag drops while Pilgrim Rags is active (tests temp drop cleanup on remote settle)
    Apply-State $GuestProfile 2 @{ collectables = @{ 'Pilgrim Rag' = 2 } }
    $gBeforeCase2 = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case2.guestPilgrimRagsAccepted' (Get-Prop $gBeforeCase2.quests 'Pilgrim Rags' 'unseen') 'accepted'
    Assert-Eq 'Case2.guestPilgrimRagSeeded' ([int](Get-Prop $gBeforeCase2.collectables 'Pilgrim Rag' 0)) 2
    Assert-Eq 'Case2.guestShakraAccepted' (Get-Prop $gBeforeCase2.quests 'Shakra Final Quest' 'unseen') 'accepted'

    Apply-State $HostProfile 1 @{
        quests = @{
            'Pilgrim Rags' = 'completed'
            'Shakra Final Quest' = 'completed'
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] quest\.settled slot=2 id=QuestPilgrimRags quest="Pilgrim Rags" mode=ReadyToSettle rewardGranted=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] quest\.settled slot=2 id=QuestShakraFinal quest="Shakra Final Quest" mode=ReadyToSettle rewardGranted=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=.*QuestShakraFinal')

    $gAfterCase2 = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case2.guestPilgrimRagsCompleted' (Get-Prop $gAfterCase2.quests 'Pilgrim Rags' 'unseen') 'completed'
    Assert-Eq 'Case2.guestPilgrimRagsRewardOnce' ([int](Get-Prop $gAfterCase2.collectables 'Rosary_Set_Medium' 0)) ($initRosaryMed + 1)
    Assert-Eq 'Case2.guestPilgrimRagTempDropCleaned' ([int](Get-Prop $gAfterCase2.collectables 'Pilgrim Rag' 0)) 0
    Assert-Eq 'Case2.guestShakraCompleted' (Get-Prop $gAfterCase2.quests 'Shakra Final Quest' 'unseen') 'completed'
    Assert-Eq 'Case2.guestShakraToolUnlocked' (@($gAfterCase2.tools) -contains 'Shakra Ring') $true

    $flagsCase2 = Query-Scene $GuestProfile @{
        playerDataFields = @('shakraAidForumBattle', 'blackThreadWorld')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestAntTrapper' },
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestPilgrimRags' },
            @{ scene = 'SilkConnect'; id = 'QuestReward/QuestPilgrimRags' },
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestShakraFinal' }
        )
    }
    Assert-Eq 'Case2.guestShakraAidForumBattle' ([bool]$flagsCase2.playerData.shakraAidForumBattle) $true
    Assert-Eq 'Case2.receiptAntEffect' ([bool]$flagsCase2.sceneBools.'SilkConnect:QuestEffect/QuestAntTrapper') $true
    Assert-Eq 'Case2.receiptPilgrimEffect' ([bool]$flagsCase2.sceneBools.'SilkConnect:QuestEffect/QuestPilgrimRags') $true
    Assert-Eq 'Case2.receiptPilgrimReward' ([bool]$flagsCase2.sceneBools.'SilkConnect:QuestReward/QuestPilgrimRags') $true
    Assert-Eq 'Case2.receiptShakraEffect' ([bool]$flagsCase2.sceneBools.'SilkConnect:QuestEffect/QuestShakraFinal') $true
    $report.cases.case2_hostCompletesWhileConnected = 'passed'

    # =========================================================================
    # CASE 3: LocalStoryGate MainQuest, unaccepted wish, and Act-3 prerequisite guard
    # =========================================================================
    Write-Host "`n=== Case 3: Cross-Act / LocalStoryGate / Unaccepted / Prerequisite safety ==="
    Apply-State $GuestProfile 2 @{
        quests = @{
            'Destroy Thread Cores' = 'accepted'
            'Black Thread Pt1 Shamans' = 'accepted'
        }
    }
    Apply-State $HostProfile 1 @{
        quests = @{
            'Black Thread Pt1 Shamans' = 'completed'
            'Rock Rollers' = 'completed'
            'Destroy Thread Cores' = 'completed'
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestMainBlackThreadPt1Shamans')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestRockRollers')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestDestroyThreadCores')
    Start-Sleep -Milliseconds 1500

    $gAfterCase3 = Get-Inventory $GuestProfile 2
    $flagsCase3 = Query-Scene $GuestProfile @{ playerDataFields = @('blackThreadWorld') }
    Assert-Eq 'Case3.mainQuestNotAutoSettled' (Get-Prop $gAfterCase3.quests 'Black Thread Pt1 Shamans' 'unseen') 'accepted'
    Assert-Eq 'Case3.unacceptedRockRollersUntouched' (Get-Prop $gAfterCase3.quests 'Rock Rollers' 'unseen') 'unseen'
    Assert-Eq 'Case3.act3WishBlockedByPrerequisite' (Get-Prop $gAfterCase3.quests 'Destroy Thread Cores' 'unseen') 'accepted'
    Assert-Eq 'Case3.guestBlackThreadWorldStillFalse' ([bool]$flagsCase3.playerData.blackThreadWorld) $false
    $report.cases.case3_crossActAndStoryGateSafety = 'passed'

    # =========================================================================
    # CASE 4: Mutual-exclusion branch conflict (Huntress Quest vs Huntress Quest Runt)
    # =========================================================================
    Write-Host "`n=== Case 4: Mutual-exclusion branch conflict preservation ==="
    Apply-State $GuestProfile 2 @{ quests = @{ 'Huntress Quest' = 'accepted' } }
    Apply-State $HostProfile 1 @{ quests = @{ 'Huntress Quest Runt' = 'completed' } }
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestHuntressRunt')
    [void](Wait-LogLine $GuestProfile '\[progress\] quest\.conflict slot=2 id=QuestHuntressRunt quest="Huntress Quest Runt" preserved=local')

    $gAfterCase4 = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case4.localHuntressBranchPreserved' (Get-Prop $gAfterCase4.quests 'Huntress Quest' 'unseen') 'accepted'
    Assert-Eq 'Case4.conflictingRuntNotApplied' (Get-Prop $gAfterCase4.quests 'Huntress Quest Runt' 'unseen') 'unseen'
    $report.cases.case4_mutexBranchConflict = 'passed'

    # =========================================================================
    # CASE 5: Offline completion -> Reconnect settlement (Fine Pins -> Rosary_Set_Large)
    # =========================================================================
    Write-Host "`n=== Case 5: Offline completion and reconnect settlement (Fine Pins) ==="
    Apply-State $GuestProfile 2 @{ quests = @{ 'Fine Pins' = 'accepted' } }
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@save'; slot = 2 } 20
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 20
    [void](Wait-LogLine $GuestProfile '\[room\] client\.disconnected')

    Apply-State $HostProfile 1 @{ quests = @{ 'Fine Pins' = 'completed' } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=QuestFinePins')

    $gOffline = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case5.guestFinePinsStillAcceptedOffline' (Get-Prop $gOffline.quests 'Fine Pins' 'unseen') 'accepted'

    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    [void](Wait-LogLine $GuestProfile '\[progress\] quest\.settled slot=2 id=QuestFinePins quest="Fine Pins" mode=ReadyToSettle rewardGranted=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=.*QuestFinePins')

    $gAfterCase5 = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case5.guestFinePinsCompletedOnReconnect' (Get-Prop $gAfterCase5.quests 'Fine Pins' 'unseen') 'completed'
    Assert-Eq 'Case5.guestFinePinsRewardOnce' ([int](Get-Prop $gAfterCase5.collectables 'Rosary_Set_Large' 0)) ($initRosaryLarge + 1)
    $report.cases.case5_offlineReconnectSettlement = 'passed'

    # =========================================================================
    # CASE 6: Guest restart, reload save, rejoin room -> persistence & zero replay
    # =========================================================================
    Write-Host "`n=== Case 6: Guest restart, reload, and rejoin idempotency ==="
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@save'; slot = 2 } 20
    Start-Sleep -Milliseconds 1000
    Stop-Isolated $GuestProfile

    $guestRun2 = Start-Isolated $GuestProfile
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30
    $null = Invoke-RoomRpc $guestRun2.Data 'legacy' @{ target = '@load'; slot = 2 } 40
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 25000; ready = $true } 30
    $guestRejoinScene = (Query-Scene $GuestProfile @{}).scene
    if ($guestRejoinScene -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestRejoinScene 'Tut_02' 'right1' }

    $null = Invoke-RoomRpc $guestRun2.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=QuestFinePins')
    Start-Sleep -Milliseconds 2000

    $gAfterRestart = Get-Inventory $GuestProfile 2
    $flagsAfterRestart = Query-Scene $GuestProfile @{
        playerDataFields = @('shakraAidForumBattle', 'blackThreadWorld')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestAntTrapper' },
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestPilgrimRags' },
            @{ scene = 'SilkConnect'; id = 'QuestReward/QuestPilgrimRags' },
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestShakraFinal' },
            @{ scene = 'SilkConnect'; id = 'QuestEffect/QuestFinePins' },
            @{ scene = 'SilkConnect'; id = 'QuestReward/QuestFinePins' }
        )
    }
    Assert-Eq 'Case6.antTrapperPersisted' (Get-Prop $gAfterRestart.quests 'Ant Trapper' 'unseen') 'completed'
    Assert-Eq 'Case6.pilgrimRagsPersisted' (Get-Prop $gAfterRestart.quests 'Pilgrim Rags' 'unseen') 'completed'
    Assert-Eq 'Case6.shakraPersisted' (Get-Prop $gAfterRestart.quests 'Shakra Final Quest' 'unseen') 'completed'
    Assert-Eq 'Case6.finePinsPersisted' (Get-Prop $gAfterRestart.quests 'Fine Pins' 'unseen') 'completed'
    Assert-Eq 'Case6.rosaryMedNotDoubled' ([int](Get-Prop $gAfterRestart.collectables 'Rosary_Set_Medium' 0)) ($initRosaryMed + 1)
    Assert-Eq 'Case6.rosaryLargeNotDoubled' ([int](Get-Prop $gAfterRestart.collectables 'Rosary_Set_Large' 0)) ($initRosaryLarge + 1)
    Assert-Eq 'Case6.shakraToolPersisted' (@($gAfterRestart.tools) -contains 'Shakra Ring') $true
    # GameManager.LoadedFromMenu() natively clears session-scoped shakraAidForumBattle on menu reload.
    Assert-Eq 'Case6.shakraAidNativeSessionReset' ([bool]$flagsAfterRestart.playerData.shakraAidForumBattle) $false
    Assert-Eq 'Case6.antEffectPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestEffect/QuestAntTrapper') $true
    Assert-Eq 'Case6.pilgrimEffectPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestEffect/QuestPilgrimRags') $true
    Assert-Eq 'Case6.pilgrimRewardPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestReward/QuestPilgrimRags') $true
    Assert-Eq 'Case6.shakraEffectPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestEffect/QuestShakraFinal') $true
    Assert-Eq 'Case6.finePinsEffectPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestEffect/QuestFinePins') $true
    Assert-Eq 'Case6.finePinsRewardPersisted' ([bool]$flagsAfterRestart.sceneBools.'SilkConnect:QuestReward/QuestFinePins') $true
    Assert-Eq 'Case6.huntressBranchStillPreserved' (Get-Prop $gAfterRestart.quests 'Huntress Quest' 'unseen') 'accepted'
    Assert-Eq 'Case6.rockRollersStillUnaccepted' (Get-Prop $gAfterRestart.quests 'Rock Rollers' 'unseen') 'unseen'
    Assert-Eq 'Case6.blackThreadWorldStillFalse' ([bool]$flagsAfterRestart.playerData.blackThreadWorld) $false
    Assert-Eq 'Case6.zeroReplayedSettlementsAfterRestart' (Count-LogMatches $GuestProfile '\[progress\] quest\.settled') 0
    $report.cases.case6_restartAndReplayIdempotency = 'passed'

    # Check BepInEx logs for SilkConnect warnings/errors
    $hostLog = $runs[$HostProfile].Data.liveBepInExLog
    $guestLog = $runs[$GuestProfile].Data.liveBepInExLog
    Copy-Item -LiteralPath $hostLog -Destination (Join-Path $artifact 'host-bepinex.log') -Force
    Copy-Item -LiteralPath $guestLog -Destination (Join-Path $artifact 'guest-rejoin-bepinex.log') -Force

    $hostErrs = @(Select-String -LiteralPath $hostLog -Pattern '\[(Error|Warning)\s*:.*SilkConnect|\[progress\] warning:')
    $guestErrs = @(Select-String -LiteralPath $guestLog -Pattern '\[(Error|Warning)\s*:.*SilkConnect|\[progress\] warning:')
    $report.hostErrors = $hostErrs.Count
    $report.guestErrors = $guestErrs.Count
    Assert-Eq 'Logs.hostZeroWarningsOrErrors' $hostErrs.Count 0
    Assert-Eq 'Logs.guestZeroWarningsOrErrors' $guestErrs.Count 0

    $report.status = 'passed'
    Write-Host "`nALL QUEST SYNC CASES PASSED! Report: $(Join-Path $artifact 'report.json')"
}
finally {
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
}
