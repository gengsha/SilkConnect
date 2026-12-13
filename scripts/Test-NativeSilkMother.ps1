[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [string]$HostFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    [string]$GuestFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'),
    [int]$Port = 28369,
    [switch]$CapturePerformance
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$scene = 'Cradle_03'
$bossPath = 'Boss Scene[0]/Silk Boss[0]'
$ending = 'Cinematic_Ending_A'
$rubbleFields = @('Rubble Field L', 'Rubble Field M', 'Rubble Field R')
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$fixture = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixture.cheats.invincible = $true
$fixture.crest = [pscustomobject]@{ id = 'Hunter' }

# Capture only the playable fight. Keep the full LateUpdate timeline even when
# the detailed frame counter window reaches its 120-second limit.
$fightCaptures = [Collections.Generic.List[object]]::new()
function Start-SilkFightCapture {
    foreach ($spec in @(
        @{ method = 'debug.motion'; options = @{ seconds = 120; frameCounters = $true }; file = 'fight-frames.json' },
        @{ method = 'debug.roomEventTrace'; options = @{}; file = 'fight-room-events.json' })) {
        foreach ($index in 0, 1) {
            $run = $case.Runs[$index].Data
            $reply = Invoke-RoomRpc $run $spec.method $spec.options 10
            if (!$reply.data.started) { throw "Side $index failed to start $($spec.method)." }
            $fightCaptures.Add(@{ run = $run; method = $spec.method; path = (Join-Path $case.CaseDirs[$index] $spec.file) })
        }
    }
}
function Stop-SilkFightCapture {
    foreach ($capture in $fightCaptures) {
        try {
            $reply = Invoke-RoomRpc $capture.run $capture.method @{ stop = $true } 35
            Copy-Item -LiteralPath $reply.data.path -Destination $capture.path -ErrorAction Stop
        } catch { Write-Warning "Failed to save $($capture.path): $($_.Exception.Message)" }
    }
    $fightCaptures.Clear()
}

function Save-SilkEvidence([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$Side] "$Label.json")
}
function Read-SilkState([int]$Side) {
    (Invoke-RoomRpc $case.Runs[$Side].Data 'scene.query' @{
        rootName = 'Boss Scene'; nameRegex = '^(Silk Boss|Intro Sequence|Challenge Region|Boss Title|Death Sequence|Battle Gate|Rubble Field [LMR])$'
        includeInactive = $true; limit = 12; playerDataFields = @('soulSnareReady', 'blackThreadWorld')
    }).data
}
function Read-SilkFsm($View, [string]$Object, [string]$Fsm) {
    return ($View.objects | Where-Object name -CEQ $Object).fsms | Where-Object name -CEQ $Fsm | Select-Object -First 1
}
function Get-PairSpecs([string]$Method, [hashtable]$First, [hashtable]$Second, [int]$Timeout) {
    @{ RunData = $case.Runs[0].Data; Method = $Method; Params = $First; TimeoutSeconds = $Timeout }
    @{ RunData = $case.Runs[1].Data; Method = $Method; Params = $Second; TimeoutSeconds = $Timeout }
}
function Save-SilkScreenshot([int]$Side, [string]$Label, [int]$Timeout = 8) {
    $path = Join-Path $case.CaseDirs[$Side] "$Label.png"
    $null = & (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $profiles[$Side] -Method screenshot `
        -Params @{ returnBinary = $true } -SaveBinaryPath $path -Timeout $Timeout -AsObject
}

try {
    $priorKeyboardOnly = $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY
    try {
        $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY = '1'
        $case = Initialize-RoomTestCase $profiles @($HostFixture, $GuestFixture) $Port 'silk-mother-ending-a' $fixture $false $started -SequentialJoin $true -SkipBuild $true
    } finally {
        $env:SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY = $priorKeyboardOnly
    }
    Save-SilkEvidence 0 'case' $case
    # Scene authority follows the first arrival. Reproduce a Host that enters second.
    $authoritySide = 1
    $observerSide = 0
    foreach ($side in @($authoritySide, $observerSide)) {
        $entry = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target=$scene;argument='left2';slot=$side+1} 40
        Save-SilkEvidence $side 'native-entry' $entry
        $view = Read-SilkState $side
        Save-SilkEvidence $side 'before-challenge' $view
        if ($view.scene -ne $scene -or !$view.ready -or $view.playerData.soulSnareReady -or $view.playerData.blackThreadWorld) {
            throw "Side $side did not enter with the normal ending fixture."
        }
        $null = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = '@combat-approach-silk-mother'; slot = $side + 1 }
    }
    $landed = @{ scene = $scene; heroOnGround = $true; heroCanInput = $true; heroXMin = 40; heroXMax = 44; heroYMin = 132; heroYMax = 135; timeoutMs = 6000 }
    $ready = Invoke-RoomRpcParallel (Get-PairSpecs 'wait.until' $landed $landed 9)
    for ($side = 0; $side -lt 2; $side++) {
        Save-SilkEvidence $side 'challenge-landing' $ready[$side]
        $view = Read-SilkState $side
        if (!$ready[$side].data.matched -or (Read-SilkFsm $view 'Challenge Region' 'Challenge').state -ne 'In Region') {
            throw "Side $side did not land inside the native challenge region."
        }
    }
    $launch = Invoke-RoomRpc $case.Runs[$authoritySide].Data 'legacy' @{
        target='@combat-challenge-silk-mother';slot=$authoritySide+1
    } 8
    Save-SilkEvidence $authoritySide 'native-challenge' $launch
    if ($launch.data.after -notin @('Challenge 1','Face Straight Back','Hornet Voice')) {
        throw "Guest did not start the challenge. State $($launch.data.after)."
    }
    $views = @($null, $null)
    $introStates = @(@{}, @{})
    $playedTitle = @($false, $false)
    $released = @($false, $false)
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        for ($side = 0; $side -lt 2; $side++) {
            $view = $views[$side] = Read-SilkState $side
            $introState = (Read-SilkFsm $view 'Intro Sequence' 'First Challenge').state
            if ($introState -and !$introStates[$side].ContainsKey($introState)) {
                $introStates[$side][$introState] = $true
                Save-SilkEvidence $side "intro-$($introState.Replace(' ', '-'))" $view
            }
            $titleState = (Read-SilkFsm $view 'Boss Title' 'Title Control').state
            if (!$playedTitle[$side] -and $titleState -eq 'Title Up') {
                $playedTitle[$side] = $true
                Save-SilkEvidence $side 'title-up' $view
                Save-SilkScreenshot $side 'boss-title'
            }
            $released[$side] = $introState -eq 'Silk Enter' -and $titleState -eq 'Title Down' -and
                $view.hero.canInput -and !$view.hero.controlRelinquished
        }
        if ($released[0] -and $released[1]) { break }
        Start-Sleep -Milliseconds 160
    } while ([DateTime]::UtcNow -lt $deadline)
    for ($side = 0; $side -lt 2; $side++) {
        Save-SilkEvidence $side 'intro-end' $views[$side]
        if (!$introStates[$side]['Burst Anim'] -or !$playedTitle[$side] -or !$released[$side]) {
            throw "Side $side intro incomplete. States $($introStates[$side].Keys -join ', '), title=$($playedTitle[$side]), control=$($released[$side])."
        }
    }
    Write-Host 'Both clients played the native cocoon burst and boss title and regained control.'

    if ($CapturePerformance) { Start-SilkFightCapture }
    $phases = @{}
    $webVerified = $false
    $crossedIntermission = $false
    $rubbleSeen = @(@{}, @{})
    $visitorObserved = @{}
    $hits = [Collections.Generic.List[object]]::new()
    $finishedFight = $false
    $lastStrikeError = $null
    $noDamageBatches = 0
    $fightDeadline = [DateTime]::UtcNow.AddSeconds(180)
    for ($batch = 0; $batch -lt 50 -and [DateTime]::UtcNow -lt $fightDeadline; $batch++) {
        $fightView = Read-SilkState $authoritySide
        $visitorView = Read-SilkState $observerSide
        $deadFsm = Read-SilkFsm $fightView 'Death Sequence' 'Control'
        if ($deadFsm.state -and $deadFsm.state -notin @('Init','Idle')) { $finishedFight = $true; break }
        $actor = $fightView.objects | Where-Object path -CEQ $bossPath
        $phase = (Read-SilkFsm $fightView 'Silk Boss' 'Phase Control').state
        $visitorPhase = (Read-SilkFsm $visitorView 'Silk Boss' 'Phase Control').state
        if ($phase -and !$phases.ContainsKey($phase)) {
            $phases[$phase] = $actor.health.hp
            Save-SilkEvidence $authoritySide "phase-$batch" $fightView
            Save-SilkEvidence $observerSide "phase-$batch" $visitorView
            Write-Host "Authority phase $phase HP $($actor.health.hp), observer phase $visitorPhase."
        }
        if ($visitorPhase) { $visitorObserved[$visitorPhase] = $true }
        if ($phase -eq 'P2' -and !$webVerified) {
            $webDeadline = [DateTime]::UtcNow.AddSeconds(35)
            $seenWeb = @($false, $false)
            do {
                for ($side = 0; $side -lt 2; $side++) {
                    if ($seenWeb[$side]) { continue }
                    $web = (Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
                        nameRegex = '^Pattern [12]$'; includeInactive = $false; limit = 2
                    }).data
                    if (@($web.objects | Where-Object { $_.fsms.state -contains 'Web Appear' -or $_.fsms.state -contains 'Web Burst Start' }).Count) {
                        $seenWeb[$side] = $true
                        Save-SilkEvidence $side 'web-pattern' $web
                        Save-SilkScreenshot $side 'web-pattern'
                    }
                }
                if ($seenWeb[0] -and $seenWeb[1]) { break }
                Start-Sleep -Milliseconds 140
            } while ([DateTime]::UtcNow -lt $webDeadline)
            $webVerified = $seenWeb[0] -and $seenWeb[1]
            if (!$webVerified) { throw "Native web pattern did not play on both clients. Host=$($seenWeb[0]) Guest=$($seenWeb[1])." }
            Write-Host 'Both clients played the native web pattern.'
        }
        if ($phase -in @('Stagger Hit','Stagger Fall','Stagger Pause','BG Break Sequence','Rubble M','Rubble Sides')) {
            $intermissionDeadline = [DateTime]::UtcNow.AddSeconds(25)
            do {
                $fightView = Read-SilkState $authoritySide
                $visitorView = Read-SilkState $observerSide
                if ($fightView.hero.y -lt 132 -or $visitorView.hero.y -lt 132) {
                    Save-SilkEvidence $authoritySide 'below-arena' $fightView
                    Save-SilkEvidence $observerSide 'below-arena' $visitorView
                    throw "A player fell below the upper arena. Guest y=$($fightView.hero.y), Host y=$($visitorView.hero.y)."
                }
                $phase = (Read-SilkFsm $fightView 'Silk Boss' 'Phase Control').state
                $rubbleClear = $true
                for ($side = 0; $side -lt 2; $side++) {
                    $rubbleView = if ($side -eq $authoritySide) { $fightView } else { $visitorView }
                    foreach ($field in $rubbleFields) {
                        $rubbleState = (Read-SilkFsm $rubbleView $field 'FSM').state
                        if ($rubbleState -in @('Antic', 'Rock Spawn')) { $rubbleSeen[$side][$field] = $true }
                        if ($rubbleState -ne 'Idle') { $rubbleClear = $false }
                    }
                }
                if ($phase -eq 'P4' -and $rubbleClear) { break }
                Start-Sleep -Milliseconds 120
            } while ([DateTime]::UtcNow -lt $intermissionDeadline)
            if ($phase -ne 'P4' -or !$rubbleClear -or $rubbleSeen[0].Count -ne 3 -or $rubbleSeen[1].Count -ne 3) {
                Save-SilkEvidence $authoritySide 'intermission-incomplete' $fightView
                Save-SilkEvidence $observerSide 'intermission-incomplete' $visitorView
                throw "Intermission or rubble lifecycle incomplete. Phase=$phase clear=$rubbleClear Host fields=$($rubbleSeen[0].Keys -join ', ') Guest fields=$($rubbleSeen[1].Keys -join ', ')."
            }
            $crossedIntermission = $true
            $noDamageBatches = 0
            Save-SilkEvidence $authoritySide 'intermission-complete' $fightView
            Save-SilkEvidence $observerSide 'intermission-complete' $visitorView
            $idleParticles = (Invoke-RoomRpc $case.Runs[$observerSide].Data 'scene.query' @{
                rootName = 'Boss Scene'; pathContains = '/Rubble Fields[0]/Rubble Field'; components = @('ParticleSystem')
                includeInactive = $true; limit = 64
            }).data
            Save-SilkEvidence $observerSide 'intermission-idle-particles' $idleParticles
            if (!$idleParticles.objects.Count -or @($idleParticles.objects | Where-Object {
                $_.particles.emitting -or $_.particles.count -gt 0
            }).Count) { throw 'The observer still has rubble particles after the native fields returned to Idle, or the query found no emitters.' }
            Write-Host 'Both clients stayed on the upper floor and all three native rubble fields returned to Idle.'
            continue
        }
        if ($phase -notin @('P1','P2','P3','P4','P5','P6') -or !$actor.active -or $actor.health.dead) {
            # Set P3 waits for the native roar. Poll that transition without
            # counting empty strike batches or exhausting the attack budget.
            Start-Sleep -Milliseconds 250
            $batch--
            continue
        }
        try {
            $strike = Invoke-RoomRpc $case.Runs[$authoritySide].Data 'legacy' @{
                target = '@encounter-strike'; argument = $bossPath; fromScene = '5'; slot = $authoritySide+1
            } 25
            $hits.Add($strike.data)
            if ($strike.data.sent -gt 0 -and $strike.data.hp -eq $strike.data.initialHp) { $noDamageBatches++ }
            elseif ($strike.data.hp -ne $strike.data.initialHp) { $noDamageBatches = 0 }
            if ($noDamageBatches -ge 4) { break }
        } catch {
            # A terminal camera takeover can end the strike while the native ending starts.
            $lastStrikeError = $_.ToString()
            break
        }
    }
    Save-SilkEvidence $authoritySide 'native-needle-batches' @($hits.ToArray())
    $fightView = Read-SilkState $authoritySide
    $visitorView = Read-SilkState $observerSide
    Save-SilkEvidence $authoritySide 'after-combat' $fightView
    Save-SilkEvidence $observerSide 'after-combat' $visitorView
    if ($CapturePerformance) { Stop-SilkFightCapture }
    $deadFsm = Read-SilkFsm $fightView 'Death Sequence' 'Control'
    if (!$finishedFight -and (!$deadFsm.state -or $deadFsm.state -in @('Init','Idle'))) {
        throw "Authority did not enter the native death sequence. State $($deadFsm.state). Strike error: $lastStrikeError"
    }
    if (!$webVerified -or !$crossedIntermission) { throw 'Missing web or intermission evidence.' }
    Write-Host 'Driving each native Bind prompt with a Cast press on both clients.'

    $bindCounts = @(0, 0)
    $deathStates = @(@{}, @{})
    $seenEnding = @($false, $false)
    $leftEnding = @($false, $false)
    $endingShot = @($false, $false)
    $captureAfter = @($null, $null)
    $captureDeadline = @($null, $null)
    $endingDeadline = [DateTime]::UtcNow.AddSeconds(190)
    do {
        for ($side = 0; $side -lt 2; $side++) {
            if ($leftEnding[$side]) { continue }
            $view = Read-SilkState $side
            if ($view.scene -eq $ending) {
                $now = [DateTime]::UtcNow
                if (!$seenEnding[$side]) {
                    $seenEnding[$side] = $true
                    Save-SilkEvidence $side 'ending-a-entered' $view
                    $captureAfter[$side] = $now.AddSeconds(2)
                    $captureDeadline[$side] = $now.AddSeconds(8)
                    Write-Host "Side $side entered $ending."
                }
                if (!$endingShot[$side] -and $now -ge $captureAfter[$side] -and $now -lt $captureDeadline[$side]) {
                    try {
                        Save-SilkScreenshot $side 'ending-a' 4
                        $endingShot[$side] = $true
                    } catch {
                        Write-Warning "Side $side ending capture deferred: $($_.Exception.Message)"
                        $captureAfter[$side] = [DateTime]::UtcNow.AddSeconds(1)
                    }
                }
                continue
            }
            if ($seenEnding[$side]) {
                if ($view.scene -eq 'End_Credits' -and !$view.inTransition) {
                    $leftEnding[$side] = $true
                    Save-SilkEvidence $side 'after-ending-a' $view
                    Write-Host "Side $side finished $ending and reached $($view.scene)."
                }
                continue
            }
            $death = Read-SilkFsm $view 'Death Sequence' 'Control'
            $state = $death.state
            if ($state -and !$deathStates[$side].ContainsKey($state)) {
                $deathStates[$side][$state] = $true
                Save-SilkEvidence $side ('death-' + $state.Replace(' ', '-').Replace('?', '')) $view
            }
            if ($view.ready -and $state -in @('Bind Or Needolin', 'Ready 1', 'Ready 2', 'Ready 3', 'Ready 4') -and $bindCounts[$side] -lt 12) {
                $press = $bindCounts[$side] + 1
                Save-SilkEvidence $side "bind-$press-ready" $view
                if ($press -eq 1) {
                    $blades = (Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
                        nameRegex = '^Finger Blade [LMR]$'; includeInactive = $true; limit = 12
                    }).data
                    Save-SilkEvidence $side 'bind-combat-blades' $blades
                    $activeBlades = @($blades.objects | Where-Object active)
                    if ($activeBlades.Count) { throw "Side $side still has active combat blades at the Bind prompt." }
                    try { Save-SilkScreenshot $side 'bind-prompt' 4 }
                    catch { Write-Warning "Side $side Bind prompt capture failed: $($_.Exception.Message)" }
                }
                $route = Invoke-RoomRpc $case.Runs[$side].Data 'input.route' @{ scene = $scene; steps = @(
                    @{ms=120;keys=@('Cast')}, @{ms=100;keys=@()}
                ) } 8
                Save-SilkEvidence $side "bind-$press-input" $route
                $nextView = Read-SilkState $side
                if ((Read-SilkFsm $nextView 'Death Sequence' 'Control').state -eq $state) {
                    throw "Side $side did not accept Cast for Bind prompt '$state' at press $press."
                }
                $bindCounts[$side] = $press
                Write-Host "Side $side advanced Bind $press/12 from '$state'."
            }
        }
        if ($leftEnding[0] -and $leftEnding[1]) { break }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $endingDeadline)

    for ($side = 0; $side -lt 2; $side++) {
        Save-SilkEvidence $side 'final' (Read-SilkState $side)
    }
    Save-SilkEvidence 0 'result' @{ bindCounts=$bindCounts; sceneEntered=$seenEnding; sceneFinished=$leftEnding; endingCaptured=$endingShot; deathStates=$deathStates; rubbleFields=$rubbleSeen; authorityPhases=$phases; observerPhases=$visitorObserved }
    if ($bindCounts[0] -ne 12 -or $bindCounts[1] -ne 12 -or !$leftEnding[0] -or !$leftEnding[1]) {
        throw "Silk Mother ending A differed between clients. Host binds=$($bindCounts[0]) entered=$($seenEnding[0]) finished=$($leftEnding[0]); guest binds=$($bindCounts[1]) entered=$($seenEnding[1]) finished=$($leftEnding[1]). Evidence: $($case.CaseDirs -join ', ')"
    }
    Write-Host "Both clients completed Silk Mother ending A. Evidence: $($case.CaseDirs -join ', ')"
} finally {
    try { if ($fightCaptures.Count) { Stop-SilkFightCapture } }
    finally { Stop-RoomTestClients $started }
}
