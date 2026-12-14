[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28354,
    [switch]$UsePrebuilt,
    [switch]$DamageOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$fixture = @{ abilities = @{ 'Swift Step' = $true }; crest = @{ id = 'Hunter' }; cheats = @{ invincible = $true } }
$scene = 'Chapel_Wanderer'

function Invoke-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}

function Read-Chapel([int]$Side) {
    Invoke-Side $Side 'scene.query' @{ rootNames = @('Battle Scene'); nameRegex = '^(?:Pilgrim.*|.*Hunter.*)$'; playerDataFields = @('CurrentCrestID', 'hasDash', 'completedMemory_wanderer'); limit = 24; includeInactive = $true }
}

function Save-Side([int]$Side, [string]$Label, $Data) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$Side] "$Label.json"), ($Data | ConvertTo-Json -Depth 16))
}

function Wait-Chapel([int]$Side, [string]$Label, [hashtable]$Conditions) {
    $spec = @{ scene = $scene; heroCanInput = $true; heroOnGround = $true; timeoutMs = 8000 }
    foreach ($key in $Conditions.Keys) { $spec[$key] = $Conditions[$key] }
    $receipt = Invoke-Side $Side 'wait.until' $spec 12
    Save-Side $Side $Label $receipt
    if (!$receipt.matched) { throw "Side $Side did not reach $Label. See $($roomCase.CaseDirs[$Side])." }
}

function Approach-Chapel([int]$Side, [string]$Label) {
    $null = Invoke-Side $Side 'legacy' @{ target = $scene; argument = 'left1'; slot = $Side + 1 } 35
    Wait-Chapel $Side "$Label-entry" @{}
    $null = Invoke-Side $Side 'legacy' @{ target = '@encounter-walk'; argument = '49'; slot = $Side + 1 }
    Wait-Chapel $Side "$Label-upper-ledge" @{ heroXMin = 48; heroYMax = 108 }
    $null = Invoke-Side $Side 'legacy' @{ target = '@encounter-walk'; argument = '66'; slot = $Side + 1 }
    Wait-Chapel $Side "$Label-arena-floor" @{ heroXMin = 64; heroYMax = 83 }
}

function Trace-Sprint([int]$Side, [string]$Label, [string]$Direction = 'Left', [int]$RunMs = 550) {
    $before = Read-Chapel $Side
    $route = Invoke-Side $Side 'input.route' @{ scene = $scene; steps = @(
        @{ ms = $RunMs; keys = @($Direction, 'Dash') },
        @{ ms = 80; keys = @($Direction, 'Dash', 'Attack') },
        @{ ms = 850; keys = @() }
    ) } 12
    $after = Read-Chapel $Side
    Save-Side $Side $Label @{ before = $before; route = $route; after = $after }
    $states = @($route.sprintTrace | ForEach-Object { "$($_.state)/$($_.clip)" } | Select-Object -Unique)
    Write-Host "$($profiles[$Side]) $Label crest=$($before.playerData.CurrentCrestID) x=$($before.hero.x)->$($after.hero.x) y=$($before.hero.y)->$($after.hero.y) canInput=$($after.hero.canInput) states=$($states -join ', ')"
    return @{ before = $before; route = $route; after = $after }
}

function Compare-WaveOneHealth($Before, $After) {
    foreach ($prior in $Before.objects) {
        if (!$prior.path.StartsWith('Battle Scene[0]/Wave 1[0]/', [StringComparison]::Ordinal) -or $prior.health.hp -le 0) {
            continue
        }
        $current = $After.objects | Where-Object path -CEQ $prior.path | Select-Object -First 1
        if ($null -ne $current.health.hp -and $current.health.hp -lt $prior.health.hp) {
            [pscustomobject]@{ name = $prior.name; before = $prior.health.hp; after = $current.health.hp }
        }
    }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'sprint-attack' $fixture $false $started -SequentialJoin $true -SkipBuild $UsePrebuilt.IsPresent
    foreach ($side in 0, 1) { Approach-Chapel $side 'before-crest' }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"unlockCrests":["Wanderer"],"crest":{"id":"Wanderer"}}'))
    foreach ($side in 0, 1) {
        $equip = Invoke-Side $side 'legacy' @{ target = '@state'; slot = $side + 1; payload = $payload }
        Save-Side $side 'wanderer-equip' $equip
    }
    $failures = [Collections.Generic.List[string]]::new()
    function Assert-Sprint([int]$Side, [string]$Label, $Trace) {
        $attack = @($Trace.route.sprintTrace | Where-Object state -Match '^(?:Wanderer Attacking|Hit Enemy Wait 2|Wanderer Recoil)$' | Select-Object -First 1)
        if ($Trace.route.phase -ne 'finished' -or $attack.Count -ne 1 -or $Trace.after.scene -ne $scene -or
            !$Trace.after.hero.canInput -or $null -eq $Trace.route.sprintFinalVx -or [Math]::Abs($Trace.route.sprintFinalVx) -gt 1) {
            $failures.Add("$($profiles[$Side]) did not finish the Wanderer sprint attack at $Label.")
        }
        return $attack
    }

    if (!$DamageOnly) {
        foreach ($side in 0, 1) {
            $result = Trace-Sprint $side 'wanderer-equipped-in-place'
            $attack = Assert-Sprint $side 'equip' $result
            if ($attack -and ($attack.x - $result.after.hero.x) -lt 1) {
                $failures.Add("$($profiles[$side]) did not move left through the attack after equipping Wanderer.")
            }
        }
        foreach ($side in 0, 1) {
            $null = Invoke-Side $side 'legacy' @{ target = 'Bonegrave'; argument = 'door1'; slot = $side + 1 } 35
            Approach-Chapel $side 'reentered'
        }
        foreach ($side in 0, 1) {
            $result = Trace-Sprint $side 'wanderer-reentered'
            $null = Assert-Sprint $side 're-entry' $result
        }
    }

    # Host enters first so the following guest attack must settle on the other client.
    foreach ($side in 0, 1) {
        $null = Invoke-Side $side 'legacy' @{ target = '@encounter-walk'; argument = '38'; slot = $side + 1 }
        Wait-Chapel $side 'arena-started' @{ heroXMax = 39; heroXMin = 37; encounterId = 2; encounterStarted = $true; encounterEnemies = 3 }
    }
    foreach ($side in 1, 0) {
        $snapshot = Read-Chapel $side
        $ownerBefore = Read-Chapel 0
        $path = 'Battle Scene[0]/Wave 1[0]/Pilgrim 03[0]'
        $target = $snapshot.objects | Where-Object path -CEQ $path | Select-Object -First 1
        $healthBefore = ($ownerBefore.objects | Where-Object path -CEQ $path | Select-Object -First 1).health.hp
        if (!$target.active -or $healthBefore -le 0 -or [Math]::Abs($target.y - $snapshot.hero.y) -gt 3) {
            $failures.Add("$($profiles[$side]) has no live first-wave Pilgrim 03 on its sprint path.")
            continue
        }
        $distance = $target.x - $snapshot.hero.x
        $direction = if ($distance -gt 0) { 'Right' } else { 'Left' }
        $runMs = [int][Math]::Clamp((([Math]::Abs($distance) - 4.5) / 25) * 1000, 185, 380)
        $damage = Trace-Sprint $side 'wanderer-arena-hit' $direction $runMs
        $null = Assert-Sprint $side 'arena hit' $damage
        $ownerAfter = Read-Chapel 0
        Save-Side $side 'wanderer-arena-authority' @{ before = $ownerBefore; after = $ownerAfter }
        $healthAfter = ($ownerAfter.objects | Where-Object path -CEQ $path | Select-Object -First 1).health.hp
        $changed = @(Compare-WaveOneHealth $ownerBefore $ownerAfter)
        $changes = ($changed | ForEach-Object { "$($_.name) $($_.before) -> $($_.after)" }) -join ', '
        Write-Host "$($profiles[$side]) aimed $direction at Pilgrim 03 ($($snapshot.hero.x) -> $($target.x), dash ${runMs}ms), target HP $healthBefore -> $healthAfter, wave one: $changes"
        if (!$changed.Count) {
            $failures.Add("$($profiles[$side]) did not reduce any first-wave enemy HP on the authority.")
        }
    }
    if ($failures.Count) { throw ($failures -join ' ') }
} finally {
    Stop-RoomTestClients $started
}
