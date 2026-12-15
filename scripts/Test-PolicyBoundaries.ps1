[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'pbound-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'pbound-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Policy boundaries test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/policy-boundaries/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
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

function Seed-ProfileSaveBeforeStart([string]$profile, [int]$slot, [string]$fixturePath) {
    $profileRoot = Join-Path $repo "artifacts/profiles/$profile"
    [void](New-Item -ItemType Directory -Path $profileRoot -Force)
    $profileFile = Join-Path $profileRoot 'profile.json'
    if (Test-Path -LiteralPath $profileFile) {
        $identity = Get-Content -LiteralPath $profileFile -Raw | ConvertFrom-Json
        if ($identity.company -cnotmatch '^SC[0-9a-f]{9}$') { throw "Invalid profile identity: $profileFile" }
    } else {
        $identity = [pscustomobject]@{ company = 'SC' + [guid]::NewGuid().ToString('N').Substring(0, 9) }
        $identity | ConvertTo-Json | Set-Content -LiteralPath $profileFile -Encoding UTF8
    }
    $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow\$($identity.company)\Hollow Knight Silksong"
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

function Invoke-JoinProbe([string]$profile, [string]$target, [string]$argument = '', [int]$slot = 0) {
    $req = @{ target = $target }
    if ($argument) { $req.argument = $argument }
    if ($slot -gt 0) { $req.slot = $slot }
    (Invoke-RoomRpc $runs[$profile].Data 'legacy' $req 25).data
}

function Wait-JoinArmed([string]$profile, [int]$timeoutSec = 25) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    while ([DateTime]::UtcNow -lt $deadline) {
        $probe = Invoke-JoinProbe $profile '@room-join-probe'
        if ($probe.connected -and $probe.armed -and $probe.menu -ceq 'SAVE_PROFILES' -and !$probe.fading) {
            return $probe
        }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for $profile save profile menu to be armed."
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
}

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 60) {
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
    $procId = $runs[$profile].Data.pid
    try { $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@quit' } 15 }
    catch {
        try { Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue } catch {}
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (!(Get-Process -Id $procId -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 150
    }
    $profileExe = [IO.Path]::GetFullPath((Join-Path $repo "artifacts/profiles/$profile/game/Hollow Knight Silksong.exe"))
    $lingering = @(Get-Process -Name 'Hollow Knight Silksong' -ErrorAction SilentlyContinue |
        Where-Object Path -eq $profileExe)
    if ($lingering.Count) {
        $lingering | Stop-Process -Force -ErrorAction SilentlyContinue
        $lingering | Wait-Process -Timeout 8 -ErrorAction SilentlyContinue
    }
    $runs.Remove($profile)
}

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) { throw "Assertion failed [$label]: expected '$expected', actual '$actual'." }
    Write-Host "  [PASS] $label = $actual"
}

function Assert-True([string]$label, [bool]$condition, [string]$detail = '') {
    if (!$condition) { throw "Assertion failed [$label]: $detail" }
    Write-Host "  [PASS] $label$(if ($detail) { " ($detail)" })"
}

$report = [ordered]@{
    status = 'failed'
    startedUtc = [DateTime]::UtcNow.ToString('o')
    port = $Port
    pluginSha256 = $pluginHash
    harnessSha256 = $harnessHash
    cases = [ordered]@{}
}

try {
    Write-Host "Seeding isolated fixtures and starting Host ($HostProfile) and Guest ($GuestProfile) on port $Port..."
    Seed-ProfileSaveBeforeStart $HostProfile 1 $HostFixture
    Seed-ProfileSaveBeforeStart $GuestProfile 2 $GuestFixture
    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile

    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30

    # Host loads slot 1 and starts room server
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@load'; slot = 1 } 40
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 25000; ready = $true } 30
    $hostScene0 = (Query-Scene $HostProfile @{}).scene
    if ($hostScene0 -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene0 'Tut_02' 'right1' }
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')

    # =========================================================================
    # CASE 1: Save Join Confirmation progress summary (Act 1 fresh save)
    # =========================================================================
    Write-Host "`n=== Case 1: SaveJoinConfirmation progress summary (Act 1 slot 2) ==="
    $null = Invoke-JoinProbe $GuestProfile '@room-join-calibrated-display'
    $null = Invoke-JoinProbe $GuestProfile '@room-join-menu' ([string]$Port)
    $armed = Wait-JoinArmed $GuestProfile
    Assert-True 'Case1.guestArmedOnSaveProfiles' ([bool]$armed.armed) "menu=$($armed.menu)"

    $warn = Invoke-JoinProbe $GuestProfile '@room-join-slot' '' 2
    Assert-Eq 'Case1.warningVisible' ([bool]$warn.warning) $true
    Start-Sleep -Milliseconds 250
    $warnFocus = Invoke-JoinProbe $GuestProfile '@room-join-probe'
    Assert-Eq 'Case1.defaultFocusCancel' ([bool]$warnFocus.cancelSelected) $true
    $summary1 = [string]$warnFocus.summary
    Assert-True 'Case1.summaryPresentInDialog' ($summary1.Length -gt 0 -and (@($warnFocus.text) -contains $summary1)) $summary1
    Assert-True 'Case1.summaryShowsSlot2Act1ZeroAbilities' ($summary1 -match '2' -and $summary1 -match '(第 1 幕|Act 1)' -and $summary1 -match '0/8') $summary1

    $afterCancel = Invoke-JoinProbe $GuestProfile '@room-join-cancel'
    Assert-Eq 'Case1.cancelClosesDialog' ([bool]$afterCancel.warning) $false

    $warn2 = Invoke-JoinProbe $GuestProfile '@room-join-slot' '' 2
    Assert-Eq 'Case1.reselectShowsDialogAgain' ([bool]$warn2.warning) $true
    Start-Sleep -Milliseconds 250
    $null = Invoke-JoinProbe $GuestProfile '@room-join-confirm'
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 30000; ready = $true; connected = $true; roomReady = $true } 35
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    $guestScene0 = (Query-Scene $GuestProfile @{}).scene
    if ($guestScene0 -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestScene0 'Tut_02' 'right1' }
    $report.cases.case1_joinConfirmationSummaryAct1 = [ordered]@{ status = 'passed'; summary = $summary1 }

    # =========================================================================
    # CASE 2: Broken SilkShot, real ToolPouchCaravan, Curve Claws unchained
    # =========================================================================
    Write-Host "`n=== Case 2: Broken SilkShot, ToolPouchCaravan, and Curve Claws non-locking ==="
    $guestBefore = Query-Scene $GuestProfile @{
        playerDataFields = @('ToolPouchUpgrades')
    }
    $basePouch = [int]$guestBefore.playerData.ToolPouchUpgrades
    $hostBefore = Query-Scene $HostProfile @{
        playerDataFields = @('ToolPouchUpgrades')
    }
    $hostBasePouch = [int]$hostBefore.playerData.ToolPouchUpgrades

    Apply-State $HostProfile 1 @{
        sceneBools = @{
            Shadow_Weavehome    = @{ 'Collectable Item Pickup' = $true }
            Aqueduct_05_caravan = @{ 'Caravan Troupe Leader Fleatopia NPC' = $true }
        }
        collectables = @{ 'Broken SilkShot' = 1 }
        tools = @('Curve Claws', 'Curve Claws Upgraded')
        stats = @{ toolPouchUpgrades = $hostBasePouch + 1 }
    }

    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*BrokenSilkShot(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*ToolPouchCaravan(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*ToolCurveClaws(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*ToolCurveClawsUpgraded(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=BrokenSilkShot')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=ToolPouchCaravan')

    $guestCase2 = Query-Scene $GuestProfile @{
        playerDataFields = @('ToolPouchUpgrades')
        sceneBools = @(
            @{ scene = 'Shadow_Weavehome'; id = 'Collectable Item Pickup' },
            @{ scene = 'SilkConnect'; id = 'Upgrade/ToolPouchCaravan' }
        )
    }
    $guestInv2 = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case2.brokenSilkShotMarkerSet' (Get-SceneBool $guestCase2 'Shadow_Weavehome' 'Collectable Item Pickup') $true
    Assert-Eq 'Case2.brokenSilkShotCollectedAmount' ([int]$guestInv2.collectables.'Broken SilkShot') 1
    Assert-Eq 'Case2.toolPouchCaravanIncremented' ([int]$guestCase2.playerData.ToolPouchUpgrades) ($basePouch + 1)
    Assert-Eq 'Case2.toolPouchCaravanReceipt' (Get-SceneBool $guestCase2 'SilkConnect' 'Upgrade/ToolPouchCaravan') $true
    Assert-True 'Case2.curveClawsAndUpgradedBothUnlocked' ((@($guestInv2.tools) -contains 'Curve Claws') -and (@($guestInv2.tools) -contains 'Curve Claws Upgraded')) 'both coexist without locking'
    $report.cases.case2_catalogBoundaryFixes = 'passed'

    # =========================================================================
    # CASE 3: Four action abilities sync immediately and seven rewards are eligibility-only
    # =========================================================================
    Write-Host "`n=== Case 3: Four immediate abilities and seven eligibility-only rewards ==="
    $logOffsets[$GuestProfile] = @(Get-Content -LiteralPath $runs[$GuestProfile].Data.liveBepInExLog).Count

    Apply-State $HostProfile 1 @{
        abilities = @{
            "Drifter's Cloak"  = $true
            'Clawline'         = $true
            'Faydown Cloak'    = $true
            'Needle Strike'    = $true
            'Needolin'         = $true
            'Silk Soar'        = $true
            'Elegy of the Deep' = $true
            'Beastling Call'   = $true
        }
        stats = @{ silkHearts = 2 }
        playerFlags = @{
            HasMelodyArchitect = $true
            HasMelodyConductor = $true
            HasMelodyLibrarian = $true
            UnlockedMelodyLift = $true
            completedSuperJumpSequence = $true
            defeatedBellBeast = $true
            soulSnareReady = $true
            blackThreadWorld = $true
        }
    }

    $routeBIds = @('Clawline', 'FaydownCloak', 'Needolin', 'SilkSoar')
    $gatedIds = @('DriftersCloak', 'NeedleStrike', 'ElegyOfTheDeep', 'BeastlingCall')
    $melodyIds = @('MelodyArchitect', 'MelodyConductor', 'MelodyLibrarian')
    foreach ($id in ($routeBIds + $gatedIds + $melodyIds + 'SilkHeartLevel2')) {
        [void](Wait-LogLine $GuestProfile "\[progress\] committed slot=2 ids=(?:[^, ]+,)*$id(?:,|$)")
    }
    $popups = [ordered]@{}
    foreach ($id in ($routeBIds + $melodyIds)) {
        $line = Wait-LogLine $GuestProfile "\[progress\] popup slot=2 id=$id "
        Assert-True "Case3.popupHasNativeSprite.$id" ($line -notmatch 'sprite=<missing>') $line
        $popups[$id] = $line
    }

    $guestCase3 = Query-Scene $GuestProfile @{
        playerDataFields = @(
            'hasBrolly', 'hasHarpoonDash', 'hasDoubleJump', 'hasChargeSlash', 'hasNeedolin', 'hasSuperJump',
            'hasNeedolinMemoryPowerup', 'UnlockedFastTravelTeleport',
            'HasMelodyArchitect', 'HasMelodyConductor', 'HasMelodyLibrarian',
            'UnlockedMelodyLift', 'defeatedBellBeast', 'soulSnareReady', 'blackThreadWorld',
            'silkRegenMax'
        )
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' },
            @{ scene = 'SilkConnect'; id = 'Under_18/ClawlineEligibility' },
            @{ scene = 'SilkConnect'; id = 'Peak_08b/FaydownCloakEligibility' },
            @{ scene = 'SilkConnect'; id = 'Room_Pinstress/NeedleStrikeEligibility' },
            @{ scene = 'SilkConnect'; id = 'Belltown_Shrine/NeedolinEligibility' },
            @{ scene = 'SilkConnect'; id = 'Abyss/SilkSoarEligibility' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/NeedleStrike' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/SilkSoar' },
            @{ scene = 'SilkConnect'; id = 'Tut_04/ElegyOfTheDeepEligibility' },
            @{ scene = 'SilkConnect'; id = 'Bellway_Centipede_Arena/BeastlingCallEligibility' },
            @{ scene = 'SilkConnect'; id = 'Under_17/MelodyArchitectEligibility' },
            @{ scene = 'SilkConnect'; id = 'Hang_12/MelodyConductorEligibility' },
            @{ scene = 'SilkConnect'; id = 'Library_08/MelodyLibrarianEligibility' }
        )
    }

    foreach ($flag in @('hasHarpoonDash', 'hasDoubleJump', 'hasNeedolin', 'hasSuperJump')) {
        Assert-Eq "Case3.routeBGranted.$flag" ([bool]$guestCase3.playerData.$flag) $true
    }
    Assert-Eq 'Case3.brollyGranted.hasBrolly' ([bool]$guestCase3.playerData.hasBrolly) $true
    foreach ($id in $melodyIds) {
        Assert-Eq "Case3.melodyGranted.$id" ([bool]$guestCase3.playerData."Has$id") $true
    }
    foreach ($flag in @('hasChargeSlash', 'hasNeedolinMemoryPowerup', 'UnlockedFastTravelTeleport', 'UnlockedMelodyLift', 'defeatedBellBeast', 'soulSnareReady', 'blackThreadWorld')) {
        Assert-Eq "Case3.chapterFlagUntouched.$flag" ([bool]$guestCase3.playerData.$flag) $false
    }
    foreach ($id in @(
        'Bone_East_Umbrella/DriftersCloakEligibility',
        'Peak_08b/FaydownCloakEligibility',
        'Room_Pinstress/NeedleStrikeEligibility',
        'Belltown_Shrine/NeedolinEligibility',
        'Abyss/SilkSoarEligibility',
        'RemoteAbility/FaydownCloak',
        'RemoteAbility/SilkSoar',
        'Tut_04/ElegyOfTheDeepEligibility',
        'Bellway_Centipede_Arena/BeastlingCallEligibility'
    )) {
        Assert-Eq "Case3.receipt.SilkConnect:$id" (Get-SceneBool $guestCase3 'SilkConnect' $id) $true
    }
    foreach ($id in @('Under_17/MelodyArchitectEligibility', 'Hang_12/MelodyConductorEligibility', 'Library_08/MelodyLibrarianEligibility')) {
        Assert-Eq "Case3.noLegacyReceipt.SilkConnect:$id" (Get-SceneBool $guestCase3 'SilkConnect' $id) $false
    }
    Assert-Eq 'Case3.clawlineHasNoReceipt' (Get-SceneBool $guestCase3 'SilkConnect' 'Under_18/ClawlineEligibility') $false
    Assert-Eq 'Case3.clawlineHasNoRemoteOnlyMarker' (Get-SceneBool $guestCase3 'SilkConnect' 'RemoteAbility/Clawline') $false
    Assert-Eq 'Case3.syncsSilkHeartLevel' ([int]$guestCase3.playerData.silkRegenMax) 2
    Assert-Eq 'Case3.needleStrikeHasNoLegacyMarker' (Get-SceneBool $guestCase3 'SilkConnect' 'RemoteAbility/NeedleStrike') $false
    $report.cases.case3_routeBImmediateSyncAndChapterIsolation = 'passed'

    # =========================================================================
    # CASE 4: Real bench rest -> GameManager.TimePasses() side-effect guard
    #         + Dock_12/Abyss_08 redirect + Clawline at Under_18
    # =========================================================================
    Write-Host "`n=== Case 4: Bench rest TimePasses guard, Diving Bell/Abyss_08 redirect, Clawline at Under_18 ==="
    $logOffsets[$GuestProfile] = @(Get-Content -LiteralPath $runs[$GuestProfile].Data.liveBepInExLog).Count

    Apply-State $GuestProfile 2 @{
        sceneBools = @{ Bellway_03 = @{ bell_toll_machine = $true } }
    }
    Warp-To $GuestProfile 2 'Tut_02' 'Bellway_03' 'left1'
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@progress-bench-sit'; slot = 2 } 25
    $maskLine = Wait-LogLine $GuestProfile '\[progress\] storyGate\.timePassesMasked flags=hasDoubleJump,hasSuperJump'
    Assert-True 'Case4.timePassesMaskedFiredOnBenchRest' ($maskLine.Length -gt 0) $maskLine
    $restDeadline = [DateTime]::UtcNow.AddSeconds(10)
    while ([DateTime]::UtcNow -lt $restDeadline) {
        $bState = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@progress-benches'; slot = 2 } 15).data
        if ($bState.restState -ceq 'Resting') { break }
        Start-Sleep -Milliseconds 200
    }
    try { $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@progress-bench-stand'; slot = 2 } 15 } catch {}
    Start-Sleep -Milliseconds 500

    $afterBench = Query-Scene $GuestProfile @{
        playerDataFields = @(
            'hasHarpoonDash', 'hasDoubleJump', 'hasChargeSlash', 'hasSuperJump',
            'antMerchantKilled', 'citadelHalfwayComplete', 'pinstressStoppedResting', 'enclaveNPC_songKnightFan'
        )
    }
    Assert-Eq 'Case4.clawlineAdvancesAntMerchant' ([bool]$afterBench.playerData.antMerchantKilled) $true
    Assert-Eq 'Case4.clawlineAdvancesCitadelHalfway' ([bool]$afterBench.playerData.citadelHalfwayComplete) $true
    Assert-Eq 'Case4.pinstressUntouched' ([bool]$afterBench.playerData.pinstressStoppedResting) $false
    Assert-Eq 'Case4.songKnightFanUntouched' ([bool]$afterBench.playerData.enclaveNPC_songKnightFan) $false
    Assert-Eq 'Case4.abilitiesRestoredAfterTimePasses' ([bool]$afterBench.playerData.hasHarpoonDash -and [bool]$afterBench.playerData.hasDoubleJump -and ![bool]$afterBench.playerData.hasChargeSlash -and [bool]$afterBench.playerData.hasSuperJump) $true

    Warp-To $GuestProfile 2 'Bellway_03' 'Dock_12' 'left1'
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.redirect action=TestGameObjectActivator scene=Dock_12 owner="States" flag=hasSuperJump redirected=False reason=SkippedByEarlySuperJump/')

    $dockState = Query-Scene $GuestProfile @{
        nameRegex = '^(Standard|Repair)$'
        includeInactive = $true
        playerDataFields = @('hasSuperJump')
    }
    $dockStandard = $dockState.objects | Where-Object { $_.name -ceq 'Standard' } | Select-Object -First 1
    $dockRepair = $dockState.objects | Where-Object { $_.name -ceq 'Repair' } | Select-Object -First 1
    Assert-Eq 'Case4.dock12StandardActive' ([bool]$dockStandard.active) $true
    Assert-Eq 'Case4.dock12RepairInactive' ([bool]$dockRepair.active) $false
    Assert-Eq 'Case4.dock12HasSuperJumpPreserved' ([bool]$dockState.playerData.hasSuperJump) $true

    Warp-To $GuestProfile 2 'Dock_12' 'Abyss_08' 'left1'
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.redirect action=PlayerDataBoolTest scene=Abyss_08 owner="Shrine Weaver Ability" state="Collected Check" flag=hasSuperJump redirected=False reason=SkippedByEarlySuperJump/')
    $abyssState = Query-Scene $GuestProfile @{
        nameRegex = '^(weaver_spire_base control|Shrine Weaver Ability)$'
        components = @('PlayMakerFSM')
        includeInactive = $true
    }
    $shrineObj = $abyssState.objects | Where-Object { $_.name -ceq 'Shrine Weaver Ability' } | Select-Object -First 1
    $shrineFsm = $shrineObj.fsms | Where-Object { $_.name -ceq 'Inspection' } | Select-Object -First 1
    Assert-Eq 'Case4.abyss08ShrineStillIdle' ([bool]$shrineObj.active -and ($shrineFsm.state -ceq 'Idle')) $true

    # Clawline is already unlocked on arrival and has no remote-only marker.
    Warp-To $GuestProfile 2 'Abyss_08' 'Under_18' 'right1'
    $under18State = Query-Scene $GuestProfile @{
        playerDataFields = @('hasHarpoonDash')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/NeedleStrike' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/SilkSoar' }
        )
    }
    Assert-Eq 'Case4.clawlineUnlockedAtUnder18' ([bool]$under18State.playerData.hasHarpoonDash) $true
    Assert-Eq 'Case4.clawlineHasNoRemoteOnlyAtUnder18' (Get-SceneBool $under18State 'SilkConnect' 'RemoteAbility/Clawline') $false
    Assert-Eq 'Case4.otherRemoteOnlyMarkersPreserved' ((Get-SceneBool $under18State 'SilkConnect' 'RemoteAbility/FaydownCloak') -and !(Get-SceneBool $under18State 'SilkConnect' 'RemoteAbility/NeedleStrike') -and (Get-SceneBool $under18State 'SilkConnect' 'RemoteAbility/SilkSoar')) $true

    Warp-To $GuestProfile 2 'Under_18' 'Tut_02' 'right1'
    $report.cases.case4_timePassesAndStoryGateGuards = 'passed'

    # =========================================================================
    # CASE 5: Save, restart Guest, verify Act 2 / 4/8 summary on rejoin, zero duplicate popups
    # =========================================================================
    Write-Host "`n=== Case 5: Guest restart, Act 2 (4/8) join summary, persistence & zero duplicate popups ==="
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@save'; slot = 2 } 20
    Start-Sleep -Milliseconds 1200
    Stop-Isolated $GuestProfile

    $guestRun2 = Start-Isolated $GuestProfile
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30
    $null = Invoke-JoinProbe $GuestProfile '@room-join-calibrated-display'
    $null = Invoke-JoinProbe $GuestProfile '@room-join-menu' ([string]$Port)
    $null = Wait-JoinArmed $GuestProfile

    $rejoinWarn = Invoke-JoinProbe $GuestProfile '@room-join-slot' '' 2
    Assert-Eq 'Case5.rejoinWarningVisible' ([bool]$rejoinWarn.warning) $true
    Start-Sleep -Milliseconds 250
    $rejoinFocus = Invoke-JoinProbe $GuestProfile '@room-join-probe'
    $summary2 = [string]$rejoinFocus.summary
    Assert-True 'Case5.rejoinSummaryShowsAct2And4Of8Abilities' ($summary2 -match '2' -and $summary2 -match '(第 2 幕|Act 2)' -and $summary2 -match '4/8') $summary2

    $null = Invoke-JoinProbe $GuestProfile '@room-join-confirm'
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 30000; ready = $true; connected = $true; roomReady = $true } 35
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=MelodyLibrarian')
    Start-Sleep -Milliseconds 2000

    $afterRestart = Query-Scene $GuestProfile @{
        playerDataFields = @(
            'ToolPouchUpgrades',
            'hasBrolly', 'hasHarpoonDash', 'hasDoubleJump', 'hasChargeSlash', 'hasNeedolin', 'hasSuperJump',
            'hasNeedolinMemoryPowerup', 'UnlockedFastTravelTeleport', 'HasMelodyArchitect', 'HasMelodyConductor', 'HasMelodyLibrarian', 'blackThreadWorld', 'silkRegenMax'
        )
        sceneBools = @(
            @{ scene = 'Shadow_Weavehome'; id = 'Collectable Item Pickup' },
            @{ scene = 'SilkConnect'; id = 'Upgrade/ToolPouchCaravan' },
            @{ scene = 'SilkConnect'; id = 'Abyss/SilkSoarEligibility' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/SilkSoar' }
        )
    }
    $invAfter = Get-Inventory $GuestProfile 2
    Assert-Eq 'Case5.brokenSilkShotPersisted' ([int]$invAfter.collectables.'Broken SilkShot') 1
    Assert-Eq 'Case5.brokenSilkShotMarkerPersisted' (Get-SceneBool $afterRestart 'Shadow_Weavehome' 'Collectable Item Pickup') $true
    Assert-Eq 'Case5.toolPouchPersisted' ([int]$afterRestart.playerData.ToolPouchUpgrades) ($basePouch + 1)
    Assert-Eq 'Case5.toolPouchCaravanReceiptPersisted' (Get-SceneBool $afterRestart 'SilkConnect' 'Upgrade/ToolPouchCaravan') $true
    Assert-Eq 'Case5.silkSoarReceiptPersisted' (Get-SceneBool $afterRestart 'SilkConnect' 'Abyss/SilkSoarEligibility') $true
    Assert-Eq 'Case5.silkHeartLevelPersisted' ([int]$afterRestart.playerData.silkRegenMax) 2
    Assert-Eq 'Case5.clawlineHasNoRemoteOnlyAfterReload' (Get-SceneBool $afterRestart 'SilkConnect' 'RemoteAbility/Clawline') $false
    Assert-Eq 'Case5.silkSoarRemoteOnlyPersisted' (Get-SceneBool $afterRestart 'SilkConnect' 'RemoteAbility/SilkSoar') $true
    Assert-True 'Case5.curveClawsBothPersisted' ((@($invAfter.tools) -contains 'Curve Claws') -and (@($invAfter.tools) -contains 'Curve Claws Upgraded')) 'both persisted'
    Assert-Eq 'Case5.abilityPolicyPersisted' ([bool]$afterRestart.playerData.hasBrolly -and [bool]$afterRestart.playerData.hasHarpoonDash -and [bool]$afterRestart.playerData.hasDoubleJump -and ![bool]$afterRestart.playerData.hasChargeSlash -and [bool]$afterRestart.playerData.hasNeedolin -and [bool]$afterRestart.playerData.hasSuperJump) $true
    Assert-Eq 'Case5.chapterKeysStillFalseAfterRestart' (![bool]$afterRestart.playerData.hasNeedolinMemoryPowerup -and ![bool]$afterRestart.playerData.UnlockedFastTravelTeleport -and ![bool]$afterRestart.playerData.blackThreadWorld) $true
    Assert-Eq 'Case5.melodiesPersisted' ([bool]$afterRestart.playerData.HasMelodyArchitect -and [bool]$afterRestart.playerData.HasMelodyConductor -and [bool]$afterRestart.playerData.HasMelodyLibrarian) $true
    Assert-Eq 'Case5.zeroDuplicatePopupsAfterRestart' (Count-LogMatches $GuestProfile '\[progress\] popup ') 0
    $report.cases.case5_restartAct2SummaryAndIdempotency = [ordered]@{ status = 'passed'; summary = $summary2 }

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
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    Write-Host "`nALL 5 POLICY BOUNDARY CASES PASSED! Report: $(Join-Path $artifact 'report.json')"
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    foreach ($p in @($runs.Keys)) {
        try { Copy-Item -LiteralPath $runs[$p].Data.liveBepInExLog -Destination (Join-Path $artifact "$p-failed.log") -Force } catch {}
    }
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    throw
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
}
