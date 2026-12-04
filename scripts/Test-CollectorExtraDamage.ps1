[CmdletBinding()]
param([string]$HostProfile = 'collector-extra-a', [string]$GuestProfile = 'collector-extra-b', [switch]$ReadyTimeout)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$case = $null
$report = [ordered]@{ status = 'failed'; samples = [ordered]@{} }

function Wait-BepInEx([int]$side, [string]$pattern, [int]$seconds = 15) {
    $log = $case.Runs[$side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $line = Select-String -LiteralPath $log -Pattern $pattern | Select-Object -Last 1 -ExpandProperty Line
        if ($line) { return $line }
        Start-Sleep -Milliseconds 160
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "No matching line on side $side for '$pattern'. See $log"
}

function Extra-Damage([int]$side, [string]$source, [int]$damage, [int]$before, [int]$after, [bool]$dead = $false) {
    $response = Invoke-RoomRpc $case.Runs[$side].Data 'combat.collectorExtraDamage' @{ source = $source; damage = $damage } 15
    if ($response.status -ne 'collectorExtraDamage' -or $response.data.before -ne $before -or
        $response.data.after -ne $after -or $response.data.dead -ne $dead) {
        throw "Unexpected Collector state on side $side ($source): $($response | ConvertTo-Json -Depth 6 -Compress)"
    }
    return $response.data
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $case = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'collector-extra' @{
        cheats = @{ invincible = $true }
    } $false $started
    $report.manifests = @($case.Runs.File)
    if ($ReadyTimeout) {
        $injected = Invoke-RoomRpc $case.Runs[0].Data 'fault.inject' @{
            target = 'network'; mode = 'drop'; channel = 'send:Combat'; kind = 'Ready'
        }
        if ($injected.status -ne 'faultStatus') { throw 'Unable to suppress the initial Collector acknowledgement.' }
    }
    for ($side = 0; $side -lt 2; $side++) {
        $null = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{
            target = 'Mosstown_02'; argument = 'bot2'; slot = $side + 1
        } 45
        $null = Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{
            scene = 'Mosstown_02'; ready = $true; heroCanInput = $true; timeoutMs = 20000
        } 25
        if ($side -eq 0) {
            if ($ReadyTimeout) {
                $report.samples.readyDropped = Wait-BepInEx 0 'event=fault\.netDropped .*channel="send:Combat" type=CombatPacket'
            } else {
                $report.authority = Wait-BepInEx 0 '\[combat\] authority .*epoch=1 hp=15$'
            }
        }
    }
    $authority = 0
    $replica = 1
    $epoch = 1
    if ($ReadyTimeout) {
        $report.samples.timeout = Wait-BepInEx 0 '\[combat\] authority timed out scene=Mosstown_02 epoch=1$' 28
        $authority = 1
        $replica = 0
        $epoch = 2
        $report.authority = Wait-BepInEx $authority '\[combat\] authority .*epoch=2 hp=15$'
    }
    $report.samples.replicaBaseline = Wait-BepInEx $replica "\[combat\] snapshot .*epoch=$epoch rev=1 hp=15 life=Alive$"
    $report.samples.replicaTickerRejected = Extra-Damage $replica 'ticker' 15 15 15
    $report.samples.replicaHitRejected = Extra-Damage $replica 'hit' 15 15 15
    $report.samples.authorityTicker = Extra-Damage $authority 'ticker' 2 15 13
    $report.samples.replicaAfterTicker = Wait-BepInEx $replica "\[combat\] snapshot .*epoch=$epoch rev=2 hp=13 life=Alive$"
    $report.samples.authorityHit = Extra-Damage $authority 'hit' 2 13 11
    $report.samples.replicaAfterHit = Wait-BepInEx $replica "\[combat\] snapshot .*epoch=$epoch rev=3 hp=11 life=Alive$"
    $report.samples.authorityTickerDeath = Extra-Damage $authority 'ticker' 11 11 0 $true
    $report.samples.replicaAfterDeath = Wait-BepInEx $replica "\[combat\] snapshot .*epoch=$epoch rev=4 hp=0 life=Dead$"
    $report.status = 'passed'
    Write-Host "Collector extra damage passed. Evidence $($case.CaseDirs[0])"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    if ($case) {
        $report | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'report.json') -Encoding utf8
    }
    Stop-RoomTestClients $started
}
