[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28578,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CoralTowerCase.ps1')
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'coral-death' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    Enter-Tower
    Start-TowerSection 2
    Test-TowerChamber 2
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $frames = @(Select-RoomTestLog $guestLog '\[combat\] corpse\.frame encounter=133 entity=(\d+) body=.+ renderer=True')
    $bodies = @($frames | Where-Object Line -Match 'body=Corpse Coral Big Jellyfish\(Clone\)')
    $slots = @(Select-RoomTestLog $hostLog '\[world-combat\] bind .*encounter=133 .*entity=(\d+) .*prefab=@corpse/Corpse Coral Big Jellyfish/(\d+) dynamic=True')
    $replicas = @(Select-RoomTestLog $guestLog '\[combat\] corpse.enemy entity=(\d+) prefab=@corpse/Corpse Coral Big Jellyfish/(\d+) hp=5 frozen=True renderer=True')
    Save-Tower 0 offspring @($slots | ForEach-Object Line)
    Save-Tower 1 offspring @($replicas | ForEach-Object Line)
    Save-Tower 1 bodies @(Select-RoomTestLog $guestLog '\[combat\] corpse.frame' | ForEach-Object Line)
    if ($bodies.Count -ne 1 -or $slots.Count -ne 5 -or $replicas.Count -ne 5) {
        throw "Expected one rendered body and five live children. Bodies=$($bodies.Count), authority=$($slots.Count), guest=$($replicas.Count)"
    }
    foreach ($id in 1..21) {
        if (@($frames | Where-Object { $_.Matches[0].Groups[1].Value -ceq [string]$id }).Count -ne 1) {
            throw "Expected exactly one rendered death for chamber enemy $id"
        }
    }
    foreach ($i in 0..4) {
        $slot = @($slots | Where-Object { $_.Matches[0].Groups[2].Value -ceq [string]$i })
        $copy = @($replicas | Where-Object { $_.Matches[0].Groups[2].Value -ceq [string]$i })
        if ($slot.Count -ne 1 -or $copy.Count -ne 1 -or $slot[0].Matches[0].Groups[1].Value -cne $copy[0].Matches[0].Groups[1].Value) {
            throw "Spawned enemy slot $i mismatched"
        }
        $entity = $slot[0].Matches[0].Groups[1].Value
        $deaths = @(Select-RoomTestLog $guestLog "\[combat\] presentation.play kind=WorldDeathEffect entity=$entity ")
        $renders = @($frames | Where-Object { $_.Matches[0].Groups[1].Value -ceq $entity })
        if ($deaths.Count -ne $renders.Count) { throw "Child $entity received $($deaths.Count) deaths but rendered $($renders.Count) bodies" }
    }
    Write-Host "Verified 21 native death bodies and five rendered enemy replicas. Evidence: $($roomCase.CaseDirs -join ', ')"
} finally {
    Stop-RoomTestClients $started
}

