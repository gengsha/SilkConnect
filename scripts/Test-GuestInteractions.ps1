[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28571,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{ Needolin=$true }
    tools = @('Brolly Spike','White Ring','Quickbind','Dazzle Bind','Wisp Lantern','Revenge Crystal')
    crest = @{ id='Wanderer'; openSlots=@(2,3,4); tools=@{'0'='Thread Sphere';'2'='Lava Charm';'3'='';'5'='Compass';'6'='Rosary Magnet'} }
    playerFlags = @{ UnlockedFastTravel=$true; defeatedBellBeast=$true; UnlockedCityStation=$true; travelling=$false; UnlockedCityBellwayTube=$true }
}
$started = [Collections.Generic.List[string]]::new()
$city = 'Bellway_City'
function Invoke-Check([int]$side, [string]$method, $params, [string]$label) {
    $data = (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $params 35).data
    $file = Join-Path $roomCase.CaseDirs[$side] ('{0}-{1}.json' -f (Get-Date -Format HHmmssfff),$label)
    $data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $file -Encoding UTF8
    return $data
}
function Read-Interaction($action='read', $side=1, $scene=$city) {
    Invoke-Check $side 'legacy' @{target='@guest-interaction';argument=$action;fromScene=$scene;slot=$side+1} $action
}
function Press-Key([string]$key, [int]$release=300, $scene=$city, [int]$hold=110) {
    $route = Invoke-Check 1 'input.route' @{scene=$scene;uiRoute=$true;steps=@(
        @{keys=@($key);ms=$hold}, @{keys=@();ms=$release}
    )} $key
    if ($route.phase -notin 'finished','entered' -or $route.inputTicks -le 0) { throw "Input $key failed: $($route.phase)" }
}
function Wait-Control($scene, $side=1) {
    $ready = Invoke-Check $side 'wait.until' @{
        slot=$side+1; scene=$scene; connected=$true; roomReady=$true; ready=$true; heroCanInput=$true; heroOnGround=$true; timeoutMs=22000
    } 'ready'
    if (!$ready.matched) { throw "Client $side cannot play in $scene" }
}
function Enter-City($side) {
    $null = Invoke-Check $side 'legacy' @{target=$city;argument='left1';slot=$side+1} 'entry'
    Wait-Control $city $side
}
function Start-Interaction($marker) {
    $position = Read-Interaction $marker
    Wait-Control $city
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $now = Read-Interaction
        $available = $marker -ne 'bell' -or $now.Interaction -in 'Idle','Start Asleep'
        if ($available -and $now.prompt -and [Math]::Abs($position.x - $now.x) -lt 0.6) {
            # City randomly starts the beast asleep. Its first interaction is Hero Call, not Open map.
            if ($marker -eq 'bell' -and $now.Interaction -eq 'Start Asleep') {
                Press-Key Up
                $awake = Invoke-Check 1 'wait.until' @{
                    scene=$city; heroCanInput=$true; timeoutMs=10000
                    fsm=@{name='Bone Beast NPC';fsmName='Interaction';state='Idle'}
                } 'awake'
                if (!$awake.matched) { throw 'Bell Beast did not wake up.' }
                Write-Host 'Guest woke the sleeping Bell Beast.'
            }
            Press-Key Up
            return
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "No native prompt at $marker : $($now | ConvertTo-Json -Compress)"
}
function Assert-Host {
    Wait-Control $city 0
    $state = Read-Interaction read 0
    if ($state.inventory -or $state.map -or $state.atBench -or $state.station -ne 'City' -or
        ($state.saved -join '|') -ne $hostLoadout -or [Math]::Abs($state.x - $hostStart.x) -gt 0.3) { throw 'Guest action affected host.' }
}
function Assert-Equipment($state, $tool) {
    $slot = @($state.slots | Where-Object { $_.color -eq 'Blue' -and $_.index -eq 3 -and !$_.locked })
    if ($slot.Count -ne 1 -or $slot[0].item -ne $tool -or $state.mode -ne 'None' -or $state.picked -or
        ($state.saved -join '|') -ne "Thread Sphere||Lava Charm|$tool||Compass|Rosary Magnet") { throw "UI/save mismatch after equipping $tool" }
}
function Test-Travel($marker, $map, $source, $target, $destination) {
    Start-Interaction $marker
    $deadline = [DateTime]::UtcNow.AddSeconds(6)
    do {
        $ui = Read-Interaction
        if ($ui.active -and $ui.map -eq $map -and $ui.cooldown -le 0) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$ui.active -or $ui.cooldown -gt 0 -or $ui.map -ne $map -or $ui.choices[$ui.index] -ne $source) { throw "Wrong initial $map selection: $($ui | ConvertTo-Json -Compress)" }
    $origin = $ui.index
    for ($i=0; $i -lt $ui.choices.Count; $i++) {
        Press-Key Up
        $ui = Read-Interaction
        if (!$ui.active -or $ui.map -ne $map -or $ui.index -eq $origin) { throw "No progress in $map" }
        if ($ui.choices[$ui.index] -eq $target) { break }
    }
    if ($ui.choices[$ui.index] -ne $target) { throw "Cannot select $target in $map" }
    Assert-Host
    Press-Key MenuSubmit 480
    Wait-Control $destination
    $arrival = Read-Interaction read 1 $destination
    if ($arrival.map -or $arrival.inventory -or $arrival.saved[3] -ne 'White Ring') { throw "Invalid arrival at $destination" }
    Press-Key Left 220 $destination 230
    $after = Read-Interaction read 1 $destination
    if (!$after.canInput -or $after.x -gt $arrival.x - 0.5) { throw "Cannot move after $map" }
    Assert-Host
    Write-Host "$map $source -> $target : $destination, moved $($arrival.x) -> $($after.x), host unchanged."
}
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'guest-interaction' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        $entry = (Invoke-Check $side 'scene.query' @{limit=1} 'start').scene
        if ((Read-Interaction station $side $entry).station -ne 'City') { throw 'Bell Beast not at City.' }
        Enter-City $side
    }
    $hostStart = Read-Interaction read 0
    $hostLoadout = $hostStart.saved -join '|'
    $check = Invoke-Check 1 'legacy' @{target='@fsm-registry-fixture';slot=2} 'registry'
    if (!$check.repaired -or $check.lookup -ne 'Inventory Control') { throw 'Stale FSM lookup failed.' }
    Start-Interaction bench
    $rest = Invoke-Check 1 'wait.until' @{scene=$city;fsm=@{name='RestBench';fsmName='Bench Control';state='Resting'};timeoutMs=5000} 'rest'
    if (!$rest.matched) { throw 'Not resting.' }
    Press-Key OpenInventoryTools 950
    $start = Read-Interaction
    if (!$start.atBench -or !$start.inventory -or $start.crest -ne 'Wanderer' -or $start.tool -ne 'Brolly Spike' -or
        $start.saved[3] -or ($start.saved -join '|') -ne $hostLoadout) { throw 'Unexpected inventory starting state.' }
    Press-Key MenuSubmit 600
    Assert-Equipment (Read-Interaction) 'Brolly Spike'
    Press-Key Left
    if ((Read-Interaction).tool -ne 'White Ring') { throw 'Cannot select White Ring.' }
    foreach ($slot in 2,3) {
        if ($slot -eq 2) { Press-Key MenuSubmit 480 } else { Press-Key Right }
        $ui = Read-Interaction
        if ($ui.picked -ne 'White Ring' -or $ui.mode -ne 'PlaceTool' -or $ui.slot -ne $slot -or $ui.color -ne 'Blue') { throw "Cannot select blue slot $slot" }
    }
    Press-Key MenuSubmit 650
    Assert-Equipment (Read-Interaction) 'White Ring'
    Press-Key MenuCancel 800
    Press-Key Jump 850
    Wait-Control $city
    $exit = Read-Interaction
    if ($exit.atBench -or $exit.inventory -or $exit.saved[3] -ne 'White Ring') { throw 'Failed to leave bench with White Ring.' }
    Assert-Host
    Write-Host 'Guest filled blue slot, navigated from blue 2 to 3, replaced tool, left bench. Host unchanged.'
    Test-Travel bell FastTravelMap City Bonetown Bellway_01
    Enter-City 1
    Test-Travel tube TubeTravelMap CityBellway Hub Tube_Hub
    foreach ($client in $roomCase.Runs) {
        if (Select-RoomTestLog $client.Data.liveBepInExLog 'NullReferenceException|MissingReferenceException') { throw "Invalid reference on $($client.Data.profile)" }
    }
    Write-Host "Guest interactions passed. Evidence $($roomCase.CaseDirs -join ', ')"
} finally {
    Stop-RoomTestClients $started
}
