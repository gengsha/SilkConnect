[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-race-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-race-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65535)][int]$Port = 28244,
    [switch]$ResumeFromNativeHost,
    [ValidateSet('RewardBeforeAcceptance','AcceptedBeforeReconnect')][string]$GuestTiming = 'RewardBeforeAcceptance'
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Quest smoke requires two isolated profiles.' }
$guestAcceptsEarly = $GuestTiming -eq 'AcceptedBeforeReconnect'
if ($guestAcceptsEarly -and $ResumeFromNativeHost) { throw 'Reconnect coverage requires a new native host completion.' }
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

function Read-Gourmand([string]$profile, [int]$slot, [string]$operation = 'Progress-Gourmand') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $operation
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

function Assert-Gourmand($state, [int]$amount, [bool]$receipt, [bool]$completed) {
    if ($state.amount -ne $amount -or $state.rewardReceipt -ne $receipt -or $state.completed -ne $completed -or
        $state.everCompleted -ne $completed -or $state.nativeRewardCollected -ne $completed -or
        (@($state.given | Where-Object { $_ }).Count -ne (5 * [int]$completed))) {
        throw "Unexpected quest state. $($state | ConvertTo-Json -Compress)"
    }
    Write-Host ($state | ConvertTo-Json -Compress)
}

function Wait-Servant([scriptblock]$complete) {
    $deadline = [DateTime]::UtcNow.AddSeconds(100)
    $lastState = ''
    do {
        $state = Read-Gourmand $HostProfile $HostSlot 'Progress-Gourmand-Advance'
        if ($state.servantState -ne $lastState -or $state.step -eq 'yes') {
            Write-Host ($state | ConvertTo-Json -Compress)
            $lastState = $state.servantState
        }
        if (& $complete $state) { return $state }
        Start-Sleep -Milliseconds 135
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Native servant did not complete the interaction. $($state | ConvertTo-Json -Compress)"
}

try {
    Start-Profile $HostProfile $HostSlot
    $hostState = Read-Gourmand $HostProfile $HostSlot
    if ($ResumeFromNativeHost) { Assert-Gourmand $hostState 2 $true $true }
    else { Assert-Gourmand $hostState 0 $false $false }
    Start-Profile $GuestProfile $GuestSlot
    $guestState = Read-Gourmand $GuestProfile $GuestSlot
    Assert-Gourmand $guestState $guestState.amount $false $false
    if ((!$ResumeFromNativeHost -and $hostState.accepted) -or $guestState.accepted) { throw 'Wrong initial quest state.' }
    if ($runs[$HostProfile].pluginSha256 -ne $runs[$GuestProfile].pluginSha256 -or $runs[$HostProfile].storage -eq $runs[$GuestProfile].storage) {
        throw 'Isolation or build mismatch.'
    }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($guestState.scene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    if ($guestAcceptsEarly) {
        $accepted = Read-Gourmand $GuestProfile $GuestSlot 'Progress-Gourmand-Accept'
        if (!$accepted.accepted) { throw 'The guest did not accept locally.' }
        Assert-Gourmand $accepted $guestState.amount $false $false
        & $debug -Profile $GuestProfile -Save | Out-Host
        & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
        Wait-Log $GuestProfile '\[room\] client.disconnected localConnection=1'
    }
    if ($ResumeFromNativeHost) {
        if ($hostState.scene -eq 'Tut_01') {
            & $debug -Profile $HostProfile -Slot $HostSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
        }
    } else {
        & $debug -Profile $HostProfile -Slot $HostSlot -FromScene $hostState.scene -Scene Song_09b -Gate left1 | Out-Host
        for ($attempt = 0; $attempt -lt 4; $attempt++) {
            $started = Read-Gourmand $HostProfile $HostSlot 'Progress-Gourmand-Talk'
            Write-Host ($started | ConvertTo-Json -Compress)
            $nativeAccept = Wait-Servant { param($state) $state.heroCanInput -and $state.servantState -in @('Idle', 'Rest Active') }
            if ($nativeAccept.accepted) { break }
        }
        if (!$nativeAccept.accepted -or $nativeAccept.completed -or !$nativeAccept.holderPresent -or !$nativeAccept.servantMet) { throw 'Failed native quest acceptance.' }
        $supplied = Read-Gourmand $HostProfile $HostSlot 'Progress-Gourmand-Supply'
        if (@($supplied.ingredients | Where-Object { $_ -ne 1 }).Count) { throw 'Incorrect native ingredient fixture.' }
        [void](Read-Gourmand $HostProfile $HostSlot 'Progress-Gourmand-Talk')
        $nativeFinish = Wait-Servant { param($state) $state.completed -and $state.heroCanInput -and $state.holderInteractionEnabled }
        if ($nativeFinish.rewardReceipt -or $nativeFinish.amount -ne $nativeAccept.amount -or
            @($nativeFinish.ingredients | Where-Object { $_ -ne 0 }).Count -or @($nativeFinish.given | Where-Object { !$_ }).Count) {
            throw "Native hand-ins or separate reward holder failed. $($nativeFinish | ConvertTo-Json -Compress)"
        }
        Assert-Gourmand (Read-Gourmand $HostProfile $HostSlot 'Progress-Gourmand-Pickup') ($nativeAccept.amount + 1) $true $true
    }
    Wait-Log $HostProfile '\[progress\] ledger .*id=GreatGourmandCompleted'
    Wait-Log $HostProfile '\[progress\] ledger .*id=GreatGourmandPaleOil'
    $expectedBefore = [int][Math]::Max($guestState.amount + 1, $hostState.amount + [int]!$ResumeFromNativeHost)
    if ($guestAcceptsEarly) {
        $before = Read-Gourmand $GuestProfile $GuestSlot
        Assert-Gourmand $before $guestState.amount $false $false
        if (!$before.accepted) { throw 'The disconnected guest lost its accepted quest.' }
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
        Wait-Log $GuestProfile '\[room\] client.connected localConnection=2'
    }
    Wait-Log $GuestProfile "\[progress\] applied slot=$GuestSlot fact=GreatGourmandPaleOil amount="
    Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=GreatGourmandPaleOil"
    if (!$guestAcceptsEarly) {
        $before = Read-Gourmand $GuestProfile $GuestSlot
        if ($before.accepted) { throw 'The guest quest was accepted by room traffic.' }
        Assert-Gourmand $before $expectedBefore $true $false
        [void](Read-Gourmand $GuestProfile $GuestSlot 'Progress-Gourmand-Accept')
    }
    Wait-Log $GuestProfile "\[progress\] completed remotely slot=$GuestSlot quest=Great Gourmand scene=$($before.scene)"
    Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=.*GreatGourmandCompleted"
    $after = Read-Gourmand $GuestProfile $GuestSlot
    Assert-Gourmand $after $expectedBefore $true $true
    if ($after.scene -ne $before.scene) { throw 'Remote quest completion moved the guest.' }
    $afterSpend = $expectedBefore - 1
    Assert-Gourmand (Read-Gourmand $GuestProfile $GuestSlot 'Progress-Gourmand-Spend') $afterSpend $true $true
    & $debug -Profile $GuestProfile -Save | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    $expectedConnection = 2 + [int]$guestAcceptsEarly
    Wait-Log $GuestProfile "\[room\] client\.connected localConnection=$expectedConnection"
    & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene $after.scene -Scene Song_09b -Gate left1 | Out-Host
    $returned = Read-Gourmand $GuestProfile $GuestSlot
    Assert-Gourmand $returned $afterSpend $true $true
    if (!$returned.holderPresent -or $returned.holderInteractionEnabled -or $returned.servantState -ne 'Idle') {
        throw "Native scene did not restore completed NPC and reward state. $($returned | ConvertTo-Json -Compress)"
    }
    $repeated = Read-Gourmand $GuestProfile $GuestSlot 'Progress-Gourmand-Repeat-Pickup'
    Assert-Gourmand $repeated $afterSpend $true $true
    if ($repeated.holderPickupAccepted -ne $false) { throw 'The disabled native holder accepted a second pickup.' }
    if (@(Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] popup .*GreatGourmandPaleOil').Count -ne 1) {
        throw 'Guest displayed the quest reward more than once.'
    }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Gourmand (Read-Gourmand $GuestProfile $GuestSlot) $afterSpend $true $true
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Great Gourmand isolated completion smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
