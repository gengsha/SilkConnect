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
$bench = 'Bellshrine_Enclave'
$library = 'Library_01'
$coral = 'Coral_32'
$logs = @()

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}
function Legacy([int]$Side, [string]$Target, [string]$Argument = '') {
    Rpc $Side 'legacy' @{ target = $Target; argument = $Argument; slot = $Side + 1 }
}
function Await([string]$Description, [scriptblock]$Probe, [int]$Seconds = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $value = & $Probe
        if ($value) { return $value }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $Description. Logs: $($logs -join ', ')"
}
function Wait-Log([int]$Side, [string]$Pattern, [int]$Seconds = 15) {
    Await "side $Side log $Pattern" {
        Select-RoomTestLog $logs[$Side] $Pattern | Select-Object -First 1
    } $Seconds
}
function Warp([int]$Side, [string]$Scene, [string]$Gate) {
    $from = (Rpc $Side 'scene.query' @{}).scene
    $null = Rpc $Side 'legacy' @{ target = $Scene; argument = $Gate; fromScene = $from; slot = $Side + 1 } 35
    $ready = Rpc $Side 'wait.until' @{ scene = $Scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20
    if (!$ready.matched) { throw "Side $Side was not ready at $Scene/$Gate." }
}
function Find-Actor([int]$Side, [string]$Name) {
    (Legacy $Side '@combat').worldObjects | Where-Object prefab -CEQ $Name | Select-Object -First 1
}
function Return-To-Title([int]$Side) {
    $null = Legacy $Side '@return-title'
    $title = Rpc $Side 'wait.until' @{ scene = 'Menu_Title'; menuReady = $true; timeoutMs = 20000 } 25
    if (!$title.matched) { throw "Side $Side did not reach the title menu." }
}

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'steam-log-regressions' @{
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started -SkipBuild:$UsePrebuilt
    $logs = @($roomCase.Runs.Data | ForEach-Object liveBepInExLog)
    foreach ($side in 0, 1) {
        $assigned = Wait-Log $side 'Retrieved addon SilkConnectSkins .*ID:'
        $announced = Wait-Log $side '\[skins\] announce '
        if ($assigned.LineNumber -ge $announced.LineNumber) { throw "Side $side announced before SSMP assigned the addon ID." }
        $null = Wait-Log $side '\[skins\] peer\.update '
        Write-Host "Side $side negotiated the skins addon and received peer skin state."
    }

    Warp 1 $bench 'left1'
    if (!(Legacy 1 '@rescue-wipe-fixture' 'checkpoint').prepared) { throw 'Missing personal bench fixture.' }
    Warp 0 $library 'right1'
    Warp 1 $library 'right1'
    if (!(Legacy 1 '@rescue-wipe-fixture' 'broken-drop').prepared) { throw 'Missing invalid registered currency fixture.' }
    Start-Sleep -Seconds 2
    $null = Legacy 1 '@room-chat' '/screscue probe damage 10 1'
    $null = Wait-Log 1 '\[rescue\] client\.down serial=1 scene=Library_01 '
    $null = Legacy 1 '@room-chat' '/screscue giveup'
    $null = Wait-Log 1 '\[rescue\] client\.returning serial=1 reason=give-up dest=Bellshrine_Enclave'
    $null = Wait-Log 1 '\[rescue\] skipped currency death callback with missing physics components'
    $null = Wait-Log 1 '\[rescue\] client\.returned serial=1 scene=Bellshrine_Enclave' 29
    $jumped = $false
    $null = Await 'guest standing with input at the personal bench' {
        $player = Rpc 1 'scene.query' @{ playerDataFields = @('atBench') }
        if ($player.scene -ne $bench) { throw 'Guest did not stay at the personal bench.' }
        if ($player.hero.canInput -and !$player.playerData.atBench) { return $player }
        $benchFsm = Rpc 1 'fsm.act' @{ name = 'RestBench'; fsmName = 'Bench Control'; action = 'getVars' }
        if (!$jumped -and $benchFsm.state -eq 'Resting') {
            $null = Rpc 1 'input.route' @{ scene = $bench; steps = @(@{ keys = @('Jump'); ms = 180 }, @{ keys = @(); ms = 500 }) }
            $script:jumped = $true
        }
    }
    if ((Rpc 0 'scene.query' @{}).scene -ne $library) { throw 'The host was moved by the guest personal return.' }
    Write-Host 'Guest bypassed the invalid currency callback and stood up at Bellshrine_Enclave. Host stayed in Library_01.'

    # First entrant is the scene authority. The room server remains with the host when the guest leaves.
    Warp 1 $coral 'right1'
    $actorName = 'Coral Conch Shooter (1)'
    $authority = Await 'guest Coral_32 authority' {
        $actor = Find-Actor 1 $actorName
        if ($actor.authority -and $actor.ready -and !$actor.frozen) { $actor }
    }
    Warp 0 $coral 'right1'
    $null = Await 'host Coral_32 replica with the native checkpoint' {
        $actor = Find-Actor 0 $actorName
        if ($actor.entity -eq $authority.entity -and !$actor.authority -and $actor.frozen -and $actor.nativeCheckpoint -gt 0) { $actor }
    }
    if (!(Legacy 1 '@camera-teardown-fixture').prepared) { throw 'Missing native low-pass filter for the title transition.' }
    Return-To-Title 1
    $promoted = Await 'host Coral_32 authority resumed from checkpoint' {
        $actor = Find-Actor 0 $actorName
        if ($actor.entity -eq $authority.entity -and $actor.authority -and $actor.ready -and !$actor.frozen -and
            $actor.nativeRestored -and !$actor.restoreError -and $actor.epoch -gt $authority.epoch) { $actor }
    }
    if (!(Legacy 0 '@camera-check-fixture').prepared) { throw 'Missing local camera or target bindings.' }
    Write-Host "Coral_32 promoted host to epoch $($promoted.epoch), restored the shooter, and rebound both native camera-check references."
    if (!(Legacy 0 '@camera-teardown-fixture').prepared) { throw 'Missing native low-pass filter on the host.' }
    Return-To-Title 0
} catch {
    Write-Host $_.ScriptStackTrace
    throw
} finally {
    Stop-RoomTestClients $started
}
$regression = 'CheckOutOfCamera\.DoCheck|LowPassDistance\.LateUpdate|BossCueSync\.BeforeCancelCameraShake|Cannot send data when client addon has no ID|personal return exceeded 30s|The LinkedList node does not belong to current LinkedList\.|Crash!!!'
foreach ($side in 0, 1) {
    $manifest = Get-Content -LiteralPath $roomCase.Runs[$side].File -Raw | ConvertFrom-Json
    if ($null -eq $manifest.exitCode -or $manifest.exitCode -ne 0) { throw "Side $side did not exit cleanly." }
    $errors = @(Select-RoomTestLog $logs[$side] $regression) +
        @(Select-String -LiteralPath $manifest.unityLog -Pattern $regression)
    if ($errors.Count) { throw "Side $side logged a regression. $($errors[0])" }
}
Write-Host 'PASS: Steam log regressions verified through native personal return, Coral_32 authority handoff, title and process shutdown, and the skins handshake.'
