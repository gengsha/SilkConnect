[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 4,
    [ValidateRange(1024, 65535)][int]$Port = 28276,
    [switch]$ResumeHost,
    [switch]$Movement
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Unlock smoke needs isolated host and guest profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$sources = if ($Movement) { @(
    @{ id = 'SwiftStep'; scene = 'Bone_East_05'; gate = 'left1'; revisited = 'Ability Collected' }
    @{ id = 'ClingGrip'; scene = 'Shellwood_10'; gate = 'left1'; revisited = 'Ability Collected' }
) } else { @(
    @{ id = 'Silkspear'; scene = 'Mosstown_02'; gate = 'left1'; revisited = 'Ability Collected' }
    @{ id = 'CrestReaper'; scene = 'Greymoor_20c'; gate = 'left1'; revisited = 'Inactive'; canDeactivate = $true }
) }

function Start-Profile([string]$profile, [int]$slot) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release -DebugMod:($profile -eq $GuestProfile)
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowHiddenAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    & $debug -Profile $profile -Slot $slot -Load | Out-Host
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Unlocks([string]$profile, [int]$slot, [string]$probe = 'Progress-Unlocks') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Visit([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $before = Read-Unlocks $profile $slot
    if ($before.scene -cne $scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $before.scene -Scene $scene -Gate $gate | Out-Host
    }
    Read-Unlocks $profile $slot
}

function Wait-Log([string]$profile, [string]$pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern | Select-Object -First 1
        if ($line) { Write-Host "$($line.LineNumber) $($line.Line)"; return $line }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Assert-Loadout($state, $before) {
    foreach ($field in @('crest', 'slots', 'vesticrest', 'equippedSilkSkills')) {
        if ((ConvertTo-Json -InputObject $state.$field -Depth 12 -Compress) -cne
            (ConvertTo-Json -InputObject $before.$field -Depth 12 -Compress)) { throw "Unlock replaced guest $field." }
    }
    $beforeAmmo = @{}
    foreach ($entry in $before.toolAmmo.PSObject.Properties) { $beforeAmmo[$entry.Name] = $entry.Value }
    foreach ($entry in $state.toolAmmo.PSObject.Properties) {
        if ($beforeAmmo.ContainsKey($entry.Name)) {
            if ($entry.Value -ne $beforeAmmo[$entry.Name]) { throw "Unlock changed ammo for $($entry.Name)." }
            $beforeAmmo.Remove($entry.Name)
        } elseif ($entry.Value -ne 0) {
            throw "Unlock granted ammo for $($entry.Name)."
        }
    }
    if ($beforeAmmo.Count) { throw 'Unlock removed one or more guest ammo entries.' }
}

function Assert-Settled($state, $before) {
    $state | ConvertTo-Json -Depth 12 -Compress | Out-Host
    if ((!$Movement -and !$state.hasSilkSpecial) -or @($sources | Where-Object { $state.receipts -cnotcontains $_.id }).Count -ne 0) {
        throw 'One or more native unlocks are missing.'
    }
    Assert-Loadout $state $before
}

try {
    Start-Profile $HostProfile $HostSlot
    Start-Profile $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    [void](Visit $HostProfile $HostSlot 'Tut_02' 'right1')
    [void](Visit $GuestProfile $GuestSlot 'Tut_02' 'right1')
    $fixture = Join-Path (Split-Path $runs[$GuestProfile].archivedBepInExLog) 'unlock-smoke-loadout.json'
    @{
        silkSkills = @('Thread Storm')
        tools = @('Straight Pin')
        crest = @{ id = 'Hunter'; tools = @{ '0' = 'Straight Pin'; '3' = 'Thread Sphere' } }
        craftTools = $true
        toolAmmo = @{ 'Straight Pin' = 1 }
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $fixture -Encoding utf8
    & $debug -Profile $GuestProfile -Slot $GuestSlot -StateFile $fixture | Out-Host
    $guestBefore = Read-Unlocks $GuestProfile $GuestSlot
    if ($guestBefore.slots.'3'.tool -cne 'Thread Sphere' -or $guestBefore.toolAmmo.'Straight Pin' -ne 1) {
        throw 'Guest needs a bound skill and a counted tool with nonzero ammo.'
    }
    $guestBefore | ConvertTo-Json -Depth 12 -Compress | Out-Host
    if (@($sources | Where-Object { $guestBefore.receipts -ccontains $_.id }).Count -ne 0) { throw 'Guest fixture already has test unlocks.' }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    foreach ($source in $sources) {
        $id = $source.id
        $hasPreviousReceipt = (Read-Unlocks $HostProfile $HostSlot).receipts -ccontains $id
        if (!$ResumeHost -or !$hasPreviousReceipt) {
            $hostBefore = Visit $HostProfile $HostSlot $source.scene $source.gate
            $hostBefore | ConvertTo-Json -Depth 12 -Compress | Out-Host
            if ($hostBefore.shrineState -cne 'Idle' -or $hostBefore.receipts -ccontains $id) { throw "Native fixture unavailable for $id." }
            Read-Unlocks $HostProfile $HostSlot 'Progress-Unlock-Grant' | ConvertTo-Json -Depth 12 -Compress | Out-Host
        }
        [void](Wait-Log $HostProfile "\[progress\] ledger .*id=$id`$")
        $commit = Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*$id(?:,|$)"
        $popup = Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=$id(?: |$)"
        if ($popup.LineNumber -le $commit.LineNumber -or $popup.Line -notmatch 'name="[^"]+" sprite=(?!<missing>)\S+$') {
            throw "Expected a localized popup with a native sprite after saving $id."
        }
        $guestState = Read-Unlocks $GuestProfile $GuestSlot
        if ($guestState.receipts -cnotcontains $id) { throw "Missing guest unlock $id." }
        Assert-Loadout $guestState $guestBefore
    }
    Assert-Settled (Read-Unlocks $GuestProfile $GuestSlot) $guestBefore
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile "\[room\] member localConnection=2 .+ generation=3 .+slot=$GuestSlot scene=Tut_02 present=True")
    foreach ($source in $sources) {
        $guestState = Visit $GuestProfile $GuestSlot $source.scene $source.gate
        Assert-Settled $guestState $guestBefore
        $finalState = $guestState.shrineState -ceq $source.revisited
        $disabled = $source.canDeactivate -and $guestState.shrineActive -eq $false
        if ((!$finalState -and !$disabled) -or !$guestState.heroCanInput) {
            throw "Unexpected native return state for $($source.id)."
        }
        if (@(Select-String -LiteralPath $runs[$HostProfile].liveBepInExLog -Pattern "\[progress\] ledger .*id=$($source.id)$").Count -ne 1 -or
            @(Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] popup slot=$GuestSlot id=$($source.id)(?: |$)").Count -ne 1) {
            throw "Duplicate ledger entry or popup for $($source.id)."
        }
    }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Settled (Read-Unlocks $GuestProfile $GuestSlot) $guestBefore
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($source in $sources) { [void](Wait-Log $GuestProfile "\[progress\] received id=$($source.id)$") }
    Assert-Settled (Read-Unlocks $GuestProfile $GuestSlot) $guestBefore
    foreach ($source in $sources) {
        if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] (?:applied|popup).*\b(?:fact|id)=$($source.id)(?: |$)") {
            throw "Restart and replay issued $($source.id) again."
        }
    }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output "Unlock progress smoke passed for $($sources.id -join ", ")."
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
