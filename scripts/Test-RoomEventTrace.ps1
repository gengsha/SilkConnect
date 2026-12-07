[CmdletBinding()]
param(
    [string]$HostProfile = 'room-event-trace-a',
    [string]$GuestProfile = 'room-event-trace-b',
    [ValidateRange(5, 60)][int]$Seconds = 20,
    [string]$Scene = 'Bone_03',
    [string]$Gate = 'right1'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
if ($HostProfile -ieq $GuestProfile) { throw 'Two isolated profiles are required.' }
$started = [Collections.Generic.List[string]]::new()
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
function Invoke-Pair($RoomCase, [string]$Method, [hashtable]$Parameters) {
    Invoke-RoomRpcParallel @(
        @{ RunData = $RoomCase.Runs[0].Data; Method = $Method; Params = $Parameters; TimeoutSeconds = 50 },
        @{ RunData = $RoomCase.Runs[1].Data; Method = $Method; Params = $Parameters; TimeoutSeconds = 50 }
    )
}

try {
    $case = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'room-event-trace' @{
        cheats = @{ invincible = $true }; abilities = @{ "Hunter's Journal" = $true }
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started
    $null = Invoke-RoomRpc $case.Runs[0].Data 'legacy' @{ target = $Scene; argument = $Gate; slot = 1 } 45
    $null = Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{ target = $Scene; argument = $Gate; slot = 2 } 45
    $null = Invoke-Pair $case 'wait.until' @{ timeoutMs = 15000; connected = $true; roomReady = $true; scene = $Scene }
    $null = Invoke-Pair $case 'debug.roomEventTrace' @{}
    Write-Host "Recording $Seconds seconds in $Scene on two isolated clients."
    Start-Sleep -Milliseconds ($Seconds * 1000 + 800)
    $responses = Invoke-Pair $case 'debug.roomEventTrace' @{ stop = $true }
    $outDir = $case.CaseDirs[0]
    $paths = @('host', 'guest' | ForEach-Object { Join-Path $outDir "$_-trace.json" })
    foreach ($side in 0, 1) {
        Copy-Item -LiteralPath $responses[$side].data.path -Destination $paths[$side]
    }
    $python = (& (Join-Path $PSScriptRoot 'Get-OptionalTool.ps1') 'python').Path
    $analysis = Join-Path $outDir 'long-frames.json'
    & $python (Join-Path $PSScriptRoot 'analyze_room_events.py') @paths --output $analysis
    if ($LASTEXITCODE -ne 0) { throw 'Trace analysis failed.' }
    $report = Get-Content -Raw -LiteralPath $analysis | ConvertFrom-Json
    foreach ($side in 0, 1) {
        $traceReport = $report.traces[$side]
        foreach ($stage in @('packet.encode', 'packet.decode', 'client.submit', 'client.enqueue', 'client.apply', 'RoomPlugin.LateUpdate')) {
            if ($traceReport.stageCounts.$stage -lt 1) { throw "Side $side has no $stage evidence." }
        }
        if ($traceReport.frameIntervals -lt 20 -or $traceReport.queueWaitSamples -lt 1) {
            throw "Side $side did not record frame intervals and queue waits."
        }
    }
    if ($report.traces[0].stageCounts.'server.receive' -lt 1) { throw 'Host trace did not cover the server receive path.' }
    Write-Host "Two-client trace verified. Evidence $outDir"
} finally {
    Stop-RoomTestClients $started
}
