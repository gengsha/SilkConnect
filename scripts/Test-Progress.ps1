[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-b',
    [ValidateRange(1024, 65535)][int]$Port = 27164,
    [switch]$Craftmetal,
    [switch]$ResumeFromSavedSource,
    [switch]$ResumeAfterSpending,
    [switch]$ConcurrentNativeClaims
)

$ErrorActionPreference = 'Stop'
if ($ConcurrentNativeClaims -and $ResumeFromSavedSource) { throw '-ConcurrentNativeClaims requires two fresh slots.' }
if ($ResumeAfterSpending -and !$ResumeFromSavedSource) { throw '-ResumeAfterSpending requires a saved-source run.' }
if ($HostProfile -eq $GuestProfile) { throw 'Progress smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$manifests = @{}
$started = [Collections.Generic.List[string]]::new()

function Read-Progress([string]$profile, [int]$slot, [string]$command = 'Progress') {
    $path = & $debug -Profile $profile -Slot $slot -ProgressProbe $command
    Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
}

function Expect-Progress([string]$profile, [int]$slot, [bool]$journal, [bool]$receipt, [int]$keys) {
    $state = Read-Progress $profile $slot
    if ($state.journal -ne $journal -or $state.coralKeyReceipt -ne $receipt -or $state.simpleKeys -ne $keys) {
        throw "Unexpected progress for $profile/$slot. $($state | ConvertTo-Json -Depth 6 -Compress)"
    }
    Write-Host "$profile/$slot $($state.scene) journal=$journal receipt=$receipt keys=$keys"
    $state
}

function Wait-ProgressLog([string]$profile, [string]$pattern, [int]$after = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (!(Get-Process -Id $manifests[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $match = Select-String -Path $manifests[$profile].liveBepInExLog -Pattern $pattern | Where-Object LineNumber -GT $after | Select-Object -Last 1
        if ($match) { Write-Host $match.Line; return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern"
}

function Go-To([string]$profile, [int]$slot, [string]$from, [string]$scene, [string]$gate) {
    & $debug -Profile $profile -Slot $slot -FromScene $from -Scene $scene -Gate $gate | Out-Host
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    [void]$started.Remove($profile)
}

function Start-Profile([string]$profile) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release
    $launch | Out-Host
    $started.Add($profile)
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $manifests[$profile] = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
}

try {
    Start-Profile $HostProfile
    if ($ResumeFromSavedSource) { & $debug -Profile $HostProfile -Slot 1 -Load | Out-Host }
    else { & $debug -Profile $HostProfile -Slot 1 -NewGame | Out-Host }
    & $debug -Profile $HostProfile -Save | Out-Host
    Start-Profile $GuestProfile
    if ($ResumeFromSavedSource) { & $debug -Profile $GuestProfile -Slot 2 -Load | Out-Host }
    else { & $debug -Profile $GuestProfile -Slot 2 -NewGame | Out-Host }
    & $debug -Profile $GuestProfile -Save | Out-Host
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) { throw 'Wrong isolation or build identity.' }
    [void](Expect-Progress $HostProfile 1 $ResumeFromSavedSource $ResumeFromSavedSource ([int]$ResumeFromSavedSource.IsPresent))
    [void](Expect-Progress $GuestProfile 2 $ResumeAfterSpending $ResumeAfterSpending 0)

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        & $debug -Profile $profile -RoomAction Join -RoomArgument $Port | Out-Host
        Wait-ProgressLog $profile '\[progress\] sharing enabled=True'
    }
    if ($Craftmetal) {
        Go-To $HostProfile 1 Tut_01 Coral_32 left1
        Go-To $GuestProfile 2 Tut_01 Under_19b right1
        foreach ($case in @(
            @{ native = $HostProfile; slot = 1; remote = $GuestProfile; remoteSlot = 2; id = 'BlastedStepsCraftmetal'; receipt = 'stepsMetalReceipt'; count = 1 },
            @{ native = $GuestProfile; slot = 2; remote = $HostProfile; remoteSlot = 1; id = 'UnderworksCraftmetal'; receipt = 'underworksMetalReceipt'; count = 2 }
        )) {
            [void](Read-Progress $case.native $case.slot 'Progress-Metal-Break')
            $deadline = [DateTime]::UtcNow.AddSeconds(5)
            do {
                $native = Read-Progress $case.native $case.slot 'Progress-Metal-Pickup'
                if ($native.craftmetal -eq $case.count -and $native.($case.receipt)) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTime]::UtcNow -lt $deadline)
            if ($native.craftmetal -ne $case.count -or !$native.($case.receipt)) {
                throw "Native grant mismatch for $($case.id). $($native | ConvertTo-Json -Depth 6 -Compress)"
            }
            Wait-ProgressLog $case.remote "\[progress\] applied slot=$($case.remoteSlot) fact=$($case.id) amount=$($case.count)"
            Wait-ProgressLog $case.remote "\[progress\] popup slot=$($case.remoteSlot) id=$($case.id)"
            $remote = Read-Progress $case.remote $case.remoteSlot
            if ($remote.craftmetal -ne $case.count -or !$remote.($case.receipt)) { throw "Remote grant mismatch for $($case.id)." }
            if (@(Select-String -LiteralPath $manifests[$HostProfile].liveBepInExLog -Pattern "\[progress\] ledger .*id=$($case.id)$").Count -ne 1) {
                throw "Expected one room settlement for $($case.id)."
            }
        }
        & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
        Wait-ProgressLog $GuestProfile '\[room\] client\.connected localConnection=2'
        Go-To $GuestProfile 2 Under_19b Coral_32 left1
        $returned = Read-Progress $GuestProfile 2
        $metal = $returned.pickups | Where-Object item -CEQ 'Tool Metal'
        if (!$metal -or $metal.active -or !$metal.saved -or $returned.craftmetal -ne 2) { throw 'Remote metal source reappeared.' }
        Quit-Profile $GuestProfile
        Start-Profile $GuestProfile
        & $debug -Profile $GuestProfile -Slot 2 -Load | Out-Host
        $restored = Read-Progress $GuestProfile 2
        if ($restored.craftmetal -ne 2 -or !$restored.stepsMetalReceipt -or !$restored.underworksMetalReceipt) {
            throw 'Native save did not restore both metal receipts and the inventory.'
        }
        Write-Output 'Craftmetal source smoke passed.'
        return
    }
    if ($ConcurrentNativeClaims) {
        Go-To $HostProfile 1 Tut_01 Bellshrine_Coral left1
        Go-To $GuestProfile 2 Tut_01 Bellshrine_Coral left1
        # Run the two isolated native pickup calls in parallel. The source receipts
        # must converge to one room fact and a single item in each save.
        $pickupJobs = foreach ($profile in @($HostProfile, $GuestProfile)) {
            $slot = if ($profile -eq $HostProfile) { 1 } else { 2 }
            Start-ThreadJob -ScriptBlock { param($script, $profile, $slot)
                $ErrorActionPreference = 'Stop'
                & $script -Profile $profile -Slot $slot -ProgressProbe Progress-Pickup
            } -ArgumentList $debug, $profile, $slot
        }
        try {
            $pickupJobs | Receive-Job -Wait -ErrorAction Stop | Out-Host
        } finally {
            $pickupJobs | Remove-Job -Force
        }
        Wait-ProgressLog $HostProfile '\[progress\] ledger .*id=CoralBellshrineKey'
        foreach ($profile in @($HostProfile, $GuestProfile)) {
            $slot = if ($profile -eq $HostProfile) { 1 } else { 2 }
            & $debug -Profile $profile -Save | Out-Host
            [void](Expect-Progress $profile $slot $false $true 1)
        }
        if (@(Select-String -LiteralPath $manifests[$HostProfile].liveBepInExLog -Pattern '\[progress\] ledger .*id=CoralBellshrineKey').Count -ne 1) {
            throw 'Expected one room settlement for the shared source.'
        }
        Write-Output 'Concurrent source smoke passed.'
        return
    }
    if (!$ResumeFromSavedSource) {
        Go-To $HostProfile 1 Tut_01 Bellshrine_Coral left1
        $source = (Read-Progress $HostProfile 1).pickups | Where-Object path -CEQ 'Collectable Item Pickup[0]'
        if (!$source.active -or $source.item -cne 'Simple Key' -or $source.markerScene -cne 'Bellshrine_Coral' -or
            $source.markerId -cne 'Collectable Item Pickup' -or $source.semiPersistent) { throw 'Wrong native pickup.' }
        [void](Read-Progress $HostProfile 1 'Progress-Journal')
        [void](Read-Progress $HostProfile 1 'Progress-Pickup')
        & $debug -Profile $HostProfile -Save | Out-Host
        [void](Expect-Progress $HostProfile 1 $true $true 1)
    }

    if (!$ResumeAfterSpending) {
        # Tut_01 retains native control for the tutorial. Progress waits for ordinary gameplay.
        Go-To $GuestProfile 2 Tut_01 Tut_02 right1
        Wait-ProgressLog $GuestProfile '\[progress\] applied slot=2 fact=CoralBellshrineKey keys=1'
        [void](Expect-Progress $GuestProfile 2 $true $true 1)
        [void](Read-Progress $GuestProfile 2 'Progress-Spend')
        & $debug -Profile $GuestProfile -Save | Out-Host
        [void](Expect-Progress $GuestProfile 2 $true $true 0)
    } else {
        Go-To $GuestProfile 2 Tut_01 Tut_02 right1
    }
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-ProgressLog $GuestProfile '\[room\] client\.connected localConnection=2'
    Go-To $GuestProfile 2 Tut_02 Bellshrine_Coral left1
    $source = (Expect-Progress $GuestProfile 2 $true $true 0).pickups | Where-Object path -CEQ 'Collectable Item Pickup[0]'
    if ($null -eq $source -or $source.active) { throw 'Spent source reappeared at the native pickup.' }

    # Switch slots in the same process. The second save receives its own copy.
    $beforeTitle = @(Get-Content -LiteralPath $manifests[$GuestProfile].liveBepInExLog).Count
    & $debug -Profile $GuestProfile -Slot 2 -ProgressProbe Return-Title | Out-Host
    Wait-ProgressLog $GuestProfile 'event=debug\.menuReady .*scene="Menu_Title"' $beforeTitle
    & $debug -Profile $GuestProfile -Slot 3 -NewGame | Out-Host
    Go-To $GuestProfile 3 Tut_01 Tut_02 right1
    if (!(Select-String -LiteralPath $manifests[$GuestProfile].liveBepInExLog -Pattern '\[progress\] applied slot=3 fact=CoralBellshrineKey keys=1')) {
        $state = Read-Progress $GuestProfile 3
        if (!$state.coralKeyReceipt) { & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host }
        Wait-ProgressLog $GuestProfile '\[progress\] applied slot=3 fact=CoralBellshrineKey keys=1'
    }
    [void](Expect-Progress $GuestProfile 3 $true $true 1)
    & $debug -Profile $GuestProfile -Save | Out-Host
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile
    & $debug -Profile $GuestProfile -Slot 2 -Load | Out-Host
    [void](Expect-Progress $GuestProfile 2 $true $true 0)
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-ProgressLog $GuestProfile '\[progress\] sharing enabled=True'
    [void](Expect-Progress $GuestProfile 2 $true $true 0)
} finally {
    $started.Reverse()
    foreach ($profile in $started) {
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
Write-Output 'Progress smoke passed.'
