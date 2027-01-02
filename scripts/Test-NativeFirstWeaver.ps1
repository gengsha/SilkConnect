[CmdletBinding()]
param(
    [string]$HostProfile = 'cadence-t0-a', [string]$GuestProfile = 'cadence-t0-b',
    [int]$Port = 28568, [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host','guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$fixture = @{ cheats=@{invincible=$true};playerFlags=@{encounteredFirstWeaver=$true} }
$query = @{ nameRegex='^(First Weaver|Shrine First Weaver|First Weaver Gate|Pin Projectiles|Blasts|FW Pin Projectile.*|Damager|First Weaver Blast.*|Blast|hero_damager)$'
    includeInactive=$true;includeRenderers=$true;limit=100;playerDataFields=@('hasSilkBomb','encounteredFirstWeaver') }
function Call-Side([int]$Side, [string]$Method, [hashtable]$Params) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params 40).data
}
function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}
function Contacts($View) {
    $View.objects | Where-Object { $_.active -and $_.path -cmatch '(FW Pin Projectile[^/]+/Damager|First Weaver Blast[^/]+/.+hero_damager|First Weaver Blast[^/]+/hero_damager)\[' -and $_.colliders.active -contains $true }
}
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'weaver-silence' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        # Native BeginSceneTransition to Slab_10c/door1's destination, on a refight save.
        $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target='Slab_10b';argument='left1';slot=$side+1} 40
        Save-Side $side 'entry' $entry
        if ($entry.reply -cnotmatch 'status=arrived actualScene="Slab_10b" actualGate="left1"') { throw "Bad arena entry on $side" }
        $null = Call-Side $side 'wait.until' @{scene='Slab_10b';roomReady=$true;connected=$true;heroCanInput=$true;heroOnGround=$true;timeoutMs=8000}
        $v = Call-Side $side 'scene.query' $query
        Save-Side $side 'before' $v
        if ($v.playerData.hasSilkBomb -or !$v.playerData.encounteredFirstWeaver -or $v.hero.x -gt 35) { throw "Unexpected refight save on $side" }
    }
    $route = @(Invoke-RoomRpcParallel @(foreach ($side in 0,1) {
        @{RunData=$roomCase.Runs[$side].Data;Method='input.route';TimeoutSeconds=15;Params=@{scene='Slab_10b';steps=@(@{ms=4300;keys=@('Right');stopWhen=@{xGte=38.3}},@{ms=250;keys=@()},@{ms=180;keys=@('Up')},@{ms=150;keys=@()})}}
    }))
    foreach ($side in 0,1) { Save-Side $side 'approach' $route[$side].data }
    foreach ($side in 0,1) {
        $check = Call-Side $side 'wait.until' @{scene='Slab_10b';fsm=@{path='Shrine First Weaver[0]';fsmName='Inspection';state='Bind Prompt'};timeoutMs=8000}
        if (!$check.matched) { throw "Side $side did not reach the shrine prompt." }
    }
    $null = Invoke-RoomRpcParallel @(foreach ($side in 0,1) {
        @{RunData=$roomCase.Runs[$side].Data;Method='input.route';TimeoutSeconds=15;Params=@{scene='Slab_10b';steps=@(@{ms=450;keys=@('Cast')},@{ms=200;keys=@()})}}
    })
    foreach ($side in 0,1) {
        $null = Call-Side $side 'wait.until' @{scene='Slab_10b';fsm=@{path='Shrine First Weaver[0]';fsmName='Inspection';state='Set Respawn'};timeoutMs=13000}
        $null = Call-Side $side 'wait.until' @{scene='Slab_10b';heroCanInput=$true;timeoutMs=6500}
        $step = Call-Side $side 'input.route' @{scene='Slab_10b';steps=@(@{ms=400;keys=@('Right')},@{ms=100;keys=@()})}
        Save-Side $side 'released' $step
        if ($step.x -lt 40) { throw "Side $side could not walk out of the shrine pose." }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        $v = Call-Side 1 'scene.query' $query
        if (@(Contacts $v).Count) { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'attack' $v
    if (!@(Contacts $v).Count) { throw 'No live guest damage collider in the native refight.' }
    try {
        foreach ($channel in 'recv:Combat','recv:CombatPose') {
            $null = Call-Side 1 'fault.inject' @{target='network';channel=$channel;mode='delayMs';ms=7000}
        }
        $before = Call-Side 1 'scene.query' $query
        Save-Side 1 'held' $before
        $live = @(Contacts $before)
        if (!$live.Count) { throw 'Contact window ended before interruption.' }
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $v = Call-Side 1 'scene.query' $query
            $held = @($v.objects | Where-Object { $_.path -cin $live.path -and $_.active })
            $pins = @($v.objects | Where-Object { $_.name -like 'FW Pin Projectile*' })
            if ($held.Count -eq $live.Count -and $held.colliders.enabled -notcontains $true -and $pins.renderers.forceRenderingOff -notcontains $false) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        Save-Side 1 'silent' $v
        $fault = Call-Side 1 'fault.status' @{}
        Save-Side 1 'fault' $fault
        if (!$fault.network.delayedCount -or $held.Count -ne $live.Count -or $held.colliders.enabled -contains $true -or
            $pins.Count -ne 10 -or !$pins.renderers.Count -or $pins.renderers.forceRenderingOff -contains $false) { throw 'Guest retained contact or art during silence.' }
        $sim = Call-Side 0 'scene.query' $query
        Save-Side 0 'authority' $sim
        if (!($sim.objects | Where-Object { $_.name -ceq 'First Weaver' -and $_.active -and $_.health.hp -gt 0 })) { throw 'Host boss not live.' }
    } finally { $null = Call-Side 1 'fault.clear' @{target='network'} }
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $v = Call-Side 1 'scene.query' $query
        $restored = @(Contacts $v).Count -and ($v.objects | Where-Object name -Like 'FW Pin Projectile*').renderers.forceRenderingOff -contains $false
        if ($restored) { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'restored' $v
    if (!$restored) { throw 'No live attack after network recovery.' }
    Write-Host "PASS: both walked after shrine; $($live.Count) active hitbox(es) suppressed, all pin art hidden, contact resumed after $($fault.network.delayedCount) delayed packets."
} finally {
    if ($roomCase) { foreach ($side in 0,1) { try { Save-Side $side 'end' (Call-Side $side 'scene.query' $query) } catch { Write-Warning $_.Exception.Message } } }
    Stop-RoomTestClients $started
}
