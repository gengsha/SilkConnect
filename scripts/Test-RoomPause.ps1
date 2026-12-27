[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$started = [Collections.Generic.List[string]]::new()
$checks = [ordered]@{}
$case = $null
function Read-PauseState($run) {
    (Invoke-RoomRpc $run 'scene.query' @{ playerDataFields = @('health','disablePause'); nameRegex = '^Bone Goomba'; limit = 15 } 5).data
}
function Hud($run, [string]$action) {
    (Invoke-RoomRpc $run 'legacy' @{ target = "@room-hud-$action" } 5).data
}
try {
    $fixtures = @('host-default.dat','guest-default.dat') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" }
    $case = Initialize-RoomTestCase -Profiles @($HostProfile,$GuestProfile) -Fixtures $fixtures -Case 'room-pause' `
        -Port (Get-FreeUdpPort) -Started $started -SkipBuild:$UsePrebuilt.IsPresent -SequentialJoin $true `
        -FixtureState @{ cheats = @{ invincible = $false }; playerFlags = @{ bindCutscenePlayed = $true } }
    foreach ($side in 0,1) {
        $run = $case.Runs[$side].Data
        $arrival = Invoke-RoomRpc $run 'legacy' @{ target='Bone_03'; argument='right1'; slot=$side+1 } 40
        if ($arrival.status -ne 'arrived') { throw "Unable to enter Bone_03 on $($run.profile)" }
        $null = Invoke-RoomRpc $run 'wait.until' @{ timeoutMs=5000; scene='Bone_03'; heroCanInput=$true; heroOnGround=$true; roomReady=$true } 8
    }
    foreach ($side in 0,1) {
        $run = $case.Runs[$side].Data
        $peer = $case.Runs[1-$side].Data
        $null = Invoke-RoomRpc $run 'wait.until' @{ timeoutMs=5000; scene='Bone_03'; heroCanInput=$true; heroOnGround=$true; roomReady=$true } 8
        $ground = Read-PauseState $run
        $null = Invoke-RoomRpc $run 'input.route' @{ scene='Bone_03'; steps=@(@{ ms=150; keys=@('Jump') }) } 5
        # The menu wrapper yields one frame before PauseGameToggle changes the game state.
        $null = Hud $run 'native-pause'
        $null = Invoke-RoomRpc $run 'wait.until' @{ timeoutMs=1500; heroCanInput=$false; roomReady=$true } 4
        $open = Read-PauseState $run
        $checks[$run.profile] = [ordered]@{ open=$open; startY=$ground.hero.y; health=$ground.playerData.health }
        if (!$open.paused -or $open.hero.canInput -or $open.timeScale -le 0 -or $open.hero.y -lt $ground.hero.y + 0.4) {
            throw "Expected a live midair pause on $($run.profile): $($open | ConvertTo-Json -Compress -Depth 4)"
        }
        $null = Invoke-RoomRpc $run 'wait.until' @{ timeoutMs=3500; heroOnGround=$true; heroCanInput=$false; roomReady=$true } 5
        $land = Read-PauseState $run
        $other = Read-PauseState $peer
        $checks[$run.profile].land = $land.hero
        $checks[$run.profile].enemies = @($land.objects | Select-Object path,x,y)
        if (!$land.paused -or $land.hero.y -gt $open.hero.y - 0.3 -or $other.paused -or !$other.hero.canInput) { throw 'Gravity or independent peer input failed' }
        $null = Hud $run 'pause-hit'
        $until = [DateTime]::UtcNow.AddSeconds(3)
        do {
            $hit = Read-PauseState $run
            if ($hit.playerData.health -lt $land.playerData.health -and $hit.timeScale -ge 0.99 -and $hit.hero.onGround) { break }
            Start-Sleep -Milliseconds 60
        } while ([DateTime]::UtcNow -lt $until)
        $checks[$run.profile].afterHit = $hit.playerData.health
        $checks[$run.profile].afterEnemies = @($hit.objects | Select-Object path,x,y)
        $patrol = @($open,$land,$hit | ForEach-Object { $_.objects | Where-Object path -CEQ 'Bone Goomba Large[0]' })
        $range = $patrol | Measure-Object -Property x -Maximum -Minimum
        if ($patrol.Count -ne 3 -or $range.Maximum - $range.Minimum -lt 0.05) { throw 'Enemy stopped moving during pause' }
        if (!$hit.paused -or $hit.hero.canInput -or $hit.playerData.health -ne $land.playerData.health - 1) {
            throw "Expected one contact hit while paused: $($hit | ConvertTo-Json -Compress -Depth 4)"
        }
        $null = Hud $run 'native-pause'
        $null = Invoke-RoomRpc $run 'wait.until' @{ timeoutMs=3500; heroCanInput=$true; roomReady=$true } 5
        $resume = Read-PauseState $run
        $checks[$run.profile].resume = $resume.hero
        if ($resume.paused -or $resume.timeScale -le 0 -or [math]::Abs($resume.hero.y - $land.hero.y) -gt 0.3) { throw 'Resume rewound hero or froze time' }
        Write-Host "$($run.profile) PASS pausedY=$($open.hero.y) landedY=$($land.hero.y) hp=$($land.playerData.health)->$($hit.playerData.health) resumedY=$($resume.hero.y)"
    }
} finally {
    try {
        if ($case) { $checks | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'pause.json') -Encoding UTF8 }
    } finally { Stop-RoomTestClients $started }
}
