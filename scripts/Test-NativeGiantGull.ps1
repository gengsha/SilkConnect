[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024, 65535)][int]$Port = 28570,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Bay_Island_Pillars'
$gate = 'bot_sub'
$bossPath = 'Boss Scene[0]/Bay Gull Huge[0]'
$rewardItem = 'Giant Gull Remains'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    crest = @{ id = 'Hunter' }
    playerFlags = @{
        bayHugeGullChasedFromTavern = $true
        defeatedBayGull = $false
        collectedGiantGullRemains = $false
    }
}
$arenaQuery = @{
    nameRegex = '^(Bay Gull Huge|Corpse Bay Gull Huge.*|Collectable Item Pickup Feather.*)$'
    includeInactive = $true
    includeRenderers = $true
    playerDataFields = @('defeatedBayGull', 'collectedGiantGullRemains')
    limit = 24
}

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout
}

function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}

function Read-Arena([int]$Side) {
    (Call-Side $Side 'scene.query' $arenaQuery).data
}

function Read-Pair {
    $requests = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'scene.query'; Params = $arenaQuery; TimeoutSeconds = 15 }
    }
    Invoke-RoomRpcParallel $requests | ForEach-Object data
}

function Read-Gull($Snapshot) {
    $Snapshot.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1
}

function Read-Remains($Snapshot) {
    $Snapshot.objects | Where-Object {
        $_.active -and $_.pickup.item -ceq $rewardItem -and $_.pickup.ready -and !$_.pickup.consumed
    }
}

function Test-Hurtbox($Gull) {
    $Gull -and $Gull.active -and $Gull.health.hp -gt 0 -and !$Gull.health.dead -and
        @($Gull.colliders | Where-Object active).Count -gt 0
}

function Strike-Gull([int]$Side) {
    # The existing probe moves Hornet within this room and invokes the actual needle attack.
    Call-Side $Side 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = $Side + 1 }
}

function Get-CaseLog([int]$Side, [string]$Pattern) {
    $log = $roomCase.Runs[$Side].Data.liveBepInExLog
    Select-String -LiteralPath $log -Pattern $Pattern | Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$log] }
}

$poses = [Collections.Generic.List[object]]::new()
$attacks = [Collections.Generic.List[object]]::new()
$deathSeen = @($false, $false)
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-giant-gull' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        if ($run.gameVersion -cne '1.1.33339' -or [string]$run.steamBuild -cne '27278562') { throw 'DLC runtime identity mismatch.' }
    }
    # Both saves enter through the native submarine gate. Stage the host before bringing the guest in.
    foreach ($side in 0, 1) {
        $arrival = Call-Side $side 'legacy' @{ target = $scene; argument = $gate; slot = $side + 1 } 40
        Save-Side $side 'native-entry' $arrival
        if ($arrival.reply -cnotmatch ('status=arrived actualScene="{0}" actualGate="{1}"' -f $scene, $gate)) {
            throw "Side $side did not arrive through $scene/$gate."
        }
        $ready = (Call-Side $side 'wait.until' @{
            scene = $scene; connected = $true; roomReady = $true; ready = $true; timeoutMs = 8000
        } 12).data
        $before = Read-Arena $side
        Save-Side $side 'before-fight' $before
        if (!$ready.matched -or $before.playerData.defeatedBayGull -or $before.playerData.collectedGiantGullRemains -or
            (Read-Gull $before).health.hp -le 0 -or @(Read-Remains $before).Count) {
            throw "Side $side did not reach a fresh, unclaimed Gull encounter."
        }

        if ($side -eq 0) {
            $approach = Call-Side 0 'legacy' @{ target = '@combat-approach-giant-gull'; slot = 1 }
            Save-Side 0 'arena-placement' $approach
            if ($approach.status -cne 'combatApproach' -or $null -eq $approach.data.wakeRangeWestX) {
                throw "The isolated host could not reach the roof beside the native Wake Range. $($approach.data.error)"
            }
            $position = $approach.data
            $roofReady = @{
                scene = $scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 8000
                heroXMin = $position.x - 0.8; heroXMax = $position.wakeRangeWestX - 0.4
                heroYMin = $position.floorY; heroYMax = $position.floorY + 3
            }
        } else {
            Save-Side 1 'arena-teleport-request' (Call-Side 1 'legacy' @{ target = '@room-chat'; argument = '/tp "SilkHost"' })
        }
        $roof = (Call-Side $side 'wait.until' $roofReady 12).data
        Save-Side $side 'arena-ready' $roof
        if (!$roof.matched) { throw "Side $side did not land on the roof outside the native Wake Range." }
        Save-Side $side 'combat-before' ((Call-Side $side 'legacy' @{ target = '@combat'; slot = $side + 1 }).data)
    }
    $teleport = @(Get-CaseLog 1 '\[tp\] arrived mode=same-scene scene=Bay_Island_Pillars\b')
    Save-Side 1 'arena-teleport' ($teleport.Line)
    if (!$teleport.Count) { throw 'The guest did not reach the arena via same-room teammate teleport.' }

    # Walk the host into Wake Range so the game opens the fight through its own trigger.
    $route = Call-Side 0 'input.route' @{ scene = $scene; steps = @(
        @{ ms = 1200; keys = @('Right'); stopWhen = @{ xGte = $position.wakeRangeWestX + 0.8 } }
    ) } 8
    Save-Side 0 'native-wake-approach' $route
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $pair = @(Read-Pair)
        $gulls = @((Read-Gull $pair[0]), (Read-Gull $pair[1]))
        $hostEntry = @(Get-CaseLog 0 '\[native-boss\] native-entry .* id=505 state=Roar\b')
        $hostBattle = @(Get-CaseLog 0 '\[encounter\] publish .* phase=Fighting .* encounter=505\b')
        $guestBattle = @(Get-CaseLog 1 '\[world-combat\] bind .* encounter=505 attempt=[1-9][0-9]* .*path=Boss Scene\[0\]/Bay Gull Huge\[0\] ')
        if ($hostEntry.Count -and $hostBattle.Count -and $guestBattle.Count -and
            (Test-Hurtbox $gulls[0]) -and (Test-Hurtbox $gulls[1]) -and $pair[1].hero.canAttack) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0, 1) { Save-Side $side 'battle-start' $pair[$side] }
    Save-Side 0 'battle-start-events' @($hostEntry.Line; $hostBattle.Line)
    Save-Side 1 'battle-start-events' @($guestBattle.Line)
    if (!$hostEntry.Count -or !$hostBattle.Count -or !$guestBattle.Count -or !$pair[1].hero.canAttack -or
        !(Test-Hurtbox $gulls[0]) -or !(Test-Hurtbox $gulls[1])) {
        throw 'The native Roar, shared Fighting attempt, or damageable Gull was not observed.'
    }
    Write-Host 'Giant Gull: native Roar and shared combat confirmed. Guest will attack with the needle.'

    $deadline = [DateTime]::UtcNow.AddSeconds(125)
    $nextAttack = [DateTime]::UtcNow.AddSeconds(4)
    do {
        $pair = @(Read-Pair)
        $gulls = @((Read-Gull $pair[0]), (Read-Gull $pair[1]))
        for ($side = 0; $side -lt 2; $side++) {
            $corpse = $pair[$side].objects | Where-Object { $_.active -and $_.name -like 'Corpse Bay Gull Huge*' } | Select-Object -First 1
            if ($corpse -and !$deathSeen[$side]) {
                $deathSeen[$side] = $true
                Save-Side $side 'native-corpse' $pair[$side]
            }
        }
        if ($pair[0].playerData.defeatedBayGull -and $pair[1].playerData.defeatedBayGull) { break }
        if ((Test-Hurtbox $gulls[0]) -and (Test-Hurtbox $gulls[1])) {
            $poses.Add([pscustomobject]@{ host = $gulls[0]; guest = $gulls[1] })
            if ([DateTime]::UtcNow -ge $nextAttack -and $pair[1].hero.canAttack -and !$gulls[1].health.invincible) {
                $attacks.Add((Strike-Gull 1))
                $nextAttack = [DateTime]::UtcNow.AddMilliseconds(650)
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'guest-attacks' ($attacks.ToArray())
    Save-Side 1 'paired-boss-poses' ($poses.ToArray())
    foreach ($side in 0, 1) {
        Save-Side $side 'defeat' $pair[$side]
        Save-Side $side 'boss-cues' @(Get-CaseLog $side '\[boss-cue\] (?:title|roar) |\[world-audio\] (?:send|replay) .*clip=gull_boss_.*roar' | ForEach-Object Line)
    }
    if (!$pair[0].playerData.defeatedBayGull -or !$pair[1].playerData.defeatedBayGull -or $false -in $deathSeen) {
        throw "The defeat flag or native corpse was missing. Corpse observed host=$($deathSeen[0]), guest=$($deathSeen[1])."
    }
    $lethal = @(Get-CaseLog 0 'enemy="Boss Scene\[0\]/Bay Gull Huge\[0\]".*source="SilkConnect forwarded native hit\[0\]".*attack=Nail.*(?:hpAfter=-?0\b|hpAfter=-\d+\b|dead=True\b)')
    Save-Side 0 'guest-lethal-hit' ($lethal.Line)
    if ($lethal.Count -ne 1) { throw "Expected exactly one guest needle hit to kill the authoritative Gull, found $($lethal.Count)." }

    # The native corpse exposes a quest item on each client's own save.
    foreach ($side in 0, 1) {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            $before = Read-Arena $side
            $drops = @(Read-Remains $before)
            if ($drops.Count -gt 0) { break }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        Save-Side $side 'remains-before-pickup' $before
        if ($drops.Count -ne 1 -or $before.playerData.collectedGiantGullRemains -or $drops[0].pickup.amount -ne 0) {
            throw "Side $side did not expose exactly one unclaimed native Gull Remains pickup."
        }
        Save-Side $side 'remains-native-pickup' ((Call-Side $side 'fsm.act' @{ path = $drops[0].path; action = 'pickupInstant' }).data)
        $settled = (Call-Side $side 'wait.until' @{
            scene = $scene; roomReady = $true; heroCanInput = $true; timeoutMs = 10000
            playerDataBool = @{ defeatedBayGull = $true; collectedGiantGullRemains = $true }
        }).data
        $after = Read-Arena $side
        $inventory = (Call-Side $side 'legacy' @{ target = '@inventory'; slot = $side + 1 }).data
        $amount = $inventory.collectables.$rewardItem
        Save-Side $side 'settled' @{ wait = $settled; arena = $after; remainsAmount = $amount }
        if (!$settled.matched -or $amount -ne 1 -or @(Read-Remains $after).Count -or (Test-Hurtbox (Read-Gull $after))) {
            throw "Side $side did not settle the defeat, retire the hurtbox and close the loot interaction."
        }
    }
    $aligned = @($poses | Where-Object {
        $_.guest.spriteAnimation.clip -and @($_.guest.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff }).Count -and
            [Math]::Abs($_.guest.x - $_.host.x) -le 4 -and [Math]::Abs($_.guest.y - $_.host.y) -le 4
    })
    $x = $aligned | ForEach-Object { $_.guest.x } | Measure-Object -Minimum -Maximum
    $y = $aligned | ForEach-Object { $_.guest.y } | Measure-Object -Minimum -Maximum
    if ($aligned.Count -lt 4 -or (($x.Maximum - $x.Minimum) -lt 4 -and ($y.Maximum - $y.Minimum) -lt 4)) {
        throw 'The guest did not show a moving animated Gull aligned with the host and its own hurtbox.'
    }

    Write-Host 'PASS: Giant Gull native arrival, shared opening and motion, guest lethal hit, both corpses and native Remains pickups.'
} catch {
    if ($roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' (Read-Arena $side) } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    Stop-RoomTestClients $started
}
