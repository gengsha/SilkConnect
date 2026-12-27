[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28569,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$arena = 'Memory_Coral_Tower'
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{ Needolin = $true; 'Elegy of the Deep' = $true; 'Beastling Call' = $false }
    playerFlags = @{ blackThreadWorld = $true }
}
$started = [Collections.Generic.List[string]]::new()
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'coral-bindings' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{ target = $arena; argument = 'door_wakeInMemory'; slot = $side + 1 } 40
        $entry | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] 'native-entry.json') -Encoding UTF8
    }
    $missing = @()
    foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        $arrival = Invoke-RoomRpc $run 'wait.until' @{
            timeoutMs = 15000; scene = $arena; ready = $true; connected = $true; roomReady = $true; heroCanInput = $true
            fsm = @{ name = 'door_wakeInMemory'; fsmName = 'Wake Up'; state = 'End'; includeInactive = $true }
        } 20
        $arrival | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] 'awake.json') -Encoding UTF8
        if (!$arrival.data.matched) { throw "Client $side failed native memory entry." }
        $view = Invoke-RoomRpc $run 'scene.query' @{ rootName='Battle Scenes'; nameRegex='^Battle Scene Chamber [1-4]$'; includeInactive=$true; limit=8 } 10
        $view | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] 'chambers.json') -Encoding UTF8
        if (@($view.data.objects).Count -ne 4) { throw "Client $side missing native chambers." }
        $lines = @(Select-RoomTestLog $run.liveBepInExLog '\[encounter\] (bound|bind.rejected) scene=Memory_Coral_Tower ' | ForEach-Object Line)
        $lines | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] 'bindings.log') -Encoding UTF8
        $lines | ForEach-Object { Write-Host "Client $side $_" }
        foreach ($id in 132..135) {
            if (!($lines -match "bound scene=$arena .* id=$id$")) { $missing += "client=$side encounter=$id" }
        }
    }
    if ($missing.Count) { throw "Unbound: $($missing -join ', ')" }
    $registry = Invoke-RoomRpc $roomCase.Runs[1].Data 'legacy' @{ target = '@fsm-registry-fixture'; slot = 2 } 10
    $registry | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[1] 'fsm-registry.json') -Encoding UTF8
    if (!$registry.data.repaired) { throw 'Guest could not recover native lookup after a stale FSM and duplicate registration.' }
    Write-Host "Guest recovered native FSM lookup: $($registry.data.lookup)"
    Write-Host "Both clients bound all four native Coral Tower chambers. Evidence $($roomCase.CaseDirs -join ', ')"
} finally {
    Stop-RoomTestClients $started
}
