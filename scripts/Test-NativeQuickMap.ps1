[CmdletBinding()]
param(
    [string]$HostProfile = 'report-map-a',
    [string]$GuestProfile = 'report-map-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
$started = [Collections.Generic.List[string]]::new()
$scenes = @('Tut_02','Tut_01')
$names = @('SilkHost','SilkGuest')

function Enter-Scene($side, $scene, $gate) {
    $receipt = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target=$scene; argument=$gate; slot=$side+1} 40
    $receipt | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "entry-$scene.json")
    if ($receipt.status -ne 'arrived') { throw "$($names[$side]) failed to enter $scene/$gate" }
}

function Wait-Playable($side) {
    $ready = Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{
        scene=$scenes[$side]; slot=$side+1; connected=$true; roomReady=$true; ready=$true
        heroCanInput=$true; heroOnGround=$true; timeoutMs=12000
    } 15
    if (!$ready.data.matched) { throw "$($names[$side]) not ready in $($scenes[$side])" }
}

function Assert-QuickMap($side, $route) {
    $trace = $route.quickMap
    $events = @($trace.events)
    $samples = @($trace.samples)
    $held = @($samples | Where-Object { $_.ms -ge 900 -and $_.ms -le 3400 })
    $last = $samples[-1]
    $name = $names[$side]
    if ($route.phase -ne 'finished' -or $route.inputTicks -le 0 -or $events.Count -lt 2 -or
        !$events[0].quick -or $events[0].zone -ne 'MOSS_CAVE' -or $events[-1].quick -or
        $held.Count -lt 8 -or $held[-1].ms - $held[0].ms -lt 1800) {
        throw "$name did not hold and release the native quick map. Events: $($events | ConvertTo-Json -Compress)"
    }
    $offPositionSince = $null
    foreach ($sample in $held) {
        $peer = @($sample.markers | Where-Object { $_.name -eq $names[1-$side] -and $_.scene -eq $scenes[1-$side] })
        if (!$sample.pressed -or $sample.state -ne 'Map Idle' -or !$sample.native -or !$sample.open -or $sample.count -ne 1 -or
            $peer.Count -ne 1 -or !$peer[0].fresh -or !$peer[0].hasMap -or !$peer[0].active -or !$peer[0].visible) {
            throw "$name lost the teammate marker: $($sample | ConvertTo-Json -Depth 5 -Compress)"
        }
        # A new presence can arrive between the service's 250 ms marker ticks.
        if ($peer[0].atPeer) { $offPositionSince = $null }
        elseif ($null -eq $offPositionSince) { $offPositionSince = $sample.ms }
        elseif ($sample.ms - $offPositionSince -gt 300) {
            throw "$name marker did not catch up within a refresh: $($sample | ConvertTo-Json -Depth 5 -Compress)"
        }
    }
    if ($last.pressed -or $last.state -ne 'Inactive' -or $last.native -or $last.open -or $last.count -ne 0 -or ($last.markers | Where-Object active)) {
        throw "$name failed to hide the teammate marker on release: $($last | ConvertTo-Json -Depth 5 -Compress)"
    }
    Write-Host "$name PASS: $($held.Count) visible marker samples $($held[0].ms)..$($held[-1].ms) ms; hidden on release."
}

try {
    $fixtures = @('host-default.dat','guest-default.dat') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" }
    $case = Initialize-RoomTestCase -Profiles @($HostProfile,$GuestProfile) -Fixtures $fixtures -Case 'native-quick-map' `
        -Port (Get-FreeUdpPort) -Started $started -SkipBuild:$UsePrebuilt.IsPresent -SequentialJoin $true `
        -FixtureState @{cheats=@{invincible=$true}; playerFlags=@{bindCutscenePlayed=$true; HasMossGrottoMap=$true}}
    Enter-Scene 0 Tut_02 right1
    Enter-Scene 1 Tut_02 right1
    Enter-Scene 1 Tut_01 left1
    foreach ($side in 0,1) { Wait-Playable $side }

    # Collect both views before asserting so a regression on one side preserves both traces.
    $routes = @{}
    foreach ($side in 0,1) {
        $run = $case.Runs[$side].Data
        $dir = $case.CaseDirs[$side]
        $route = (Invoke-RoomRpc $run 'input.route' @{scene=$scenes[$side]; uiRoute=$true; traceMap=$true; steps=@(
            @{keys=@('QuickMap'); ms=3600}, @{keys=@(); ms=1200}
        )} 12).data
        $routes[$side] = $route
        $route | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $dir 'quick-map.json') -Encoding UTF8
        Copy-Item -LiteralPath $route.quickMap.shot -Destination (Join-Path $dir 'quick-map.png')
        Wait-Playable $side
    }
    foreach ($side in 0,1) { Assert-QuickMap $side $routes[$side] }
} finally {
    Stop-RoomTestClients $started
}
