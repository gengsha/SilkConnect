[CmdletBinding()]
param(
    [string]$HostProfile = 'first-combat-a',
    [string]$GuestProfile = 'first-combat-b'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$started = [Collections.Generic.List[string]]::new()
$case = $null
$report = [ordered]@{ status = 'failed'; scenarios = @() }
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })

function Enter-Scene([int]$side, $scenario) {
    Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{
        target = $scenario.scene; argument = $scenario.gate; slot = $side + 1
    } 45
}

function Events([int]$side, [string]$scene) {
    # Snapshot only complete records while Unity still owns the live log handle.
    $stream = [IO.FileStream]::new($case.Runs[$side].Data.eventLog, 'Open', 'Read', 'ReadWrite')
    $reader = [IO.StreamReader]::new($stream)
    try { $contents = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $lastNewline = $contents.LastIndexOf("`n")
    if ($lastNewline -lt 0) { return }
    $snapshot = Join-Path $case.CaseDirs[$side] 'event-snapshot.jsonl'
    [IO.File]::WriteAllText($snapshot, $contents.Substring(0, $lastNewline + 1))
    & (Join-Path $PSScriptRoot 'Read-JsonLines.ps1') -Path $snapshot | Where-Object scene -CEQ $scene
}

function Wait-Event([int]$side, [string]$scene, [string]$pattern) {
    $until = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $entry = Events $side $scene | Where-Object message -Match $pattern | Select-Object -First 1
        if ($entry) { return $entry }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Side $side, $scene did not record '$pattern'."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $case = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'first-combat' @{
        cheats = @{ invincible = $true }; abilities = @{ "Hunter's Journal" = $true }
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started
    $report.manifests = @($case.Runs.File)
    foreach ($scenario in @(
        @{ scene = 'Bone_03'; gate = 'right1'; path = 'Bone Goomba Large[0]'; hp = 30; settledHp = 25 },
        @{ scene = 'Mosstown_02'; gate = 'bot2'; path = 'Aspid Collector[0]'; hp = 15; settledHp = 10 }
    )) {
        $scene = $scenario.scene
        $escaped = [regex]::Escape($scenario.path)
        $result = [ordered]@{ scene = $scene; path = $scenario.path }
        $report.scenarios += $result
        $null = Enter-Scene 0 $scenario
        $authorityPattern = if ($scene -eq 'Bone_03') { '\[world-combat\] baseline .*authority=True' } else { '\[combat\] authority .*hp=15$' }
        $result.authority = Wait-Event 0 $scene $authorityPattern
        $null = Invoke-RoomRpc $case.Runs[1].Data 'combat.armEntryAttack' @{ scene = $scene; path = $scenario.path }
        $result.arrival = Enter-Scene 1 $scenario
        $result.entry = Wait-Event 1 $scene 'event=native\.finishedEnteringScene '
        $result.attack = Wait-Event 1 $scene "event=combat\.entryAttack .*enemy=`"$escaped`" hp=$($scenario.hp)$"
        $result.contact = Wait-Event 1 $scene "event=combat\.damage .*contact=local enemy=`"$escaped`" attack=Nail hp=$($scenario.hp)$"
        $elapsed = [int](1000 * ($result.contact.t - $result.entry.t))
        $result.entryToContactMs = $elapsed
        if ($elapsed -lt 0 -or $elapsed -gt 1000) { throw "First native contact in $scene took ${elapsed}ms." }
        $until = [DateTime]::UtcNow.AddSeconds(5)
        do {
            foreach ($side in 0, 1) {
                $snapshot = (Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = '@combat'; slot = $side + 1 }).data.enemies |
                    Where-Object path -CEQ $scenario.path
                if ($side -eq 0) { $result.host = $snapshot } else { $result.replica = $snapshot }
            }
            if ($result.host -and !$result.host.dead -and $result.host.hp -eq $scenario.settledHp -and
                $result.replica -and !$result.replica.dead -and $result.replica.hp -eq $scenario.settledHp) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $until)
        if (!$result.host -or $result.host.dead -or $result.host.hp -ne $scenario.settledHp -or
            !$result.replica -or $result.replica.dead -or $result.replica.hp -ne $scenario.settledHp) {
            throw "Expected $($scenario.settledHp) HP on both clients in $scene. Host=$($result.host.hp), guest=$($result.replica.hp)."
        }
        if (Events 1 $scene | Where-Object message -Match "event=combat\.damage .*enemy=`"$escaped`" .*owner=local .*hpBefore=") {
            throw "Replica applied a native damage debit in $scene."
        }
        $result.hostVisitTiming = (Invoke-RoomRpc $case.Runs[0].Data 'legacy' @{ target = '@combat'; slot = 1 }).data.timing
        $result.guestVisitTiming = (Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{ target = '@combat'; slot = 2 }).data.timing
        Write-Host "First native contact at ${elapsed}ms settled to $($scenario.settledHp) HP on both clients in $scene."
    }
    $report.status = 'passed'
    Write-Host "Entry combat evidence $($case.CaseDirs[0])"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    if ($case) {
        $report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'report.json') -Encoding utf8
    }
    Stop-RoomTestClients $started
}
