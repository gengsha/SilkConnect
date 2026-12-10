[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 4,
    [ValidateRange(1024, 65535)][int]$Port = 28270,
    [switch]$ResumeHost
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Flea rescue requires two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$claim = 'FleaBone_06'

function Start-Profile([string]$profile, [int]$slot) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    & $debug -Profile $profile -Slot $slot -Load | Out-Host
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Fleas([string]$profile, [int]$slot, [string]$probe = 'Progress-Fleas') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Go-To([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $before = Read-Fleas $profile $slot
    if ($before.scene -cne $scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $before.scene -Scene $scene -Gate $gate | Out-Host
    }
}

function Wait-Log([string]$profile, [string]$pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern | Select-Object -First 1
        if ($line) { Write-Host "$($line.LineNumber) $($line.Line)"; return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Assert-Flea($state, $before) {
    $state | ConvertTo-Json -Compress | Out-Host
    if ($state.count -ne $before.count + 1 -or $state.counter -ne $before.counter + 1 -or
        @($state.order).Count -ne $state.counter -or $state.receipts -cnotcontains $claim) {
        throw 'Expected one saved flea, one quest counter increment, and the native order entry.'
    }
}

try {
    Start-Profile $HostProfile $HostSlot
    Start-Profile $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    Go-To $GuestProfile $GuestSlot 'Tut_02' 'right1'
    $guestBefore = Read-Fleas $GuestProfile $GuestSlot
    if ($guestBefore.receipts -ccontains $claim -or $null -eq $guestBefore.counter) { throw 'Guest needs an existing save with an unresolved Bone_06 flea.' }
    if ($ResumeHost) { Go-To $HostProfile $HostSlot 'Tut_02' 'right1' }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { Wait-Log $profile '\[progress\] sharing enabled=True' }
    if ($ResumeHost) {
        if ((Read-Fleas $HostProfile $HostSlot).receipts -cnotcontains $claim) { throw 'Host fixture lacks the saved native claim.' }
    } else {
        Go-To $HostProfile $HostSlot 'Bone_06' 'left1'
        $before = Read-Fleas $HostProfile $HostSlot
        $before | ConvertTo-Json -Compress | Out-Host
        if ($before.branchState -cne 'Idle' -or $before.receipts -ccontains $claim -or $null -eq $before.counter) { throw 'Native rescue is unavailable.' }
        [void](Read-Fleas $HostProfile $HostSlot 'Progress-Flea-Rescue')
        Wait-Log $HostProfile "\[progress\] ledger .*id=$claim$"
        Assert-Flea (Read-Fleas $HostProfile $HostSlot) $before
    }
    Wait-Log $GuestProfile "\[progress\] granted flea slot=$GuestSlot id=$claim scene=Tut_02$"
    Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*$claim(?:,|$)"
    Assert-Flea (Read-Fleas $GuestProfile $GuestSlot) $guestBefore
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile "\[room\] member localConnection=2 .+ generation=3 .+slot=$GuestSlot scene=Tut_02 present=True"
    Go-To $GuestProfile $GuestSlot 'Bone_06' 'left1'
    $guest = Read-Fleas $GuestProfile $GuestSlot
    Assert-Flea $guest $guestBefore
    if (!$guest.branchPresent -or $guest.branchActive) { throw 'The vanilla rescued branch should exist and be disabled on scene entry.' }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Flea (Read-Fleas $GuestProfile $GuestSlot) $guestBefore
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile "\[progress\] received id=$claim$"
    Go-To $GuestProfile $GuestSlot 'Tut_02' 'right1'
    Assert-Flea (Read-Fleas $GuestProfile $GuestSlot) $guestBefore
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] granted flea .*id=$claim ") { throw 'Restart and replay granted the flea again.' }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Bone_06 flea rescue smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
