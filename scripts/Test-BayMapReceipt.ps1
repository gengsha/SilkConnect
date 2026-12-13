[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

function Invoke-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 20) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}

function Read-Maps([int]$Side) {
    Invoke-Side $Side 'legacy' @{ target = '@progress-maps'; slot = $Side + 1 }
}

function Save-Evidence([int]$Side, [string]$Name, $Value) {
    $Value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Name.json") -Encoding UTF8
}

try {
    $fixture = @{ playerFlags = @{ HasBayTownMap = $false } }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'bay-map-receipt' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        if ($run.gameVersion -cne '1.1.33339' -or [string]$run.steamBuild -cne '27278562') { throw 'Unexpected DLC build.' }
    }
    foreach ($side in 0, 1) {
        $arrival = Invoke-Side $side 'legacy' @{ target = 'Bay_Shop'; argument = 'left1'; slot = $side + 1 } 35
        Save-Evidence $side 'arrival' $arrival
        $ready = Invoke-Side $side 'wait.until' @{ scene = 'Bay_Shop'; roomReady = $true; heroCanInput = $true; timeoutMs = 15000 } 20
        Save-Evidence $side 'ready' $ready
        if (!$ready.matched) { throw "Side $side did not become playable in Bay_Shop." }
    }
    $before = Read-Maps 1
    $beforeMap = $before.assets | Where-Object id -CEQ BayTownMap
    if (!$beforeMap -or $beforeMap.owned) { throw 'Guest did not start without BayTownMap.' }
    Save-Evidence 1 'before' $before

    # Drive the existing save-to-room-to-guest path with a committed host claim.
    $claimJson = @{ playerFlags = @{ HasBayTownMap = $true } } | ConvertTo-Json -Depth 4 -Compress
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($claimJson))
    $source = Invoke-Side 0 'legacy' @{ target = '@state'; slot = 1; payload = $payload } 30
    Save-Evidence 0 'claim' $source
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    do {
        $offered = Select-RoomTestLog $hostLog '\[progress\] ledger .*id=BayTownMap$' | Select-Object -First 1
        if ($offered) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$offered) { throw 'Host claim did not reach the room ledger.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    $after = $null
    do {
        $after = Read-Maps 1
        $map = $after.assets | Where-Object id -CEQ BayTownMap
        if ($map.owned -and $map.sprite -and $map.name) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 1 'after' $after
    if (!$map.owned -or !$map.sprite -or !$map.name) { throw 'Guest did not receive BayTownMap with its native sprite and name.' }
    if ($after.rosaries -ne $before.rosaries) { throw 'Remote BayTownMap changed the guest rosary balance.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    do {
        $commit = Select-RoomTestLog $guestLog '\[progress\] committed slot=2 ids=(?:[^, ]+,)*BayTownMap(?:,|$)' | Select-Object -First 1
        if ($commit) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$commit) { throw 'Guest BayTownMap was not committed to the isolated save.' }
    Write-Host 'BayTownMap synchronized and committed to the guest save with the native asset and unchanged rosaries.'
} finally {
    Stop-RoomTestClients $started
}
