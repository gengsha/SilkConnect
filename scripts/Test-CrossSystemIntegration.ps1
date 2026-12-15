[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'comp-xsys-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'comp-xsys-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Cross-system integration test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/comprehensive/cross-system-{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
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
    if (Get-Process -Id $procId -ErrorAction SilentlyContinue) {
        try { Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue } catch {}
        try { Wait-Process -Id $procId -Timeout 8 -ErrorAction SilentlyContinue } catch {}
    }
    $runs.Remove($profile)
}

function Mark-Log([string]$profile) {
    $logOffsets[$profile] = @(Get-Content -LiteralPath $runs[$profile].Data.liveBepInExLog -Encoding UTF8).Count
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
    $lines = @(Get-Content -LiteralPath $runs[$profile].Data.liveBepInExLog -Encoding UTF8)
    $count = 0
    for ($i = $fromOffset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $count++ }
    }
    return $count
}

function Send-Chat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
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
        if ($probe.connected -and $probe.armed -and $probe.menu -ceq 'SAVE_PROFILES' -and !$probe.fading) { return $probe }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for $profile SAVE_PROFILES arm."
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{ timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true } 25
}

function Query-Watch([string]$profile) {
    Mark-Log $profile
    Send-Chat $profile '/scwatchprobe status'
    return Parse-LogKeyValues (Wait-LogLine $profile '\[spectate\] probe\.status ')
}

function Wait-Watch([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 30) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        try {
            $last = Query-Watch $profile
            if (& $predicate $last) { return $last }
        } catch {
            if ($_.Exception.Message -notmatch 'roomUnavailable|Timed out waiting') { throw }
        }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile watch [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Query-Scaling([string]$profile) {
    Mark-Log $profile
    Send-Chat $profile '/scscalingprobe status'
    return Parse-LogKeyValues (Wait-LogLine $profile '\[scaling\] probe\.status ')
}

function Wait-Scaling([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-Scaling $profile
        if (& $predicate $last) { return $last }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile scaling [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) { throw "Assertion failed [$label]: expected '$expected', actual '$actual'." }
    Write-Host "  [PASS] $label = $actual"
}

function Assert-True([string]$label, [bool]$cond, [string]$detail = '') {
    if (!$cond) { throw "Assertion failed [$label]: $detail" }
    Write-Host "  [PASS] $label$(if ($detail) { " ($detail)" })"
}

$report = [ordered]@{
    suite         = 'CrossSystemIntegration'
    status        = 'failed'
    startedUtc    = [DateTime]::UtcNow.ToString('o')
    port          = $Port
    pluginSha256  = $pluginHash
    harnessSha256 = $harnessHash
    phases        = [ordered]@{}
}

try {
    Write-Host "=== Cross-System End-to-End Integration ($HostProfile / $GuestProfile on UDP $Port) ==="
    Seed-ComprehensiveSaveBeforeStart $repo $HostProfile 1 $HostFixture
    Seed-ComprehensiveSaveBeforeStart $repo $GuestProfile 2 $GuestFixture

    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data;  Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 }
    )

    # Host loads slot 1, enters Tut_02, starts room server
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@load'; slot = 1 } 40
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 25000; ready = $true } 30
    $hostStartScene = (Query-Scene $HostProfile @{}).scene
    if ($hostStartScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStartScene 'Tut_02' 'right1' }
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')

    # =========================================================================
    # PHASE 1: SaveJoinConfirmation summary + join into active room
    # =========================================================================
    Write-Host "`n=== Phase 1: SaveJoinConfirmation summary & join ==="
    $null = Invoke-JoinProbe $GuestProfile '@room-join-calibrated-display'
    $null = Invoke-JoinProbe $GuestProfile '@room-join-menu' ([string]$Port)
    $null = Wait-JoinArmed $GuestProfile
    $warn = Invoke-JoinProbe $GuestProfile '@room-join-slot' '' 2
    Assert-Eq 'Phase1.warningVisible' ([bool]$warn.warning) $true
    Start-Sleep -Milliseconds 250
    $probe1 = Invoke-JoinProbe $GuestProfile '@room-join-probe'
    $summary1 = [string]$probe1.summary
    Assert-True 'Phase1.summaryAct1ZeroAbilities' ($summary1 -match '0/8' -and $summary1 -match '(第 1 幕|Act 1)') $summary1

    $null = Invoke-JoinProbe $GuestProfile '@room-join-confirm'
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 30000; ready = $true; connected = $true; roomReady = $true } 35
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    Apply-State $GuestProfile 2 @{ stats = @{ rosaries = 123 }; cheats = @{ invincible = $true } }
    Apply-State $HostProfile 1 @{ cheats = @{ invincible = $true } }
    $guestInitial = Query-Scene $GuestProfile @{ playerDataFields = @('respawnScene', 'geo') }
    $guestHomeRespawn = [string]$guestInitial.playerData.respawnScene
    $guestStartScene = [string]$guestInitial.scene
    if ($guestStartScene -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestStartScene 'Tut_02' 'right1' }
    $report.phases.phase1_joinAndSummary = [ordered]@{ status = 'passed'; summary = $summary1 }

    # =========================================================================
    # PHASE 2: Route B abilities + early Silk Skills (Parry/SilkBomb/SilkBossNeedle)
    #          + Bone_East_08 (Fourth Chorus) & Peak_08b (Faydown Cloak) route safety
    # =========================================================================
    Write-Host "`n=== Phase 2: Route B abilities + Parry/SilkBomb/SilkBossNeedle + Bone_East_08 & Peak_08b safety ==="
    Mark-Log $GuestProfile
    Apply-State $HostProfile 1 @{
        abilities  = @{ "Drifter's Cloak" = $true; 'Faydown Cloak' = $true; 'Clawline' = $true }
        silkSkills = @('Cross Stitch', 'Rune Rage', 'Pale Nails')
    }
    foreach ($id in @('DriftersCloak', 'FaydownCloak', 'Clawline', 'CrossStitch', 'RuneRage', 'PaleNails')) {
        [void](Wait-LogLine $GuestProfile "\[progress\] committed slot=2 ids=(?:[^, ]+,)*$id(?:,|$)")
    }
    $guestSkills = Query-Scene $GuestProfile @{
        playerDataFields = @('hasBrolly', 'hasDoubleJump', 'hasHarpoonDash', 'hasParry', 'hasSilkBomb', 'hasSilkBossNeedle', 'CurrentCrestID')
        sceneBools       = @(
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' }
        )
    }
    foreach ($f in @('hasDoubleJump', 'hasHarpoonDash', 'hasParry', 'hasSilkBomb', 'hasSilkBossNeedle')) {
        Assert-Eq "Phase2.synced.$f" ([bool]$guestSkills.playerData.$f) $true
    }
    Assert-Eq 'Phase2.cloakRequiresNativeGrant' ([bool]$guestSkills.playerData.hasBrolly) $false
    Assert-Eq 'Phase2.localCrestPreserved' ([string]$guestSkills.playerData.CurrentCrestID) 'Hunter'
    Assert-Eq 'Phase2.faydownRemoteOnlySet' (Get-SceneBoolValue $guestSkills 'SilkConnect' 'RemoteAbility/FaydownCloak') $true

    # Enter Bone_East_08 (Fourth Chorus) via native left1 with an undefeated boss
    Warp-To $GuestProfile 2 'Tut_02' 'Bone_East_08' 'left1'
    $golemScene = Query-Scene $GuestProfile @{
        nameRegex        = '^Boss Scene$'
        components       = @('PlayMakerFSM')
        includeInactive  = $true
        playerDataFields = @('hasBrolly', 'defeatedSongGolem')
    }
    $bossSceneObj = $golemScene.objects | Where-Object { $_.name -ceq 'Boss Scene' } | Select-Object -First 1
    $bossCtrlFsm = if ($bossSceneObj) { $bossSceneObj.fsms | Where-Object { $_.name -ceq 'Control' } | Select-Object -First 1 } else { $null }
    Assert-True 'Phase2.boneEast08BossControlAliveNotDefeated' ($null -ne $bossCtrlFsm -and $bossCtrlFsm.state -cne 'Defeated' -and ![bool]$golemScene.playerData.defeatedSongGolem) "state=$($bossCtrlFsm.state)"

    # Enter Peak_08b (Faydown Cloak summit) via native bot4 -> clears RemoteAbility/FaydownCloak cleanly
    Mark-Log $GuestProfile
    Warp-To $GuestProfile 2 'Bone_East_08' 'Peak_08b' 'bot4'
    [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.remoteOnlyCleared id=FaydownCloak scene=Peak_08b')
    $peakState = Query-Scene $GuestProfile @{
        playerDataFields = @('hasDoubleJump')
        sceneBools       = @(
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' }
        )
    }
    Assert-Eq 'Phase2.peak08bHasDoubleJumpPreserved' ([bool]$peakState.playerData.hasDoubleJump) $true
    Assert-Eq 'Phase2.peak08bClearedFaydownRemoteOnly' (Get-SceneBoolValue $peakState 'SilkConnect' 'RemoteAbility/FaydownCloak') $false
    Assert-Eq 'Phase2.peak08bClawlineHasNoRemoteOnlyMarker' (Get-SceneBoolValue $peakState 'SilkConnect' 'RemoteAbility/Clawline') $false

    Warp-To $GuestProfile 2 'Peak_08b' 'Tut_02' 'right1'
    $report.phases.phase2_routeBSilkSkillsAndScenes = [ordered]@{ status = 'passed'; boneEast08State = $bossCtrlFsm.state }

    # =========================================================================
    # PHASE 3: Dynamic Health + Flexible Targeting + Voluntary /watch + /unwatch + /tp
    # =========================================================================
    Write-Host "`n=== Phase 3: DynamicHealth + Targeting + /watch + /unwatch + /tp live synergy ==="
    Send-Chat $HostProfile '/scscalingprobe set on on 60'
    $hs2 = Wait-Scaling $HostProfile { param($s) $s['boss'] -eq 'True' -and $s['ordinary'] -eq 'True' -and $s['multOrd'] -eq '1.6' } '2-player 1.6x scaling'
    Assert-Eq 'Phase3.twoPlayerOrdinaryScaling' $hs2['multOrd'] '1.6'

    # Guest starts /watch SilkHost -> Host scales back to 1.00x and excludes Guest from targeting
    Send-Chat $GuestProfile '/watch SilkHost'
    $gWatch = Wait-Watch $GuestProfile { param($s) $s['phase'] -eq 'Observing' -and $s['targetName'] -eq 'SilkHost' } 'guest observing SilkHost'
    $hDuring = Wait-Watch $HostProfile { param($s) ([int]$s['hiddenRemoteCount'] -ge 1) -and $s['ordPlayers'] -eq '1' -and $s['ordMult'] -eq '1.00' } 'host rescales to 1.00x during watch'
    Mark-Log $HostProfile
    Send-Chat $HostProfile '/sctargetingprobe eval true MossBone Crawler'
    $tEval = Parse-LogKeyValues (Wait-LogLine $HostProfile '\[targeting\] probe\.eval ')
    Assert-True 'Phase3.targetingExcludesSpectatingGuest' ($tEval['found'] -eq 'True' -and [int]$tEval['target'] -eq 0) ($tEval | ConvertTo-Json -Compress)

    # Guest /unwatch -> returns to personal respawn (Tut_01) preserving rosaries
    Send-Chat $GuestProfile '/unwatch'
    $gUnwatch = Wait-Watch $GuestProfile { param($s) $s['phase'] -eq 'Inactive' -and $s['scene'] -eq $guestHomeRespawn -and $s['canInput'] -eq 'True' } 'guest returned via /unwatch'
    Assert-Eq 'Phase3.unwatchPreservedRosaries' ([int]$gUnwatch['rosaries']) 123

    # Guest /tp SilkHost -> cross-scene teleport back to Host in Tut_02 without modifying personal respawn
    Send-Chat $GuestProfile '/tp SilkHost'
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; scene = 'Tut_02'; ready = $true } 25
    $afterTp = Query-Scene $GuestProfile @{ playerDataFields = @('respawnScene') }
    Assert-Eq 'Phase3.tpArrivedAtHostScene' ([string]$afterTp.scene) 'Tut_02'
    Assert-Eq 'Phase3.tpPreservedPersonalRespawn' ([string]$afterTp.playerData.respawnScene) $guestHomeRespawn
    $hsBack = Wait-Scaling $HostProfile { param($s) $s['multOrd'] -eq '1.6' } '2-player scaling restored after /tp'
    Assert-Eq 'Phase3.scalingRestoredAfterTp' $hsBack['multOrd'] '1.6'
    $report.phases.phase3_scalingTargetingWatchTp = 'passed'

    # =========================================================================
    # PHASE 4: Visual Opacity + Save/Restart + Updated Summary + Zero Duplicate Popups + Log Audit
    # =========================================================================
    Write-Host "`n=== Phase 4: Visual opacity, save/restart continuity & classified log audit ==="
    Send-Chat $GuestProfile '/scopacity 50'
    Start-Sleep -Milliseconds 350
    Mark-Log $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $v50 = Parse-LogKeyValues (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    Assert-True 'Phase4.opacity50Applied' ($v50['remoteFound'] -eq 'True' -and [Math]::Abs([double]$v50['remoteAlpha'] - 0.50) -lt 0.1) ($v50 | ConvertTo-Json -Compress)
    Send-Chat $GuestProfile '/scopacity 100'

    # Save & restart Guest, verify SaveJoinConfirmation shows 2/8 key abilities (Faydown Cloak and Clawline)
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@save'; slot = 2 } 20
    Start-Sleep -Milliseconds 1200
    $firstGuestLog = Join-Path $artifact 'guest-phase1-4-bepinex.log'
    Copy-Item -LiteralPath $guestRun.Data.liveBepInExLog -Destination $firstGuestLog -Force
    Stop-Isolated $GuestProfile

    $guestRun2 = Start-Isolated $GuestProfile
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30
    $null = Invoke-JoinProbe $GuestProfile '@room-join-calibrated-display'
    $null = Invoke-JoinProbe $GuestProfile '@room-join-menu' ([string]$Port)
    $null = Wait-JoinArmed $GuestProfile
    $warn2 = Invoke-JoinProbe $GuestProfile '@room-join-slot' '' 2
    Assert-Eq 'Phase4.rejoinWarningVisible' ([bool]$warn2.warning) $true
    Start-Sleep -Milliseconds 250
    $probe2 = Invoke-JoinProbe $GuestProfile '@room-join-probe'
    $summary2 = [string]$probe2.summary
    Assert-True 'Phase4.rejoinSummaryUpdatedTo2Of8' ($summary2 -match '2/8') $summary2

    $null = Invoke-JoinProbe $GuestProfile '@room-join-confirm'
    $null = Invoke-RoomRpc $guestRun2.Data 'wait.until' @{ timeoutMs = 30000; ready = $true; connected = $true; roomReady = $true } 35
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=PaleNails')
    Start-Sleep -Milliseconds 1500

    $persisted = Query-Scene $GuestProfile @{
        playerDataFields = @('hasBrolly', 'hasDoubleJump', 'hasHarpoonDash', 'hasParry', 'hasSilkBomb', 'hasSilkBossNeedle')
        sceneBools       = @(
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/Clawline' }
        )
    }
    Assert-Eq 'Phase4.skillsAndAbilitiesPersisted' (![bool]$persisted.playerData.hasBrolly -and [bool]$persisted.playerData.hasDoubleJump -and [bool]$persisted.playerData.hasHarpoonDash -and [bool]$persisted.playerData.hasParry -and [bool]$persisted.playerData.hasSilkBomb -and [bool]$persisted.playerData.hasSilkBossNeedle) $true
    Assert-Eq 'Phase4.faydownClearedPersisted' (Get-SceneBoolValue $persisted 'SilkConnect' 'RemoteAbility/FaydownCloak') $false
    Assert-Eq 'Phase4.clawlineHasNoRemoteOnlyAfterReload' (Get-SceneBoolValue $persisted 'SilkConnect' 'RemoteAbility/Clawline') $false
    Assert-Eq 'Phase4.zeroDuplicatePopupsAfterRestart' (Count-LogMatches $GuestProfile '\[progress\] popup ') 0

    $hostLog = Join-Path $artifact 'host-bepinex.log'
    $guestRejoinLog = Join-Path $artifact 'guest-rejoin-bepinex.log'
    Copy-Item -LiteralPath $hostRun.Data.liveBepInExLog -Destination $hostLog -Force
    Copy-Item -LiteralPath $guestRun2.Data.liveBepInExLog -Destination $guestRejoinLog -Force
    $auditHost = Audit-BepInExLog $hostLog
    $auditGuest1 = Audit-BepInExLog $firstGuestLog
    $auditGuest2 = Audit-BepInExLog $guestRejoinLog
    $report.logAudit = [ordered]@{ host = $auditHost; guestFirstRun = $auditGuest1; guestRejoin = $auditGuest2 }
    Assert-Eq 'Phase4.hostZeroSilkConnectErrors' $auditHost.silkConnectErrors.Count 0
    Assert-Eq 'Phase4.guest1ZeroSilkConnectErrors' $auditGuest1.silkConnectErrors.Count 0
    Assert-Eq 'Phase4.guest2ZeroSilkConnectErrors' $auditGuest2.silkConnectErrors.Count 0

    $report.phases.phase4_visualsRestartAndAudit = [ordered]@{ status = 'passed'; summary = $summary2 }
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    foreach ($p in @($runs.Keys)) {
        try { Copy-Item -LiteralPath $runs[$p].Data.liveBepInExLog -Destination (Join-Path $artifact "$p-failed.log") -Force } catch {}
    }
    throw
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "CrossSystemIntegration [$($report.status)] -> $reportPath"
}
