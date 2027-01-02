[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28563,
    [switch]$UsePrebuilt,
    [switch]$TormentedAssist,
    [switch]$HelperFirst,
    [string]$ThirdProfile,
    [switch]$TwoWishHolders,
    [switch]$LateHelper,
    [switch]$MotionOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
if ($ThirdProfile) {
    if (!$TormentedAssist) { throw 'ThirdProfile requires TormentedAssist.' }
    $profiles += $ThirdProfile
    $fixtures += $fixtures[1]
} elseif ($TwoWishHolders) { throw 'TwoWishHolders requires ThirdProfile.' }
if ($LateHelper -and (!$TormentedAssist -or $HelperFirst -or $ThirdProfile -or $MotionOnly)) {
    throw 'LateHelper requires the two-player TormentedAssist case with the host holding the wish.'
}
$sides = 0..($profiles.Count - 1)
$started = [Collections.Generic.List[string]]::new()
$arena = 'Library_13'
$stagePath = 'Grand Stage Scene[0]/Boss Scene Trobbio[0]'
$bossPath = "$stagePath/Trobbio[0]"
$fixture = @{
    playerFlags = @{ blackThreadWorld = $false; encounteredTrobbio = $false; defeatedTrobbio = $false }
    stats = @{ needleUpgrades = 3 }
    cheats = @{ invincible = $true }
}
$stageQuery = @{
    rootName = 'Grand Stage Scene'; includeInactive = $true; includeRenderers = $true; includeMusic = $true; limit = 80
    nameRegex = '^(Trobbio|Battle Gate(?: \(1\))?|Collectable Item Pickup|Fake Death Sprite|Start Range Meet|CamLock Boss|CamLock Intro|Damage Collider|Tornado Damager|Pt DeathStream|Post_defeat_set|Spotlight [LR]|Steam Jet(?: \(\d+\))?)$'
    playerDataFields = @('encounteredTrobbio', 'defeatedTrobbio', 'disablePause')
}

if ($TormentedAssist) {
    $stagePath = 'Grand Stage Scene[0]/Boss Scene TormentedTrobbio[0]'
    $bossPath = "$stagePath/Tormented Trobbio[0]"
    $fixture.playerFlags = @{ blackThreadWorld=$true; defeatedTrobbio=$true; encounteredTormentedTrobbio=$false; defeatedTormentedTrobbio=$false }
    $fixture.quests = @{'Tormented Trobbio'='unseen'}
    $fixture.tools = @('Dazzle Bind')
    $fixture.stats.needleUpgrades = 4
    $stageQuery.Remove('rootName')
    # The upgrade pickup detaches from Item Spawn when it launches.
    $stageQuery.rootNames = @('Grand Stage Scene','Corpse Tormented Trobbio(Clone)','Collectable Item Pickup')
    $stageQuery.nameRegex = '^(Corpse Tormented Trobbio\(Clone\)|Grand Stage Scene|Boss Scene TormentedTrobbio|Tormented Trobbio|Second_Stage|Third_Stage_refight|Battle Gate(?: \(1\))?|Collectable Item Pickup|CamLock Boss|Tornado Damager)$'
    $stageQuery.includeDialogue = $true
    $stageQuery.wishName = 'Tormented Trobbio'
    $stageQuery.playerDataFields = @('encounteredTormentedTrobbio','defeatedTormentedTrobbio','disablePause')
    $holderCount = if ($TwoWishHolders) { 2 } else { 1 }
    $holders = @($sides | Select-Object -First $holderCount)
    if ($HelperFirst) { $holders = @($sides | Select-Object -Last $holderCount) }
    $helpers = @($sides | Where-Object { $_ -notin $holders })
}

function Call-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 12) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Write-Evidence([int]$side, [string]$name, $data) {
    $file = Join-Path $roomCase.CaseDirs[$side] "$name.json"
    [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject $data -Depth 18))
}

function Read-Party([string]$method, [hashtable]$parameters, [int]$timeout = 12, [int[]]$participants = $sides) {
    Invoke-RoomRpcParallel @(foreach ($side in $participants) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = $method; Params = $parameters; TimeoutSeconds = $timeout }
    }) | ForEach-Object { $_.data }
}

function Boss($view) { $view.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1 }
function Control-State($actor) { ($actor.fsms | Where-Object name -CEQ 'Control').state }
function Mesh-On($actor) {
    $actor.active -and @($actor.renderers | Where-Object { $_.type -eq 'MeshRenderer' -and $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
}
function Stage-Object($view, [string]$name) {
    $view.objects | Where-Object { $_.name -ceq $name -and $_.path.StartsWith("$stagePath/") } | Select-Object -First 1
}
function Gates($view) {
    $view.objects | Where-Object { $_.path.StartsWith("$stagePath/Gates[0]/") -and $_.name -cin @('Battle Gate', 'Battle Gate (1)') }
}
function Blocking-Gates($view) {
    Gates $view | Where-Object { @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0 }
}

function Assert-StageReward([int]$side, $drops, $inventory, [bool]$eligible) {
    if ($null -eq $inventory.tools -or $null -eq $drops.objects) { throw "Missing inventory or pickup snapshot on side $side." }
    $upgrade = @($drops.objects | Where-Object { $_.active -and $_.pickup.item -ceq 'Dazzle Bind Upgraded' }).Count
    $owned = $inventory.tools -ccontains 'Dazzle Bind Upgraded'
    if (($upgrade + [int]$owned) -ne [int]$eligible) { throw "Unexpected upgrade on side $side (drops=$upgrade, tools=$($inventory.tools))." }
}

function Enter-Stage([int[]]$participants) {
    $approach = @(Read-Party 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 5000; keys = @('Left'); stopWhen = @{ xLte = 85 } },
        @{ ms = 3500; keys = @('Left'); stopWhen = @{ xLte = 85 } }, @{ ms = 300; keys = @() }
    ) } 24 $participants)
    $ready = @(Read-Party 'scene.query' $stageQuery -participants $participants)
    for ($i = 0; $i -lt $participants.Count; $i++) {
        $side = $participants[$i]
        Write-Evidence $side 'east-approach' $approach[$i]
        if ($ready[$i].hero.x -lt 81.4 -or $ready[$i].hero.x -gt 88.3) {
            Write-Evidence $side 'failed-approach' $ready[$i]
            throw "Side $side did not reach the stage between the east gate and first-meet range."
        }
    }
    $trigger = @(Read-Party 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 2000; keys = @('Left'); stopWhen = @{ xLte = 78 } }, @{ ms = 500; keys = @() }
    ) } 15 $participants)
    for ($i = 0; $i -lt $participants.Count; $i++) {
        Write-Evidence $participants[$i] 'first-meet-route' $trigger[$i]
    }
}

function Start-SoloStage {
    Enter-Stage @(0)
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    $initial = $null
    do {
        $view = Call-Side 0 'scene.query' $stageQuery
        $actor = Boss $view
        if ($null -ne $initial -and $actor.health.hp -gt 0 -and $actor.health.hp -lt $initial -and @(Blocking-Gates $view).Count -eq 2) {
            Write-Evidence 0 'solo-hit' $view
            Write-Host "Host hit before guest entered: $initial -> $($actor.health.hp), both gates closed."
            return
        }
        if ($view.dialogue.running -or $view.dialogue.open) {
            $null = Call-Side 0 'input.route' @{scene=$arena;steps=@(@{ms=80;keys=@('Dash')},@{ms=250;keys=@()})}
        } elseif ((Mesh-On $actor) -and $view.hero.canAttack -and !$actor.health.invincible -and @(Blocking-Gates $view).Count -eq 2) {
            if ($null -eq $initial) { $initial = $actor.health.hp }
            $null = Call-Side 0 'legacy' @{target='@combat-attack';argument=$bossPath;slot=1}
        }
        Start-Sleep -Milliseconds 170
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence 0 'solo-failed' $view
    throw 'Host did not start a closed-gate fight and damage Trobbio before late entry.'
}

function Test-TormentedAssist {
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    $seen = [bool[]]::new($profiles.Count)
    $hp = $null
    $hits = 0
    $win = $false
    $observations = [Collections.Generic.List[object]]::new()
    do {
        $pair = @(Read-Party 'scene.query' $stageQuery)
        $actor = Boss $pair[0]
        $state = Control-State $actor
        $health = @(foreach ($view in $pair) { (Boss $view).health.hp })
        $observations.Add(@{state=$state;hp=$health;confirmedHelpers=$hits;
            corpses=@($pair | ForEach-Object { Control-State ($_.objects | Where-Object name -CEQ 'Corpse Tormented Trobbio(Clone)') })
            stages=@($pair | ForEach-Object { Control-State ($_.objects | Where-Object name -CEQ 'Grand Stage Scene') })})
        foreach ($side in $sides) {
            $view = $pair[$side]
            $bossActor = Boss $view
            if ((Mesh-On $bossActor) -and $bossActor.health.hp -gt 0) { $seen[$side]=$true }
            if ($side -in $helpers -and ($view.playerData.encounteredTormentedTrobbio -or $view.wish.accepted -or $view.wish.completed -or $view.playerData.defeatedTormentedTrobbio -or
                @($view.objects | Where-Object { $_.pickup.item -ceq 'Dazzle Bind Upgraded' -and $_.active }).Count)) {
                Write-Evidence $side 'invalid-helper' $view
                throw 'Helper received local quest, defeat or reward.'
            }
        }
        # One helper at a time, with no other attacker until every client saw the drop.
        if ($null -ne $hp -and $health.Count -eq $profiles.Count -and $health[0] -gt 0 -and
            @($health | Where-Object { $_ -ne $health[0] }).Count -eq 0 -and $health[0] -lt $hp) {
            Write-Host "Helper $($helpers[$hits]) hit: $hp -> $($health -join '/')"
            $hits++
            $hp = $null
        }
        if (@($holders | Where-Object { !$pair[$_].wish.completed -or !$pair[$_].playerData.defeatedTormentedTrobbio }).Count -eq 0 -and
            @($pair | Where-Object { (Control-State ($_.objects | Where-Object name -CEQ 'Grand Stage Scene')) -cne 'End Battle' -or
                !$_.hero.canInput -or $_.playerData.disablePause -or @(Blocking-Gates $_).Count -or (Stage-Object $_ 'CamLock Boss').active }).Count -eq 0) {
            # Check every root, including pickups reparented by the native bounce.
            $drops = @(Read-Party 'scene.query' @{components=@('CollectableItemPickup');includeInactive=$false;includePersistent=$true})
            foreach ($side in $sides) {
                Write-Evidence $side 'stage-drops' $drops[$side]
                $inventory = Call-Side $side 'legacy' @{target='@inventory';slot=$side+1}
                Write-Evidence $side 'aftermath-inventory' $inventory
                Assert-StageReward $side $drops[$side] $inventory ($side -in $holders)
            }
            $win=$true
            break
        }
        $speakers = @(foreach ($side in $sides) { if ($pair[$side].dialogue.running -or $pair[$side].dialogue.open) { $side } })
        $menus = @(foreach ($side in $holders) {
            if ($pair[$side].wish.completed -and $pair[$side].wish.blocked -and
                !($pair[$side].objects | Where-Object { $_.pickup.item -ceq 'Dazzle Bind Upgraded' -and $_.active })) { $side }
        })
        if ($menus.Count) {
            foreach ($side in $menus) {
                $null = Call-Side $side 'input.route' @{scene=$arena;steps=@(@{ms=100;keys=@('MenuSubmit','Jump')},@{ms=250;keys=@()})}
            }
        } elseif ($speakers.Count) {
            foreach ($side in $speakers) {
                $null = Call-Side $side 'input.route' @{scene=$arena;steps=@(@{ms=80;keys=@('Dash')},@{ms=250;keys=@()})}
            }
        } elseif ($state -and $state -cnotin @('Init','Wait','State','Take Control','Intro Jet','End Dialogue 1','Start Pause') -and
            $seen -notcontains $false -and $actor.health.hp -gt 0 -and !$actor.health.dead -and !$actor.health.invincible) {
            $side = if ($hits -lt $helpers.Count) { $helpers[$hits] } else { 0 }
            if ($pair[$side].hero.canAttack -and (Mesh-On (Boss $pair[$side]))) {
                if ($hits -lt $helpers.Count -and $null -eq $hp) { $hp=$actor.health.hp }
                $null = Call-Side $side 'legacy' @{target='@combat-attack';argument=$bossPath;slot=$side+1}
            }
        }
        Start-Sleep -Milliseconds 170
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in $sides) { Write-Evidence $side 'tormented-end' $pair[$side] }
    Write-Evidence 0 'tormented-battle' ($observations.ToArray())
    if ($hits -ne $helpers.Count -or !$win -or $seen -contains $false) { throw "Tormented stage: helpers=$helpers visible=$($seen -join '/') helperHits=$hits victory=$win state=$state hp=$($actor.health.hp)" }
    $exits = @(Read-Party 'input.route' @{ scene=$arena; steps=@(
        @{ms=5000;keys=@('Right')}, @{ms=5000;keys=@('Right')}, @{ms=5000;keys=@('Right')}
    ) } 25)
    foreach ($side in $sides) {
        $exit = $exits[$side]
        Write-Evidence $side 'native-exit' $exit
        if ($exit.phase -ne 'entered' -or $exit.scene -ne 'Library_11' -or $exit.gate -ne 'left1') { throw "Side $side failed to walk out of the stage." }
    }
    Write-Host "PASS: Tormented Trobbio helpers=$helpers holders=$holders; all saw each helper's damage, only holders rewarded, all walked out."
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-trobbio' $fixture $false $started -SequentialJoin $true -SkipBuild ([bool]$UsePrebuilt)
    if ($TormentedAssist) {
        $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"quests":{"Tormented Trobbio":"accepted"}}'))
        foreach ($side in $holders) { $null = Call-Side $side 'legacy' @{target='@state';slot=$side+1;payload=$payload} }
    }
    # The first scene member owns simulation. Complete the host transition
    # before moving the guest, so host/guest observations have stable roles.
    $entry = @(foreach ($side in $sides) {
        if ($TormentedAssist -and $HelperFirst -and $side -eq $holders[0]) {
            foreach ($waiting in $helpers) {
                $view = Call-Side $waiting 'scene.query' $stageQuery
                Write-Evidence $waiting 'before-holder' $view
                if ($view.scene -ne $arena -or $view.wish.accepted -or (Boss $view).active -or
                    !($view.objects | Where-Object name -CEQ 'Second_Stage').active) { throw "Unexpected stage before wish holder arrived on side $waiting." }
            }
        }
        $staged = Call-Side $side 'legacy' @{ target = 'Library_11'; argument = 'left1'; slot = $side+1 } 40
        Write-Evidence $side 'staging' $staged
        if ($LateHelper -and $side -eq 1) { Start-SoloStage }
        Call-Side $side 'input.route' @{ scene = 'Library_11'; steps = @(
            @{ ms = 360; keys = @('Right') }, @{ ms = 2500; keys = @('Left') }
        ) } 24
    })
    if ($TormentedAssist) {
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $probes = @(Read-Party 'scene.query' $stageQuery)
            if (!@($probes | Where-Object { !(Boss $_).active }).Count) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
    }
    $before = @(Read-Party 'scene.query' $stageQuery)
    foreach ($side in $sides) {
        Write-Evidence $side 'native-entry' $entry[$side]
        Write-Evidence $side 'before-battle' $before[$side]
        if ($entry[$side].phase -ne 'entered' -or $entry[$side].scene -ne $arena -or $entry[$side].gate -ne 'right2') {
            throw "Side $side did not walk from Library_11/left1 through Library_13/right2. See native-entry.json."
        }
        if ($TormentedAssist) {
            if (!(Boss $before[$side]).active -or $before[$side].wish.accepted -ne ($side -in $holders) -or $before[$side].wish.completed -or
                $before[$side].playerData.defeatedTormentedTrobbio -or @(Gates $before[$side]).Count -ne 2 -or
                ($before[$side].objects | Where-Object name -CEQ 'Second_Stage').active -or
                !($before[$side].objects | Where-Object name -CEQ 'Third_Stage_refight').active) { throw "Side $side did not enter the correct Act 3 stage." }
            continue
        }
        if ($before[$side].playerData.encounteredTrobbio -or $before[$side].playerData.defeatedTrobbio -or
            @(Gates $before[$side]).Count -ne 2 -or @(Blocking-Gates $before[$side]).Count -ne 0 -or
            (Stage-Object $before[$side] 'Collectable Item Pickup').active) {
            throw "Side $side did not load fresh Act 2 Trobbio with open gates and the reward hidden."
        }
    }
    foreach ($side in $sides) {
        $inventory = Call-Side $side 'legacy' @{ target = '@combat'; slot = $side+1 }
        Write-Evidence $side 'combat-authority' $inventory
        $actor = $inventory.worldObjects | Where-Object { $_.prefab -ceq $(if ($TormentedAssist) { 'Tormented Trobbio' } else { 'Trobbio' }) -and $_.active } | Select-Object -First 1
        if (!$actor -or !$actor.ready -or $actor.authority -ne ($side -eq 0)) {
            throw "Side $side did not have the expected Trobbio authority. See combat-authority.json."
        }
    }
    if ($LateHelper) { Enter-Stage @(1) } else { Enter-Stage $sides }

    if ($TormentedAssist) { Test-TormentedAssist; return }

    # DialogueBox uses InputHandler.WasSkipButtonPressed, which includes Dash.
    $intro = [Collections.Generic.List[object]]::new()
    $sawFirstDialogue = $false
    $opening = @('Init', 'State', 'Wait', 'Wait Refight', 'Take Control', 'Intro Jet', 'Convo 1', 'End Dialogue', 'Start Pause')
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    $startedFight = $false
    $lightsMoved = @($false, $false)
    $jetStarted = @($false, $false)
    $jetCleared = @($false, $false)
    $scanAngles = @(@{}, @{})
    do {
        $pair = @(Read-Party 'scene.query' $stageQuery)
        $intro.Add($pair)
        for ($side = 0; $side -lt 2; $side++) {
            $view = $pair[$side]
            foreach ($lampName in @('Spotlight L','Spotlight R')) {
                $lamp = Stage-Object $view $lampName
                $scan = ($lamp.fsms | Where-Object name -CEQ 'FSM').state -cin @('Scan L','Scan R')
                if (!$scan) { continue }
                if (!$scanAngles[$side].ContainsKey($lampName)) { $scanAngles[$side][$lampName] = [double]$lamp.rotationZ }
                $difference = [Math]::Abs([double]$lamp.rotationZ - $scanAngles[$side][$lampName])
                if ([Math]::Min($difference, 360 - $difference) -gt 2) { $lightsMoved[$side] = $true }
            }
            $jets = @($view.objects | Where-Object { $_.path.StartsWith("$stagePath/Steam Jets[0]/") -and $_.particles })
            if ($jets.particles.emitting -contains $true) { $jetStarted[$side] = $true }
        }
        $trobbio = Boss $pair[0]
        $state = Control-State $trobbio
        if ($state -ceq 'Convo 1') { $sawFirstDialogue = $true }
        $startedFight = $sawFirstDialogue -and $pair[0].playerData.encounteredTrobbio -and $pair[0].hero.canInput -and
            $state -cnotin $opening -and (Mesh-On $trobbio) -and @(Blocking-Gates $pair[0]).Count -eq 2
        if ($startedFight) { break }
        $dialogueClients = @(for ($side = 0; $side -lt 2; $side++) {
            if ((Control-State (Boss $pair[$side])) -ceq 'Convo 1') {
                @{ RunData = $roomCase.Runs[$side].Data; Method = 'input.route'; TimeoutSeconds = 10; Params = @{ scene = $arena; steps = @(
                    @{ ms = 80; keys = @('Dash') }, @{ ms = 250; keys = @() },
                    @{ ms = 80; keys = @('Dash') }, @{ ms = 250; keys = @() }
                ) } }
            }
        })
        if ($dialogueClients.Count) { $null = Invoke-RoomRpcParallel $dialogueClients }
        else { Start-Sleep -Milliseconds 170 }
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence 0 'first-meet' ($intro.ToArray())
    if (!$startedFight) { throw "Host did not reach the first Trobbio fight after native speech (state=$state, sawDialogue=$sawFirstDialogue)." }
    Write-Host 'Host entered the native first Trobbio fight after dialogue. Sampling both clients through the battle.'

    $samples = [Collections.Generic.List[object]]::new()
    $attacks = [Collections.Generic.List[object]]::new()
    $locked = @($false, $false)
    $bossShown = @($false, $false)
    $finale = @($false, $false)
    $done = @($false, $false)
    $reward = @($false, $false)
    $null = Read-Party 'debug.motion' @{ seconds = 25; path = $bossPath }
    if ($MotionOnly) {
        Start-Sleep -Seconds 25
        $traces = @(Read-Party 'debug.motion' @{ stop = $true })
        for ($side = 0; $side -lt 2; $side++) {
            if (!$traces[$side].path) { throw "Side $side did not return a motion trace." }
            $tracePath = Join-Path $roomCase.CaseDirs[$side] 'trobbio-motion.json'
            Copy-Item -LiteralPath $traces[$side].path -Destination $tracePath
            $trace = Get-Content -LiteralPath $tracePath -Raw | ConvertFrom-Json
            $tornadoFrames = @($trace.rows | Where-Object { $_[9] -ceq 'Tornado' }).Count
            Write-Host "Side $side recorded $tornadoFrames Tornado frames. Evidence: $tracePath"
            if ($tornadoFrames -lt 30) { throw "Side $side did not record enough Tornado frames." }
        }
        return
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(115)
    do {
        $pair = @(Read-Party 'scene.query' $stageQuery)
        $samples.Add($pair)
        for ($side = 0; $side -lt 2; $side++) {
            $view = $pair[$side]
            $actor = Boss $view
            $jets = @($view.objects | Where-Object { $_.path.StartsWith("$stagePath/Steam Jets[0]/") -and $_.particles })
            if ($jets.Count -gt 0 -and $jets.particles.emitting -notcontains $true -and
                @($jets | Where-Object { $_.particles.count -gt 0 }).Count -eq 0) { $jetCleared[$side] = $jetStarted[$side] }
            $pickup = Stage-Object $view 'Collectable Item Pickup'
            if ($pickup.active -and $pickup.pickup.item -eq 'Dazzle Bind') { $reward[$side] = $true }
            $opens = @(Gates $view).Count -eq 2 -and @(Blocking-Gates $view).Count -eq 0
            if (!$view.playerData.defeatedTrobbio) {
                if (@(Blocking-Gates $view).Count -eq 2) { $locked[$side] = $true }
                if ((Mesh-On $actor) -and $actor.spriteAnimation.clip -and $actor.health.hp -gt 0) { $bossShown[$side] = $true }
            }
            if ((Mesh-On $actor) -and $actor.spriteAnimation.clip -like 'Death Pose*') { $finale[$side] = $true }
            $done[$side] = $view.playerData.defeatedTrobbio -and $view.hero.canInput -and !$view.playerData.disablePause -and $opens -and
                !$((Stage-Object $view 'CamLock Boss').active) -and !$((Stage-Object $view 'Tornado Damager').active)
        }
        if ($done -notcontains $false -and (Control-State (Boss $pair[0])) -cin @('Faked Death', 'Fanning')) { break }
        $hostActor = Boss $pair[0]
        if (!$pair[0].playerData.defeatedTrobbio -and $pair[0].hero.canAttack -and (Mesh-On $hostActor) -and
            $hostActor.health.hp -gt 0 -and !$hostActor.health.dead -and !$hostActor.health.invincible) {
            $strike = Call-Side 0 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = 1 }
            $attacks.Add(@{ ts = $pair[0].ts; hp = $hostActor.health.hp; state = (Control-State $hostActor); result = $strike })
        }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    $traces = @(Read-Party 'debug.motion' @{ stop = $true })
    for ($side = 0; $side -lt 2; $side++) {
        if ($traces[$side].path) { Copy-Item -LiteralPath $traces[$side].path -Destination (Join-Path $roomCase.CaseDirs[$side] 'trobbio-motion.json') }
        $inventory = Call-Side $side 'legacy' @{ target = '@inventory'; slot = $side+1 }
        Write-Evidence $side 'aftermath-inventory' $inventory
        $reward[$side] = $reward[$side] -or $inventory.tools -ccontains 'Dazzle Bind'
    }
    Write-Host "Trobbio presentation. Spotlight sweep=$($lightsMoved -join '/'), steam started=$($jetStarted -join '/'), steam cleared=$($jetCleared -join '/'), Dazzle Bind=$($reward -join '/')."
    Write-Evidence 0 'fight-and-finale' ($samples.ToArray())
    Write-Evidence 0 'needle-attacks' ($attacks.ToArray())
    for ($side = 0; $side -lt 2; $side++) { Write-Evidence $side 'aftermath' $pair[$side] }
    Write-Host "Trobbio result. Locked gates=$($locked -join '/'), visible boss=$($bossShown -join '/'), finale=$($finale -join '/'), aftermath and reopened gates=$($done -join '/')."
    if (!(($pair[0].playerData.defeatedTrobbio) -and (Control-State (Boss $pair[0])) -cin @('Faked Death', 'Fanning'))) {
        throw 'Host did not finish the authored death show. See fight-and-finale.json.'
    }

    $fanning = @($false, $false)
    $exitOk = @($false, $false)
    for ($side = 0; $side -lt 2; $side++) {
        if ($pair[$side].scene -ne $arena) { continue }
        try {
            $walkOff = Call-Side $side 'input.route' @{ scene = $arena; steps = @(
                @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 100 } },
                @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 100 } }, @{ ms = 600; keys = @() }
            ) } 20
            $afterWalk = Call-Side $side 'scene.query' $stageQuery
            Write-Evidence $side 'walk-past-east-gate' $walkOff
            Write-Evidence $side 'walk-off-aftermath' $afterWalk
            $fanning[$side] = $afterWalk.hero.x -gt 99 -and (Stage-Object $afterWalk 'Fake Death Sprite').active
            $exit = Call-Side $side 'input.route' @{ scene = $arena; steps = @(
                @{ ms = 5000; keys = @('Right') }, @{ ms = 5000; keys = @('Right') }
            ) } 24
            Write-Evidence $side 'native-exit' $exit
            $exitOk[$side] = $exit.phase -eq 'entered' -and $exit.scene -eq 'Library_11' -and $exit.gate -eq 'left1'
        } catch {
            Write-Evidence $side 'native-exit-error' $_.Exception.Message
        }
    }
    if ($locked -contains $false -or $bossShown -contains $false -or $finale -contains $false -or
        $done -contains $false -or $reward -contains $false -or $lightsMoved -contains $false -or $jetCleared -contains $false -or $fanning -contains $false -or $exitOk -contains $false) {
        throw "Trobbio acceptance failed. Locked=$($locked -join '/'), visible=$($bossShown -join '/'), finale=$($finale -join '/'), settlement=$($done -join '/'), fake-death sprite=$($fanning -join '/'), exits=$($exitOk -join '/')."
    }
    Write-Host 'Both clients watched Trobbio finish, saw the stage reward and fake-death sprite, and walked back to Library_11/left1.'
} finally {
    Stop-RoomTestClients $started
}
