[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28562,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$arena = 'Shellwood_18'
$bossPath = 'Boss Scene Parent[0]/Boss Scene[0]/Splinter Queen[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    playerFlags = @{ encounteredSplinterQueen = $false; defeatedSplinterQueen = $false }
    stats = @{ needleUpgrades = 2 }
}

function Call-Side([int]$side, [string]$method, [hashtable]$paramsMap, [int]$timeout = 12) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $paramsMap $timeout).data
}

function Write-Evidence([int]$side, [string]$label, $sample) {
    $path = Join-Path $roomCase.CaseDirs[$side] "$label.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $sample -Depth 18))
}

function Read-Arena([int]$side) {
    Call-Side $side 'scene.query' @{
        nameRegex = '^(Boss Scene|Battle Start Range|Splinter Queen|Corpse Splinter Queen(?:\(Clone\))?|Battle Gate Shellwood(?: \(1\))?|Splinter Queen Gate Spike(?: \(\d+\))?|terrain collider non slider)$'
        rootName = 'Boss Scene Parent'; includeInactive = $true; includeMusic = $true; limit = 200
        playerDataFields = @('defeatedSplinterQueen')
    }
}

function Read-Boss($snapshot) {
    $snapshot.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1
}

function Gate-Colliders($snapshot) {
    $snapshot.objects | Where-Object name -CIn @('Battle Gate Shellwood','Battle Gate Shellwood (1)') |
        ForEach-Object { $_.colliders | Where-Object { !$_.trigger } }
}

function Blocking-Spikes($snapshot) {
    $snapshot.objects | Where-Object { $_.name -ceq 'terrain collider non slider' -and $_.path.Contains('/Approaches[0]/') } |
        ForEach-Object { $_.colliders | Where-Object { $_.active -and !$_.trigger } }
}

function Enter-Native([int]$side) {
    $stage = Call-Side $side 'legacy' @{ target = 'Shellwood_10'; argument = 'right3'; slot = $side + 1 } 40
    Write-Evidence $side 'staging' $stage
    # Clear the boundary, then walk back through the authored transition.
    $route = Call-Side $side 'input.route' @{ scene = 'Shellwood_10'; steps = @(
        @{ ms = 300; keys = @('Left') }, @{ ms = 2500; keys = @('Right') }
    ) } 24
    Write-Evidence $side 'native-entry' $route
    if ($route.phase -ne 'entered' -or $route.scene -ne $arena -or $route.gate -ne 'left1') {
        throw "$($profiles[$side]) failed to cross Shellwood_10/right3 into Shellwood_18/left1. See native-entry.json."
    }
    $arrival = Read-Arena $side
    Write-Evidence $side 'before-fight' $arrival
    $gates = @(Gate-Colliders $arrival)
    if ($arrival.playerData.defeatedSplinterQueen -or $gates.Count -ne 2 -or @($gates | Where-Object active).Count -or
        @(Blocking-Spikes $arrival).Count) {
        throw "$($profiles[$side]) did not arrive with open passages and an undefeated boss. See before-fight.json."
    }
}

function Fight-Ready([int]$side) {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $snapshot = Read-Arena $side
        $boss = Read-Boss $snapshot
        $controller = $snapshot.objects | Where-Object name -CEQ 'Boss Scene' | Select-Object -First 1
        $battle = $controller.fsms | Where-Object name -CEQ 'Battle Control'
        $control = $boss.fsms | Where-Object name -CEQ 'Control'
        $blockerXs = @(Blocking-Spikes $snapshot | ForEach-Object { $_.center[0] })
        if ($battle.state -ceq 'Battle Start' -and ($side -eq 1 -or $control.state -cne 'Dormant') -and
            $boss.active -and $boss.health.hp -gt 0 -and !$boss.health.dead -and
            $snapshot.hero.x -gt 43 -and @($blockerXs | Where-Object { $_ -lt 44 }).Count -gt 0 -and
            @($blockerXs | Where-Object { $_ -gt 47 }).Count -gt 0) {
            Write-Evidence $side 'fight' $snapshot
            return $true
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence $side 'failed-fight' $snapshot
    return $false
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-sister-splinter' $fixture $false $started -SequentialJoin $true -SkipBuild ([bool]$UsePrebuilt)
    for ($side = 0; $side -lt 2; $side++) { Enter-Native $side }
    Write-Host 'Both clients entered Shellwood_18/left1 through the native Shellwood_10/right3 transition.'
    $routes = Invoke-RoomRpcParallel @(for ($side = 0; $side -lt 2; $side++) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'input.route'; TimeoutSeconds = 24; Params = @{ scene = $arena; steps = @(
            @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 41 } },
            @{ ms = 650; keys = @() }
        ) } }
    })
    for ($side = 0; $side -lt 2; $side++) { Write-Evidence $side 'approach-route' $routes[$side].data }
    $fightReady = @(for ($side = 0; $side -lt 2; $side++) {
        # From the west, the first-encounter right-side spike trigger enables
        # the central start range. Cross the arena and double back through it.
        $outer = Call-Side $side 'input.route' @{ scene = $arena; steps = @(
            @{ ms = 2500; keys = @('Right'); stopWhen = @{ xGte = 54 } }, @{ ms = 300; keys = @() }
        ) } 24
        Write-Evidence $side 'right-spike-trigger-route' $outer
        $armed = Read-Arena $side
        Write-Evidence $side 'start-range-armed' $armed
        $range = $armed.objects | Where-Object name -CEQ 'Battle Start Range' | Select-Object -First 1
        if (!$range.active -or !@($range.colliders | Where-Object active).Count -or $armed.hero.x -le 48) {
            throw "$($profiles[$side]) did not arm the native start range from the east side. See start-range-armed.json."
        }
        $trigger = Call-Side $side 'input.route' @{ scene = $arena; steps = @(
            @{ ms = 1800; keys = @('Left'); stopWhen = @{ xLte = 45.8 } }, @{ ms = 450; keys = @() }
        ) } 24
        Write-Evidence $side 'start-trigger-route' $trigger
        $ready = Fight-Ready $side
        if ($side -eq 0 -and !$ready) { throw 'The authority did not start the native Sister Splinter fight. See failed-fight.json.' }
        $ready
    })
    Write-Host "Sister Splinter started on the host. Guest start assertions passed=$($fightReady[1]). Starting host needle attacks."

    $deadline = [DateTime]::UtcNow.AddSeconds(100)
    $attacks = [Collections.Generic.List[object]]::new()
    $visibility = [Collections.Generic.List[object]]::new()
    $bossQuery = @{ rootName = 'Boss Scene Parent'; nameRegex = '^Splinter Queen$'; includeRenderers = $true
        playerDataFields = @('defeatedSplinterQueen'); limit = 2 }
    $queries = @(for ($side = 0; $side -lt 2; $side++) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'scene.query'; Params = $bossQuery; TimeoutSeconds = 12 }
    })
    $hiddenDuringSpree = $false
    $awaitingReappearance = $false
    $reappearedTogether = $false
    $mismatchSince = $null
    $sustainedMismatch = $false
    do {
        $pair = @(Invoke-RoomRpcParallel $queries | ForEach-Object { $_.data })
        $snapshot = $pair[0]
        $boss = Read-Boss $snapshot
        $guestBoss = Read-Boss $pair[1]
        $visibility.Add([ordered]@{
            hostTime = $snapshot.ts; guestTime = $pair[1].ts; host = $boss; guest = $guestBoss
        })
        if ($snapshot.playerData.defeatedSplinterQueen) { break }

        $hostMeshOn = $boss.active -and @($boss.renderers | Where-Object { $_.type -eq 'MeshRenderer' -and $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
        $guestMeshOn = $guestBoss.active -and @($guestBoss.renderers | Where-Object { $_.type -eq 'MeshRenderer' -and $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
        $state = ($boss.fsms | Where-Object name -CEQ 'Control').state
        if ($state -ceq 'Spike Spree') {
            if (!$hostMeshOn -and !$guestMeshOn) { $hiddenDuringSpree = $true }
            $awaitingReappearance = $true
            $reappearedTogether = $false
        } elseif ($awaitingReappearance -and $hostMeshOn -and $guestMeshOn) {
            $reappearedTogether = $true
            $awaitingReappearance = $false
        }
        if ($boss.health.hp -gt 0 -and $hostMeshOn -and !$guestMeshOn) {
            if ($null -eq $mismatchSince) { $mismatchSince = [double]$snapshot.t }
            if ([double]$snapshot.t - $mismatchSince -ge 0.5) { $sustainedMismatch = $true }
        } else {
            $mismatchSince = $null
        }

        if ($snapshot.hero.canAttack -and $boss.active -and $boss.health.hp -gt 0 -and !$boss.health.dead -and !$boss.health.invincible) {
            $strike = Call-Side 0 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = 1 }
            $attacks.Add([ordered]@{ time = [DateTime]::UtcNow.ToString('o'); hpBefore = $boss.health.hp; result = $strike })
        }
        Start-Sleep -Milliseconds 170
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence 0 'fight-visibility' ($visibility.ToArray())
    Write-Evidence 0 'needle-attacks' ($attacks.ToArray())
    Write-Evidence 0 'authority-terminal' $snapshot
    if (!$snapshot.playerData.defeatedSplinterQueen -or $attacks.Count -lt 1) {
        Write-Evidence 1 'guest-at-authority-timeout' (Read-Arena 1)
        throw "Host did not complete the native fight. Strikes=$($attacks.Count), last observed HP=$($boss.health.hp)."
    }
    Write-Host "Host reached the native defeat flag after $($attacks.Count) needle attacks. Checking both arena endings."

    $completed = @($false, $false)
    $corpseVisible = @($false, $false)
    $corpseFinished = @($false, $false)
    $deathSamples = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        for ($side = 0; $side -lt 2; $side++) {
            $sample = Read-Arena $side
            $gates = @(Gate-Colliders $sample)
            $spikes = @(Blocking-Spikes $sample)
            $localBoss = Read-Boss $sample
            $completed[$side] = $sample.playerData.defeatedSplinterQueen -and
                (!$localBoss.active -or $localBoss.health.dead) -and $sample.hero.canInput -and
                $gates.Count -eq 2 -and !@($gates | Where-Object active).Count -and $spikes.Count -eq 0
            $death = Call-Side $side 'scene.query' @{
                nameRegex = '^Corpse Splinter Queen(?:\(Clone\))?$'; includeInactive = $false; includeRenderers = $true; limit = 4
            }
            $deathSamples[$side].Add(@{ time = $death.ts; corpses = $death.objects })
            foreach ($corpse in $death.objects) {
                $deathState = ($corpse.fsms | Where-Object name -CEQ 'Death').state
                if ($deathState -in @('Stun Fall', 'Stun Land', 'Steam') -and $corpse.spriteAnimation.clip -and
                    @($corpse.renderers | Where-Object { $_.type -eq 'MeshRenderer' -and $_.enabled -and $_.isVisible }).Count -gt 0) {
                    $corpseVisible[$side] = $true
                }
                if ($deathState -ceq 'Blow') { $corpseFinished[$side] = $true }
            }
            Write-Evidence $side 'terminal-arena' $sample
        }
        if ($completed -notcontains $false -and $corpseFinished -notcontains $false) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Write-Evidence $side 'native-death' ($deathSamples[$side].ToArray()) }
    if ($completed -contains $false) {
        throw "Sister Splinter aftermath failed (host=$($completed[0]), guest=$($completed[1])). Expected defeated flag, retired boss, restored control, open gates and cleared spike collisions. See terminal-arena.json on both sides."
    }
    for ($side = 0; $side -lt 2; $side++) {
        $exit = Call-Side $side 'input.route' @{ scene = $arena; steps = @(
            @{ ms = 5000; keys = @('Left') }, @{ ms = 3800; keys = @('Left') }
        ) } 24
        Write-Evidence $side 'native-exit' $exit
        if ($exit.phase -ne 'entered' -or $exit.scene -ne 'Shellwood_10' -or $exit.gate -ne 'right3') {
            throw "$($profiles[$side]) could not walk through the reopened west gate and return to Shellwood_10/right3."
        }
    }
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $sentTitle = @(Select-RoomTestLog $hostLog '\[boss-cue\] title send key=SPLINTER_QUEEN right=(True|False) scene=Shellwood_18 scope=0')
    $shownTitle = @(Select-RoomTestLog $guestLog '\[boss-cue\] title replay key=SPLINTER_QUEEN active=True right=(True|False)')
    $finalHit = @(Select-RoomTestLog $guestLog '\[boss-outcome\] Corpse Splinter Queen final hit prefab=Boss Death FinalHit\(Clone\) active=True')
    $spawnedCorpse = @(Select-RoomTestLog $guestLog '\[boss-outcome\] spawned local-corpse scene=Shellwood_18 .* corpse=Corpse Splinter Queen')
    Write-Evidence 0 'title-cue' @($sentTitle | ForEach-Object Line)
    Write-Evidence 1 'title-and-death-cues' @(@($shownTitle + $finalHit + $spawnedCorpse) | ForEach-Object Line)
    if ($sentTitle.Count -ne 1 -or $shownTitle.Count -ne 1 -or
        $sentTitle[0].Matches[0].Groups[1].Value -cne $shownTitle[0].Matches[0].Groups[1].Value) {
        throw "Expected matching native title cues (host sent=$($sentTitle.Count), guest displayed=$($shownTitle.Count))."
    }
    if ($corpseVisible -contains $false -or $corpseFinished -contains $false -or $spawnedCorpse.Count -ne 1 -or $finalHit.Count -ne 1) {
        throw "Native death assertions failed (visible host/guest=$($corpseVisible -join '/'), explosion host/guest=$($corpseFinished -join '/'), guest corpses=$($spawnedCorpse.Count), guest final hits=$($finalHit.Count)). See native-death.json."
    }
    Write-Host 'Guest displayed one native title and final-hit flash. Both clients rendered the native death animation through Blow.'
    if (!$fightReady[1]) { throw 'Both clients escaped after defeat, but the guest did not match the native fight-start assertions.' }
    if (!$hiddenDuringSpree -or !$reappearedTogether -or $sustainedMismatch) {
        throw "Sister Splinter visibility assertions failed (both hidden during Spike Spree=$hiddenDuringSpree, both restored after the final spree=$reappearedTogether, sustained guest mismatch=$sustainedMismatch). See fight-visibility.json."
    }
    Write-Host 'Both clients hid the boss during Spike Spree and restored its mesh after the attack.'
    Write-Host 'Both clients defeated Sister Splinter, cleared the gates and spikes, and walked back into Shellwood_10/right3.'
} finally {
    Stop-RoomTestClients $started
}
