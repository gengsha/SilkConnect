[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [string]$OutputPath,
    [switch]$FromMemoryEnding
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$runs = @($profiles | ForEach-Object { Get-RoomTestRun $_ (Get-RoomTestPluginHash) (Get-RoomTestHarnessHash) })
if (!$OutputPath) { $OutputPath = Join-Path $PSScriptRoot ('../artifacts/shrine-continuation/' + [guid]::NewGuid().ToString('N') + '/report.json') }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$dir = Split-Path -Parent $OutputPath
[void](New-Item -ItemType Directory -Path $dir -Force)
$bossPath = 'Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]'
$results = [Collections.Generic.List[object]]::new()
function Evidence([int]$Side, [string]$Label, $Value) {
    [IO.File]::WriteAllText((Join-Path $dir ("$Side-$Label.json")), ($Value | ConvertTo-Json -Depth 30), [Text.UTF8Encoding]::new($false))
}
try {
    if ($FromMemoryEnding) {
        foreach ($side in 0,1) {
            $start = (Invoke-RoomRpc $runs[$side].Data 'scene.query' @{ playerDataFields=@('spinnerDefeated','hasNeedolin');limit=1 }).data
            Evidence $side 'before' $start
            if ($start.scene -ne 'Memory_Needolin' -or !$start.playerData.spinnerDefeated -or !$start.playerData.hasNeedolin) { throw 'Return requires both native Needolin grants and Memory arrivals.' }
            $null = Invoke-RoomRpc $runs[$side].Data 'debug.shrinePresentation' @{}
        }
        # Start at the final orb's authored MEMORY END event. Let the game's
        # Memory Control run its ending and choose the real Shrine return door.
        $endSpecs = @(foreach ($side in 0,1) {
            @{ RunData=$runs[$side].Data; Method='fsm.act'; Params=@{name='Memory Control';fsmName='Memory Control';action='sendEvent';event='MEMORY END'} }
        })
        $ending = @(Invoke-RoomRpcParallel $endSpecs)
        foreach ($side in 0,1) {
            Evidence $side 'memory-end' $ending[$side]
            if ($ending[$side].data.stateAfter -ne 'End Pause') { throw "Memory Control did not accept MEMORY END for $($profiles[$side])." }
            $arrival = Invoke-RoomRpc $runs[$side].Data 'wait.until' @{ timeoutMs=30000;scene='Belltown_Shrine';ready=$true;playerDataBool=@{spinnerDefeated=$true;hasNeedolin=$true} } 35
            Evidence $side 'memory-native-arrival' $arrival
            if (!$arrival.data.matched) { throw "Native Memory return did not reach the Shrine for $($profiles[$side])." }
        }
    }
    for ($side = 0; $side -lt 2; $side++) {
        if (!$FromMemoryEnding) {
            $start = (Invoke-RoomRpc $runs[$side].Data 'scene.query' @{ playerDataFields = @('spinnerDefeated','hasNeedolin'); limit = 1 }).data
            Evidence $side 'before' $start
            if ($start.scene -ne 'Memory_Needolin' -or !$start.playerData.spinnerDefeated -or !$start.playerData.hasNeedolin) { throw 'Continuation requires a visitor with the preceding native reward and Memory result.' }
            # Explicit native transition setup for an owned-completed arrival. This
            # does not claim to complete the Memory puzzle or its physical return.
            $arrival = Invoke-RoomRpc $runs[$side].Data 'legacy' @{ target='Belltown_Shrine'; argument='top1'; slot=$side+1 } 45
            Evidence $side 'completed-native-arrival' $arrival
        }
        $null = Invoke-RoomRpc $runs[$side].Data 'legacy' @{ target='@encounter-jump-walk'; argument='52.08'; slot=$side+1 } 20
        $until = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $combat = (Invoke-RoomRpc $runs[$side].Data 'legacy' @{ target='@combat'; slot=$side+1 }).data
            $boss = @($combat.nativeBosses | Where-Object id -eq 501)[0]
            if ($boss.entered -and $boss.continued -and $boss.ownedOnArrival -and $boss.barriersReleased) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $until)
        Evidence $side 'owned-completed-continuation' $combat
        if (!$boss.entered -or !$boss.continued -or !$boss.ownedOnArrival -or !$boss.barriersReleased -or $boss.localAftermath) { throw 'Owned completion failed to continue without replaying the local reward sequence.' }
        if ($FromMemoryEnding) {
            $trace = (Invoke-RoomRpc $runs[$side].Data 'debug.shrinePresentation' @{stop=$true}).data
            Evidence $side 'memory-return-presentation' $trace
            $replays = @($trace.events | Where-Object { $_.kind -in 'state','fakeStaggerReplay' })
            $reanimated = @($combat.worldObjects | Where-Object { $_.encounter -eq 501 -and ($_.samples -gt 0 -or ($_.prefab -eq 'Spinner Boss' -and $_.active)) })
            if ($replays.Count -or $reanimated.Count -or $boss.nativeAftermathEntered) { throw "The completed Shrine replayed its fight or aftermath for $($profiles[$side])." }
        }
        $index = Invoke-RoomRpc $runs[$side].Data 'combat.sceneIndexCheck' @{} 15
        Evidence $side 'scene-index-equivalence' $index
        if (!$index.data.matched) { throw 'Read-only scene index/proxy reference equivalence failed.' }
        $native = (Invoke-RoomRpc $runs[$side].Data 'scene.query' @{ pathContains=($bossPath+'/Gates[0]'); components=@('PlayMakerFSM','Collider2D'); includeInactive=$true; limit=40 }).data
        Evidence $side 'released-local-gates' $native
        if (@($native.objects.colliders | Where-Object { $_.active -and !$_.trigger }).Count) { throw 'A native Shrine barrier collider is still closed.' }
        $left = Invoke-RoomRpc $runs[$side].Data 'input.route' @{ scene='Belltown_Shrine'; steps=@(@{ms=5000;keys=@('Left');stopWhen=@{xLte=32}},@{ms=150;keys=@()}) } 8
        Evidence $side 'left-gate-crossing' $left
        if ($left.data.x -gt 35) { throw 'Native movement did not cross the left battle gate.' }
        $right = Invoke-RoomRpc $runs[$side].Data 'legacy' @{ target='@encounter-jump-walk'; argument='98'; slot=$side+1 } 20
        Evidence $side 'right-exit-route' $right
        $exit = Invoke-RoomRpc $runs[$side].Data 'wait.until' @{ timeoutMs=20000;scene='Belltown_06';ready=$true;playerDataBool=@{spinnerDefeated=$true;hasNeedolin=$true} } 25
        Evidence $side 'native-right-exit' $exit
        if (!$exit.data.matched) { throw 'Native right1 exit did not reach Belltown_06.' }
        $results.Add([ordered]@{profile=$profiles[$side];ownedCompletedArrival=$true;leftGateCrossed=$true;rightExit='Belltown_06/left3';run=$runs[$side].Data})
    }
    $report = [ordered]@{ status='passed';completedUtc=[DateTime]::UtcNow.ToString('o');visitors=@($results.ToArray());memoryEnding=$FromMemoryEnding.IsPresent;limits=@('The Memory puzzles before the final orb event are outside this check.','Top gate inward traversal is covered by the preceding entry case; outward top exit remains comprehensive regression.','Completion-before-entry for an unowned visitor is a separate case.') }
} catch { $report = [ordered]@{status='failed';error=$_.Exception.Message;completedVisitors=@($results.ToArray())}; throw }
finally { if ($report) { [IO.File]::WriteAllText($OutputPath, ($report | ConvertTo-Json -Depth 16), [Text.UTF8Encoding]::new($false)) } }
$report | ConvertTo-Json -Depth 16 -Compress
