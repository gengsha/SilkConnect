[CmdletBinding()]
param(
    [string]$HostProfile = 'cadence-world-a', [string]$GuestProfile = 'cadence-world-b',
    [int]$Port = 28568, [switch]$Slide, [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host','guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$scene, $gate, $outward, $inward, $bank, $target = if ($Slide) {
    'Peak_05','right3','Left','Right',189,182
} else {
    'Peak_06','left1','Right','Left',9,13.4
}
$fixture = @{ cheats=@{invincible=$true}; abilities=@{'Faydown Cloak'=$false}; crest=@{id='Hunter'} }
function Call-Side([int]$Side, [string]$Method, [hashtable]$Params) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params 40).data
}
function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}
function View([int]$Side) {
    Call-Side $Side 'scene.query' @{nameRegex='^SilkConnectRescueCocoon_';includePersistent=$true;includeInactive=$false;playerDataFields=@('health','hasDoubleJump')}
}
function Walk([int]$Side, [string]$Direction, [double]$X) {
    $stop = if ($Direction -eq 'Left') { @{xLte=$X} } else { @{xGte=$X} }
    Call-Side $Side 'input.route' @{scene=$scene;steps=@(@{ms=4500;keys=@($Direction);stopWhen=$stop},@{ms=80;keys=@()})}
}
function Event-Line([int]$Side, [string]$Pattern) {
    Select-String -LiteralPath $roomCase.Runs[$Side].Data.liveBepInExLog -Pattern $Pattern | Where-Object { $_.LineNumber -gt $offsets[$Side] } | Select-Object -Last 1
}
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'peak-rescue' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $null = Call-Side 0 'legacy' @{target='@room-chat';argument='/screscue probe config enabled=1 limit=0 spectate=0 entry=0'}
    $offsets = foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        Save-Side $side 'entry' (Call-Side $side 'legacy' @{target=$scene;argument=$gate;slot=$side+1})
        $ready = Call-Side $side 'wait.until' @{scene=$scene;connected=$true;roomReady=$true;heroCanInput=$true;heroOnGround=$true;timeoutMs=5000}
        if (!$ready.matched) { throw "Side $side not ready at $scene/$gate" }
        Save-Side $side 'approach' (Walk $side $outward $bank)
        $v = View $side
        Save-Side $side 'bank' $v
        if (!$v.hero.onGround -or [Math]::Abs($v.hero.x-$bank) -gt 1 -or $v.playerData.hasDoubleJump) { throw "Side $side failed approach: $($v.hero)" }
        @(Get-Content -LiteralPath $run.liveBepInExLog).Count
    }
    # Charge outdoors with native damage disabled; only arm the 1 HP guest
    # once the original environmental controller has actually taken over.
    if ($Slide) {
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        do { $v = View 1; if ($v.hero.frosted) { break }; Start-Sleep -Milliseconds 150 } while ([DateTime]::UtcNow -lt $deadline)
        if (!$v.hero.frosted) { throw "Not exposed to frost: $($v.hero)" }
    }
    Save-Side 1 'traverse' (Walk 1 $outward $target)
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $v = View 1
        $attached = if ($Slide) { $v.hero.sliding } else { $v.hero.inWater }
        if ($attached) { break }
        Start-Sleep -Milliseconds 60
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'attached' $v
    if (!$attached) { throw "Guest did not enter traversal: $($v.hero)" }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"cheats":{"invincible":false},"stats":{"health":1}}'))
    Save-Side 1 'armed' (Call-Side 1 'legacy' @{target='@state';slot=2;payload=$payload})
    $trace = [Collections.Generic.List[object]]::new()
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $v = View 1
        $trace.Add($v.hero)
        $down = Event-Line 1 "client\.down .*scene=$scene "
        if ($down) { break }
        Start-Sleep -Milliseconds 80
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'traversal-trace' $trace
    if (!$down -or $down.Line -notmatch 'landing=True .*terrainHazard=True inPlace=False rushingWater=False frostTraversal=True') {
        throw "No safe lethal frost interception during traversal: $($down.Line) $($v.hero)"
    }
    Write-Host $down.Line
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do { $q = View 0; if ($q.objects.Count) { break }; Start-Sleep -Milliseconds 100 } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 0 'cocoon' $q
    Save-Side 1 'down' (View 1)
    $marker = $q.objects[0]
    if ($q.objects.Count -ne 1) { throw 'Host did not see a single cocoon.' }
    Write-Host "Host at $($q.hero.x),$($q.hero.y); cocoon $($marker.x),$($marker.y); guest $($v.hero)"
    if ([Math]::Abs($marker.y-$q.hero.y) -gt .6) { throw 'Cocoon not on the safe bank.' }
    $sign = if ($Slide) { -1 } else { 1 }
    if (($marker.x-$q.hero.x)*$sign -lt 1.8) { Save-Side 0 'space' (Walk 0 $inward ($marker.x-3*$sign)) }
    Save-Side 0 'aim' (Walk 0 $outward ($marker.x-1.15*$sign))
    foreach ($i in 1,2) {
        Save-Side 0 "strike-$i" (Call-Side 0 'input.route' @{scene=$scene;steps=@(@{ms=160;keys=@('Attack')},@{ms=350;keys=@()})})
    }
    if (!(Event-Line 1 'client\.revived kind=needle serial=1 .*hp=1 ')) { throw 'No needle revive.' }
    $ready = Call-Side 1 'wait.until' @{scene=$scene;roomReady=$true;heroCanInput=$true;heroOnGround=$true;timeoutMs=3500}
    $v = View 1
    Save-Side 1 'revive' $v
    if (!$ready.matched -or !$v.hero.bodyEnabled -or $v.hero.sliding -or $v.hero.inWater) { throw "Guest did not regain control on land: $($v.hero)" }
    Save-Side 1 'walk' (Walk 1 $inward ($v.hero.x-4*$sign))
    $moved = View 1
    Save-Side 1 'moved' $moved
    if ($moved.hero.frosted -or !$moved.hero.canInput -or ($v.hero.x-$moved.hero.x)*$sign -lt 3) { throw "Guest did not walk: $($moved.hero)" }
    $null = Call-Side 1 'legacy' @{target='@room-chat';argument='/tp "SilkHost"'}
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do { $arrived = Event-Line 1 "\[tp\] arrived mode=same-scene scene=$scene\b"; if ($arrived) { break }; Start-Sleep -Milliseconds 100 } while ([DateTime]::UtcNow -lt $deadline)
    $back = View 1
    Save-Side 1 'teleported' $back
    if (!$arrived -or [Math]::Abs($back.hero.x-$marker.x) -gt 3) { throw 'Guest did not teleport.' }
    # Walk across the next 1.75 s frost tick, without enabling invincibility.
    if ($Slide) {
        Save-Side 1 'after-tick' (Call-Side 1 'input.route' @{scene=$scene;steps=@(@{ms=1000;keys=@('Right')},@{ms=820;keys=@('Left')})})
        $v = View 1
        if (!$v.hero.canInput -or $v.playerData.health -ne 1 -or (Event-Line 1 'client\.down serial=2 ')) { throw 'Frost instantly downed the revived guest.' }
    }
    Write-Host "PASS: $scene traversal, needle revive, movement and same-scene TP."
} finally {
    if ($roomCase) { foreach ($side in 0,1) { try { Save-Side $side 'end' (View $side) } catch { Write-Warning $_.Exception.Message } } }
    Stop-RoomTestClients $started
}
