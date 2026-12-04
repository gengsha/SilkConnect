[CmdletBinding()]
param(
    [string]$HostProfile = 'ant02-test-a',
    [string]$GuestProfile = 'ant02-test-b',
    [switch]$Reverse
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$started = [Collections.Generic.List[string]]::new()
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$out = Join-Path $PSScriptRoot ('../artifacts/ant02-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$out = (New-Item -ItemType Directory -Path $out).FullName
$room = $null

function Save-Evidence([string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out "$Label.json") -Encoding UTF8
}
function Call-Game([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 28) {
    Invoke-RoomRpc $room.Runs[$Side].Data $Method $Params $Timeout
}
function Read-Guard([int]$Side) {
    (Call-Game $Side 'scene.query' @{ nameRegex = '^Bone Hunter Throw$'; includeInactive = $true }).data
}
function Enter-GuardRoom([int]$Side) {
    $null = Call-Game $Side 'legacy' @{ target = 'Ant_02'; argument = 'left1'; slot = $Side + 1 } 45
    $null = Call-Game $Side 'wait.until' @{ timeoutMs = 20000; scene = 'Ant_02'; ready = $true; heroCanInput = $true } 25
    $before = Read-Guard $Side
    Save-Evidence "before-$Side" $before
    if ($before.objects[0].fsms[0].state -ne 'Rest') { throw "Expected the guard to be resting at entry on side $Side." }
    $null = Call-Game $Side 'legacy' @{ target = '@encounter-jump-walk'; slot = $Side + 1; argument = '55' } 30
    $null = Call-Game $Side 'wait.until' @{ timeoutMs = 16000; scene = 'Ant_02'; encounterId = 100; encounterStarted = $true } 20
}

try {
    $room = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'ant02' `
        @{ cheats = @{ invincible = $true }; crest = @{ id = 'Hunter' } } $false $started
    Save-Evidence 'case' $room
    $first, $late = if ($Reverse) { @(1, 0) } else { @(0, 1) }
    Enter-GuardRoom $first
    Start-Sleep -Seconds 3
    Enter-GuardRoom $late
    Start-Sleep -Seconds 3
    foreach ($side in @($first, $late)) {
        $roar = (Call-Game $side 'scene.query' @{ nameRegex = '^Roar Wave Emitter'; includeCameraEffects = $true }).data
        Save-Evidence "roar-after-$side" $roar
        if (@($roar.objects).Count -ne 2) { throw "Native camera roar emitters were not found on side $side." }
        $stuck = @($roar.objects | Where-Object { @($_.fsms | Where-Object { $_.name -eq 'Control' -and $_.state -eq 'Idle' }).Count -ne 1 })
        if ($stuck.Count) { throw "The native camera roar emitter is still active on side ${side}: $($stuck.fsms.state -join ', ')" }
    }
    $before = Read-Guard $first
    $visitor = Read-Guard $late
    Save-Evidence 'first' $before
    Save-Evidence 'late' $visitor
    $guard = $visitor.objects | Where-Object { $_.active -and $_.health.hp -gt 0 } | Select-Object -First 1
    if (!$guard) { throw 'Expected the late visitor to see a live guard.' }
    Save-Evidence 'strike' (Call-Game $late 'legacy' @{ target = '@encounter-strike'; slot = $late + 1; argument = $guard.path; fromScene = '3' } 25).data
    $deadline = [DateTime]::UtcNow.AddSeconds(7)
    do {
        $after = Read-Guard $first
        $remote = Read-Guard $late
        if ($after.objects[0].health.hp -lt $before.objects[0].health.hp -and $remote.objects[0].health.hp -eq $after.objects[0].health.hp) { break }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 'first-after' $after
    Save-Evidence 'late-after' $remote
    if ($after.objects[0].health.hp -ge $before.objects[0].health.hp -or $remote.objects[0].health.hp -ne $after.objects[0].health.hp) {
        throw 'Late visitor strike did not settle on both peers.'
    }
    Write-Host "Guard HP $($before.objects[0].health.hp) -> $($after.objects[0].health.hp) on both peers."
} finally {
    try {
        if ($room) {
            foreach ($side in 0, 1) {
                Copy-Item -LiteralPath $room.Runs[$side].Data.liveBepInExLog -Destination (Join-Path $out "side-$side.log")
            }
        }
    } finally {
        Stop-RoomTestClients $started
        Write-Host "Evidence: $out"
    }
}
