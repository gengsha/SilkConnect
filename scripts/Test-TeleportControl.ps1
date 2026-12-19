[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt,
    [switch]$ReuseClients
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}
function Warp([int]$Side, [string]$Scene, [string]$Gate = 'right1') {
    $from = (Rpc $Side 'scene.query' @{}).scene
    $null = Rpc $Side 'legacy' @{ target = $Scene; argument = $Gate; fromScene = $from; slot = $Side + 1 } 35
    $null = Rpc $Side 'wait.until' @{ scene = $Scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20
}
function Wait-Arrival([string]$Mode, [string]$Scene) {
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $entry = Select-RoomTestLog $guestLog "\[tp\] arrived mode=$Mode scene=$Scene\b" | Select-Object -First 1
        if ($entry) {
            $snapshot = Rpc 1 'scene.query' @{ playerDataFields = @('respawnScene', 'respawnMarkerName', 'respawnType') }
            if ($snapshot.scene -ne $Scene -or !$snapshot.hero.canInput -or $snapshot.hero.controlRelinquished -or $snapshot.inTransition) {
                throw "Arrival left guest unable to play: $($snapshot | ConvertTo-Json -Depth 5 -Compress)"
            }
            Write-Host $entry.Line
            return $snapshot
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $Mode teleport arrival in $Scene. See $guestLog."
}

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'tp-control' `
        @{ playerFlags = @{ bindCutscenePlayed = $true } } $ReuseClients.IsPresent $started -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    Warp 0 'Tut_02'
    Warp 1 'Tut_02'
    $null = Rpc 1 'legacy' @{ target = '@room-tp-control-fixture'; slot = 2 }
    $before = Rpc 1 'scene.query' @{ playerDataFields = @('respawnScene', 'respawnMarkerName', 'respawnType') }
    if ($before.hero.canInput -or !$before.hero.controlRelinquished -or $before.inTransition) {
        throw 'Fixture did not reproduce leftover hero locks in a settled scene.'
    }
    $null = Rpc 1 'legacy' @{ target = '@room-chat'; argument = '/tp SilkHost'; slot = 2 }
    $same = Wait-Arrival 'same-scene' 'Tut_02'
    $null = Rpc 1 'input.route' @{ scene = 'Tut_02'; steps = @(@{ keys = @('Left'); ms = 280 }) } 10
    $moved = Rpc 1 'scene.query' @{}
    if ($moved.scene -ne 'Tut_02' -or $moved.hero.x -gt $same.hero.x - 0.5) { throw 'Guest could not walk left after teleport.' }

    Warp 0 'Tut_03'
    $null = Rpc 1 'legacy' @{ target = '@room-chat'; argument = '/tp SilkHost'; slot = 2 }
    $cross = Wait-Arrival 'cross-scene' 'Tut_03'
    if ($cross.playerData.respawnScene -cne $before.playerData.respawnScene -or
        $cross.playerData.respawnMarkerName -cne $before.playerData.respawnMarkerName -or
        $cross.playerData.respawnType -ne $before.playerData.respawnType) { throw 'Teleport changed the guest respawn point.' }

    Warp 0 'Coral_Judge_Arena' 'left1'
    $null = Rpc 1 'legacy' @{ target = '@room-chat'; argument = '/tp SilkHost'; slot = 2 }
    $judge = Wait-Arrival 'cross-scene' 'Coral_Judge_Arena'
    $judgeBegin = Select-RoomTestLog $guestLog '\[tp\] begin mode=cross-scene targetScene=Coral_Judge_Arena\b' | Select-Object -First 1
    if (!$judgeBegin) { throw "Missing Coral_Judge_Arena teleport begin log. See $guestLog." }
    if ($judgeBegin.Line -match 'gate=door_caravanTravelEnd\b') { throw "Teleport entered Coral_Judge_Arena via unsafe caravan gate: $($judgeBegin.Line)" }
    if ($judge.playerData.respawnScene -cne $before.playerData.respawnScene -or
        $judge.playerData.respawnMarkerName -cne $before.playerData.respawnMarkerName -or
        $judge.playerData.respawnType -ne $before.playerData.respawnType) {
        throw "Coral_Judge_Arena teleport mutated guest respawn checkpoint: before=$($before.playerData | ConvertTo-Json -Compress) after=$($judge.playerData | ConvertTo-Json -Compress)"
    }
    [ordered]@{ locked = $before; same = $same; moved = $moved; cross = $cross; judge = $judge; judgeBegin = $judgeBegin.Line } | ConvertTo-Json -Depth 10 |
        Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[1] 'control.json') -Encoding utf8
    Write-Host "PASS: Same-scene teleport released hero locks and allowed movement. Cross-scene teleport (Tut_03 + Coral_Judge_Arena) avoided unsafe gates and preserved respawn. Evidence: $($roomCase.CaseDirs[1])"
} finally {
    Stop-RoomTestClients $started
}
