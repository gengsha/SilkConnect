[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
function Save-Side([int]$side, [string]$label, $value) {
    $value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json") -Encoding UTF8
}
function Read-Pilgrims([int]$side) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data 'scene.query' @{
        nameRegex = '^Pilgrim 01$'; playerDataFields = @('CurrentCrestID')
    }).data
}
try {
    $state = @{ cheats = @{invincible = $true}; abilities = @{'Swift Step' = $true}; crest = @{id = 'Seafarer_v2'} }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'seafarer' $state $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256) evidence=$($roomCase.CaseDirs[$side])"
        $null = Invoke-RoomRpc $run 'legacy' @{target = 'Bone_04'; argument = 'right1'; slot = $side + 1} 35
        $ready = Invoke-RoomRpc $run 'wait.until' @{scene = 'Bone_04'; heroCanInput = $true; connected = $true; roomReady = $true; timeoutMs = 12000} 16
        if (!$ready.data.matched) { throw "Side $side was not ready in Bone_04." }
    }
    $guestRun = $roomCase.Runs[1].Data
    $hostRun = $roomCase.Runs[0].Data
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $before = Read-Pilgrims 0
        $replica = Read-Pilgrims 1
        $actor = $before.objects | Where-Object { $_.active -and $_.health.hp -gt 6 -and !$_.health.invincible } | Sort-Object x -Descending | Select-Object -First 1
        $copy = $replica.objects | Where-Object { $_.path -ceq $actor.path -and $_.active -and $_.health.hp -eq $actor.health.hp }
        if ($copy -and $replica.hero.canAttack) { break }
        Start-Sleep -Milliseconds 100
    } until ([DateTime]::UtcNow -gt $deadline)
    Save-Side 0 'before' $before
    Save-Side 1 'before' $replica
    if (!$copy -or !$replica.hero.canAttack -or $replica.playerData.CurrentCrestID -cne 'Seafarer_v2') { throw 'No matching Seafarer replica target.' }
    $strike = Invoke-RoomRpc $guestRun 'legacy' @{target = '@combat-attack'; argument = $actor.path; slot = 2}
    if ($strike.status -cne 'combatAttack') { throw "Guest attack failed: $($strike.reply)" }
    # Cue the second press during Hook, before the short ground-recovery branch.
    $route = Invoke-RoomRpc $guestRun 'input.route' @{scene = 'Bone_04'; traceSkin = $true; steps = @(
        @{ms=100;keys=@()}, @{ms=110;keys=@('Attack')}, @{ms=1200;keys=@()}
    )}
    Save-Side 1 'swing' $route.data
    $after = Read-Pilgrims 0
    Save-Side 0 'after' $after
    $clips = $route.data.gameplayTrace.clip | Select-Object -Unique
    $bindPattern = '\[world-combat\] bind .* entity=(\d+) path=' + [regex]::Escape($actor.path) + ' prefab='
    $binding = Select-String -LiteralPath $hostRun.liveBepInExLog -Pattern $bindPattern |
        Where-Object LineNumber -GT $roomCase.LogOffsets[$hostRun.liveBepInExLog] | Select-Object -Last 1
    if (!$binding) { throw 'No host world binding for the selected Pilgrim.' }
    $entity = $binding.Matches[0].Groups[1].Value
    $pattern = "deferred-hit\.replay entity=$entity .* sequence=(\d+) hpBefore=(\d+) hpAfter=(\d+) authority=True ready=True"
    $hits = @(Select-String -LiteralPath $hostRun.liveBepInExLog -Pattern $pattern | Where-Object LineNumber -GT $binding.LineNumber)
    Save-Side 0 'forwarded' @($hits.Line)
    Write-Host "Guest clips: $($clips -join ', '); host forwarded damage events: $($hits.Count)"
    if (!($clips -match 'Slash(Alt)? Hook') -or !($clips -match 'Slash(Alt)? Tear$') -or $hits.Count -ne 2) {
        throw 'Missing native hook, tear, or authoritative damage.'
    }
    $first = $hits[0].Matches[0].Groups
    $second = $hits[1].Matches[0].Groups
    if ($first[1].Value -eq $second[1].Value -or [int]$first[2].Value -le [int]$first[3].Value -or
        $first[3].Value -ne $second[2].Value -or [int]$second[2].Value -le [int]$second[3].Value) {
        throw 'Expected two distinct consecutive HP debits on the host.'
    }
    Write-Host "Host HP: $($first[2].Value) -> $($first[3].Value) -> $($second[3].Value)"
    Write-Host 'PASS guest Seafarer hook and tear against a host-owned enemy.'
} finally { Stop-RoomTestClients $started }
