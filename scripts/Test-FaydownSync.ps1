[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 0,
    [switch]$UsePrebuilt,
    [switch]$Manual,
    [switch]$CheckSummit,
    [ValidateSet('NeedleStrike', 'Bay')][string[]]$StoryChecks = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

if ($Manual -and ($CheckSummit -or $StoryChecks.Count)) { throw 'Story checks require an automated run.' }
if ($Port -le 0) { $Port = Get-FreeUdpPort }
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @(
    (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat')
)
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$manualReady = $false

function Call-Side([int]$side, [string]$method, [hashtable]$arguments = @{}, [int]$timeout = 20) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $arguments $timeout).data
}

function Legacy([int]$side, [string]$target, [string]$argument = '', [int]$timeout = 25) {
    Call-Side $side 'legacy' @{ target = $target; argument = $argument; slot = $side + 1 } $timeout
}

function Query-Ability([int]$side) {
    Call-Side $side 'scene.query' @{
        playerDataFields = @('hasDoubleJump', 'hasNeedolin')
        sceneBools = @(
            @{ scene = 'SilkConnect'; id = 'Peak_08b/FaydownCloakEligibility' },
            @{ scene = 'SilkConnect'; id = 'RemoteAbility/FaydownCloak' }
        )
    }
}

function Save-Evidence([int]$side, [string]$name, $data) {
    $path = Join-Path $roomCase.CaseDirs[$side] "$name.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $data -Depth 18))
}

function Wait-Log([int]$side, [string]$pattern, [int]$seconds = 90) {
    $data = $roomCase.Runs[$side].Data
    $path = $data.liveBepInExLog
    $offset = [int]$roomCase.LogOffsets[$path]
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        if (!(Get-Process -Id $data.pid -ErrorAction SilentlyContinue)) {
            throw "$($data.profile) exited while waiting for '$pattern'."
        }
        $lines = @(Get-Content -LiteralPath $path -Encoding UTF8)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $pattern) { return $lines[$i] }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $($data.profile) log '$pattern'."
}

function Wait-Condition([scriptblock]$condition, [string]$failure, [int]$seconds = 90) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $value = & $condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $failure
}

function Warp([int]$side, [string]$scene, [string]$gate) {
    $entry = Legacy $side $scene $gate 40
    $null = Call-Side $side 'wait.until' @{ scene = $scene; heroCanInput = $true; timeoutMs = 20000 } 25
    Save-Evidence $side "entry-$scene" @{ warp = $entry; scene = (Call-Side $side 'scene.query' @{}) }
}

function Route([int]$side, [string]$scene, [object[]]$steps, [string]$name, [int]$timeout = 30, [switch]$TraceDoubleJumpFx) {
    $result = Call-Side $side 'input.route' @{ scene = $scene; steps = $steps; traceDoubleJumpFx = [bool]$TraceDoubleJumpFx } $timeout
    Save-Evidence $side $name $result
    if ($result.phase -notin @('finished', 'entered')) { throw "Input route '$name' ended as '$($result.phase)' at $($result.scene)." }
    $result
}

function Get-FsmState([int]$side, [string]$name, [string]$fsmName) {
    $query = Call-Side $side 'scene.query' @{
        nameRegex = '^' + [regex]::Escape($name) + '$'
        components = @('PlayMakerFSM')
        includeInactive = $true
        limit = 4
    }
    $object = @($query.objects | Where-Object { $_.name -ceq $name } | Select-Object -First 1)
    if ($object.Count -ne 1) { return $null }
    $fsm = @($object[0].fsms | Where-Object { $_.name -ceq $fsmName } | Select-Object -First 1)
    if ($fsm.Count -ne 1) { return $null }
    $fsm[0].state
}

function Get-SequenceState([int]$side) {
    Get-FsmState $side 'DJ Get Sequence' 'DJ Get Sequence'
}

function Test-BayAccess {
    $fields = @{ playerDataFields = @('UnlockedBaySubmersible', 'BaySubmersibleDidFirstTravel', 'defeatedBayTownAssault') }
    # The preceding Pinstress check can leave the guest in dialogue, which defers progress application.
    Warp 1 'Tut_02' 'right1'
    $before = Call-Side 1 'scene.query' $fields
    if ($before.scene -cne 'Tut_02' -or !$before.hero.canInput) {
        throw 'Bay test requires the guest to be ready for input in Tut_02.'
    }
    if ($before.playerData.UnlockedBaySubmersible -or $before.playerData.BaySubmersibleDidFirstTravel -or
        (Call-Side 0 'scene.query' $fields).playerData.UnlockedBaySubmersible) {
        throw 'Bay test requires a locked submersible and an unused guest first voyage.'
    }
    Warp 0 'Bay_Submersible' 'top1'
    $source = Call-Side 0 'scene.query' $fields
    Save-Evidence 0 'bay-native-console-grant' $source
    if (!$source.playerData.UnlockedBaySubmersible -or $source.playerData.BaySubmersibleDidFirstTravel) {
        throw 'Console startup must grant access before the first voyage.'
    }
    [void](Wait-Log 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*BaySubmersible(?:,|$)' 20)
    $received = Call-Side 1 'scene.query' $fields
    Save-Evidence 1 'bay-remote-access' @{ before = $before; after = $received }
    if ($received.visit -ne $before.visit -or !$received.playerData.UnlockedBaySubmersible -or
        $received.playerData.BaySubmersibleDidFirstTravel -or
        $received.playerData.defeatedBayTownAssault -ne $before.playerData.defeatedBayTownAssault) {
        throw 'Expected access in place with first-voyage and assault flags intact.'
    }
    Warp 1 'Bay_Submersible' 'top1'
    $mapState = Get-FsmState 1 'Machine' 'Sub Map'
    if ($mapState -cne 'Idle') { throw "Expected the guest console to be idle, got '$mapState'." }
    $interaction = Call-Side 1 'fsm.act' @{ name = 'Machine'; fsmName = 'Sub Map'; action = 'sendEvent'; event = 'INTERACT' }
    $null = Wait-Condition {
        if ((Get-FsmState 1 'Machine' 'Sub Map') -ceq 'Open map') { $true }
    } 'Guest interaction did not open the destination map.' 8
    $atMap = Call-Side 1 'scene.query' $fields
    Save-Evidence 1 'bay-guest-destination-map' @{ interaction = $interaction; state = 'Open map'; snapshot = $atMap }
    if ($atMap.playerData.BaySubmersibleDidFirstTravel) { throw 'Opening the map completed the guest first voyage.' }
    Write-Host 'Bay passed: guest received access, opened the native map, and still had an unused first voyage.'
}

function Test-NeedleStrike {
    $fields = @{
        playerDataFields = @('hasChargeSlash', 'pinstressStoppedResting')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Room_Pinstress/NeedleStrikeEligibility' })
    }
    $before = Call-Side 1 'scene.query' $fields
    if ($before.playerData.hasChargeSlash -or $before.sceneBools[0].value -or
        (Call-Side 0 'scene.query' $fields).playerData.hasChargeSlash) {
        throw 'Needle Strike test requires two saves without the ability or guest eligibility.'
    }
    Warp 0 'Room_Pinstress' 'left1'
    $npc = 'Pinstress Interior Ground Sit'
    $grant = Call-Side 0 'fsm.act' @{ name = $npc; fsmName = 'Behaviour'; action = 'setState'; state = 'Save' }
    $source = Call-Side 0 'scene.query' $fields
    Save-Evidence 0 'needle-strike-native-grant' @{ grant = $grant; snapshot = $source }
    if (!$source.playerData.hasChargeSlash) { throw 'The native Save state did not grant Needle Strike.' }
    [void](Wait-Log 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*NeedleStrike(?:,|$)' 20)
    $popup = Wait-Log 1 '\[progress\] popup slot=2 id=NeedleStrike name="[^"]+(?:available to learn|可学习|可學習)[^"]*" sprite=Hornet_Inv_pane_icons_0003_needle_sharpened(?:\(Clone\))?$' 20
    $received = Call-Side 1 'scene.query' $fields
    Save-Evidence 1 'needle-strike-shared-eligibility' @{ before = $before; after = $received; popup = $popup }
    if ($received.visit -ne $before.visit -or !$received.sceneBools[0].value -or $received.playerData.hasChargeSlash -or
        $received.playerData.pinstressStoppedResting -ne $before.playerData.pinstressStoppedResting) {
        throw 'Expected eligibility in place with the native ability flag and Pinstress state unchanged.'
    }
    Warp 1 'Room_Pinstress' 'left1'
    $branch = Call-Side 1 'fsm.act' @{ name = $npc; fsmName = 'Behaviour'; action = 'setState'; state = 'Met?' }
    $state = Get-FsmState 1 $npc 'Behaviour'
    Save-Evidence 1 'needle-strike-guest-teaching' @{ branch = $branch; state = $state; snapshot = (Call-Side 1 'scene.query' $fields) }
    if ($state -cnotin @('Meet Dlg', 'Reoffer Dlg', 'Offer Teach')) {
        throw "Pinstress did not take a teaching branch on the receiving save, got '$state'."
    }
    Write-Host "Needle Strike policy passed: eligibility arrived, the ability flag stayed false, and the NPC entered '$state'."
}

function Prove-DoubleJump([int]$side, [string]$label) {
    $start = Call-Side $side 'scene.query' @{}
    $scene = [string]$start.scene
    if (!$start.hero.onGround -or !$start.hero.canInput) {
        throw "Cannot test double jump for $label from an unsafe start: scene=$scene grounded=$($start.hero.onGround) canInput=$($start.hero.canInput)."
    }
    $route = Route $side $scene @(
        @{ ms = 140; keys = @('Jump') },
        @{ ms = 100; keys = @() },
        @{ ms = 140; keys = @('Jump') },
        @{ ms = 180; keys = @() }
    ) "$label-double-jump-input" 20 -TraceDoubleJumpFx
    $beforeSecond = @($route.trace | Where-Object { $_.index -eq 2 } | Select-Object -First 1)
    $effects = @($route.doubleJumpFxTrace | Where-Object { $_ })
    if ($route.phase -ne 'finished' -or $beforeSecond.Count -ne 1 -or $beforeSecond[0].grounded -or
        $effects.Count -ne 1 -or $effects[0].index -ne 3 -or $effects[0].grounded) {
        Save-Evidence $side "$label-double-jump-failed" @{ route = $route; beforeSecond = $beforeSecond }
        throw "Expected one native double-jump effect during the second airborne Jump press for $label. Observed: $($effects | ConvertTo-Json -Compress)."
    }
    Save-Evidence $side "$label-double-jump-passed" @{ route = $route; beforeSecond = $beforeSecond[0]; effect = $effects[0] }
    Write-Host "$label spawned '$($effects[0].instance)' on the second airborne Jump press."
}

function Test-Faydown {
    $hostStart = Query-Ability 0
    if ($hostStart.scene -ne 'Tut_02') {
        Warp 0 'Tut_02' 'right1'
        $hostStart = Query-Ability 0
    }
    $guestStart = Query-Ability 1
    if ($guestStart.scene -ne 'Tut_02') {
        Warp 1 'Tut_02' 'right1'
        $guestStart = Query-Ability 1
    }
    if ($hostStart.scene -ne 'Tut_02' -or $guestStart.scene -ne 'Tut_02') {
        throw "Expected both clients to start in Tut_02; host=$($hostStart.scene), guest=$($guestStart.scene)."
    }
    if ($hostStart.playerData.hasDoubleJump -or $guestStart.playerData.hasDoubleJump) {
        throw 'The fixture already has double jump; cannot verify acquisition synchronization.'
    }
    if (!$hostStart.playerData.hasNeedolin -or !$guestStart.playerData.hasNeedolin) {
        throw 'Needolin is a native prerequisite for the Faydown acquisition flow and was not present in the fixture.'
    }
    Save-Evidence 0 'before-acquisition' $hostStart
    Save-Evidence 1 'guest-start-area-before-acquisition' $guestStart

    [void](Wait-Log 0 '\[progress\] sharing enabled=True')
    [void](Wait-Log 1 '\[progress\] sharing enabled=True')

    Warp 0 'Peak_08b' 'left1'
    $entryState = Query-Ability 0
    if ($entryState.hero.x -lt 205 -or $entryState.hero.x -gt 214 -or $entryState.hero.y -lt 77 -or
        $entryState.hero.y -gt 84 -or !$entryState.hero.onGround -or !$entryState.hero.canInput) {
        throw "Unexpected left1 landing for Peak_08b; expected the verified upper entry near x=209/y=80, got x=$($entryState.hero.x) y=$($entryState.hero.y) grounded=$($entryState.hero.onGround) canInput=$($entryState.hero.canInput)."
    }
    Save-Evidence 0 'native-double-jump-sequence-entry' $entryState

    $approach = Legacy 0 '@progress-faydown-approach' '' 25
    Save-Evidence 0 'native-faydown-platform-placement' $approach
    if ($approach.scene -ne 'Peak_08b' -or [math]::Abs([double]$approach.landingX - [double]$approach.targetX) -gt 1.5) {
        throw "Harness did not place the host on the local platform beside DJ Get Sequence; scene=$($approach.scene) target=($($approach.targetX),$($approach.targetY)) landing=($($approach.landingX),$($approach.landingY))."
    }
    $inRange = Wait-Condition {
        $state = Get-SequenceState 0
        $heroState = Call-Side 0 'scene.query' @{}
        if ($state -eq 'In Range' -and $heroState.scene -eq 'Peak_08b' -and $heroState.hero.onGround -and
            $heroState.hero.canInput -and [math]::Abs([double]$heroState.hero.x - [double]$approach.landingX) -le 0.6) { $heroState }
    } 'Native DJ Get Sequence did not enter In Range at the tuning fork.' 15
    if ($inRange.scene -ne 'Peak_08b' -or !$inRange.hero.onGround -or !$inRange.hero.canInput) {
        throw "DJ Get Sequence became In Range outside its verified controllable platform; scene=$($inRange.scene) x=$($inRange.hero.x) y=$($inRange.hero.y) grounded=$($inRange.hero.onGround) canInput=$($inRange.hero.canInput)."
    }
    Save-Evidence 0 'native-fork-in-range' @{ placement = $approach; fsm = (Get-SequenceState 0); scene = $inRange }

    if ($Manual) {
        $guestReady = Query-Ability 1
        if ($guestReady.scene -ne 'Tut_02' -or $guestReady.playerData.hasDoubleJump -or !$guestReady.hero.onGround) {
            throw "Manual Guest is not in the expected no-double-jump starting area: scene=$($guestReady.scene) hasDoubleJump=$($guestReady.playerData.hasDoubleJump) grounded=$($guestReady.hero.onGround)."
        }
        Save-Evidence 1 'manual-guest-ready-before-acquisition' $guestReady
        $script:manualReady = $true
        Write-Host "Manual Faydown test ready. Host PID=$($roomCase.Runs[0].Data.pid) is grounded in Peak_08b at DJ Get Sequence; Guest PID=$($roomCase.Runs[1].Data.pid) remains in Tut_02. No ability acquisition input has been sent. Windows and test saves are being left open for manual verification."
        return
    }

    $needolinRoute = Route 0 'Peak_08b' @(
        @{ ms = 5000; keys = @('Needolin') },
        @{ ms = 120; keys = @() }
    ) 'host-play-native-needolin' 20
    Save-Evidence 0 'native-needolin-input' $needolinRoute

    $hostAcquired = Wait-Condition {
        $state = Query-Ability 0
        if ($state.playerData.hasDoubleJump) { $state }
    } 'Host did not acquire hasDoubleJump through the native tuning-fork flow.' 90
    Save-Evidence 0 'host-native-faydown-acquired' $hostAcquired

    [void](Wait-Log 0 '\[progress\] offered nativeMovement slot=1 id=FaydownCloak')
    [void](Wait-Log 1 '\[progress\] received id=FaydownCloak$')
    [void](Wait-Log 1 '\[progress\] applied sharedMovement slot=2 id=FaydownCloak$')
    [void](Wait-Log 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*FaydownCloak(?:,|$)')

    $guestSynced = Wait-Condition {
        $state = Query-Ability 1
        $remoteOnly = $state.sceneBools | Where-Object { $_.scene -ceq 'SilkConnect' -and $_.id -ceq 'RemoteAbility/FaydownCloak' }
        if ($state.playerData.hasDoubleJump -and $state.scene -eq 'Tut_02' -and $remoteOnly.value) { $state }
    } 'Guest did not receive double jump while remaining in Tut_02.'
    if (!$guestSynced.playerData.hasDoubleJump) { throw 'Guest hasDoubleJump remained false after the room commit.' }
    [void](Wait-Log 1 '\[progress\] popup slot=2 id=FaydownCloak name="[^"]+" sprite=Inv_0015_dash-cloak(?:\(Clone\))?$' 20)
    Save-Evidence 1 'guest-start-area-after-sync' $guestSynced
    Prove-DoubleJump 1 'guest-start-area'

    Warp 1 'Bone_East_08' 'left1'
    $guestAfterTransition = Wait-Condition {
        $state = Query-Ability 1
        $remoteOnly = $state.sceneBools | Where-Object { $_.scene -ceq 'SilkConnect' -and $_.id -ceq 'RemoteAbility/FaydownCloak' }
        if ($state.scene -eq 'Bone_East_08' -and $state.playerData.hasDoubleJump -and $remoteOnly.value) { $state }
    } 'Guest lost double jump or its remote-only guard after the native scene transition.' 20
    Save-Evidence 1 'guest-after-native-scene-transition' $guestAfterTransition
    Prove-DoubleJump 1 'guest-after-scene-transition'

    Write-Host 'Faydown sync passed: host acquired through the native Needolin flow, guest completed real double jumps in Tut_02 and after a native scene transition.'
    if ($CheckSummit) {
        Warp 1 'Peak_08b' 'left1'
        $guestSummit = Query-Ability 1
        $summitState = Get-SequenceState 1
        Save-Evidence 1 'guest-faydown-source-branch' @{ state = $summitState; snapshot = $guestSummit }
        if (!$guestSummit.playerData.hasDoubleJump -or $summitState -cne 'Completed') {
            throw "Expected the summit's native ability check to take its Completed branch, got '$summitState'."
        }
        Write-Host 'Faydown story check passed: the guest entered the summit with the tuning fork already in Completed.'
    }
}

try {
    $fixture = @{ cheats = @{ invincible = $true }; abilities = @{ Needolin = $true } }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'faydown-double-jump-sync' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true

    if (!$StoryChecks.Count) { Test-Faydown }
    else {
        $checks = @('Test-Faydown')
        if ($StoryChecks -contains 'NeedleStrike') { $checks += 'Test-NeedleStrike' }
        if ($StoryChecks -contains 'Bay') { $checks += 'Test-BayAccess' }
        $failures = [Collections.Generic.List[string]]::new()
        foreach ($check in $checks) {
            try { & $check }
            catch {
                $message = "$check failed. $($_.Exception.Message)"
                Write-Warning $message
                $failures.Add($message)
            }
        }
        if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
    }
}
finally {
    if (!$manualReady -and $started.Count -gt 0) { Stop-RoomTestClients $started }
}
