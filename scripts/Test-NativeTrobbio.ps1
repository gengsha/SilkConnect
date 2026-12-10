[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28563,
    [switch]$UsePrebuilt,
    [switch]$MotionOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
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

function Call-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 12) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Write-Evidence([int]$side, [string]$name, $data) {
    $file = Join-Path $roomCase.CaseDirs[$side] "$name.json"
    [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject $data -Depth 18))
}

function Read-Pair([string]$method, [hashtable]$parameters, [int]$timeout = 12) {
    Invoke-RoomRpcParallel @(for ($side = 0; $side -lt 2; $side++) {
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

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-trobbio' $fixture $false $started -SequentialJoin $true -SkipBuild ([bool]$UsePrebuilt)
    # The first scene member owns simulation. Complete the host transition
    # before moving the guest, so host/guest observations have stable roles.
    $entry = @(for ($side = 0; $side -lt 2; $side++) {
        $staged = Call-Side $side 'legacy' @{ target = 'Library_11'; argument = 'left1'; slot = $side+1 } 40
        Write-Evidence $side 'staging' $staged
        Call-Side $side 'input.route' @{ scene = 'Library_11'; steps = @(
            @{ ms = 360; keys = @('Right') }, @{ ms = 2500; keys = @('Left') }
        ) } 24
    })
    $before = @(Read-Pair 'scene.query' $stageQuery)
    for ($side = 0; $side -lt 2; $side++) {
        Write-Evidence $side 'native-entry' $entry[$side]
        Write-Evidence $side 'before-battle' $before[$side]
        if ($entry[$side].phase -ne 'entered' -or $entry[$side].scene -ne $arena -or $entry[$side].gate -ne 'right2') {
            throw "Side $side did not walk from Library_11/left1 through Library_13/right2. See native-entry.json."
        }
        if ($before[$side].playerData.encounteredTrobbio -or $before[$side].playerData.defeatedTrobbio -or
            @(Gates $before[$side]).Count -ne 2 -or @(Blocking-Gates $before[$side]).Count -ne 0 -or
            (Stage-Object $before[$side] 'Collectable Item Pickup').active) {
            throw "Side $side did not load fresh Act 2 Trobbio with open gates and the reward hidden."
        }
    }
    for ($side = 0; $side -lt 2; $side++) {
        $inventory = Call-Side $side 'legacy' @{ target = '@combat'; slot = $side+1 }
        Write-Evidence $side 'combat-authority' $inventory
        $actor = $inventory.worldObjects | Where-Object { $_.prefab -ceq 'Trobbio' -and $_.active } | Select-Object -First 1
        if (!$actor -or !$actor.ready -or $actor.authority -ne ($side -eq 0)) {
            throw "Side $side did not have the expected Trobbio authority. See combat-authority.json."
        }
    }
    $approach = @(Read-Pair 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 5000; keys = @('Left'); stopWhen = @{ xLte = 85 } },
        @{ ms = 3500; keys = @('Left'); stopWhen = @{ xLte = 85 } }, @{ ms = 300; keys = @() }
    ) } 24)
    $ready = @(Read-Pair 'scene.query' $stageQuery)
    for ($side = 0; $side -lt 2; $side++) {
        Write-Evidence $side 'east-approach' $approach[$side]
        if ($ready[$side].hero.x -lt 81.4 -or $ready[$side].hero.x -gt 88.3) {
            Write-Evidence $side 'failed-approach' $ready[$side]
            throw "Side $side did not reach the stage between the east gate and first-meet range."
        }
    }
    $trigger = @(Read-Pair 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 2000; keys = @('Left'); stopWhen = @{ xLte = 78 } }, @{ ms = 500; keys = @() }
    ) } 15)
    for ($side = 0; $side -lt 2; $side++) { Write-Evidence $side 'first-meet-route' $trigger[$side] }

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
        $pair = @(Read-Pair 'scene.query' $stageQuery)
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
    $null = Read-Pair 'debug.motion' @{ seconds = 25; path = $bossPath }
    if ($MotionOnly) {
        Start-Sleep -Seconds 25
        $traces = @(Read-Pair 'debug.motion' @{ stop = $true })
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
        $pair = @(Read-Pair 'scene.query' $stageQuery)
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
    $traces = @(Read-Pair 'debug.motion' @{ stop = $true })
    for ($side = 0; $side -lt 2; $side++) {
        if ($traces[$side].path) { Copy-Item -LiteralPath $traces[$side].path -Destination (Join-Path $roomCase.CaseDirs[$side] 'trobbio-motion.json') }
        $inventory = Call-Side $side 'legacy' @{ target = '@inventory'; slot = $side+1 }
        Write-Evidence $side 'aftermath-inventory' $inventory
        $reward[$side] = $reward[$side] -or $inventory.toolClaims -ccontains 'ToolDazzleBind'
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
