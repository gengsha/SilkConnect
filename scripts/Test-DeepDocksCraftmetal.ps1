[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-race-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-race-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65535)][int]$Port = 28252
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Deep Docks smoke requires two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}

function Start-Profile([string]$profile, [int]$slot) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release
    $launch | Out-Host
    $manifest = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $runs[$profile] = Get-Content -LiteralPath $manifest.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $run = $runs[$profile]
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw 'Profile checks failed.' }
    & $debug -Profile $profile -Slot $slot -Load | Out-Host
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Progress([string]$profile, [int]$slot, [string]$probe = 'Progress') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Wait-Log([string]$profile, [string]$pattern) {
    $run = $runs[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $run.pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $found = Select-String -LiteralPath $run.liveBepInExLog -Pattern $pattern | Select-Object -First 1
        if ($found) { Write-Host $found.Line; return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Assert-Metal($state, [int]$amount, [bool]$receipt, [bool]$opened) {
    if ($state.craftmetal -ne $amount -or $state.docksMetalReceipt -ne $receipt -or $state.docksChestOpened -ne $opened) {
        throw "Unexpected metal or chest state. $($state | ConvertTo-Json -Depth 6 -Compress)"
    }
    Write-Host ("scene={0} metal={1} receipt={2} chestOpened={3} chestState={4}" -f $state.scene, $state.craftmetal, $receipt, $opened, $state.chestState)
}

function Open-Chest([string]$profile, [int]$slot) {
    $state = Read-Progress $profile $slot 'Progress-Metal-Break'
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while ($state.chestState -ne 'Opened' -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 250
        $state = Read-Progress $profile $slot
    }
    if ($state.chestState -ne 'Opened' -or !$state.liveChestOpened) {
        throw "$profile native chest failed to open. $($state | ConvertTo-Json -Depth 6 -Compress)"
    }
    $state
}

try {
    Start-Profile $HostProfile $HostSlot
    Start-Profile $GuestProfile $GuestSlot
    if ($runs[$HostProfile].pluginSha256 -ne $runs[$GuestProfile].pluginSha256 -or $runs[$HostProfile].storage -eq $runs[$GuestProfile].storage) {
        throw 'Isolation or build mismatch.'
    }
    $hostState = Read-Progress $HostProfile $HostSlot
    $guestState = Read-Progress $GuestProfile $GuestSlot
    Assert-Metal $hostState $hostState.craftmetal $false $false
    Assert-Metal $guestState $guestState.craftmetal $false $false
    $hostTotal = $hostState.craftmetal + 1
    $guestTotal = $guestState.craftmetal + 1

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($guestState.scene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
        $guestState = Read-Progress $GuestProfile $GuestSlot
    }
    & $debug -Profile $HostProfile -Slot $HostSlot -FromScene $hostState.scene -Scene Dock_03 -Gate left1 | Out-Host
    $opened = Open-Chest $HostProfile $HostSlot
    if ($opened.craftmetal -ne ($hostTotal - 1) -or $opened.docksMetalReceipt) { throw 'Opening the chest settled the pickup too early.' }
    $pickup = $opened.pickups | Where-Object item -CEQ 'Tool Metal'
    if (!$pickup.active -or $pickup.saved -or $pickup.markerScene -cne 'Dock_03' -or
        $pickup.markerId -cne 'Collectable Item Pickup' -or $pickup.semiPersistent) {
        throw "Unexpected native metal source. $($pickup | ConvertTo-Json -Compress)"
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $claim = Read-Progress $HostProfile $HostSlot 'Progress-Metal-Pickup'
        if ($claim.docksMetalReceipt) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($claim.craftmetal -ne $hostTotal -or !$claim.docksMetalReceipt -or !$claim.liveChestOpened) {
        throw "Native pickup did not settle. $($claim | ConvertTo-Json -Depth 6 -Compress)"
    }
    Wait-Log $HostProfile '\[progress\] ledger .*id=DeepDocksCraftmetal$'
    Wait-Log $GuestProfile "\[progress\] applied slot=$GuestSlot fact=DeepDocksCraftmetal amount=$guestTotal$"
    Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=DeepDocksCraftmetal$"
    Assert-Metal (Read-Progress $GuestProfile $GuestSlot) $guestTotal $true $false
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile '\[room\] client\.connected localConnection=2'
    & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene $guestState.scene -Scene Dock_03 -Gate left1 | Out-Host
    $closed = Read-Progress $GuestProfile $GuestSlot
    Assert-Metal $closed $guestTotal $true $false
    if ($closed.chestState -ne 'Idle') { throw 'The guest chest did not remain independently closed.' }
    $opened = Open-Chest $GuestProfile $GuestSlot
    if ($opened.craftmetal -ne $guestTotal -or !$opened.docksMetalReceipt) { throw 'Opening the guest chest changed the metal amount or receipt.' }
    $pickup = $opened.pickups | Where-Object item -CEQ 'Tool Metal'
    if (!$pickup -or $pickup.active -or !$pickup.saved) { throw 'The settled native source became available.' }
    & $debug -Profile $GuestProfile -Save | Out-Host
    Assert-Metal (Read-Progress $GuestProfile $GuestSlot) $guestTotal $true $true
    if (@(Select-String -LiteralPath $runs[$HostProfile].liveBepInExLog -Pattern '\[progress\] ledger .*id=DeepDocksCraftmetal$').Count -ne 1 -or
        @(Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] popup .*id=DeepDocksCraftmetal$').Count -ne 1) {
        throw 'The source settled or displayed more than once.'
    }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Metal (Read-Progress $GuestProfile $GuestSlot) $guestTotal $true $true
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Deep Docks Craftmetal smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
