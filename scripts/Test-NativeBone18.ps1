[CmdletBinding()]
param(
    [string]$HostProfile = 'cadence-t0-a',
    [string]$GuestProfile = 'cadence-t0-b',
    [switch]$UsePrebuilt,
    [switch]$GripMismatch
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$fixture = @{
    abilities = @{ 'Cling Grip' = !$GripMismatch }
    playerFlags = @{ blackThreadWorld = $false }
    sceneBools = @{ Bone_18 = @{ 'Battle Scene' = $false } }
    stats = @{ needleUpgrades = 4 }
    cheats = @{ invincible = $true }
}
$normal = 'Quest Scene[0]/Final Encounter[0]/Battle Scene[0]'
$thread = 'Black Thread States[0]/Black Thread World[0]/Battle Scene[0]'
$roots = @($normal, $thread)
if ($GripMismatch) { $roots[1] = $normal }
function Rpc([int]$side, [string]$method, [hashtable]$params, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $params $timeout).data
}
function Save-Evidence([int]$side, [string]$name, $value) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "$name.json"), ($value | ConvertTo-Json -Depth 20))
}
function Read-Arena([int]$side) {
    Rpc $side 'scene.query' @{
        nameRegex = '^(Battle Scene|Pilgrim Stomper Fight NPC|Pilgrim Stomper NPC|Pilgrim (01|03|05|Fly)|Battle Gate Bone|Wall Collider|Collectable Item Pickup|Wake Range)$'
        playerDataFields = @('blackThreadWorld','hasWalljump'); includeInactive = $true; includeRenderers = $true
        sceneBools = @(@{scene='Bone_18';id='Battle Scene'}); limit = 100
    }
}
function Read-Pair([string]$label) {
    foreach ($side in 0,1) {
        $view = Read-Arena $side
        if ($label) { Save-Evidence $side $label $view }
        $view
    }
}
function Local-Battle($view) {
    $view.objects | Where-Object { $_.battleScene -and $_.active } | Select-Object -ExpandProperty battleScene
}
function Alive($view) {
    $view.objects | Where-Object { $_.active -and $_.health -and !$_.health.dead -and $_.health.hp -gt 0 -and $_.path.Contains('/Wave ') }
}
function Blocking($view) {
    @($view.objects | Where-Object { $_.active -and $_.path.Contains('/Gates[0]/') } | ForEach-Object {
        $_.colliders | Where-Object { $_.active -and !$_.trigger }
    }).Count
}
function Enter-Scene([int]$side) {
    $null = Rpc $side 'legacy' @{target='Bone_06';argument='right1';slot=$side+1} 40
    $route = Rpc $side 'input.route' @{scene='Bone_06';steps=@(
        @{keys=@('Left');ms=260}, @{keys=@('Right');ms=2200}
    )} 15
    Save-Evidence $side 'entry' $route
    if ($route.phase -ne 'entered' -or $route.scene -ne 'Bone_18' -or $route.gate -ne 'left1') { throw "Side $side missed Bone_18/left1." }
    $ready = Rpc $side 'wait.until' @{scene='Bone_18';connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=10000}
    if (!$ready.matched) { throw "Side $side not ready." }
}
function Approach([int]$side) {
    $placement = Rpc $side 'legacy' @{target='@combat-approach-bone18';slot=$side+1}
    Save-Evidence $side 'placement' $placement
    $landed = Rpc $side 'wait.until' @{scene='Bone_18';heroOnGround=$true;heroCanInput=$true;heroYMin=$placement.floorY;
        heroXMin=$placement.x-0.6;heroXMax=$placement.x+0.6;timeoutMs=5000}
    if (!$landed.matched -or $placement.arena -cne $roots[$side]) { throw "Side $side missed the approach floor." }
}
function Wake([int]$side) {
    $route = Rpc $side 'input.route' @{scene='Bone_18';steps=@(@{keys=@('Right');ms=1300;stopWhen=@{xGte=35.5}})}
    Save-Evidence $side 'wake' $route
}
try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) $fixtures 28368 'bone18' $fixture $false $started -SequentialJoin $true -SkipBuild $UsePrebuilt.IsPresent
    if ($GripMismatch) {
        Enter-Scene 1
        $early = Read-Arena 1
        Save-Evidence 1 'no-grip' $early
        if ($early.playerData.hasWalljump -or $early.playerData.blackThreadWorld -or (Local-Battle $early)) { throw 'Expected no battle before Cling Grip.' }
        $config = '{"abilities":{"Cling Grip":true}}'
        $changeSide = 0
    } else {
        $config = '{"playerFlags":{"blackThreadWorld":true}}'
        $changeSide = 1
    }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($config))
    $null = Rpc $changeSide 'legacy' @{target='@state';slot=$changeSide+1;payload=$payload}
    Enter-Scene 0
    if (!$GripMismatch) { Enter-Scene 1 }
    else {
        $deadline = [DateTime]::UtcNow.AddSeconds(16)
        do {
            $guest = Read-Arena 1
            if ($guest.playerData.hasWalljump -and (Local-Battle $guest)) { break }
            Start-Sleep -Milliseconds 250
        } while ([DateTime]::UtcNow -lt $deadline)
        Save-Evidence 1 'after-grip' $guest
        Write-Host "Guest received grip=$($guest.playerData.hasWalljump) arena=$([bool](Local-Battle $guest)) at x=$($guest.hero.x)"
        if (!$guest.playerData.hasWalljump -or !(Local-Battle $guest) -or (Local-Battle $guest).started -or
            $guest.hero.x -gt 10 -or !$guest.hero.canInput -or $guest.sceneBools[0].value) {
            throw 'Visitor needs a normal unstarted arena after the actual Cling Grip grant, without re-entry.'
        }
    }
    $views = @(Read-Pair 'before')
    foreach ($side in 0,1) {
        $view = $views[$side]
        $active = @($view.objects | Where-Object { $_.active -and $_.battleScene })
        Write-Host "Side $side thread=$($view.playerData.blackThreadWorld) grip=$($view.playerData.hasWalljump) arena=$($active.path)"
        if ($view.scene -cne 'Bone_18' -or $view.sceneBools[0].value -or $view.playerData.blackThreadWorld -ne ($side -eq 1 -and !$GripMismatch)) { throw 'Incorrect world fixture.' }
        if (!$view.playerData.hasWalljump -or $active.Count -ne 1 -or $active[0].path -cne $roots[$side] -or $active[0].battleScene.started) { throw "Incorrect branch on side $side." }
        Approach $side
    }
    Wake 0
    Wake 1
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $views = @(Read-Pair '')
        $primary = Local-Battle $views[0]
        $partner = Local-Battle $views[1]
        if ($primary.started -and $primary.currentEnemies -eq 1 -and
            ($partner.started -and $partner.currentEnemies -eq 1)) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    $views = @(Read-Pair 'opened')
    if (!(Local-Battle $views[0]).started -or !(Alive $views[0]) -or !(Blocking $views[0])) { throw 'Host did not start the battle.' }
    $first = Alive $views[1] | Where-Object name -CEQ 'Pilgrim 05'
    if (!$first -or !(Local-Battle $views[1]).started -or !(Blocking $views[1])) { throw 'Guest did not reach the first wave.' }
    $initial = (Alive $views[0] | Where-Object name -CEQ 'Pilgrim 05').health.hp
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    $attempt = 0
    do {
        if ($views[1].hero.canAttack -and $attempt -lt 5 -and (!$attempt -or ($hp.Count -eq 2 -and $hp[0] -eq $initial -and $hp[1] -eq $initial))) {
            $strike = Rpc 1 'legacy' @{target='@encounter-strike';slot=2;argument=$first.path;fromScene='1'} 30
            $attempt++
            Save-Evidence 1 "first-strike-$attempt" $strike
        }
        $views = @(Read-Pair '')
        $hp = @(foreach ($view in $views) { ($view.objects | Where-Object { $_.name -ceq 'Pilgrim 05' -and $_.active }).health.hp })
        if ($hp.Count -eq 2 -and $hp[0] -eq $hp[1] -and $hp[0] -lt $initial) { break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Save-Evidence $side 'after-hit' $views[$side] }
    Write-Host "Guest first strike: host initial=$initial, after=$($hp -join '/')."
    if (!$attempt -or $hp.Count -ne 2 -or $hp[0] -ne $hp[1] -or $hp[0] -ge $initial) { throw 'Guest strike did not reduce the same enemy HP on both clients.' }
    foreach ($wave in 1..3) {
        $deadline = [DateTime]::UtcNow.AddSeconds(18)
        do {
            $views = @(Read-Pair '')
            $targets = @(Alive $views[1] | Where-Object { $_.path.Contains("/Wave $wave[0]/") })
            $actors = @(Alive $views[0] | Where-Object { $_.path.Contains("/Wave $wave[0]/") })
            $expected = if ($wave -eq 1) { 1 } else { 2 }
            $ready = @($views | Where-Object {
                $battle = Local-Battle $_
                $battle.currentWave -eq ($wave - 1) -and $battle.currentEnemies -eq $expected
            }).Count -eq 2
            if ($ready -and $targets.Count -eq $expected -and $actors.Count -eq $expected) { break }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        foreach ($side in 0,1) { Save-Evidence $side "wave-$wave" $views[$side] }
        if (!$ready -or $actors.Count -ne $expected -or $targets.Count -ne $expected) { throw "Wave $wave mismatch." }
        foreach ($target in $targets) {
            $peer = $actors | Where-Object name -CEQ $target.name
            if (!$peer -or $peer.health.hp -ne $target.health.hp) { throw "Wave $wave HP mismatch: $($target.name)." }
        }
        Write-Host "Wave $wave matched HP: $($targets.health.hp -join '/')."
        foreach ($enemy in $targets) {
            $hit = Rpc 1 'legacy' @{target='@encounter-strike';slot=2;argument=$enemy.path;fromScene='0'} 40
            Save-Evidence 1 "wave-$wave-$($enemy.name)" $hit
            if (!$hit.defeated) { throw "Did not defeat $($enemy.path)." }
        }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $views = @(Read-Pair '')
        if (!@($views | Where-Object { !$_.sceneBools[0].value -or (Blocking $_) -or !$_.hero.canInput }).Count) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Save-Evidence $side 'end' $views[$side] }
    foreach ($side in 0,1) {
        $view = $views[$side]
        if (!$view.sceneBools[0].value -or (Alive $view) -or (Blocking $view) -or !$view.hero.canInput -or
            !(Local-Battle $view).completed -or $view.playerData.blackThreadWorld -ne ($side -eq 1 -and !$GripMismatch)) { throw "Invalid settlement on side $side." }
    }
    $log = $roomCase.Runs[0].Data.liveBepInExLog
    $deaths = @(Select-RoomTestLog -LiteralPath $log -Pattern 'event=combat\.damage .*scene="Bone_18" .*owner=remote:1 attack=Nail .*dead=True' |
        ForEach-Object Line)
    Save-Evidence 0 'remote-kills' $deaths
    $authority = Wait-RoomEncounterAuthority $log 1
    if ($authority.Player -ne 0 -or $authority.Encounter -ne 111) { throw "Unexpected authority: $($authority.Line)" }
    if ($deaths.Count -ne 5) { throw "Expected five guest kills on the host, found $($deaths.Count)." }
    Write-Host 'PASS: guest damage, three waves, both gates and native clears.'
} finally { Stop-RoomTestClients $started }
