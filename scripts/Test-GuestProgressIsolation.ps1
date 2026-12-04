[CmdletBinding()]
param(
    [string]$HostProfile = 'guest-progress-a',
    [string]$GuestProfile = 'guest-progress-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$case = $null
$report = [ordered]@{ status = 'failed'; source = 'CoralBellshrineKey'; samples = [ordered]@{} }
$scene = 'Bellshrine_Coral'
$gate = 'left1'

function Invoke-Legacy([int]$side, [string]$target, [string]$argument = '') {
    Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = $target; slot = $side + 1; argument = $argument } 35
}

function Read-KeyState([int]$side, [bool]$claimed, [bool]$checkPickup = $true) {
    $state = (Invoke-Legacy $side '@progress').data
    if ($state.scene -cne $scene -or $state.simpleKeys -ne [int]$claimed -or $state.coralKeyReceipt -ne $claimed) {
        throw "Unexpected key state on side ${side}: $($state | ConvertTo-Json -Depth 7 -Compress)"
    }
    $pickup = @($state.pickups | Where-Object path -CEQ 'Collectable Item Pickup[0]')
    if ($checkPickup -and ($pickup.Count -ne 1 -or $pickup[0].item -cne 'Simple Key' -or $pickup[0].markerScene -cne $scene -or
        $pickup[0].markerId -cne 'Collectable Item Pickup' -or $pickup[0].semiPersistent -or
        $pickup[0].active -eq $claimed -or $pickup[0].saved -ne $claimed)) {
        throw "Unexpected native pickup on side ${side}: $($pickup | ConvertTo-Json -Compress)"
    }
    [ordered]@{ scene = $state.scene; keys = $state.simpleKeys; permanentMarker = $state.coralKeyReceipt; pickup = $pickup }
}

function Wait-ProgressLog([int]$side, [string]$pattern) {
    $path = $case.Runs[$side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $entry = Select-String -LiteralPath $path -Pattern $pattern | Where-Object LineNumber -GT $case.LogOffsets[$path] |
            Select-Object -First 1
        if ($entry) { return $entry.Line }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing '$pattern' in $path."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    if ($UsePrebuilt) {
        foreach ($profile in @($HostProfile, $GuestProfile)) {
            & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $profile -RoomTest -DebugMod -Configuration Release `
                -PrebuiltPluginSha256 (Get-RoomTestPluginHash) -PrebuiltHarnessSha256 (Get-RoomTestHarnessHash) | Out-Host
            $started.Add($profile)
        }
    }
    $case = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'guest-progress' @{
        cheats = @{ invincible = $true }
    } $UsePrebuilt.IsPresent $started
    $report.manifests = @($case.Runs.File)
    $config = Join-Path $PSScriptRoot "../artifacts/profiles/$HostProfile/game/BepInEx/config/org.silkconnect.room.cfg"
    $trust = @(Select-String -LiteralPath $config -Pattern '^\s*TrustGuestProgress\s*=\s*false\s*$')
    if ($trust.Count -ne 1) { throw 'The host profile must use the default TrustGuestProgress value (false).' }
    $report.trustGuestProgress = $false
    foreach ($side in 0, 1) {
        $null = Invoke-Legacy $side $scene $gate
        $null = Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{
            scene = $scene; timeoutMs = 15000; ready = $true; heroCanInput = $true; roomReady = $true
        } 20
        $report.samples["before$side"] = Read-KeyState $side $false
    }
    $null = Invoke-Legacy 1 '@progress-pickup'
    $report.samples.guestCommit = Wait-ProgressLog 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*CoralBellshrineKey(?:,|$)'
    $report.samples.guestAfter = Read-KeyState 1 $true $false
    # Offers repeat once per second in gameplay. Keep both clients connected
    # across several offer intervals before checking the host or closing the room.
    Start-Sleep -Seconds 3
    foreach ($side in 0, 1) {
        $null = Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{
            scene = $scene; timeoutMs = 3000; connected = $true; roomReady = $true
        } 5
    }
    $report.observedWhileConnectedSeconds = 3
    $report.samples.hostAfter = Read-KeyState 0 $false
    $null = Invoke-Legacy 0 '@save'
    $null = Invoke-RoomRpc $case.Runs[0].Data 'session.reset' @{} 20
    $null = Invoke-RoomRpc $case.Runs[0].Data 'wait.until' @{ timeoutMs = 15000; menuReady = $true; scene = 'Menu_Title' } 20
    $null = Invoke-Legacy 0 '@load'
    $null = Invoke-Legacy 0 $scene $gate
    $report.samples.hostReloaded = Read-KeyState 0 $false
    $hostLog = $case.Runs[0].Data.liveBepInExLog
    if (Select-String -LiteralPath $hostLog -Pattern '\[progress\] (?:ledger .*id=|received id=)CoralBellshrineKey$') {
        throw 'Guest-only source entered the room ledger or reached the host.'
    }
    $report.status = 'passed'
    Write-Host "Guest-only pickup stayed out of the host save and room ledger. Evidence $($case.CaseDirs[0])"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    if ($case) {
        $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'report.json') -Encoding utf8
    }
    Stop-RoomTestClients $started
}
