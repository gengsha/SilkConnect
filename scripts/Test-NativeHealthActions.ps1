[CmdletBinding()]
param([string]$HostProfile = 'p53-entry-close-a', [string]$GuestProfile = 'p53-entry-close-b')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$report = [ordered]@{ status = 'failed'; samples = [ordered]@{} }

function Legacy([int]$side, [string]$target, [string]$argument = '') {
    Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{ target = $target; argument = $argument; slot = $side + 1 } 40
}
function Health([int]$side, [string]$action = 'read', [int]$value = 0, [string]$path = '') {
    $parameters = @{ action = $action; value = $value }
    if ($path) { $parameters.path = $path }
    (Invoke-RoomRpc $roomCase.Runs[$side].Data 'combat.healthAction' $parameters 10).data
}
function Enter-Scene([string]$scene, [string]$gate) {
    foreach ($side in 0, 1) {
        $null = Legacy $side $scene $gate
        $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'wait.until' @{ scene = $scene; ready = $true; heroCanInput = $true; timeoutMs = 15000 } 20
    }
}
function Wait-Hp([string]$label, [int]$authorityHp, [int]$replicaHp, [string]$path = '') {
    $until = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $hostActor = Health 0 'read' 0 $path
        $guestActor = Health 1 'read' 0 $path
        if ($hostActor.hp -eq $authorityHp -and $guestActor.hp -eq $replicaHp -and !$hostActor.dead -and !$guestActor.dead) {
            $sample = @{ authority = $hostActor; replica = $guestActor }
            $report.samples[$label] = $sample
            Write-Host "${label}: $authorityHp / $replicaHp"
            return $sample
        }
        Start-Sleep -Milliseconds 90
    } while ([DateTime]::UtcNow -lt $until)
    throw "Expected ${label} HP $authorityHp/$replicaHp, observed $($hostActor.hp)/$($guestActor.hp)."
}
function Wait-LogLine([int]$side, [string]$pattern) {
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    $until = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $line = Select-RoomTestLog $log $pattern | Select-Object -Last 1 -ExpandProperty Line
        if ($line) { return $line }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $until)
    throw "Missing '$pattern' in $log."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'native-health' @{
        cheats = @{ invincible = $true }; abilities = @{ "Hunter's Journal" = $true }
        stats = @{ needleUpgrades = 0 }
        playerFlags = @{ completedLibraryEntryBattle = $false; scholarAcolytesInLibrary_02 = $false; completedLibraryAcolyteBattle = $false }
    } $false $started
    $report.manifests = @($roomCase.Runs.File)
    Enter-Scene 'Abyss_02' 'left1'
    $null = Wait-LogLine 0 '\[combat\] authority .*epoch=1 hp=50$'
    $null = Legacy 0 '@combat-approach-cocoon'
    $null = Wait-LogLine 1 '\[combat\] snapshot .*epoch=1 rev=1 hp=50 life=Alive$'
    $null = Wait-Hp 'gloomflyBaseline' 50 50
    $report.samples.gloomflyNativeSetHp = Health 0 'setHp' 44
    if ($report.samples.gloomflyNativeSetHp.hp -ne 44) { throw 'Native SetHP action did not write HP.' }
    $null = Wait-Hp 'gloomflySetHpSynced' 44 44
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    try {
        $report.samples.gloomflyImbuedNeedles = @()
        $report.samples.gloomflyNativeContacts = @()
        $direct = 0
        for ($strike = 0; $strike -lt 5; $strike++) {
            $previousContacts = @(Select-RoomTestLog $guestLog 'event=combat\.damage .*contact=local enemy="Gloomfly.* attack=Nail hp=\d+$').Count
            $native = Health 1 'poisonNeedle' $strike
            $report.samples.gloomflyImbuedNeedles += $native
            Write-Host ("Poison needle $strike at $($native.hp) HP, native config " + ($native.nativeEffect | ConvertTo-Json -Compress))
            if (!$native.imbuement) { throw 'No native needle imbuement.' }
            $until = [DateTime]::UtcNow.AddSeconds(3.5)
            do {
                $contacts = @(Select-RoomTestLog $guestLog 'event=combat\.damage .*contact=local enemy="Gloomfly.* attack=Nail hp=\d+$')
                $curves = @(Select-RoomTestLog $hostLog '\[combat\] publish .*epoch=1 .*life=Alive$')
                $debits = @(Select-RoomTestLog $hostLog 'event=combat\.damage .*enemy="Gloomfly.* attack=Nail hpBefore=\d+ hpAfter=\d+ dead=False$')
                if ($contacts.Count -gt $previousContacts -and $debits.Count -gt $direct -and $curves.Count -ge (4 + $debits.Count)) { break }
                Start-Sleep -Milliseconds 120
            } while ([DateTime]::UtcNow -lt $until)
            $direct = $debits.Count
            if ($curves.Count -ge (4 + $direct) -and $direct -gt 0) { break }
        }
        $report.samples.gloomflyNativeContacts = @($contacts | ForEach-Object Line)
        $report.samples.gloomflyDirectDebits = @($debits | ForEach-Object Line)
        if (!$direct -or $curves.Count -lt (4 + $direct)) { throw 'Expected at least two native HP updates from poison after guest needle contacts.' }
        $followUp = Health 0
        $null = Wait-LogLine 1 "\[combat\] snapshot .*epoch=1 .*hp=$($followUp.hp) life=Alive$"
        $sample = Wait-Hp 'gloomflyAfterImbuement' $followUp.hp $followUp.hp
        if ($sample.replica.tags.Count -ne 0) { throw 'The visitor installed its own native damage tag.' }
    } finally {
        $report.samples.gloomflyAuthorityCurve = @(Select-RoomTestLog $hostLog '\[combat\] publish .*epoch=1 .*life=Alive$' | ForEach-Object Line)
        $report.samples.gloomflyReplicaCurve = @(Select-RoomTestLog $guestLog '\[combat\] snapshot .*epoch=1 .*life=Alive$' | ForEach-Object Line)
    }

    Enter-Scene 'Library_02' 'left2'
    foreach ($side in 0, 1) {
        $null = Legacy $side '@combat-approach-library'
        $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'input.route' @{
            scene = 'Library_02'; steps = @(@{ms=3300;keys=@('Right');stopWhen=@{xGte=76}},@{ms=400;keys=@()})
        } 15
    }
    $null = Wait-LogLine 0 '\[encounter\] local\.authority .*epoch=1 attempt=1 encounter=3$'
    $battle = (Legacy 0 '@combat').data.encounters | Where-Object id -EQ 3
    $target = $battle.waves[0].enemies | Where-Object { $_.active -and $_.hp -eq 30 } | Select-Object -First 1
    if (!$battle.started -or !$target) { throw 'The first Library wave did not activate its 30 HP slot.' }
    $report.samples.libraryTarget = $target.path
    $baseline = Wait-Hp 'libraryBaseline' 30 30 $target.path
    $null = Health 0 'specialOn' 0 $target.path
    $null = Health 0 'setHp' 0 $target.path
    $zero = Wait-Hp 'librarySpecialDeath' 0 1 $target.path
    $null = Health 0 'addHp' 19 $target.path
    $healed = Wait-Hp 'libraryRecovered' 19 19 $target.path
    foreach ($sample in $zero, $healed) {
        if ($sample.authority.objectId -ne $baseline.authority.objectId -or $sample.replica.objectId -ne $baseline.replica.objectId) {
            throw 'A special-death fixture replaced a live encounter slot.'
        }
    }
    foreach ($side in 0, 1) {
        $battleAfter = (Legacy $side '@combat').data.encounters | Where-Object id -EQ 3
        if (!$battleAfter.started -or $battleAfter.completed -or $battleAfter.currentWaveIndex -ne $battle.currentWaveIndex -or
            $battleAfter.currentEnemies -ne $battle.currentEnemies) { throw "Side $side advanced or completed the battle during the temporary HP change." }
    }
    $null = Health 0 'specialOff' 0 $target.path
    $debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
    $resultPath = & $debug -Profile $GuestProfile -Slot 2 -EncounterStrike $target.path
    $report.samples.libraryTerminalStrike = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    if (!$report.samples.libraryTerminalStrike.defeated) { throw 'The native terminal strike did not defeat the slot.' }
    $terminal = (Legacy 1 '@combat').data.encounters | Where-Object id -EQ 3
    if (@($terminal.waves[0].enemies | Where-Object path -CEQ $target.path).Count -ne 0) { throw 'Terminal replica slot remained in the wave.' }
    $report.status = 'passed'
    Write-Host "Native Gloomfly HP and Library health-action fixture passed. Evidence $($roomCase.CaseDirs[0])"
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    if ($roomCase) { $report | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[0] 'report.json') -Encoding utf8 }
    Stop-RoomTestClients $started
}
