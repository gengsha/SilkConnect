[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'sgate-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'sgate-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Story gates test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/story-gates/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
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

function Get-SceneBool($queryData, [string]$scene, [string]$id) {
    $hit = @($queryData.sceneBools | Where-Object { $_.scene -ceq $scene -and $_.id -ceq $id })
    if ($hit.Count -ne 1) {
        throw "Expected exactly one sceneBool entry for '${scene}:${id}', found $($hit.Count)."
    }
    return [bool]$hit[0].value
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

function Wait-SceneBool([string]$profile, [string]$scene, [string]$id, [bool]$expected, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $query = Query-Scene $profile @{ sceneBools = @(@{ scene = $scene; id = $id }) }
        $last = Get-SceneBool $query $scene $id
        if ($last -eq $expected) { return $last }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for sceneBool ${scene}:${id}=$expected on $profile; last=$last."
}
function Wait-PlayerDataBool([string]$profile, [string]$field, [bool]$expected, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $query = Query-Scene $profile @{ playerDataFields = @($field) }
        $last = [bool]$query.playerData.$field
        if ($last -eq $expected) { return $last }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for playerData.$field=$expected on $profile; last=$last."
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
    # CASE 1: Diving Bell / Early hasSuperJump Skipped-Save Diagnosis &
    #         Live Surgical Dock_12 + Abyss_08 Redirect (preserving hasSuperJump=True!)
    # =========================================================================
    Write-Host "`n=== Case 1: Early hasSuperJump skipped-save diagnosis & live Dock_12 + Abyss_08 redirect ==="
    Apply-State $GuestProfile 2 @{
        abilities = @{ 'Silk Soar' = $true }
        playerFlags = @{
            completedSuperJumpSequence = $false
            BallowMovedToDivingBell = $true
            BallowGivenKey = $true
            BallowTalkedPostRepair = $false
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.divingBell slot=2 .*status=SkippedByEarlySuperJump .*redirect=True')

    Warp-To $GuestProfile 2 'Tut_02' 'Dock_12' 'left1'
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.redirect action=TestGameObjectActivator scene=Dock_12 owner="States" flag=hasSuperJump redirected=False reason=SkippedByEarlySuperJump/')
    $dock12 = Query-Scene $GuestProfile @{
        nameRegex = '^(Standard|Repair)$'
        includeInactive = $true
        playerDataFields = @('hasSuperJump', 'completedSuperJumpSequence')
    }
    $dockStandard = $dock12.objects | Where-Object { $_.name -ceq 'Standard' } | Select-Object -First 1
    $dockRepair = $dock12.objects | Where-Object { $_.name -ceq 'Repair' } | Select-Object -First 1
    Assert-Eq 'Case1.dock12StandardActive' ([bool]$dockStandard.active) $true
    Assert-Eq 'Case1.dock12RepairInactive' ([bool]$dockRepair.active) $false
    Assert-Eq 'Case1.dock12HasSuperJumpPreserved' ([bool]$dock12.playerData.hasSuperJump) $true

    Warp-To $GuestProfile 2 'Dock_12' 'Abyss_08' 'left1'
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.redirect action=GetPlayerDataBool scene=Abyss_08 owner="weaver_spire_base control" state="Idle" flag=hasSuperJump redirected=False reason=SkippedByEarlySuperJump/')
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.redirect action=PlayerDataBoolTest scene=Abyss_08 owner="Shrine Weaver Ability" state="Collected Check" flag=hasSuperJump redirected=False reason=SkippedByEarlySuperJump/')

    $abyssShrine = Query-Scene $GuestProfile @{
        nameRegex = '^(weaver_spire_base control|Shrine Weaver Ability)$'
        components = @('PlayMakerFSM')
        includeInactive = $true
        playerDataFields = @('hasSuperJump', 'completedSuperJumpSequence')
    }
    $spireObj = $abyssShrine.objects | Where-Object { $_.name -ceq 'weaver_spire_base control' } | Select-Object -First 1
    $shrineObj = $abyssShrine.objects | Where-Object { $_.name -ceq 'Shrine Weaver Ability' } | Select-Object -First 1
    $spireFsm = $spireObj.fsms | Where-Object { $_.name -ceq 'Control' } | Select-Object -First 1
    $inspFsm = $shrineObj.fsms | Where-Object { $_.name -ceq 'Inspection' } | Select-Object -First 1
    Write-Host "  Abyss_08 weaver_spire_base control active=$($spireObj.active) state=$($spireFsm.state); Shrine active=$($shrineObj.active) state=$($inspFsm.state)"
    Assert-Eq 'Case1.guestHasSuperJumpPreserved' ([bool]$abyssShrine.playerData.hasSuperJump) $true
    Assert-Eq 'Case1.spireActiveInIdle' ([bool]$spireObj.active -and ($spireFsm.state -ceq 'Idle')) $true
    Assert-Eq 'Case1.shrineActiveInIdle' ([bool]$shrineObj.active -and ($inspFsm.state -ceq 'Idle')) $true

    # =========================================================================
    # CASE 2: Contradictory Diving Bell save reports InsufficientEvidence & refuses redirect
    # =========================================================================
    Write-Host "`n=== Case 2: Contradictory Diving Bell save -> InsufficientEvidence (no redirect) ==="
    Apply-State $GuestProfile 2 @{
        abilities = @{ 'Silk Soar' = $true }
        playerFlags = @{
            completedSuperJumpSequence = $false
            BallowTalkedPostRepair = $true
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.divingBell slot=2 .*status=InsufficientEvidence .*redirect=False')
    $redirectsBeforeCase2Dock = Count-LogMatches $GuestProfile '\[progress\] storyGate\.redirect '
    Warp-To $GuestProfile 2 'Abyss_08' 'Dock_12' 'left1'
    $dock12Contradictory = Query-Scene $GuestProfile @{
        nameRegex = '^(Standard|Repair)$'
        includeInactive = $true
    }
    $dockRepair2 = $dock12Contradictory.objects | Where-Object { $_.name -ceq 'Repair' } | Select-Object -First 1
    Assert-Eq 'Case2.noRedirectLoggedOnInsufficientEvidence' (Count-LogMatches $GuestProfile '\[progress\] storyGate\.redirect ') $redirectsBeforeCase2Dock
    Assert-Eq 'Case2.dock12RepairNotOverridden' ([bool]$dockRepair2.active) $true

    # Restore Guest to clean Act 1 pre-Abyss state and return to Tut_02
    Apply-State $GuestProfile 2 @{
        abilities = @{
            'Silk Soar' = $false
            'Needolin' = $false
        }
        playerFlags = @{
            completedSuperJumpSequence = $false
            BallowMovedToDivingBell = $false
            BallowGivenKey = $false
            BallowTalkedPostRepair = $false
            HasAbyssMap = $false
            HasMelodyArchitect = $false
            HasMelodyConductor = $false
            HasMelodyLibrarian = $false
        }
    }
    Warp-To $GuestProfile 2 'Dock_12' 'Tut_02' 'right1'
    $report.cases.case1_divingBellSkippedSaveRecovery = 'passed'
    $report.cases.case2_divingBellInsufficientEvidence = 'passed'

    # =========================================================================
    # CASE 3: Independent Slab Keys (HasSlabKeyA & HasSlabKeyC) pre-capture sync + popups
    # =========================================================================
    Write-Host "`n=== Case 3: Independent Slab Keys A & C sync pre-capture ==="
    Apply-State $HostProfile 1 @{
        keys = @{
            'Key of the Indolent' = 1
            'Key of the Apostate' = 1
        }
    }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=SlabKeyA')
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=SlabKeyC')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*SlabKeyA(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*SlabKeyC(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=SlabKeyA name="[^"]+" sprite=(?!<missing>)\S+')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=SlabKeyC name="[^"]+" sprite=(?!<missing>)\S+')

    $guestKeysBefore = Query-Scene $GuestProfile @{
        playerDataFields = @('HasSlabKeyA', 'HasSlabKeyB', 'HasSlabKeyC')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'SlabKey/SlabKeyA' },
            @{ scene = 'SilkConnect'; id = 'SlabKey/SlabKeyC' }
        )
    }
    Assert-Eq 'Case3.hasSlabKeyA' ([bool]$guestKeysBefore.playerData.HasSlabKeyA) $true
    Assert-Eq 'Case3.hasSlabKeyBStillFalse' ([bool]$guestKeysBefore.playerData.HasSlabKeyB) $false
    Assert-Eq 'Case3.hasSlabKeyC' ([bool]$guestKeysBefore.playerData.HasSlabKeyC) $true
    Assert-Eq 'Case3.receiptSlabKeyA' (Get-SceneBool $guestKeysBefore 'SilkConnect' 'SlabKey/SlabKeyA') $true
    Assert-Eq 'Case3.receiptSlabKeyC' (Get-SceneBool $guestKeysBefore 'SilkConnect' 'SlabKey/SlabKeyC') $true
    $report.cases.case3_slabKeysPreCapture = 'passed'

    # =========================================================================
    # CASE 4: Slab Capture (Cloakless) & Slab_16 Mid-Battle OnBeforeSave Protection
    # =========================================================================
    Write-Host "`n=== Case 4: Cloakless capture deferral + Slab_16 mid-battle OnBeforeSave protection ==="
    Apply-State $GuestProfile 2 @{
        crest = @{ id = 'Cloakless' }
        playerFlags = @{ slab_cloak_battle_completed = $false }
    }
    $gCloakless = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case4.guestInCloakless' ([string]$gCloakless.crest) 'Cloakless'

    # While Guest is captured (Cloakless), Host unlocks SlabKeyB, MapAbyss, and ToolCompass
    Apply-State $HostProfile 1 @{
        tools = @('Compass')
        keys = @{ 'Key of the Heretic' = 1 }
        playerFlags = @{
            HasAbyssMap = $true
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=SlabKeyB')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=MapAbyss')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=ToolCompass')
    Start-Sleep -Milliseconds 1500

    $gDuringCapture = Get-Inventory $GuestProfile 2
    $fDuringCapture = Query-Scene $GuestProfile @{ playerDataFields = @('HasSlabKeyA', 'HasSlabKeyB', 'HasSlabKeyC', 'HasAbyssMap') }
    Assert-Eq 'Case4.cloaklessStillActive' ([string]$gDuringCapture.crest) 'Cloakless'
    Assert-Eq 'Case4.slabKeyBDeferredDuringCloakless' ([bool]$fDuringCapture.playerData.HasSlabKeyB) $false
    Assert-Eq 'Case4.mapAbyssDeferredDuringCloakless' ([bool]$fDuringCapture.playerData.HasAbyssMap) $false
    Assert-Eq 'Case4.toolCompassDeferredDuringCloakless' (@($gDuringCapture.tools) -contains 'Compass') $false
    Assert-Eq 'Case4.preCaptureSlabKeysPreserved' ([bool]$fDuringCapture.playerData.HasSlabKeyA -and [bool]$fDuringCapture.playerData.HasSlabKeyC) $true

    # Now enter Slab_16 mid-battle state: PreviousCrestID=Cloakless, CurrentCrestID=Hunter, slab_cloak_battle_completed=false.
    # StoryGateGuard.CanSaveProgress MUST prevent SubmitSave -> OnBeforeSave from swapping Hornet back into Cloakless!
    Warp-To $GuestProfile 2 'Tut_02' 'Slab_16' 'left1'
    Apply-State $GuestProfile 2 @{
        crest = @{ id = 'Hunter' }
        playerFlags = @{ slab_cloak_battle_completed = $false }
    }
    Start-Sleep -Milliseconds 1500
    $gMidBattle = Get-Inventory $GuestProfile 2
    $fMidBattle = Query-Scene $GuestProfile @{ playerDataFields = @('CurrentCrestID', 'PreviousCrestID', 'HasSlabKeyB', 'HasAbyssMap') }
    Assert-Eq 'Case4.slab16MidBattleCrestNotSwappedBackToCloakless' ([string]$fMidBattle.playerData.CurrentCrestID) 'Hunter'
    Assert-Eq 'Case4.slab16MidBattlePrevIsCloakless' ([string]$fMidBattle.playerData.PreviousCrestID) 'Cloakless'
    Assert-Eq 'Case4.slab16MidBattleStillDefersRemote' ([bool]$fMidBattle.playerData.HasSlabKeyB) $false

    # Finish Slab_16 battle -> deferred SlabKeyB, MapAbyss, ToolCompass all settle cleanly!
    Apply-State $GuestProfile 2 @{ playerFlags = @{ slab_cloak_battle_completed = $true } }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*SlabKeyB(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*MapAbyss(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*ToolCompass(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=SlabKeyB name="[^"]+" sprite=(?!<missing>)\S+')

    $gAfterEscape = Get-Inventory $GuestProfile 2
    $fAfterEscape = Query-Scene $GuestProfile @{ playerDataFields = @('CurrentCrestID', 'HasSlabKeyB', 'HasAbyssMap') }
    Assert-Eq 'Case4.postEscapeCrestHunter' ([string]$fAfterEscape.playerData.CurrentCrestID) 'Hunter'
    Assert-Eq 'Case4.postEscapeSlabKeyBGranted' ([bool]$fAfterEscape.playerData.HasSlabKeyB) $true
    Assert-Eq 'Case4.postEscapeMapAbyssGranted' ([bool]$fAfterEscape.playerData.HasAbyssMap) $true
    Assert-Eq 'Case4.postEscapeCompassGranted' (@($gAfterEscape.tools) -contains 'Compass') $true
    Warp-To $GuestProfile 2 'Slab_16' 'Tut_02' 'right1'
    $report.cases.case4_slabCaptureAndMidBattleProtection = 'passed'

    # =========================================================================
    # CASE 5: Direct Three Melodies + Route B Needolin and SilkSoar
    #         & story-gate flags (Lift, BellBeast, SoulSnare, Act3) never cross-written
    # =========================================================================
    Write-Host "`n=== Case 5: Three Melodies, Needolin, SilkSoar direct grants & Act3/Boss isolation ==="
    $logOffsets[$GuestProfile] = @(Get-Content -LiteralPath $runs[$GuestProfile].Data.liveBepInExLog -Encoding UTF8).Count
    Apply-State $HostProfile 1 @{
        abilities = @{
            'Needolin' = $true
            'Silk Soar' = $true
        }
        playerFlags = @{
            HasMelodyArchitect = $true
            HasMelodyConductor = $true
            HasMelodyLibrarian = $true
            UnlockedMelodyLift = $true
            MelodyLiftCanReturn = $true
            completedSuperJumpSequence = $true
            defeatedBellBeast = $true
            soulSnareReady = $true
            blackThreadWorld = $true
        }
    }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*MelodyArchitect(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*MelodyConductor(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*MelodyLibrarian(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*Needolin(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=SilkSoar' 30)

    $guestGates = Query-Scene $GuestProfile @{
        playerDataFields = @(
            'HasMelodyArchitect', 'HasMelodyConductor', 'HasMelodyLibrarian', 'UnlockedMelodyLift', 'MelodyLiftCanReturn',
            'hasNeedolin', 'hasSuperJump', 'defeatedBellBeast', 'soulSnareReady', 'blackThreadWorld'
        )
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'Under_17/MelodyArchitectEligibility' },
            @{ scene = 'SilkConnect'; id = 'Hang_12/MelodyConductorEligibility' },
            @{ scene = 'SilkConnect'; id = 'Library_08/MelodyLibrarianEligibility' },
            @{ scene = 'SilkConnect'; id = 'Belltown_Shrine/NeedolinEligibility' },
            @{ scene = 'SilkConnect'; id = 'Abyss/SilkSoarEligibility' }
        )
    }
    Assert-Eq 'Case5.noLegacyReceiptMelodyArchitect' (Get-SceneBool $guestGates 'SilkConnect' 'Under_17/MelodyArchitectEligibility') $false
    Assert-Eq 'Case5.noLegacyReceiptMelodyConductor' (Get-SceneBool $guestGates 'SilkConnect' 'Hang_12/MelodyConductorEligibility') $false
    Assert-Eq 'Case5.noLegacyReceiptMelodyLibrarian' (Get-SceneBool $guestGates 'SilkConnect' 'Library_08/MelodyLibrarianEligibility') $false
    Assert-Eq 'Case5.receiptNeedolin' (Get-SceneBool $guestGates 'SilkConnect' 'Belltown_Shrine/NeedolinEligibility') $true
    Assert-Eq 'Case5.receiptSilkSoar' (Wait-SceneBool $GuestProfile 'SilkConnect' 'Abyss/SilkSoarEligibility' $true 15) $true
    Assert-Eq 'Case5.nativeMelodyArchitectGranted' ([bool]$guestGates.playerData.HasMelodyArchitect) $true
    Assert-Eq 'Case5.nativeMelodyConductorGranted' ([bool]$guestGates.playerData.HasMelodyConductor) $true
    Assert-Eq 'Case5.nativeMelodyLibrarianGranted' ([bool]$guestGates.playerData.HasMelodyLibrarian) $true
    Assert-Eq 'Case5.nativeMelodyLiftUntouched' ([bool]$guestGates.playerData.UnlockedMelodyLift -or [bool]$guestGates.playerData.MelodyLiftCanReturn) $false
    Assert-Eq 'Case5.routeBNeedolinGranted' ([bool]$guestGates.playerData.hasNeedolin) $true
    Assert-Eq 'Case5.routeBSilkSoarGranted' (Wait-PlayerDataBool $GuestProfile 'hasSuperJump' $true 15) $true
    Assert-Eq 'Case5.nativeBellBeastUntouched' ([bool]$guestGates.playerData.defeatedBellBeast) $false
    Assert-Eq 'Case5.nativeSoulSnareUntouched' ([bool]$guestGates.playerData.soulSnareReady) $false
    Assert-Eq 'Case5.nativeBlackThreadUntouched' ([bool]$guestGates.playerData.blackThreadWorld) $false
    $report.cases.case5_melodiesAndStoryGateIsolation = 'passed'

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
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=MelodyLibrarian')
    Start-Sleep -Milliseconds 2000

    $guestAfterRestart = Query-Scene $GuestProfile @{
        playerDataFields = @('HasSlabKeyA', 'HasSlabKeyB', 'HasSlabKeyC', 'HasAbyssMap', 'hasSuperJump', 'hasNeedolin', 'HasMelodyArchitect', 'HasMelodyConductor', 'HasMelodyLibrarian', 'blackThreadWorld')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'SlabKey/SlabKeyA' },
            @{ scene = 'SilkConnect'; id = 'SlabKey/SlabKeyB' },
            @{ scene = 'SilkConnect'; id = 'SlabKey/SlabKeyC' },
            @{ scene = 'SilkConnect'; id = 'Abyss/SilkSoarEligibility' }
        )
    }
    Assert-Eq 'Case6.slabKeysPersisted' ([bool]$guestAfterRestart.playerData.HasSlabKeyA -and [bool]$guestAfterRestart.playerData.HasSlabKeyB -and [bool]$guestAfterRestart.playerData.HasSlabKeyC) $true
    Assert-Eq 'Case6.slabKeyReceiptsPersisted' ((Get-SceneBool $guestAfterRestart 'SilkConnect' 'SlabKey/SlabKeyA') -and (Get-SceneBool $guestAfterRestart 'SilkConnect' 'SlabKey/SlabKeyB') -and (Get-SceneBool $guestAfterRestart 'SilkConnect' 'SlabKey/SlabKeyC')) $true
    Assert-Eq 'Case6.eligibilityPersisted' (Get-SceneBool $guestAfterRestart 'SilkConnect' 'Abyss/SilkSoarEligibility') $true
    Assert-Eq 'Case6.melodiesPersisted' ([bool]$guestAfterRestart.playerData.HasMelodyArchitect -and [bool]$guestAfterRestart.playerData.HasMelodyConductor -and [bool]$guestAfterRestart.playerData.HasMelodyLibrarian) $true
    Assert-Eq 'Case6.routeBAbilitiesPersisted' ([bool]$guestAfterRestart.playerData.hasSuperJump -and [bool]$guestAfterRestart.playerData.hasNeedolin) $true
    Assert-Eq 'Case6.blackThreadWorldStillFalse' ([bool]$guestAfterRestart.playerData.blackThreadWorld) $false
    Assert-Eq 'Case6.zeroDuplicatePopupsAfterRestart' (Count-LogMatches $GuestProfile '\[progress\] popup ') 0
    $report.cases.case6_restartAndIdempotency = 'passed'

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
    Write-Host "`nALL STORY GATE CASES PASSED! Report: $(Join-Path $artifact 'report.json')"
}
finally {
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
}


