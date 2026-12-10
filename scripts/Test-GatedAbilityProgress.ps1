[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65534)][int]$Port = 28283,
    [switch]$ResumeHost
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
$launchScript = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$probe = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}

function Open-Save([string]$profile, [int]$slot) {
    $output = & $launchScript -Profile $profile -RoomTest -Configuration Release
    $output | Out-Host
    $manifest = $output | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    if (!$manifest) { throw "Run manifest missing for $profile." }
    $run = Get-Content -LiteralPath $manifest.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) {
        throw "Isolation failed for $profile."
    }
    & $probe -Profile $profile -Slot $slot -Load | Out-Host
}

function Close-Save([string]$profile) {
    & $probe -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Abilities([string]$profile, [int]$slot, [string]$command = 'Progress-Gated-Abilities') {
    $path = & $probe -Profile $profile -Slot $slot -ProgressProbe $command
    Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
}

function Visit([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $state = Read-Abilities $profile $slot
    if ($state.scene -cne $scene) {
        & $probe -Profile $profile -Slot $slot -FromScene $state.scene -Scene $scene -Gate $gate | Out-Host
    }
    Read-Abilities $profile $slot
}

function Wait-Log([string]$profile, [string]$pattern, [int]$afterLine = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $match = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern |
            Where-Object LineNumber -GT $afterLine | Select-Object -First 1
        if ($match) {
            Write-Host "$($match.LineNumber) $($match.Line)"
            return $match.LineNumber
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Assert-Pending($state) {
    $state | ConvertTo-Json -Depth 6 -Compress | Out-Host
    if (!$state.abilities.Clawline.eligibility -or $state.abilities.Clawline.native) {
        throw 'Expected eligibility without the native Clawline flag.'
    }
}

try {
    Open-Save $HostProfile $HostSlot
    Open-Save $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    $hostBefore = Visit $HostProfile $HostSlot 'Tut_02' 'right1'
    $guestBefore = Visit $GuestProfile $GuestSlot 'Tut_02' 'right1'
    if ($guestBefore.abilities.Clawline.native -or $guestBefore.abilities.Clawline.eligibility) { throw 'Guest needs an unresolved Clawline source.' }
    if ($hostBefore.abilities.Clawline.native -ne $ResumeHost.IsPresent) { throw 'Host fixture does not match -ResumeHost.' }
    & $probe -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    if (!$ResumeHost) {
        $hostShrine = Visit $HostProfile $HostSlot 'Under_18' 'right1'
        if ($hostShrine.nativeState -cne 'Idle') { throw 'Host Clawline shrine was unavailable.' }
        if (!(Read-Abilities $HostProfile $HostSlot 'Progress-Clawline-Grant').abilities.Clawline.native) { throw 'Native host grant failed.' }
    }
    [void](Wait-Log $HostProfile '\[progress\] ledger .*id=Clawline$')
    $commitPattern = "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*Clawline(?:,|$)"
    [void](Wait-Log $GuestProfile $commitPattern)
    Assert-Pending (Read-Abilities $GuestProfile $GuestSlot)
    Close-Save $GuestProfile
    Open-Save $GuestProfile $GuestSlot
    Assert-Pending (Visit $GuestProfile $GuestSlot 'Tut_02' 'right1')
    # A separate empty room must never receive eligibility as an acquisition.
    & $probe -Profile $GuestProfile -RoomAction Host -RoomArgument ($Port + 1) | Out-Host
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument ($Port + 1) | Out-Host
    [void](Wait-Log $GuestProfile '\[progress\] sharing enabled=True')
    $commit = Wait-Log $GuestProfile $commitPattern
    $shrine = Visit $GuestProfile $GuestSlot 'Under_18' 'right1'
    Assert-Pending $shrine
    if ($shrine.nativeState -cne 'Idle') { throw 'Eligibility bypassed the Clawline shrine.' }
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] ledger .*id=Clawline$') {
        throw 'The empty room imported eligibility as an acquisition.'
    }
    $granted = Read-Abilities $GuestProfile $GuestSlot 'Progress-Clawline-Grant'
    $granted | ConvertTo-Json -Depth 6 -Compress | Out-Host
    if (!$granted.abilities.Clawline.native -or !$granted.abilities.Clawline.eligibility) { throw 'Guest native grant failed.' }
    $nativeCommit = Wait-Log $GuestProfile $commitPattern $commit
    [void](Wait-Log $GuestProfile '\[progress\] ledger .*id=Clawline$' $nativeCommit)
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] popup .*id=Clawline(?: |$)') {
        throw 'Eligibility created a shared reward popup.'
    }
    Close-Save $GuestProfile
    Close-Save $HostProfile
    Write-Output 'Clawline eligibility, save isolation, and native grant smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Close-Save $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
