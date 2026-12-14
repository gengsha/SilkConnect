[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host-default.dat', 'guest-default.dat' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" })
$started = [Collections.Generic.List[string]]::new()

function Invoke-Side([int]$side, [string]$method, [hashtable]$parameters) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters).data
}

function Invoke-Probe([int]$side, [string]$target, [string]$argument = '') {
    Invoke-Side $side 'legacy' @{ target = $target; slot = $side + 1; argument = $argument }
}

function Set-Flags([int]$side, [hashtable]$flags) {
    $json = @{ playerFlags = $flags } | ConvertTo-Json -Depth 4 -Compress
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-Side $side 'legacy' @{ target = '@state'; slot = $side + 1; payload = $payload }
}

function Wait-Check([string]$description, [scriptblock]$predicate) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $result = & $predicate
        if ($result) { return $result }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $description."
}

function Assert-Popup([int]$side, [string]$id, [string]$icon) {
    $slot = $side + 1
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    $pattern = "\[progress\] popup slot=$slot id=$id "
    $popup = Wait-Check "$id popup" { Select-RoomTestLog -LiteralPath $log -Pattern $pattern | Select-Object -First 1 }
    $commit = Select-RoomTestLog -LiteralPath $log -Pattern "\[progress\] committed slot=$slot ids=(?:[^, ]+,)*$id(?:,|$)" | Select-Object -First 1
    if (!$commit -or $commit.LineNumber -ge $popup.LineNumber -or $popup.Line -notmatch "name=`"[^`"]+`" sprite=$([regex]::Escape($icon))(?:\(Clone\))?`$") {
        throw "Expected saved $id with icon $icon. Found $($popup.Line)"
    }
    Write-Host $popup.Line
}

try {
    $fixture = @{ stats = @{ rosaries = 40 }; playerFlags = @{ UnlockedFastTravel = $true; defeatedBellBeast = $true; bindCutscenePlayed = $true } }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'melody-station-sync' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $null = Invoke-Probe 0 'Belltown_07' 'left1'
    $null = Invoke-Probe 1 'Bellway_02' 'left1'
    $null = Invoke-Side 0 'wait.until' @{ scene = 'Belltown_07'; heroCanInput = $true; timeoutMs = 12000 }
    $null = Invoke-Side 1 'wait.until' @{ scene = 'Bellway_02'; heroCanInput = $true; timeoutMs = 12000 }

    $icons = [ordered]@{
        MelodyArchitect = 'QI_Main__0001_architect_lit'
        MelodyConductor = 'QI_Main__0000_conductor_lit'
        MelodyLibrarian = 'QI_Main__0002_librarian_lit'
    }
    $flags = @($icons.Keys | ForEach-Object { "Has$_" }) + @('UnlockedMelodyLift', 'MelodyLiftCanReturn')
    $hostBefore = Invoke-Side 0 'scene.query' @{ playerDataFields = $flags }
    if (@($flags | Where-Object { $hostBefore.playerData.$_ -ne $false }).Count) { throw 'Expected a host without melodies or lift progress.' }
    Set-Flags 1 @{ HasMelodyArchitect = $true; HasMelodyConductor = $true; HasMelodyLibrarian = $true;
        UnlockedMelodyLift = $true; MelodyLiftCanReturn = $true }
    foreach ($id in $icons.Keys) { Assert-Popup 0 $id $icons[$id] }
    $hostAfter = Invoke-Side 0 'scene.query' @{ playerDataFields = $flags }
    if ($hostAfter.scene -cne $hostBefore.scene -or $hostAfter.visit -ne $hostBefore.visit -or
        @($flags[0..2] | Where-Object { $hostAfter.playerData.$_ -ne $true }).Count -or
        $hostAfter.playerData.UnlockedMelodyLift -ne $false -or $hostAfter.playerData.MelodyLiftCanReturn -ne $false) {
        throw 'Expected all three melodies on the host in place with both lift flags false.'
    }

    $station = 'BellwayDeepDocks'
    $null = Invoke-Probe 1 '@progress-bellway-open'
    $before = Wait-Check 'native station confirmation' {
        $state = Invoke-Probe 1 '@progress-bellways'
        if ($state.childState -ceq 'Confirm' -and $state.nativeYesReady) { $state }
    }
    if ($before.owned -ccontains $station -or $before.rosaries -ne 40) { throw 'Expected the unowned station and 40 rosaries.' }
    Set-Flags 0 @{ UnlockedDocksStation = $true }
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $null = Wait-Check "$station receipt" { Select-RoomTestLog -LiteralPath $guestLog -Pattern "\[progress\] received id=$station`$" | Select-Object -First 1 }
    if ((Invoke-Probe 1 '@progress-bellways').owned -ccontains $station) { throw 'Expected the shared station to wait for native confirmation.' }
    $null = Invoke-Probe 1 '@progress-bellway-confirm'
    Assert-Popup 1 $station 'pin_stag_station_shop_icon'
    $after = Invoke-Probe 1 '@progress-bellways'
    if ($after.owned -cnotcontains $station -or $after.rosaries -ne 40 -or $after.heroControlRelinquished -or
        $after.tolls[0].floorClosed -ne $false -or
        @(Select-RoomTestLog -LiteralPath $guestLog -Pattern "\[progress\] popup slot=2 id=$station ").Count -ne 1) {
        throw 'Expected the unlocked station, an open floor, returned controls, 40 rosaries and exactly one popup.'
    }
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    foreach ($id in $icons.Keys) {
        if (@(Select-RoomTestLog -LiteralPath $hostLog -Pattern "\[progress\] popup slot=1 id=$id ").Count -ne 1) {
            throw "Expected exactly one popup for $id."
        }
    }
}
finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
