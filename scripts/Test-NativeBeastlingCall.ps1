[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28570,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{ 'Beastling Call' = $true }
    stats = @{ silk = 9 }
    playerFlags = @{ UnlockedFastTravel = $true; defeatedBellBeast = $true; UnlockedDocksStation = $true; travelling = $false }
}
$started = [Collections.Generic.List[string]]::new()
$destinations = @('Bellway_01', 'Bellway_02')
function Save-CallEvidence([int]$side, [string]$label, $value) {
    $value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json") -Encoding UTF8
}
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'beastling-call' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        $current = (Invoke-RoomRpc $run 'scene.query' @{} 10).data
        if ($current.scene -ne 'Tut_02') {
            Save-CallEvidence $side 'entry' (Invoke-RoomRpc $run 'legacy' @{ target='Tut_02'; argument='right1'; slot=$side+1 } 35)
        }
        $ready = Invoke-RoomRpc $run 'wait.until' @{
            scene='Tut_02'; connected=$true; roomReady=$true; ready=$true; heroCanInput=$true; heroOnGround=$true; timeoutMs=10000
        } 15
        Save-CallEvidence $side 'ready' $ready
        if (!$ready.data.matched) { throw "Client $side not ready to play Needolin." }
        $setup = (Invoke-RoomRpc $run 'legacy' @{ target='@beastling-call-fixture'; slot=$side+1 } 10).data
        Save-CallEvidence $side 'fixture' $setup
        Write-Host "Client $side landing and station: $($setup | ConvertTo-Json -Compress)"
        if (!$setup.clear -or $setup.destination -ne $destinations[$side]) { throw "Client $side has no valid native call position or station." }
        $settled = Invoke-RoomRpc $run 'wait.until' @{
            scene='Tut_02'; connected=$true; roomReady=$true; heroCanInput=$true; heroOnGround=$true; timeoutMs=5000
            heroXMin=($setup.x - 0.5); heroXMax=($setup.x + 0.5); heroYMin=($setup.y - 0.5); heroYMax=($setup.y + 0.5)
        } 10
        Save-CallEvidence $side 'settled' $settled
        if (!$settled.data.matched) { throw "Client $side did not settle on call terrain." }
    }
    foreach ($side in 0,1) {
        $check = (Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{ target='@beastling-call-fixture'; argument='check'; slot=$side+1 } 10).data
        Save-CallEvidence $side 'call-position' $check
        if (!$check.clear -or !$check.silk -or $check.station -ne $destinations[$side]) { throw "Invalid call position after physics settling: client=$side $($check | ConvertTo-Json -Compress)" }
    }
    $plan = @{ scene='Tut_02'; steps=@(
        # Native FT In + clearance take ~2.15s before the cancellable 3s Antic.
        # InControl steps are capped at 5s; keep the same keys held across the boundary.
        @{ ms=1150; keys=@('Needolin') }, @{ ms=3500; keys=@('Up','Needolin') },
        @{ ms=3000; keys=@('Up','Needolin') }, @{ ms=160; keys=@() }
    ) }
    $specs = @(foreach ($side in 0,1) {
        @{ RunData=$roomCase.Runs[$side].Data; Method='input.route'; Params=$plan; TimeoutSeconds=30 }
    })
    $routes = @(Invoke-RoomRpcParallel $specs)
    $failed = @()
    foreach ($side in 0,1) {
        $route = $routes[$side].data
        Save-CallEvidence $side 'call-route' $route
        $run = $roomCase.Runs[$side].Data
        $arrival = $null
        try {
            $arrival = Invoke-RoomRpc $run 'wait.until' @{
                timeoutMs=12000; scene=$destinations[$side]; connected=$true; roomReady=$true; heroCanInput=$true; ready=$true
            } 18
            Save-CallEvidence $side 'arrived' $arrival
        } catch {
            Save-CallEvidence $side 'arrival-error' $_.Exception.Message
        }
        $states = @(Select-RoomTestLog $run.liveBepInExLog '\[beastling\]' | ForEach-Object Line)
        Save-CallEvidence $side 'native-states' $states
        $states | ForEach-Object { Write-Host "Client $side $_" }
        $after = (Invoke-RoomRpc $run 'scene.query' @{
            nameRegex='^(Hornet|Bellbeast Children.*|Bone Beast NPC|door_fastTravelExit)$'; includePersistent=$true
            playerDataFields=@('FastTravelNPCLocation','UnlockedFastTravelTeleport','hasNeedolin','silk','travelling')
        } 10).data
        Save-CallEvidence $side 'post-call' $after
        Write-Host "Client $side phase=$($route.phase) scene=$($after.scene) gate=$($route.gate) input=$($after.hero.canInput)"
        if (!$arrival.data.matched -or !($states -match 'state=Children Arrive ') -or !$after.playerData.UnlockedFastTravelTeleport -or $after.scene -ne $destinations[$side] -or !$after.hero.canInput) { $failed += $side }
    }
    if ($failed.Count) { throw "Failed Beastling Call on clients: $($failed -join ', ')" }
    Write-Host "Both clients returned independently through native Beastling Call. Evidence $($roomCase.CaseDirs -join ', ')"
} finally {
    Stop-RoomTestClients $started
}
