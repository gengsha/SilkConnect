[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28561,
    [switch]$UsePrebuilt,
    [switch]$DropOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$failures = [Collections.Generic.List[string]]::new()

function Call-Side([int]$side, [string]$method, [hashtable]$arguments, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $arguments $timeout).data
}
function Legacy([int]$side, [string]$target, [string]$argument = '', [int]$timeout = 15) {
    Call-Side $side 'legacy' @{target = $target; argument = $argument; slot = $side + 1} $timeout
}
function Set-QuestFixture([int]$side, [string]$questState) {
    $state = @{ quests = @{'Pilgrim Rags' = $questState} }
    Set-Fixture $side $state
}
function Set-Fixture([int]$side, [hashtable]$state) {
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($state | ConvertTo-Json -Compress)))
    $null = Call-Side $side 'legacy' @{target = '@state'; payload = $payload; slot = $side + 1} 30
}
function Warp([int]$side, [string]$scene, [string]$gate) {
    $entry = Legacy $side $scene $gate 35
    Save-Evidence $side "entry-$scene" $entry
    $null = Call-Side $side 'wait.until' @{scene = $scene; heroCanInput = $true; timeoutMs = 12000} 15
}
function Save-Evidence([int]$side, [string]$name, $data) {
    $data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$name.json") -Encoding UTF8
}
function Find-Log([int]$side, [string]$pattern) {
    $path = $roomCase.Runs[$side].Data.liveBepInExLog
    @(Select-String -LiteralPath $path -Pattern $pattern | Where-Object LineNumber -gt $roomCase.LogOffsets[$path])
}
function Wait-Check([scriptblock]$condition, [string]$message, [int]$seconds = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 210
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $message
}

try {
    # Bone_04's native Pilgrims group is enabled by hasDash.
    $fixture = @{
        cheats = @{invincible = $true}
        abilities = @{'Swift Step' = $true}
        quests = @{'Pilgrim Rags' = 'accepted'}
    }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'local-quest' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    try {
        Set-QuestFixture 0 'unseen'
        Warp 0 'Bone_04' 'right1'
        Warp 1 'Bone_04' 'right1'
        $hostBefore = Legacy 0 '@progress-local-quest' 'state'
        $guestBefore = Legacy 1 '@progress-local-quest' 'state'
        Save-Evidence 0 'drop-before' $hostBefore
        Save-Evidence 1 'drop-before' $guestBefore
        if ($hostBefore.accepted -or !$guestBefore.accepted -or $hostBefore.count -ne 0 -or $guestBefore.count -ne 0) {
            throw 'Expected only the guest to have accepted Pilgrim Rags, with empty inventories.'
        }
        $actors = Call-Side 0 'scene.query' @{nameRegex = '^Pilgrim 01$'; includeInactive = $true; playerDataFields = @('hasDash')}
        Save-Evidence 0 'drop-candidates' $actors
        $actor = $actors.objects | Where-Object { $_.active -and $_.health -and !$_.health.dead } |
            Sort-Object x -Descending | Select-Object -First 1
        if (!$actor) { throw 'No active native Pilgrim 01 in Bone_04.' }
        Save-Evidence 0 'drop-source' $actor
        # TransformPath sibling indices can change as dying actors disappear.
        # Track this death by its stable world-combat entity, and only then inspect the corpses.
        $bindPattern = '\[world-combat\] bind .* entity=(\d+) path=' + [regex]::Escape($actor.path) + ' prefab='
        $entity = Wait-Check {
            $binding = Find-Log 0 $bindPattern | Select-Object -First 1
            if ($binding) { $binding.Matches[0].Groups[1].Value }
        } 'The room did not bind the selected Pilgrim.'
        $deathPattern = "\[combat\] presentation\.send kind=WorldDeathEffect entity=$entity\b"
        $null = Wait-Check {
            if ((Find-Log 0 $deathPattern).Count) { return $true }
            $hero = Call-Side 0 'scene.query' @{}
            if ($hero.hero.canAttack) {
                if ((Find-Log 0 $deathPattern).Count) { return $true }
                $null = Legacy 0 '@combat-attack' $actor.path
            }
        } 'Host needle did not kill the native Pilgrim 01.' 20
        $guestReady = Wait-Check {
            $sample = Legacy 1 '@progress-local-quest' 'state'
            if ($sample.pickup) { $sample }
        } 'Guest did not get a native corpse pickup.'
        $hostAfterDeath = Legacy 0 '@progress-local-quest' 'state'
        Save-Evidence 0 'drop-after-death' $hostAfterDeath
        Save-Evidence 1 'drop-after-death' $guestReady
        if ($hostAfterDeath.pickup -or $hostAfterDeath.corpses -ne 1 -or $guestReady.corpses -ne 1 -or
            (Find-Log 1 '\[combat\] quest-corpse\.local ').Count -ne 1) {
            throw 'The native death should yield one corpse per side and a pickup only for the eligible guest.'
        }
        $guestCollected = Legacy 1 '@progress-local-quest' 'collect'
        $hostAfter = Legacy 0 '@progress-local-quest' 'state'
        Save-Evidence 0 'drop-collected' $hostAfter
        Save-Evidence 1 'drop-collected' $guestCollected
        if ($guestCollected.count -ne 1 -or $hostAfter.count -ne 0) { throw 'The guest pickup should grant exactly one local Pilgrim Rag.' }
        for ($side = 0; $side -lt 2; $side++) {
            if ((Find-Log $side '\[world-drop\].*item=Pilgrim Rag\b').Count) { throw 'Pilgrim Rag entered the shared drop ledger.' }
        }
        Write-Host 'PASS Pilgrim Rags: host kill, one native corpse per side, guest-only pickup and inventory increment.'
    } catch { $failures.Add("Pilgrim Rags drop: $($_.Exception.Message)"); Write-Warning $failures[-1] }

    if ($DropOnly) {
        if ($failures.Count) { throw $failures[0] }
        return
    }

    try {
        # Bonetown's original TestGameObjectActivator assembles the board after either milestone.
        Set-Fixture 1 @{playerFlags = @{visitedShellwood = $true}}
        Warp 1 'Bonetown' 'right2'
        $boardBefore = Call-Side 1 'scene.query' @{nameRegex = '^Quest_Board$'; components = @('QuestBoardInteractable')}
        Save-Evidence 1 'quest-board-before' $boardBefore
        if (@($boardBefore.objects | Where-Object active).Count -ne 1) { throw 'Bonetown did not activate its assembled quest board.' }
        Set-QuestFixture 0 'completed'
        $null = Wait-Check {
            (Find-Log 1 '\[progress\] quest\.settled slot=2 id=QuestPilgrimRags\b').Count -eq 1
        } 'Guest did not settle the trusted host completion.' 24
        if ((Find-Log 1 '\[progress\] quest\.boardRefreshed scene=Bonetown').Count) { throw 'The board refreshed before interaction.' }
        $board = Legacy 1 '@progress-local-quest' 'open'
        Save-Evidence 1 'quest-board' $board
        if (!$board.completed -or (Find-Log 1 '\[progress\] quest\.boardRefreshed scene=Bonetown').Count -ne 1) {
            throw 'Opening the native board did not refresh exactly once using the settled quest state.'
        }
        Write-Host 'PASS Bonetown board: remote quest settlement succeeded and the board refreshed when opened.'
    } catch { $failures.Add("Bonetown quest board: $($_.Exception.Message)"); Write-Warning $failures[-1] }
    if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
} finally { Stop-RoomTestClients $started }
