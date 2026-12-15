[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Peak_04c'
$source = 'MaskPeak_04c'
$report = [ordered]@{ status = 'failed'; source = $source; samples = [ordered]@{} }

function Invoke-Legacy([int]$side, [string]$target, [string]$argument = '') {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{ target = $target; slot = $side + 1; argument = $argument } 35).data
}

function Wait-ProgressLog([int]$side, [string]$pattern) {
    $path = $roomCase.Runs[$side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $entry = Select-RoomTestLog -LiteralPath $path -Pattern $pattern | Select-Object -First 1
        if ($entry) { return $entry.Line }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing '$pattern' in $path."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $fixture = @{ cheats = @{ invincible = $true }; playerFlags = @{ bindCutscenePlayed = $true } }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'guest-progress' `
        $fixture $false $started -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true -HostLegacyGuestProgressDisabled $true
    $report.manifests = @($roomCase.Runs.File)
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $config = Join-Path (Split-Path -Parent $hostLog) 'config/org.silkconnect.room.cfg'
    if (!(Select-String -LiteralPath $config -Pattern '^\s*TrustGuestProgress\s*=\s*false\s*$')) {
        throw 'The host profile must have the obsolete TrustGuestProgress = false entry.'
    }
    $report.legacyConfig = 'TrustGuestProgress = false'
    foreach ($side in 0, 1) {
        $null = Invoke-Legacy $side $scene 'right1'
        $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'wait.until' @{
            scene = $scene; timeoutMs = 15000; ready = $true; heroCanInput = $true; connected = $true; roomReady = $true
        } 20
        $before = Invoke-Legacy $side '@progress-fragments'
        $report.samples["before$side"] = $before
        if ($before.scene -cne $scene -or $before.receipts -ccontains $source -or $before.localPickupState -cne 'Idle') {
            throw "Side $side needs an unclaimed native fragment in $scene."
        }
    }
    $visit = Get-RoomSceneVisit $hostLog $scene 2
    $guestPlayer = ($visit -split ' ')[0]
    $null = Invoke-Legacy 1 '@progress-fragment-pickup'
    $report.samples.guestCommit = Wait-ProgressLog 1 "\[progress\] committed slot=2 ids=(?:[^, ]+,)*$source(?:,|$)"
    $report.samples.roomLedger = Wait-ProgressLog 0 "\[progress\] ledger $guestPlayer id=$source$"
    $report.samples.hostCommit = Wait-ProgressLog 0 "\[progress\] committed slot=1 ids=(?:[^, ]+,)*$source(?:,|$)"
    foreach ($side in 0, 1) {
        $before = $report.samples["before$side"]
        $after = Invoke-Legacy $side '@progress-fragments'
        $report.samples["after$side"] = $after
        $gain = 4 * ($after.limit - $before.limit) + ($after.maskParts - $before.maskParts)
        # The native pickup can be removed after collection. Any remaining pickup must be unavailable.
        $stillAvailable = $after.localPickupState -ceq 'Idle' -or $after.localNativeMarker -eq $false
        if ($after.scene -cne $scene -or $gain -ne 1 -or $after.receipts -cnotcontains $source -or $stillAvailable) {
            throw "Expected exactly one additional fragment and an unavailable pickup on side $side."
        }
    }
    $entries = @(Select-RoomTestLog -LiteralPath $hostLog -Pattern "\[progress\] ledger player=\d+ id=$source$")
    if ($entries.Count -ne 1) { throw "Expected a single ledger entry for $source." }
    $report.status = 'passed'
    Write-Host "Guest $source entered the room once and added one fragment to each save. Evidence $($roomCase.CaseDirs[0])"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    if ($roomCase) {
        $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[0] 'report.json') -Encoding utf8
    }
    Stop-RoomTestClients $started
}
