[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024, 65535)][int]$Port = 28571,
    [string]$GamePath,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Bay_Treasure_Island'
$bossPath = 'Boss Scene Control[0]/Boss Scene[0]/Bay Pirate Boss[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    playerFlags = @{
        UnlockedBaySubmersible = $true
        BaySubmersibleDidFirstTravel = $true
        completedMemory_seafarer = $true
        defeatedBayTownAssault = $true
        bayPirateBossFinalEncountered = $false
        upgradedSeafarerCrest = $false
    }
}
$query = @{
    nameRegex = '^(Bay Pirate Boss|Final Intro NPC|Final Defeat NPC|Crest Get Shrine|Crest Get Shrine Return|Boss Scene|Return Scene|UI Msg Crest Evolve(?:\(Clone\))?)$'
    includeInactive = $true
    includePersistent = $true
    includeDialogue = $true
    playerDataFields = @('bayPirateBossFinalEncountered', 'upgradedSeafarerCrest', 'CurrentCrestID')
    limit = 16
}

function Call-Side([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 12) {
    Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout
}
function Save-Side([int]$Side, [string]$Name, $Value) {
    $Value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Name.json")
}
function Read-Arena([int]$Side) { (Call-Side $Side 'scene.query' $query).data }
function Find-Object($View, [string]$Name) {
    $View.objects | Where-Object { $_.active -and $_.name -ceq $Name } | Select-Object -First 1
}
function Read-Boss($View) { $View.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1 }
function Find-Log([int]$Side, [string]$Pattern) {
    $log = $roomCase.Runs[$Side].Data.liveBepInExLog
    Select-String -LiteralPath $log -Pattern $Pattern | Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$log] }
}
function Wait-Arena([int]$Side, [string]$Label, [scriptblock]$When, [int]$Seconds = 18) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $view = Read-Arena $Side
        if (& $When $view) { Save-Side $Side $Label $view; return $view }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side $Side "timeout-$Label" $view
    throw "Side $Side timed out at $Label, scene=$($view.scene), hero=$($view.hero.x),$($view.hero.y)."
}
function Send-Input([int]$Side, [string]$Label, [object[]]$Steps, [int]$Timeout = 16) {
    $route = Call-Side $Side 'input.route' @{ scene = $scene; steps = $Steps } $Timeout
    Save-Side $Side $Label $route
    if ($route.status -cne 'inputRoute') { throw "Side $Side input failed at $Label." }
}
function Confirm-Pulses {
    for ($press = 0; $press -lt 12; $press++) {
        @{ ms = 160; keys = @('QuickCast') }
        @{ ms = 260; keys = @() }
    }
}
function Finish-Dialogue([int]$Side, [string]$Label) {
    for ($cycle = 1; $cycle -le 6; $cycle++) {
        Send-Input $Side "$Label-$cycle" @(Confirm-Pulses)
        $view = Read-Arena $Side
        Save-Side $Side "$Label-state-$cycle" $view
        if (!$view.dialogue.running -and !$view.dialogue.open) { return }
    }
    throw "Side $Side did not finish the dialogue at $Label."
}
function Walk-To([int]$Side, [string]$Label, [double]$X, $View) {
    if ([Math]::Abs($View.hero.x - $X) -lt 0.6) { return }
    $key = if ($View.hero.x -lt $X) { 'Right' } else { 'Left' }
    $stop = if ($key -ceq 'Right') { @{ xGte = $X } } else { @{ xLte = $X } }
    Send-Input $Side $Label @(@{ ms = 5000; keys = @($key); stopWhen = $stop })
}
function Test-Vulnerable($Boss) {
    $Boss -and $Boss.active -and $Boss.health.hp -gt 0 -and !$Boss.health.dead -and
        !$Boss.health.invincible -and @($Boss.colliders | Where-Object active).Count -gt 0
}

function Test-FlareVolley {
    $specs = @(foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'legacy'; Params = @{ target = '@combat'; slot = $side + 1 }; TimeoutSeconds = 5 }
    })
    $hazards = @('Pirate_Flare', 'Pirate Cannonball FlareDrop')
    $hostEntities = @{}
    $guestEntities = @{}
    $guestY = @{}
    $falling = @{}
    $guestRendering = @{ includeInactive = $false; includePersistent = $true; includeRenderers = $true; limit = 64
        nameRegex = '^(Pirate_Flare_0000_core|Pirate Cannonball FlareDrop(?:\(Clone\))?)$' }
    $sawRendered = $false
    $trace = [Collections.Generic.List[object]]::new()
    $deadline = [DateTime]::UtcNow.AddSeconds(38)
    try {
        do {
            $pair = @(Invoke-RoomRpcParallel $specs)
            $hostActors = @($pair[0].data.worldObjects | Where-Object { $_.encounter -eq 503 -and $_.authority -and $_.active -and $_.prefab -cin $hazards })
            $guestActors = @($pair[1].data.worldObjects | Where-Object { $_.encounter -eq 503 -and !$_.authority -and $_.frozen -and $_.active -and $_.replicaInstance -ne 0 -and $_.prefab -cin $hazards })
            foreach ($actor in $hostActors) { $hostEntities["$($actor.entity)/$($actor.lifecycle)"] = $actor.prefab }
            foreach ($actor in $guestActors) {
                $id = "$($actor.entity)/$($actor.lifecycle)"
                $guestEntities[$id] = $actor.prefab
                if ($actor.prefab -ceq $hazards[1] -and $actor.samples -gt 0) {
                    if ($guestY.ContainsKey($id) -and ($guestY[$id] - $actor.y) -gt 0.75) { $falling[$id] = $true }
                    $guestY[$id] = $actor.y
                }
            }
            if ($hostActors.Count -or $guestActors.Count) {
                $trace.Add(@{ time = [DateTime]::UtcNow.ToString('o'); host = $hostActors; guest = $guestActors })
            }
            $sharedFlares = @($guestEntities.Keys | Where-Object { $guestEntities[$_] -ceq $hazards[0] -and $hostEntities[$_] -ceq $hazards[0] })
            $sharedDrops = @($guestEntities.Keys | Where-Object { $guestEntities[$_] -ceq $hazards[1] -and $hostEntities[$_] -ceq $hazards[1] })
            if (!$sawRendered -and ($guestActors.prefab -ccontains $hazards[0]) -and ($guestActors.prefab -ccontains $hazards[1])) {
                $view = (Call-Side 1 'scene.query' $guestRendering).data
                $glows = @($view.objects | Where-Object { $_.name -ceq 'Pirate_Flare_0000_core' -and
                    @($_.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff -and $_.isVisible -and $_.spriteAlpha -ge 0.1 }).Count })
                $shells = @($view.objects | Where-Object { $_.name -clike 'Pirate Cannonball FlareDrop*' -and
                    @($_.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff -and $_.isVisible }).Count })
                if ($glows.Count -and $shells.Count) {
                    Save-Side 1 'flare-volley-rendering' $view
                    $sawRendered = $true
                    try {
                        $shot = Call-Side 1 'screenshot' @{} 5
                        if ($shot.reply -match 'path="([^"]+)"' -and (Test-Path -LiteralPath $Matches[1] -PathType Leaf)) {
                            Copy-Item -LiteralPath $Matches[1] -Destination (Join-Path $roomCase.CaseDirs[1] 'flare-volley.png')
                        }
                    } catch { Write-Warning "Guest flare screenshot unavailable: $($_.Exception.Message)" }
                }
            }
            if ($sawRendered -and $sharedFlares.Count -ge 3 -and $sharedDrops.Count -ge 3 -and @($sharedDrops | Where-Object { $falling.ContainsKey($_) }).Count) {
                Save-Side 1 'flare-volley-matches' @{ flares = $sharedFlares; cannonballs = $sharedDrops; descending = @($falling.Keys) }
                return
            }
            Start-Sleep -Milliseconds 65
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Blueblood flare volley was incomplete on the guest: matched $($sharedFlares.Count) flares and $($sharedDrops.Count) drops, descending replicas $($falling.Count), visible glow and shell $sawRendered, host actors $($hostEntities.Count)."
    } finally {
        Save-Side 1 'flare-volley-trace' $trace.ToArray()
    }
}

$oldGamePath = $env:SILKSONG_PATH
try {
    if ($GamePath) { $env:SILKSONG_PATH = (Resolve-Path -LiteralPath $GamePath).Path }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-blueblood' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256) evidence=$($roomCase.CaseDirs[$side])"
        # Start the native transition at the same entry gate used by the galleon escape.
        $arrival = Call-Side $side 'legacy' @{ target = $scene; argument = 'door_arrive'; slot = $side + 1 } 50
        Save-Side $side 'native-entry' $arrival
        if ($arrival.status -cne 'arrived' -or $arrival.reply -cnotmatch 'actualScene="Bay_Treasure_Island" actualGate="door_arrive"') {
            throw "Side $side did not enter the island through door_arrive."
        }
        $ready = (Call-Side $side 'wait.until' @{
            scene = $scene; connected = $true; roomReady = $true; heroCanInput = $true; timeoutMs = 15000
        } 20).data
        $fresh = Read-Arena $side
        Save-Side $side 'before-fight' $fresh
        if (!$ready.matched -or $fresh.playerData.bayPirateBossFinalEncountered -or $fresh.playerData.upgradedSeafarerCrest -or !(Read-Boss $fresh).active) {
            throw "Side $side is not ready for a fresh final encounter."
        }
    }

    $triggers = @(foreach ($side in 0, 1) {
        $approach = Call-Side $side 'legacy' @{ target = '@combat-approach-blueblood'; slot = $side + 1 }
        Save-Side $side 'clifftop-placement' $approach
        if ($approach.status -cne 'combatApproach' -or $null -eq $approach.data.triggerWestX) {
            throw "Side $side could not stage west of the introduction."
        }
        $placement = $approach.data
        $null = Wait-Arena $side 'ready-outside-intro' {
            param($v) $v.hero.onGround -and $v.hero.canInput -and $v.hero.x -lt ($placement.triggerWestX - 1) -and
                [Math]::Abs($v.hero.x - $placement.x) -le 0.5 -and !$v.playerData.bayPirateBossFinalEncountered
        } 8
        $placement.triggerWestX
    })
    foreach ($side in 0, 1) {
        Walk-To $side 'walk-to-intro' ($triggers[$side] + 2) (Read-Arena $side)
        $null = Wait-Arena $side 'native-intro' { param($v) $v.dialogue.running }
    }
    Finish-Dialogue 0 'advance-native-intro'
    $null = Wait-Arena 0 'host-fighting' { param($v) $v.playerData.bayPirateBossFinalEncountered -and (Test-Vulnerable (Read-Boss $v)) }
    $null = Wait-Arena 1 'guest-fighting' { param($v) $v.playerData.bayPirateBossFinalEncountered -and $v.hero.canAttack -and (Test-Vulnerable (Read-Boss $v)) }
    $start = @(Find-Log 0 '\[native-boss\] native-entry .* id=503 state=Final Roar\b')
    $binding = @(Find-Log 1 '\[world-combat\] bind .* encounter=503 attempt=[1-9][0-9]* ')
    Save-Side 0 'authority-start' @($start.Line)
    Save-Side 1 'replica-bind' @($binding.Line)
    $guestIntro = @(Find-Log 1 '\[native-boss\] shared-intro-closed .* id=503 attempt=[1-9][0-9]*\b')
    Save-Side 1 'shared-intro-closed' @($guestIntro.Line)
    if (!$guestIntro.Count) { throw 'The guest did not complete the interrupted native introduction.' }
    if (!$start.Count -or !$binding.Count) { throw 'The native Final Roar or guest combat binding is missing.' }

    Walk-To 0 'walk-host-into-phase-three-arena' 288 (Read-Arena 0)
    $deadline = [DateTime]::UtcNow.AddSeconds(165)
    $volleyVerified = $false
    $nextAttack = [DateTime]::UtcNow
    $strikes = [Collections.Generic.List[object]]::new()
    try {
        do {
            $authority = Read-Arena 0
            $guest = Read-Arena 1
            if (Find-Object $authority 'Final Defeat NPC') { break }
            $hp = (Read-Boss $authority).health.hp
            if (!$volleyVerified -and $hp -gt 0 -and $hp -lt 800) {
                Test-FlareVolley
                $volleyVerified = $true
            }
            if ($guest.hero.canAttack -and (Test-Vulnerable (Read-Boss $authority)) -and
                (Test-Vulnerable (Read-Boss $guest)) -and [DateTime]::UtcNow -ge $nextAttack) {
                $hit = Call-Side 1 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = 2 }
                $strikes.Add(@{ beforeHp = (Read-Boss $authority).health.hp; reply = $hit.reply })
                $nextAttack = [DateTime]::UtcNow.AddMilliseconds(650)
            }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
    } finally {
        Save-Side 1 'guest-needle-inputs' $strikes.ToArray()
    }
    if (!$volleyVerified) { throw 'The native phase-three flare volley never passed validation.' }
    $lethal = @(Find-Log 0 'enemy="Boss Scene Control\[0\]/Boss Scene\[0\]/Bay Pirate Boss\[0\]".*source="SilkConnect forwarded native hit\[0\]".*attack=Nail.*(?:hpAfter=-?0\b|hpAfter=-\d+\b|dead=True\b)')
    Save-Side 0 'guest-lethal-hit' @($lethal.Line)
    if ($lethal.Count -ne 1) { throw "Expected one authoritative guest lethal needle hit, found $($lethal.Count)." }

    $completion = @(Find-Log 0 '\[encounter\] publish .* phase=Completed .* hp=0 encounter=503\b')
    Save-Side 0 'authority-completed' @($completion.Line)
    if ($completion.Count -ne 1) { throw "Expected one completed Blueblood attempt, found $($completion.Count)." }

    foreach ($side in 0, 1) {
        if ($side -eq 1) {
            $null = Wait-Arena 1 'crest-received-before-local-shrine' {
                param($v) !$v.playerData.upgradedSeafarerCrest -and @(Find-Log 1 '\[progress\] received id=CrestSeafarerUpgrade\b').Count -gt 0
            }
            Save-Side 1 'crest-room-receipt' @((Find-Log 1 '\[progress\] received id=CrestSeafarerUpgrade\b').Line)
        }
        $defeat = Wait-Arena $side 'native-final-defeat' { param($v) (Find-Object $v 'Final Defeat NPC') -and !(Test-Vulnerable (Read-Boss $v)) }
        $npc = Find-Object $defeat 'Final Defeat NPC'
        Walk-To $side 'walk-to-defeat-npc' ($npc.x - 0.7) $defeat
        Send-Input $side 'interact-with-defeat-npc' @(@{ ms = 220; keys = @('Up') })
        $null = Wait-Arena $side 'native-outro-dialogue' { param($v) $v.dialogue.running }
        Finish-Dialogue $side 'advance-native-outro'
        $outro = Wait-Arena $side 'native-shrine-open' { param($v) !$v.dialogue.running -and (Find-Object $v 'Crest Get Shrine') }
        $shrine = Find-Object $outro 'Crest Get Shrine'
        Walk-To $side 'walk-to-upgrade-shrine' ($shrine.x - 0.4) $outro
        Send-Input $side 'interact-with-upgrade-shrine' @(@{ ms = 220; keys = @('Up') })
        # The upgrade shrine initializes Binds to three and decreases it once per native Bind.
        $bindStates = @('Can Bind', 'Rebind Ready', 'Rebind Ready')
        for ($index = 0; $index -lt $bindStates.Count; $index++) {
            $state = $bindStates[$index]
            $press = $index + 1
            $bindReady = (Call-Side $side 'wait.until' @{
                fsm = @{ path = $shrine.path; fsmName = 'Control'; state = $state }; timeoutMs = 12000
            } 16).data
            Save-Side $side "shrine-before-bind-$press" $bindReady
            if (!$bindReady.matched) { throw "Side $side did not reach shrine state $state before Bind $press." }
            Send-Input $side "bind-$press" @(@{ ms = 1200; keys = @('Cast') }, @{ ms = 150; keys = @() })
        }
        $null = Wait-Arena $side 'native-crest-upgrade-message' {
            param($v)
            $currentShrine = Find-Object $v 'Crest Get Shrine'
            $message = $v.objects | Where-Object { $_.active -and $_.name -clike 'UI Msg Crest Evolve*' } | Select-Object -First 1
            $v.playerData.upgradedSeafarerCrest -and $currentShrine -and
                ($currentShrine.fsms | Where-Object name -CEQ 'Control').state -ceq 'Crest Upgrade Msg' -and
                ($message.fsms | Where-Object name -CEQ 'Msg Control').state -ceq 'Detect'
        } 30
        Send-Input $side 'confirm-crest-upgrade' @(Confirm-Pulses)
        $returned = Wait-Arena $side 'native-shrine-return' {
            param($v) $v.scene -ceq $scene -and $v.visit -gt $defeat.visit -and $v.hero.entryGate -ceq 'door_memoryEnd'
        } 40
        $roomReady = (Call-Side $side 'wait.until' @{
            scene = $scene; visitGt = $defeat.visit; connected = $true; roomReady = $true; heroCanInput = $true; timeoutMs = 15000
        } 20).data
        Save-Side $side 'room-ready-after-shrine' $roomReady
        if (!$roomReady.matched) { throw "Side $side did not rejoin the room after leaving the shrine." }
        $null = Wait-Arena $side 'settled' {
            param($v) $v.scene -ceq $scene -and $v.visit -eq $returned.visit -and $v.hero.entryGate -ceq 'door_memoryEnd' -and
                $v.playerData.upgradedSeafarerCrest -and $v.playerData.CurrentCrestID -ceq 'Seafarer_v2' -and $v.hero.canInput -and !$v.hero.controlRelinquished -and
                !$v.dialogue.running -and !$v.dialogue.open -and (Find-Object $v 'Return Scene') -and
                !(Find-Object $v 'Boss Scene') -and !(Read-Boss $v).active -and !(Find-Object $v 'Final Defeat NPC')
        }
        $replay = @(Find-Log $side "\[native-boss\] (?:bound|native-entry|continued) visit=$($returned.visit) id=503\b")
        if ($replay.Count) { throw "Side $side replayed the encounter on the upgraded visit: $($replay[0].Line)" }
    }
    Write-Host 'PASS: native Treasure Island entry, Blueblood Final Roar, replicated phase-three flare volley, guest lethal needle hit, both native outros and Seafarer upgrades.'
} catch {
    if ($roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' (Read-Arena $side) } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    $env:SILKSONG_PATH = $oldGamePath
    Stop-RoomTestClients $started
}
