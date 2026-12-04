[CmdletBinding()]
param(
    [string]$HostProfile = 'p22-song04-a',
    [string]$GuestProfile = 'p22-song04-b',
    [string]$HostFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    [string]$GuestFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'),
    [int]$Port = 28361,
    [string]$EntryGate = 'left2',
    [Nullable[float]]$WalkX,
    [switch]$InspectOnly,
    [switch]$ApproachFixture,
    [switch]$ReadyTimeout,
    [switch]$Acolyte,
    [switch]$MotionEvidence,
    [switch]$KeepClients,
    [switch]$ReuseClients
)
$ErrorActionPreference = 'Stop'
if ($ReadyTimeout -and (!$ApproachFixture -or $InspectOnly)) { throw '-ReadyTimeout requires a full native arena test.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'MotionEvidence.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$fixture = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixture.cheats.invincible = $true
$fixture | Add-Member -MemberType NoteProperty -Name playerFlags -Value ([pscustomobject]@{
    completedLibraryEntryBattle = [bool]$Acolyte
    scholarAcolytesInLibrary_02 = [bool]$Acolyte
    completedLibraryAcolyteBattle = $false
})
$encounterId = if ($Acolyte) { 4 } else { 3 }
$otherId = if ($Acolyte) { 3 } else { 4 }
$sampleSequence = @(0, 0)

function Snapshot([int]$side, [string]$name) {
    $result = (& $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatInventory -NoArchive) | ConvertFrom-Json
    $sampleSequence[$side]++
    $file = Join-Path $roomCase.CaseDirs[$side] ("{0:000}-{1}.json" -f $sampleSequence[$side], $name)
    [IO.File]::WriteAllText($file, ($result | ConvertTo-Json -Depth 20))
    return $result
}

function Wait-Battle([int]$side, [scriptblock]$accept, [string]$label) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $sample = Snapshot $side $label
        $encounter = $sample.encounters | Where-Object id -EQ $encounterId
        if (& $accept $encounter) { return $sample }
        Start-Sleep -Milliseconds 175
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Library $encounterId did not reach $label. See $($roomCase.CaseDirs[$side])."
}
function Wait-LibraryLog([int]$side, [string]$pattern, [int]$seconds = 15) {
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $line = Select-String -LiteralPath $log -Pattern $pattern | Select-Object -Last 1 -ExpandProperty Line
        if ($line) { return $line }
        Start-Sleep -Milliseconds 160
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "No matching line for Library encounter $encounterId on side $side. See $log"
}
function Enter-Native([int]$side, [switch]$WaitForWave) {
    $route = Invoke-RoomRpc $roomCase.Runs[$side].Data 'input.route' @{
        scene = 'Library_02'; steps = @(@{ms=3300;keys=@('Right');stopWhen=@{xGte=76}},@{ms=400;keys=@()})
    } 15
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] 'native-entry-input.json'), ($route | ConvertTo-Json -Depth 20))
    $sample = if ($WaitForWave) {
        Wait-Battle $side { param($e) $e.started -and $e.currentEnemies -gt 0 } 'native-first-wave'
    } else {
        Wait-Battle $side { param($e) $e.started } 'native-entered-awaiting-authority'
    }
    if (@(($sample.encounters | Where-Object id -EQ $otherId) | Where-Object started).Count -ne 0) {
        throw 'The independent Library controller started with the selected encounter.'
    }
    return $sample
}
function Strike-Native([int]$side, [string]$path) {
    for ($round=0; $round -lt 3; $round++) {
        try { $file = & $debug -Profile $profiles[$side] -Slot ($side+1) -EncounterStrike $path }
        catch {
            if ($round -lt 2 -and $_.Exception.Message -match 'The native attack sequence did not settle') { continue }
            throw
        }
        $result=Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
        if ($result.defeated) { return }
    }
    throw "Native attacks did not clear $path."
}

try {
    $roomCase = Initialize-RoomTestCase $profiles @($HostFixture, $GuestFixture) $Port 'library' $fixture $ReuseClients.IsPresent $started
    for ($side = 0; $side -lt 2; $side++) {
        & $debug -Profile $profiles[$side] -Slot ($side + 1) -Scene Library_02 -Gate $EntryGate | Out-Host
        if ($null -ne $WalkX) {
            $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{ target = '@encounter-jump-walk'; slot = $side + 1; argument = [string]$WalkX }
            $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'wait.until' @{ timeoutMs = 15000; heroXMin = $WalkX - 1; heroXMax = $WalkX + 1 } 20
        }
        $data = Snapshot $side 'arrival'
        $query = Invoke-RoomRpc $roomCase.Runs[$side].Data 'scene.query' @{
            components = @('AlertRange', 'BattleScene', 'Gate', 'TransitionPoint'); limit = 200; includeFsmGraph = $true
        }
        [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] 'entry-objects.json'), ($query.data | ConvertTo-Json -Depth 24))
        Write-Host "Library arrival: $($roomCase.CaseDirs[$side])"
        foreach ($controller in $data.encounters) {
            Write-Host ($controller | Select-Object id,controller,started,currentWaveIndex,hero,entryTriggers,wakeTrigger,gateFsms | ConvertTo-Json -Depth 6 -Compress)
        }
    }
    if (!$InspectOnly) {
        if (!$ApproachFixture) { throw 'The complete arena test requires -ApproachFixture (west gate exterior); use -InspectOnly for exploration-route inspection.' }
        foreach ($side in 0,1) {
            $null=Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target='@combat-approach-library';slot=$side+1}
            $outside=Snapshot $side 'west-gate-fixture'
            $e=$outside.encounters | Where-Object id -EQ $encounterId
            if ($e.started -or $e.hero.x -ge 60) { throw 'The Library fixture crossed the native arena boundary.' }
        }
        if ($ReadyTimeout) {
            $null = Invoke-RoomRpc $roomCase.Runs[1].Data 'fault.inject' @{
                target = 'network'; mode = 'drop'; channel = 'send:Combat'; kind = 'EncounterReady'
            }
        }
        $null = Enter-Native 1 -WaitForWave:(!$ReadyTimeout)
        $outside = Snapshot 0 'host-still-outside'
        if (($outside.encounters | Where-Object id -EQ $encounterId).started) { throw 'Guest admission started the outside host controller.' }
        if ($ReadyTimeout) {
            $drop = Wait-LibraryLog 1 'event=fault\.netDropped .*channel="send:Combat" type=CombatPacket'
            $null = Enter-Native 0
            $timeout = Wait-LibraryLog 0 "\[encounter\] authority timed out scene=Library_02 encounter=$encounterId epoch=1$" 28
            $promoted = Wait-LibraryLog 0 "\[encounter\] local\.authority .*epoch=2 attempt=1 encounter=$encounterId$"
            $null = Wait-Battle 1 { param($e) $e.started -and $e.currentEnemies -gt 0 } 'native-first-wave-after-timeout'
            [IO.File]::WriteAllLines((Join-Path $roomCase.CaseDirs[0] 'authority-timeout.log'), [string[]]@($drop, $timeout, $promoted))
        } else {
            $null = Enter-Native 0 -WaitForWave
        }
        if ($MotionEvidence) { Start-MotionEvidence $roomCase 'library-native-waves' }
        for ($clear=0; $clear -lt 36; $clear++) {
            $sample=Snapshot 1 'native-clear-progress'
            $e=$sample.encounters | Where-Object id -EQ $encounterId
            if ($e.completionFlag) { break }
            $targets=@(for($wave=0;$wave -le $e.currentWaveIndex;$wave++) {
                $e.waves[$wave].enemies | Where-Object { $_.active -and !$_.dead -and $_.hp -gt 0 }
            })
            if ($targets.Count -eq 0) { Start-Sleep -Milliseconds 300; continue }
            Strike-Native 1 $targets[0].path
        }
        foreach ($side in 0,1) {
            $final=Wait-Battle $side { param($e) $e.completionFlag -and @($e.gateColliders | Where-Object active).Count -eq 0 } 'native-completed-open-gates'
            $other=$final.encounters | Where-Object id -EQ $otherId
            if ($other.started -or (!$Acolyte -and $other.completionFlag)) { throw 'Library terminal state crossed into the other controller.' }
            $exit=Invoke-RoomRpc $roomCase.Runs[$side].Data 'input.route' @{
                scene='Library_02';steps=@(@{ms=5000;keys=@('Right');stopWhen=@{xGte=99}},@{ms=5000;keys=@('Right');stopWhen=@{xGte=99}},@{ms=300;keys=@()})
            } 15
            [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] 'native-gate-exit.json'), ($exit|ConvertTo-Json -Depth 20))
            if ($exit.data.x -lt 97) { throw 'The native right arena exit remained blocked.' }
        }
        Write-Host "Library encounter $encounterId passed native admission, independent routing, needle clear, settlement and both local gate exits."
    }
} finally {
    if ($MotionEvidence -and $roomCase) { Save-MotionEvidence $roomCase 'library-finished' }
    if (!$KeepClients) { Stop-RoomTestClients $started }
}
