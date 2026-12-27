[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024, 65535)][int]$Port = 28572,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Bay_Island_Basement'
$exitScene = 'Bay_Island_Basement_03'
$bossPath = 'Boss Scene[0]/Blue Whale Boss[0]/Sorting Group[0]/Head[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    abilities = @{ 'Swift Step' = $true }
    crest = @{ id = 'Hunter' }
    playerFlags = @{ BaySubmersibleDidFirstTravel = $false; blueWhale_encountered = $false }
}
$query = @{
    nameRegex = '^(Head|Boss Scene|Start Range|Battle Gates|Blue Whale Gate|Door Steep Slope|Escape Scene|left2|right2)$'
    includeInactive = $true; includeAdditive = $true
    playerDataFields = @('BaySubmersibleDidFirstTravel', 'blueWhale_encountered')
    limit = 36
}

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout
}

function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}

function Read-Whale($Snapshot) {
    $Snapshot.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1
}

function Read-Control($Object) {
    ($Object.fsms | Where-Object name -CEQ 'Control' | Select-Object -First 1).state
}

function Test-Hurtbox($Whale) {
    $Whale -and $Whale.active -and $Whale.health.hp -gt 0 -and !$Whale.health.dead -and
        @($Whale.colliders | Where-Object { $_.active -and $_.size[0] -gt 0 -and $_.size[1] -gt 0 }).Count -gt 0
}

function Read-Pair {
    $requests = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'scene.query'; Params = $query; TimeoutSeconds = 15 }
    }
    Invoke-RoomRpcParallel $requests | ForEach-Object data
}

function Find-CaseLog([int]$Side, [string]$Pattern) {
    $log = $roomCase.Runs[$Side].Data.liveBepInExLog
    Select-String -LiteralPath $log -Pattern $Pattern | Where-Object LineNumber -GT $roomCase.LogOffsets[$log]
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-blue-whale' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256) evidence=$($roomCase.CaseDirs[$side])"
        # Bay_Island/bot1 enters from above. The base room loads the boss scene.
        $arrival = Call-Side $side 'legacy' @{ target = $scene; argument = 'top1'; slot = $side + 1 } 40
        Save-Side $side 'native-entry' $arrival
        if ($arrival.status -cne 'arrived' -or $arrival.reply -cnotmatch 'actualScene="Bay_Island_Basement" actualGate="top1"') {
            throw "Side $side did not arrive through $scene/top1."
        }
        $ready = (Call-Side $side 'wait.until' @{
            scene = $scene; connected = $true; roomReady = $true; heroCanInput = $true; timeoutMs = 12000
        } 16).data
        $before = (Call-Side $side 'scene.query' $query).data
        Save-Side $side 'before-fight' @{ wait = $ready; arena = $before }
        $whale = Read-Whale $before
        if (!$ready.matched -or $before.playerData.BaySubmersibleDidFirstTravel -cne $false -or
            $before.playerData.blueWhale_encountered -cne $false -or $whale.health.hp -le 0 -or
            (Read-Control $whale) -cne 'Dormant') {
            throw "Side $side did not reach a fresh Blue Whale encounter."
        }
    }

    # Admission is first-arrival, not host priority. Stage the second descent only
    # once the host has triggered the native intro; both clients already loaded top1.
    foreach ($side in 0, 1) {
        $approach = Call-Side $side 'legacy' @{target = '@combat-approach-blue-whale'; slot = $side + 1}
        Save-Side $side 'arena-approach' $approach
        if ($approach.status -cne 'combatApproach' -or $null -eq $approach.data.startRangeTop) {
            throw "Side $side could not stage above Start Range. $($approach.data.error)"
        }
        if ($side -eq 0) {
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $arena = (Call-Side 0 'scene.query' $query).data
                $start = $arena.objects | Where-Object path -CEQ 'Boss Scene[0]' | Select-Object -First 1
                $control = Read-Control $start
                if ($control -and $control -cne 'Idle') { break }
                Start-Sleep -Milliseconds 100
            } while ([DateTime]::UtcNow -lt $deadline)
            Save-Side 0 'intro-start' $arena
            if (!$control -or $control -ceq 'Idle') { throw 'Host did not trigger the native intro.' }
        }
    }

    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        $pair = @(Read-Pair)
        $hostWhale = Read-Whale $pair[0]
        $guestWhale = Read-Whale $pair[1]
        $entry = @(Find-CaseLog 0 '\[native-boss\] native-entry .* id=504 state=Roar\b')
        $authority = @(Find-CaseLog 0 '\[native-boss\] authority .* id=504 ')
        $fighting = $authority.Count -eq 1 -and $entry.Count -eq 1 -and $pair[0].playerData.blueWhale_encountered -ceq $true -and
            $pair[1].hero.x -ge 272 -and (Test-Hurtbox $hostWhale) -and (Test-Hurtbox $guestWhale) -and
            $pair[0].hero.canInput -and $pair[1].hero.canInput
        if ($fighting) { break }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0, 1) { Save-Side $side 'combat-ready' $pair[$side] }
    if (!$fighting) { throw 'Blue Whale native Roar or dual-client combat readiness was not observed.' }
    Write-Host 'Blue Whale entered native combat on the host. The guest has a live hurtbox and will attack with the needle.'

    $phaseTwo = $false
    $terminal = @($false, $false)
    $settled = $false
    $attacks = [Collections.Generic.List[object]]::new()
    $nextAttack = [DateTime]::UtcNow
    $deadline = [DateTime]::UtcNow.AddSeconds(150)
    do {
        $pair = @(Read-Pair)
        $hostWhale = Read-Whale $pair[0]
        $guestWhale = Read-Whale $pair[1]
        if (!$phaseTwo -and (Read-Control $hostWhale) -match '^(Set P2|Explosion (Antic|Roar|End|Recover))$') {
            $phaseTwo = $true
            Save-Side 0 'phase-two' $pair[0]
        }
        $escape = @(foreach ($side in 0, 1) {
            $whale = Read-Whale $pair[$side]
            $escapeControl = $pair[$side].objects | Where-Object name -CEQ 'Escape Scene' | Select-Object -First 1
            if (!$terminal[$side] -and (Read-Control $whale) -match '^(Death (Hit|Steam|Explode)|Dead)$') {
                $terminal[$side] = $true
                Save-Side $side 'native-death' $pair[$side]
            }
            $gate = $pair[$side].objects | Where-Object name -CEQ 'Blue Whale Gate' | Select-Object -First 1
            (Read-Control $escapeControl) -ceq 'Escape Effects' -and (Read-Control $whale) -ceq 'Dead' -and
                (Read-Control $gate) -cin 'Open', 'Opened' -and
                !@($gate.colliders | Where-Object { $_.active -and !$_.trigger }).Count -and !(Test-Hurtbox $whale)
        })
        $settled = $phaseTwo -and ($false -notin $terminal) -and ($false -notin $escape)
        if ($settled) { break }
        # Leave the boss time to play its phase change before applying the remaining damage.
        if (($phaseTwo -or $hostWhale.health.hp -ge 475) -and (Test-Hurtbox $hostWhale) -and
            (Test-Hurtbox $guestWhale) -and !$hostWhale.health.invincible -and !$guestWhale.health.invincible -and
            [DateTime]::UtcNow -ge $nextAttack) {
            $attacks.Add((Call-Side 1 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = 2 }))
            $nextAttack = [DateTime]::UtcNow.AddMilliseconds(450)
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'guest-needle-strikes' ($attacks.ToArray())
    foreach ($side in 0, 1) { Save-Side $side 'settled' $pair[$side] }
    foreach ($side in 0, 1) {
        $bindings = @(Find-CaseLog $side ('\[world-combat\] bind .*path=\$scene:Bay_Island_Basement_boss/' + [regex]::Escape($bossPath) + ' '))
        Save-Side $side 'head-bindings' @($bindings.Line)
        if (!($bindings.Line -match ' encounter=504 attempt=[1-9]') -or ($bindings.Line -match ' encounter=0 ')) {
            throw "Side $side lost the Blue Whale head's encounter scope during admission."
        }
    }
    $hitPattern = 'enemy="' + [regex]::Escape($bossPath) + '".*source="SilkConnect forwarded native hit\[0\]".*attack=Nail.*(?:hpAfter=0\b|hpAfter=-\d+\b|dead=True\b)'
    $lethal = @(Find-CaseLog 0 $hitPattern)
    Save-Side 0 'guest-lethal-hit' @($lethal.Line)
    if (!$settled -or $lethal.Count -ne 1) {
        throw "Blue Whale aftermath incomplete. Phase two=$phaseTwo, death seen=$($terminal -join '/'), escape ready=$($escape -join '/'), forwarded lethal hits=$($lethal.Count)."
    }
    Write-Host 'Both clients completed the native death sequence and started Escape Effects. Walking through the west exit.'

    $escapeStages = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'legacy'; TimeoutSeconds = 10; Params = @{
            target = '@combat-approach-blue-whale'; argument = 'escape'; slot = $side + 1
        } }
    }
    $placements = @(Invoke-RoomRpcParallel $escapeStages)
    foreach ($side in 0, 1) {
        Save-Side $side 'escape-placement' $placements[$side]
        if ($placements[$side].status -cne 'combatApproach' -or $placements[$side].data.journalKills -ne 1) {
            throw "Side $side did not settle exactly one Blueblood Whale journal kill."
        }
    }
    $exitRoutes = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'input.route'; TimeoutSeconds = 22; Params = @{
            scene = $scene; steps = @(
                @{ ms = 250; keys = @('Left', 'Dash') }
                @{ ms = 5000; keys = @('Left') }
            )
        } }
    }
    $exits = @(Invoke-RoomRpcParallel $exitRoutes)
    foreach ($side in 0, 1) { Save-Side $side 'escape-input' $exits[$side] }
    foreach ($side in 0, 1) {
        $out = (Call-Side $side 'wait.until' @{
            scene = $exitScene; connected = $true; roomReady = $true; heroCanInput = $true; timeoutMs = 10000
        } 15).data
        $outScene = (Call-Side $side 'scene.query' $query).data
        Save-Side $side 'native-escape-exit' @{ wait = $out; scene = $outScene }
        if (!$out.matched -or !$exits[$side].data.transition -or $outScene.hero.entryGate -cne 'right2') {
            throw "Side $side did not cross the native west exit into $exitScene/right2."
        }
    }
    Write-Host 'PASS: Blue Whale native entry, Roar, phase two, guest lethal needle hit, dual native death, one journal kill per client and escape through the west exit.'
} catch {
    if ($roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' ((Call-Side $side 'scene.query' $query).data) }
            catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    Stop-RoomTestClients $started
}
