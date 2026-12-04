[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28359,
    [switch]$ReuseClients
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$started = [Collections.Generic.List[string]]::new()
$claim = 'FleaBone_06'

function Read-Flea([string]$Profile, [int]$Slot, [string]$Probe = 'Progress-Fleas', [string]$Label = $null) {
    if ($Label -and $roomCase -and $roomCase.CaseDirs) {
        $side = if ($Profile -eq $HostProfile) { 0 } else { 1 }
        $file = & $debug -Profile $Profile -Slot $Slot -ProgressProbe $Probe -Label $Label -ArchiveDir $roomCase.CaseDirs[$side]
        return [pscustomobject]@{ file = $file; state = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json }
    }
    $raw = & $debug -Profile $Profile -Slot $Slot -ProgressProbe $Probe -NoArchive
    return [pscustomobject]@{ file = '(in-memory)'; state = ($raw | ConvertFrom-Json) }
}

function Wait-Flea([string]$Profile, [int]$Slot, $Before, [string]$Label = 'flea-settled') {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $sample = Read-Flea $Profile $Slot
        if ($sample.state.receipts -ccontains $claim) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $side = if ($Profile -eq $HostProfile) { 0 } else { 1 }
    $dir = $roomCase.CaseDirs[$side]
    $seq = (@(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d{3}-' }).Count + 1).ToString('000')
    $savedFile = Join-Path $dir "${seq}-${Label}.json"
    [IO.File]::WriteAllText($savedFile, ($sample.state | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    $sample.file = $savedFile
    if ($sample.state.receipts -cnotcontains $claim -or $sample.state.count -ne ($Before.count + 1) -or
        $sample.state.counter -ne ($Before.counter + 1) -or @($sample.state.order).Count -ne $sample.state.counter) {
        throw "Expected one native rescue and quest increment for '$Profile'. Evidence $($sample.file)"
    }
    return $sample
}

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) @($HostFixture,$GuestFixture) $Port 'flea' `
        @{ cheats = @{ invincible = $true } } $ReuseClients.IsPresent $started
    & $debug -Profile $GuestProfile -Slot 2 -Scene Tut_02 -Gate right1 | Out-Null
    & $debug -Profile $HostProfile -Slot 1 -Scene Bone_06 -Gate left1 | Out-Null
    $beforeHost = Read-Flea $HostProfile 1
    $beforeGuest = Read-Flea $GuestProfile 2
    if ($beforeHost.state.branchState -ne 'Idle' -or !$beforeHost.state.branchActive -or
        $beforeHost.state.receipts -ccontains $claim -or $beforeGuest.state.receipts -ccontains $claim -or
        $null -eq $beforeHost.state.counter -or $null -eq $beforeGuest.state.counter) {
        throw "Expected unresolved native rescue in both fixtures. Evidence $($beforeHost.file), $($beforeGuest.file)"
    }
    $native = Read-Flea $HostProfile 1 'Progress-Flea-Rescue'
    $hostAfter = Wait-Flea $HostProfile 1 $beforeHost.state
    $guestAfter = Wait-Flea $GuestProfile 2 $beforeGuest.state
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $commit = Select-RoomTestLog $guestLog '\[progress\] committed slot=2 ids=(?:[^, ]+,)*FleaBone_06(?:,|$)' | Select-Object -First 1
        if (!$commit) { Start-Sleep -Milliseconds 150 }
    } until ($commit -or [DateTime]::UtcNow -ge $deadline)
    if (!$commit) { throw "Guest rescue was not committed to slot 2. Evidence $($guestAfter.file)" }
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -ProgressProbe Return-Title | Out-Null
    $null = Wait-RoomTestStatus $GuestProfile { param($s) $s.menuReady -and !$s.roomReady -and !$s.connected } 'Flea save reload preparation'
    & $debug -Profile $GuestProfile -Slot 2 -Load | Out-Null
    $persisted = Wait-Flea $GuestProfile 2 $beforeGuest.state
    Write-Host "Bone_06 rescue native $($native.file), host $($hostAfter.file), guest $($guestAfter.file), guest after native reload $($persisted.file)."
} finally {
    Stop-RoomTestClients $started
}
