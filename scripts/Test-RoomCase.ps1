[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28371,
    [switch]$ReuseClients
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$started = [Collections.Generic.List[string]]::new()

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) @($HostFixture,$GuestFixture) $Port 'room' `
        @{ cheats = @{ invincible = $true } } $ReuseClients.IsPresent $started
    $hostRun = $roomCase.Runs[0].Data
    $guestRun = $roomCase.Runs[1].Data

    # Verify FPS cap, silent mode, scene.query, and debug.capabilities over loopback HTTP RPC.
    $caps = (Invoke-RoomRpc $hostRun 'debug.capabilities').data
    if ($caps.vSyncCount -ne 0 -or $caps.targetFrameRate -ne 60) {
        throw "Expected silent FPS cap (vSync=0, targetFps=60), got vSync=$($caps.vSyncCount) targetFps=$($caps.targetFrameRate)."
    }
    $q = (Invoke-RoomRpc $hostRun 'scene.query' @{ playerDataFields = @('health', 'maxHealthBase'); components = @('TransitionPoint'); limit = 10 }).data
    if (!$q.ready -or !$q.audioMuted -or $q.vSyncCount -ne 0) {
        throw "Unexpected host scene.query baseline: $($q | ConvertTo-Json -Compress)"
    }

    # Verify bidirectional chat + /scroom command.
    & $debug -Profile $HostProfile -RoomAction Chat -RoomArgument 'room-smoke-rpc-A' | Out-Null
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument 'room-smoke-rpc-B' | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $gotA = Select-RoomTestLog $guestRun.liveBepInExLog '\[room\] chat\.received .*room-smoke-rpc-A' | Select-Object -First 1
        $gotB = Select-RoomTestLog $hostRun.liveBepInExLog '\[room\] chat\.received .*room-smoke-rpc-B' | Select-Object -First 1
        if ($gotA -and $gotB) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$gotA -or !$gotB) { throw 'Bidirectional room chat did not arrive.' }

    # Verify native scene transition + leave/reconnect generation bump.
    & $debug -Profile $GuestProfile -Slot 2 -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Null
    $guestWait = (Invoke-RoomRpc $guestRun 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; connected = $true; roomReady = $true }).data
    if (!$guestWait.matched) { throw "Guest did not settle in Tut_02: $($guestWait | ConvertTo-Json -Compress)" }

    # Verify SaveGame fault injection (failOnce) + recovery without touching disk directories.
    $null = Invoke-RoomRpc $guestRun 'fault.inject' @{ target = 'save'; mode = 'failOnce' }
    $failedSave = $false
    try {
        $null = Invoke-RoomRpc $guestRun 'legacy' @{ target = '@save' } 15
    } catch {
        if ($_.Exception.Message -match 'saveFailed') { $failedSave = $true } else { throw }
    }
    if (!$failedSave) { throw 'Expected fault.inject save failOnce to return saveFailed.' }
    $saveOk = Invoke-RoomRpc $guestRun 'legacy' @{ target = '@save' } 15
    if ($saveOk.status -ne 'saved') { throw "Expected subsequent save to succeed, got $($saveOk.status)." }
    $null = Invoke-RoomRpc $guestRun 'fault.clear' @{ target = 'all' }

    # Verify reconnect.
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Null
    $null = Invoke-RoomRpc $guestRun 'wait.until' @{ timeoutMs = 10000; connected = $false; roomReady = $false }
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Null
    $null = Invoke-RoomRpc $guestRun 'wait.until' @{ timeoutMs = 10000; connected = $true; roomReady = $true }
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/scroom' | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $scroom = Select-RoomTestLog $guestRun.liveBepInExLog '\[room\] chat\.received SilkConnect: 2 connected' | Select-Object -Last 1
        if ($scroom) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$scroom) { throw 'Missing /scroom reply after reconnect.' }

    Write-Host "Room smoke passed (fps=$($q.fps), vSync=$($q.vSyncCount), chat/warp/fault-inject/reconnect verified)."
} finally {
    Stop-RoomTestClients $started
}
