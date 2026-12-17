[CmdletBinding()]
param([string]$HostProfile = 'Host', [string]$GuestProfile = 'Guest')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat")).Path }
$started = [Collections.Generic.List[string]]::new()
$scene = 'Bay_Fort_02'
$enemyName = 'Bay Pirate Cannon'

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 12) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}

function Save-View([int]$Side, [string]$Label, $View) {
    $View | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json") -Encoding UTF8
}

function Read-Enemy([int]$Side) {
    Call-Side $Side 'scene.query' @{ nameRegex = '^Bay Pirate Cannon$'; components = @('HealthManager'); includeInactive = $true; limit = 8 }
}

function Read-Drops([int]$Side) {
    Call-Side $Side 'scene.query' @{ components = @('GeoControl', 'ShellShard'); includeInactive = $false; includePersistent = $true; playerDataFields = @('geo', 'ShellShards'); limit = 64 }
}

function Find-Log([int]$Side, [string]$Pattern) {
    $log = $roomCase.Runs[$Side].Data.liveBepInExLog
    Select-String -LiteralPath $log -Pattern $Pattern | Where-Object LineNumber -GT $roomCase.LogOffsets[$log]
}

function Wait-RoomCondition([int]$Side, [hashtable]$Condition) {
    $snapshot = Call-Side $Side 'wait.until' (@{ scene = $scene; connected = $true; roomReady = $true; timeoutMs = 8000 } + $Condition) 10
    if (!$snapshot.matched) { throw "Side $Side did not become ready in $scene." }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'world-currency-drop' `
        @{ cheats = @{ invincible = $true }; stats = @{ needleUpgrades = 4; rosaries = 0; shellShards = 0 }; crest = @{ id = 'Hunter' }; playerFlags = @{ bindCutscenePlayed = $true; defeatedBayTownAssault = $true; armadaDepartedFort = $false } } `
        $false $started -SkipBuild $true -SequentialJoin $true

    foreach ($side in 0, 1) {
        $prior = Call-Side $side 'scene.query' @{}
        $null = Call-Side $side 'legacy' @{ target = $scene; argument = 'right1'; fromScene = $prior.scene; slot = ($side + 1) } 22
        Wait-RoomCondition $side @{ heroCanInput = $true }
        # This spike killed the cannon after needle knockback in the original run.
        $hazard = Call-Side $side 'fsm.act' @{ path = 'Spike Collider (2)[0]'; action = 'setActive'; active = $false }
        if ($hazard.active) { throw "Side $side did not isolate the spike fixture." }
        $enemy = Read-Enemy $side
        Save-View $side 'enemy-before' $enemy
        if (@($enemy.objects).Count -ne 1 -or !$enemy.objects[0].active -or $enemy.objects[0].health.hp -ne 60) { throw "Missing living $enemyName on side $side." }
    }
    $target = $enemy.objects[0].path
    $before = @(Read-Drops 0; Read-Drops 1)
    foreach ($side in 0, 1) {
        Save-View $side 'currency-before' $before[$side]
        if (@($before[$side].objects).Count -ne 0 -or $before[$side].playerData.geo -ne 0 -or $before[$side].playerData.ShellShards -ne 0) { throw "Unexpected currency baseline on side $side." }
    }

    # The host takes the penultimate hit so both heroes are close when the guest kills the target.
    $readyDeadline = [DateTime]::UtcNow.AddSeconds(5)
    while (!(Find-Log 0 '\[room\] avatar .*scene=Bay_Fort_02 visible=True')) {
        if ([DateTime]::UtcNow -ge $readyDeadline) { throw 'Host did not see the guest in the target scene.' }
        Start-Sleep -Milliseconds 75
    }
    $null = Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
    for ($strike = 0; $strike -lt 8; $strike++) {
        $side = if ($strike -eq 2) { 0 } else { 1 }
        $deadline = [DateTime]::UtcNow.AddSeconds(3)
        do {
            $guestView = Read-Enemy $side
            if ($guestView.hero.canAttack -or [DateTime]::UtcNow -ge $deadline) { break }
            Start-Sleep -Milliseconds 80
        } while ($true)
        if (!$guestView.hero.canAttack) { throw "Side $side could not attack $target." }
        $null = Call-Side $side 'legacy' @{ target = '@combat-attack'; argument = $target; slot = ($side + 1) }
        $deadline = [DateTime]::UtcNow.AddSeconds(2)
        do {
            $afterHit = Read-Enemy 0
            if ($afterHit.objects[0].health.hp -lt $guestView.objects[0].health.hp -or [DateTime]::UtcNow -ge $deadline) { break }
            Start-Sleep -Milliseconds 80
        } while ($true)
        if ($afterHit.objects[0].health.dead -or (Find-Log 0 '\[combat\] currency-drop ')) { break }
    }
    $death = @(Find-Log 0 ('event=combat\.damage .*enemy="' + [regex]::Escape($target) + '" .*source="SilkConnect forwarded native hit\[0\]" .*attack=Nail .*dead=True$'))
    $sent = @(Find-Log 0 '\[combat\] currency-drop entity=(\d+) lifecycle=(\d+) geo=(\d+/\d+/\d+/\d+) shards=(\d+)$')
    if ($death.Count -ne 1 -or $sent.Count -ne 1) { throw "Expected a guest fatal needle hit and a single authority roll. Found $($death.Count) deaths and $($sent.Count) rolls." }
    $id = $sent[0].Matches[0].Groups[1].Value
    $life = $sent[0].Matches[0].Groups[2].Value
    $roll = $sent[0].Matches[0].Groups[3].Value
    $shards = [int]$sent[0].Matches[0].Groups[4].Value
    if ($roll -eq '0/0/0/0' -or $shards -le 0) { throw 'The fixture did not roll both native currencies.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $applied = @(Find-Log 1 "\[combat\] currency-drop\.apply entity=$id lifecycle=$life geo=$roll shards=$shards$")
        if ($applied.Count -gt 0 -or [DateTime]::UtcNow -ge $deadline) { break }
        Start-Sleep -Milliseconds 75
    } while ($true)
    $death[0].Line | Out-Host
    $sent[0].Line | Out-Host
    if ($applied.Count -ne 1) { throw "Expected one replica roll for entity $id. Saw $($applied.Count)." }
    $applied[0].Line | Out-Host

    $drops = @(Read-Drops 0; Read-Drops 1)
    $rollCounts = @($roll.Split('/') | ForEach-Object { [int]$_ })
    $expectedGeoObjects = ($rollCounts | Measure-Object -Sum).Sum
    foreach ($side in 0, 1) {
        Save-View $side 'currency-spawned' $drops[$side]
        $geoObjects = @($drops[$side].objects | Where-Object name -Like 'Geo *')
        $shardObjects = @($drops[$side].objects | Where-Object name -Like 'Shell Shard *')
        if ($geoObjects.Count -ne $expectedGeoObjects -or $shardObjects.Count -lt 1) {
            throw "Side $side had unexpected native drops: $($geoObjects.Count) rosary objects and $($shardObjects.Count) shard objects."
        }
    }

    $balances = @()
    foreach ($side in 0, 1) {
        $view = Read-Drops $side
        # Native fling can scatter rewards down the shaft. Check the local balance
        # change for both currencies, then retain any remaining objects as evidence.
        for ($move = 0; $move -lt 14 -and ($view.playerData.geo -le 0 -or $view.playerData.ShellShards -le 0); $move++) {
            $candidates = @($view.objects | Where-Object {
                ($view.playerData.geo -le 0 -and $_.name -like 'Geo *') -or
                ($view.playerData.ShellShards -le 0 -and $_.name -like 'Shell Shard *')
            })
            $nearest = $candidates | Sort-Object { [Math]::Abs($_.x - $view.hero.x) + 2 * [Math]::Abs($_.y - $view.hero.y) } | Select-Object -First 1
            if (!$nearest) { break }
            $distance = [double]$nearest.x - [double]$view.hero.x
            $direction = if ($distance -ge 0) { 'Right' } else { 'Left' }
            $stopAt = if ($distance -ge 0) { @{ xGte = $nearest.x + 0.25 } } else { @{ xLte = $nearest.x - 0.25 } }
            $step = @{ ms = 1000; keys = @($direction); stopWhen = $stopAt }
            if ($nearest.y -gt ($view.hero.y + 1.2) -and $view.hero.onGround) { $step.keys += 'Jump' }
            if ([Math]::Abs($distance) -lt 0.6 -and !$view.hero.onGround) { $step = @{ ms = 300; keys = @() } }
            $route = Call-Side $side 'input.route' @{ scene = $scene; steps = @($step) } 6
            Save-View $side "pickup-route-$move" $route
            $view = Read-Drops $side
        }
        Save-View $side 'currency-after-pickup' $view
        $balances += $view.playerData
        Write-Host "Side $side picked up $($view.playerData.geo) rosaries and $($view.playerData.ShellShards) shell shards."
    }
    foreach ($balance in $balances) {
        if ($balance.geo -le 0 -or $balance.ShellShards -le 0 -or $balance.ShellShards -gt $shards) {
            throw 'Expected native local balance increases in both currencies on each side.'
        }
    }
    if (@(Find-Log 0 "\[combat\] currency-drop entity=$id lifecycle=$life ").Count -ne 1 -or
        @(Find-Log 1 "\[combat\] currency-drop\.apply entity=$id lifecycle=$life ").Count -ne 1) { throw 'Duplicate currency roll.' }
    Write-Host 'World currency drop passed.'
} finally {
    Stop-RoomTestClients $started
}
