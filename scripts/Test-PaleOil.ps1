[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-race-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-race-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65535)][int]$Port = 28243
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Pale Oil smoke requires two isolated profiles.' }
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

function Assert-Oil([string]$profile, [int]$slot, [bool]$claimed) {
    $state = Read-Progress $profile $slot
    if ($state.paleOil -ne [int]$claimed -or $state.vaultsOilReceipt -ne $claimed) {
        throw "Unexpected Pale Oil inventory or receipt for $profile/$slot. $($state | ConvertTo-Json -Compress)"
    }
    Write-Host "$profile/$slot scene=$($state.scene) paleOil=$($state.paleOil) receipt=$($state.vaultsOilReceipt)"
    $state
}

try {
    Start-Profile $HostProfile $HostSlot
    $hostState = Assert-Oil $HostProfile $HostSlot $false
    Start-Profile $GuestProfile $GuestSlot
    $guestState = Assert-Oil $GuestProfile $GuestSlot $false
    if ($runs[$HostProfile].pluginSha256 -ne $runs[$GuestProfile].pluginSha256 -or $runs[$HostProfile].storage -eq $runs[$GuestProfile].storage) {
        throw 'Isolation or build mismatch.'
    }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($guestState.scene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    & $debug -Profile $HostProfile -Slot $HostSlot -FromScene $hostState.scene -Scene Library_03 -Gate left1 | Out-Host
    $pickup = (Read-Progress $HostProfile $HostSlot).pickups | Where-Object item -ceq 'Pale_Oil'
    if (!$pickup.active -or $pickup.saved -or $pickup.path -cne 'Collectable Item Pickup[0]' -or
        $pickup.markerScene -cne 'Library_03' -or $pickup.markerId -cne 'Collectable Item Pickup' -or $pickup.semiPersistent) {
        throw "Unexpected native source. $($pickup | ConvertTo-Json -Compress)"
    }
    $picked = Read-Progress $HostProfile $HostSlot 'Progress-Oil-Pickup'
    if ($picked.paleOil -ne 1 -or !$picked.vaultsOilReceipt) { throw 'Native Pale Oil pickup failed.' }
    Wait-Log $HostProfile '\[progress\] ledger .*id=WhisperingVaultsPaleOil'
    Wait-Log $GuestProfile "\[progress\] applied slot=$GuestSlot fact=WhisperingVaultsPaleOil amount=1"
    Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=WhisperingVaultsPaleOil"
    $guestState = Assert-Oil $GuestProfile $GuestSlot $true
    & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene $guestState.scene -Scene Library_03 -Gate left1 | Out-Host
    $returned = Assert-Oil $GuestProfile $GuestSlot $true
    $pickup = $returned.pickups | Where-Object item -ceq 'Pale_Oil'
    if (!$pickup -or $pickup.active -or !$pickup.saved) { throw 'The settled pickup became available on native scene entry.' }
    if (@(Select-String -LiteralPath $runs[$HostProfile].liveBepInExLog -Pattern '\[progress\] ledger .*id=WhisperingVaultsPaleOil').Count -ne 1) {
        throw 'The room settled the source more than once.'
    }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    [void](Assert-Oil $GuestProfile $GuestSlot $true)
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Whispering Vaults Pale Oil smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
