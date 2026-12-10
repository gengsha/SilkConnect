[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 3,
    [ValidateRange(1024, 65535)][int]$Port = 28280,
    [switch]$ResumeHost,
    [switch]$ResumeGuestEligibility
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Silk Soar smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}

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

function Read-Soar([string]$profile, [int]$slot, [string]$probe = 'Progress-Soar') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Visit([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $before = Read-Soar $profile $slot
    if ($before.scene -cne $scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $before.scene -Scene $scene -Gate $gate | Out-Host
    }
    Read-Soar $profile $slot
}

function Wait-Log([string]$profile, [string]$pattern, [int]$afterLine = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern |
            Where-Object LineNumber -GT $afterLine | Select-Object -First 1
        if ($line) { Write-Host "$($line.LineNumber) $($line.Line)"; return $line }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Assert-Pending($state) {
    $state | ConvertTo-Json -Compress | Out-Host
    if (!$state.eligibility -or $state.hasSuperJump -or $state.escapeCompleted) { throw 'Expected saved eligibility without movement or escape state.' }
}

try {
    Start-Profile $HostProfile $HostSlot
    Start-Profile $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    $hostBefore = Visit $HostProfile $HostSlot 'Tut_02' 'right1'
    $guestBefore = Visit $GuestProfile $GuestSlot 'Tut_02' 'right1'
    if ($guestBefore.hasSuperJump -or $guestBefore.eligibility -ne $ResumeGuestEligibility.IsPresent -or $guestBefore.escapeCompleted) { throw 'Guest needs an unresolved Silk Soar shrine.' }
    if ($hostBefore.hasSuperJump -ne $ResumeHost.IsPresent) { throw 'Host fixture does not match -ResumeHost.' }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    if (!$ResumeHost) {
        [void](Visit $HostProfile $HostSlot 'Abyss_08' 'left1')
        if (!(Read-Soar $HostProfile $HostSlot 'Progress-Soar-Grant').hasSuperJump) { throw 'Host shrine did not grant Silk Soar.' }
    }
    [void](Wait-Log $HostProfile '\[progress\] ledger .*id=SilkSoar$')
    [void](Wait-Log $GuestProfile '\[progress\] received id=SilkSoar$')
    if (!$ResumeGuestEligibility) {
        [void](Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*SilkSoar(?:,|$)")
    }
    Assert-Pending (Read-Soar $GuestProfile $GuestSlot)
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Pending (Visit $GuestProfile $GuestSlot 'Tut_02' 'right1')
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile '\[progress\] received id=SilkSoar$')
    Assert-Pending (Visit $GuestProfile $GuestSlot 'Room_Diving_Bell' 'left1')
    Read-Soar $GuestProfile $GuestSlot 'Progress-Soar-Travel' | ConvertTo-Json -Compress | Out-Host
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $travel = Read-Soar $GuestProfile $GuestSlot
        if ($travel.nativeState -ceq 'Idle') { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($travel.nativeState -cne 'Idle') { throw 'Bell did not settle in travel mode.' }
    $beforeDescent = @(Get-Content -LiteralPath $runs[$GuestProfile].liveBepInExLog).Count
    Read-Soar $GuestProfile $GuestSlot 'Progress-Soar-Sit' | ConvertTo-Json -Compress | Out-Host
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $transit = Read-Soar $GuestProfile $GuestSlot
        if ($transit.nativeState -ceq 'Cut To Cinematic') { break }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($transit.nativeState -cne 'Cut To Cinematic' -or $transit.fixedBellRoute -ne $false) {
        throw 'Bell did not choose the original first-dive film branch.'
    }
    $transit | ConvertTo-Json -Compress | Out-Host
    Read-Soar $GuestProfile $GuestSlot 'Progress-Soar-Skip-Dive-Film' | ConvertTo-Json -Compress | Out-Host
    [void](Wait-Log $GuestProfile 'event=hero\.ready .*scene="Room_Diving_Bell_Abyss" .*ready=true' $beforeDescent)
    Assert-Pending (Read-Soar $GuestProfile $GuestSlot)
    $preShrine = Visit $GuestProfile $GuestSlot 'Abyss_08' 'left1'
    Assert-Pending $preShrine
    if ($preShrine.nativeState -cne 'Idle') { throw 'Pending eligibility bypassed the native shrine.' }
    $granted = Read-Soar $GuestProfile $GuestSlot 'Progress-Soar-Grant'
    $granted | ConvertTo-Json -Compress | Out-Host
    if (!$granted.hasSuperJump -or !$granted.eligibility -or $granted.escapeCompleted) { throw 'The native shrine must grant movement and leave the escape to this save.' }
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] popup .*id=SilkSoar$') { throw 'The pending eligibility issued a duplicate popup.' }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Silk Soar eligibility, first descent, and grant smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
