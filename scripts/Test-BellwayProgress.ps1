[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 4,
    [ValidateRange(1024, 65535)][int]$Port = 28300,
    [ValidateSet('Remote', 'Present', 'Confirm', 'Cancel')][string]$Mode = 'Remote',
    [switch]$ResumeHost,
    [switch]$GuestCanTravel,
    [switch]$GuestCannotAfford
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Bellway test requires two isolated profiles.' }
$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$probe = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$id = 'BellwayDeepDocks'

function Open-Save([string]$profile, [int]$slot) {
    $output = & $launch -Profile $profile -RoomTest -Configuration Release -DebugMod
    $output | Out-Host
    $line = $output | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    if (!$line) { throw "Run manifest missing for $profile." }
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    & $probe -Profile $profile -Slot $slot -Load | Out-Host
}

function Close-Save([string]$profile) {
    & $probe -Profile $profile -Quit | Out-Host
    [void]$runs.Remove($profile)
}

function Read-Bellways([string]$profile, [int]$slot, [string]$command = 'Progress-Bellways') {
    $path = & $probe -Profile $profile -Slot $slot -ProgressProbe $command
    Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Write-State($state) { $state | ConvertTo-Json -Depth 5 -Compress | Out-Host }

function Wait-Bellways([string]$profile, [int]$slot, [scriptblock]$condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $state = Read-Bellways $profile $slot
        if (& $condition $state) { return $state }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-State $state
    throw "Unexpected native state for $profile / slot $slot. Condition: $condition"
}

function Wait-Log([string]$profile, [string]$pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $match = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern -Encoding UTF8 | Select-Object -First 1
        if ($match) { Write-Host "$profile $($match.LineNumber) $($match.Line)"; return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Go-To([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $state = Read-Bellways $profile $slot
    if ($state.scene -cne $scene) { & $probe -Profile $profile -Slot $slot -FromScene $state.scene -Scene $scene -Gate $gate | Out-Host }
    Read-Bellways $profile $slot
}

function Set-Fixture([string]$profile, [int]$slot, [bool]$canTravel, [int]$rosaries = 40) {
    $path = Join-Path (Split-Path $runs[$profile].archivedBepInExLog) 'bellway-local-fixture.json'
    @{ stats = @{ rosaries = $rosaries }; abilities = @{ 'Beastling Call' = $false }; playerFlags = @{
        UnlockedFastTravel = $canTravel; defeatedBellBeast = $canTravel; travelling = $false
    } } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $path -Encoding utf8
    & $probe -Profile $profile -Slot $slot -StateFile $path | Out-Host
}

function Open-Confirmation([string]$profile, [int]$slot, [bool]$canAfford = $true) {
    [void](Wait-Bellways $profile $slot { param($s) $s.tolls[0].state -ceq 'Inert' -and $s.tolls[0].cost -eq 40 })
    [void](Read-Bellways $profile $slot 'Progress-Bellway-Open')
    Wait-Bellways $profile $slot { param($s) $s.childState -ceq 'Confirm' -and $s.nativeYesReady -eq $canAfford }
}

function Assert-LocalFields($state, $baseline, [int]$cost = 0) {
    if ($state.rosaries -ne ($baseline.rosaries - $cost) -or $state.unlockedFastTravel -ne $baseline.unlockedFastTravel -or
        $state.unlockedFastTravelTeleport -ne $baseline.unlockedFastTravelTeleport -or
        $state.defeatedBellBeast -ne $baseline.defeatedBellBeast -or $state.travelling -ne $baseline.travelling) {
        Write-State $baseline
        Write-State $state
        throw 'Unexpected local rosary or Bellbeast travel state change.'
    }
    if ((($baseline.owned | Where-Object { $_ -cne $id }) -join '|') -cne (($state.owned | Where-Object { $_ -cne $id }) -join '|')) {
        throw 'Unexpected other station ownership change.'
    }
}

try {
    Open-Save $HostProfile $HostSlot
    Open-Save $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -ceq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    if (!$ResumeHost) { Set-Fixture $HostProfile $HostSlot $true }
    $guestMoney = if ($GuestCannotAfford) { 0 } else { 40 }
    Set-Fixture $GuestProfile $GuestSlot $GuestCanTravel.IsPresent $guestMoney
    $hostBefore = Go-To $HostProfile $HostSlot 'Bellway_02' 'left1'
    if (($hostBefore.owned -ccontains $id) -ne $ResumeHost.IsPresent) { throw 'Host station differs from the requested fixture.' }
    $guestBefore = if ($Mode -eq 'Remote') { Go-To $GuestProfile $GuestSlot 'Tut_02' 'right1' }
        else { Go-To $GuestProfile $GuestSlot 'Bellway_02' 'left1' }
    Write-State $guestBefore
    if ($guestBefore.owned -ccontains $id) { throw 'Guest already owns the Deep Docks station. Use a different isolated slot.' }
    & $probe -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    $waitInDialog = $Mode -in 'Confirm', 'Cancel'
    if (!$waitInDialog) { & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host }
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile '\[progress\] sharing enabled=True'
    if ($waitInDialog) {
        Write-State (Open-Confirmation $GuestProfile $GuestSlot (!$GuestCannotAfford.IsPresent))
        & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    }
    Wait-Log $HostProfile '\[progress\] sharing enabled=True'
    if (!$ResumeHost) {
        Write-State (Open-Confirmation $HostProfile $HostSlot)
        [void](Read-Bellways $HostProfile $HostSlot 'Progress-Bellway-Confirm')
        $purchased = Wait-Bellways $HostProfile $HostSlot { param($s) $s.owned -ccontains $id -and
            $s.tolls[0].state -ceq 'Allow Bellbeast Call' -and !$s.heroControlRelinquished -and $s.tolls[0].floorClosed -eq $false }
        Write-State $purchased
        Assert-LocalFields $purchased $hostBefore 40
    }
    Wait-Log $HostProfile "\[progress\] ledger .*id=$id$"
    Wait-Log $GuestProfile "\[progress\] received id=$id$"
    if ($waitInDialog) {
        $holding = Read-Bellways $GuestProfile $GuestSlot
        Write-State $holding
        if ($holding.owned -ccontains $id -or $holding.childState -cne 'Confirm' -or ($Mode -eq 'Confirm' -and !$holding.nativeYesReady)) { throw 'Expected the original native confirmation to be open.' }
        $command = if ($Mode -eq 'Confirm') { 'Progress-Bellway-Confirm' } else { 'Progress-Bellway-Cancel' }
        [void](Read-Bellways $GuestProfile $GuestSlot $command)
    }
    if ($Mode -eq 'Confirm') { Wait-Log $GuestProfile "\[progress\] skipped same-source Bellway fee .*id=$id amount=40$" }
    else { Wait-Log $GuestProfile "\[progress\] applied Bellway .*id=$id$" }
    Wait-Log $GuestProfile "\[progress\] committed .*ids=\S*\b$id\b"
    if ($Mode -eq 'Remote') {
        $remote = Read-Bellways $GuestProfile $GuestSlot
        if ($remote.owned -cnotcontains $id -or $remote.scene -cne 'Tut_02') { throw 'Guest did not acquire the remote unlock in place.' }
        Assert-LocalFields $remote $guestBefore
        Write-State $remote
        [void](Go-To $GuestProfile $GuestSlot 'Bellway_02' 'left1')
    }
    $openState = if ($Mode -eq 'Confirm') { 'Allow Bellbeast Call' } else { 'Map Up' }
    $owned = Wait-Bellways $GuestProfile $GuestSlot { param($s) $s.owned -ccontains $id -and $s.tolls[0].state -ceq $openState -and
        !$s.heroControlRelinquished -and $s.tolls[0].floorClosed -eq $false }
    Write-State $owned
    Assert-LocalFields $owned $guestBefore
    Close-Save $GuestProfile
    Open-Save $GuestProfile $GuestSlot
    $reloaded = Read-Bellways $GuestProfile $GuestSlot
    Write-State $reloaded
    if ($reloaded.owned -cnotcontains $id) { throw 'Guest station was not restored from disk.' }
    Assert-LocalFields $reloaded $guestBefore
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile "\[progress\] received id=$id$"
    [void](Go-To $GuestProfile $GuestSlot 'Bellway_02' 'left1')
    $replayed = Wait-Bellways $GuestProfile $GuestSlot { param($s) $s.owned -ccontains $id -and
        $s.tolls[0].state -ceq 'Map Up' -and $s.tolls[0].floorClosed -eq $false }
    Write-State $replayed
    Assert-LocalFields $replayed $guestBefore
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] applied Bellway .*id=$id$" -Encoding UTF8) {
        throw 'Replay applied an already saved unlock.'
    }
    Close-Save $GuestProfile
    Close-Save $HostProfile
    Write-Output "Deep Docks Bellway $Mode, native floor refresh and replay passed. Native host payment tested: $(!$ResumeHost.IsPresent)."
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Close-Save $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
