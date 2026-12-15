[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$scene = 'Coral_32'
$enemy = 'Coral Conch Shooter (1)'

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}

function Await([string]$Description, [scriptblock]$Probe) {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $value = & $Probe
        if ($value) { return $value }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $Description. Logs: $($logs -join ', ')"
}

function Warp([int]$Side) {
    $from = (Rpc $Side 'scene.query' @{}).scene
    $null = Rpc $Side 'legacy' @{ target = $scene; argument = 'right1'; fromScene = $from; slot = $Side + 1 } 35
    $ready = Rpc $Side 'wait.until' @{ scene = $scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20
    if (!$ready.matched) { throw "Side $Side did not enter $scene/right1." }
}

function Find-Actor([int]$Side) {
    (Rpc $Side 'legacy' @{ target = '@combat'; slot = $Side + 1 }).worldObjects |
        Where-Object prefab -CEQ $enemy | Select-Object -First 1
}

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'world-enemy-audio' @{
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started -SkipBuild:$UsePrebuilt
    $logs = @($roomCase.Runs.Data | ForEach-Object liveBepInExLog)
    Warp 0
    $authority = Await 'the native shooter on the host' {
        $actor = Find-Actor 0
        if ($actor.authority -and $actor.ready -and !$actor.frozen -and $actor.active -and $actor.hp -gt 0) { $actor }
    }
    Warp 1
    $null = Await 'the same shooter frozen on the guest' {
        $actor = Find-Actor 1
        if ($actor.entity -eq $authority.entity -and !$actor.authority -and $actor.ready -and $actor.frozen -and $actor.nativeCheckpoint -gt 0) { $actor }
    }
    if (!(Rpc 0 'scene.query' @{}).audioMuted -or !(Rpc 1 'scene.query' @{}).audioMuted) {
        throw 'Both clients must start muted.'
    }
    $keyboard = New-Object -ComObject WScript.Shell
    if (!$keyboard.AppActivate([int]$roomCase.Runs[1].Data.pid)) { throw 'Could not focus the isolated guest for F7.' }
    $keyboard.SendKeys('{F7}')
    $null = Await 'guest F7 audio' { if (!(Rpc 1 'scene.query' @{}).audioMuted) { $true } }
    if (!(Rpc 0 'scene.query' @{}).audioMuted) { throw 'The host must stay muted.' }

    foreach ($log in $logs) { $roomCase.LogOffsets[$log] = @(Get-Content -LiteralPath $log).Count }
    $sendPattern = '\[world-audio\] send actor=' + [regex]::Escape($enemy) + ' clip=(.+?) key=.* scope=0 .* loop=False'
    # Enter the original control state, including its PlayAudioEventRandom action on the authority.
    $null = Rpc 0 'fsm.act' @{ name = $enemy; fsmName = 'Control'; action = 'setState'; state = 'Alert' }
    $sent = Await 'one original shooter alert sent by the host' {
        Select-RoomTestLog $logs[0] $sendPattern | Select-Object -First 1
    }
    $clip = $sent.Matches[0].Groups[1].Value
    $replayPattern = '\[world-audio\] replay clip=' + [regex]::Escape($clip) + ' key=.* loop=False'
    $replay = Await 'the shooter alert played by the guest' {
        Select-RoomTestLog $logs[1] $replayPattern | Select-Object -First 1
    }
    Start-Sleep -Milliseconds 350
    if (@(Select-RoomTestLog $logs[0] $sendPattern).Count -ne 1 -or @(Select-RoomTestLog $logs[1] $replayPattern).Count -ne 1) {
        throw 'The native alert must be sent once and replayed once.'
    }
    Write-Host $sent.Line
    Write-Host $replay.Line
} finally {
    Stop-RoomTestClients $started
}
Write-Host "PASS: $enemy played its native alert once on the replica in $scene. Logs: $($logs -join ', ')"
