[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 4,
    [ValidateRange(1024, 65535)][int]$Port = 28276,
    [switch]$ResumeHost,
    [switch]$Movement,
    [switch]$FreshSaves,
    [switch]$GuestClingGrip,
    [string]$OnlyId,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Unlock smoke needs isolated host and guest profiles.' }
if ($FreshSaves -and $ResumeHost) { throw '-FreshSaves cannot be used with -ResumeHost.' }
if ($GuestClingGrip -and (!$Movement -or $ResumeHost)) { throw '-GuestClingGrip requires -Movement without -ResumeHost.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$runs = @{}
$availableSources = if ($Movement) { @(
    @{ id = 'SwiftStep'; scene = 'Bone_East_05'; gate = 'left1'; revisited = 'Ability Collected' }
    @{ id = 'ClingGrip'; scene = 'Shellwood_10'; gate = 'left1'; revisited = 'Ability Collected' }
) } else { @(
    @{ id = 'Silkspear'; scene = 'Mosstown_02'; gate = 'left1'; revisited = 'Ability Collected' }
    @{ id = 'CrestReaper'; scene = 'Greymoor_20c'; gate = 'left1'; revisited = 'Inactive'; canDeactivate = $true }
) }
$sources = @(
    if ($OnlyId) { $availableSources | Where-Object { $_.id -ceq $OnlyId } }
    else { $availableSources }
)
if ($OnlyId -and $sources.Count -ne 1) { throw "Unknown unlock id '$OnlyId' for the selected test mode." }

$prebuiltArgs = @{}
if ($UsePrebuilt) {
    $plugin = Join-Path $PSScriptRoot '../src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll'
    $harness = Join-Path $PSScriptRoot '../src/SilkConnect.TestHarness/bin/Release/netstandard2.1/SilkConnect.TestHarness.dll'
    if (!(Test-Path -LiteralPath $plugin -PathType Leaf) -or !(Test-Path -LiteralPath $harness -PathType Leaf)) {
        throw 'The selected Release plugin or test harness is missing.'
    }
    $prebuiltArgs.PrebuiltPluginSha256 = (Get-FileHash -LiteralPath $plugin).Hash
    $prebuiltArgs.PrebuiltHarnessSha256 = (Get-FileHash -LiteralPath $harness).Hash
}

function Start-Profile([string]$profile, [int]$slot, [switch]$CreateSave) {
    $startArgs = @{
        Profile = $profile
        RoomTest = $true
        Configuration = 'Release'
        DebugMod = ($profile -eq $GuestProfile)
    }
    foreach ($entry in $prebuiltArgs.GetEnumerator()) { $startArgs[$entry.Key] = $entry.Value }
    $launch = & $start @startArgs
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    if ($CreateSave) {
        & $debug -Profile $profile -Slot $slot -NewGame | Out-Host
        & $debug -Profile $profile -Save | Out-Host
    } else {
        & $debug -Profile $profile -Slot $slot -Load | Out-Host
    }
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Unlocks([string]$profile, [int]$slot, [string]$probe = 'Progress-Unlocks') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Query-PlayerData([string]$profile) {
    (Invoke-RoomRpc $runs[$profile] 'scene.query' @{ playerDataFields = @('hasNeedleThrow') } 20).data
}

function Visit([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $before = Read-Unlocks $profile $slot
    if ($before.scene -cne $scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $before.scene -Scene $scene -Gate $gate | Out-Host
    }
    Read-Unlocks $profile $slot
}

function Wait-Log([string]$profile, [string]$pattern, [int]$afterLine = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern | Where-Object LineNumber -gt $afterLine | Select-Object -First 1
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
    Start-Profile $HostProfile $HostSlot -CreateSave:$FreshSaves
    Start-Profile $GuestProfile $GuestSlot -CreateSave:$FreshSaves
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
    if ($sources.id -ccontains 'Silkspear') {
        $hostAbilityBefore = Query-PlayerData $HostProfile
        $guestAbilityBefore = Query-PlayerData $GuestProfile
        if ($hostAbilityBefore.playerData.hasNeedleThrow -or $guestAbilityBefore.playerData.hasNeedleThrow) {
            throw 'The Silkspear fixture already has hasNeedleThrow; cannot verify acquisition synchronization.'
        }
    }
    $guestBefore | ConvertTo-Json -Depth 12 -Compress | Out-Host
    if (@($sources | Where-Object { $guestBefore.receipts -ccontains $_.id }).Count -ne 0) { throw 'Guest fixture already has test unlocks.' }
    if ($GuestClingGrip) {
        $config = Join-Path $PSScriptRoot "../artifacts/profiles/$HostProfile/game/BepInEx/config/org.silkconnect.room.cfg"
        if (!(Select-String -LiteralPath $config -Pattern '^\s*TrustGuestProgress\s*=\s*true\s*$')) {
            throw 'The isolated host profile must start with TrustGuestProgress = true for -GuestClingGrip.'
        }
        if ((Read-Unlocks $HostProfile $HostSlot).receipts -ccontains 'ClingGrip') { throw 'Host fixture already has Cling Grip.' }
    }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    $guestMemberPattern = "\[room\] member localConnection=\d+ player=(?<player>\d+) generation=\d+ rev=\d+ visit=\d+ slot=$GuestSlot scene=Tut_02 present=True$"
    $guestPlayer = $null
    $hostBeforeClingGrip = $null
    if ($GuestClingGrip) {
        $member = Wait-Log $HostProfile $guestMemberPattern
        $guestPlayer = $member.Matches[0].Groups["player"].Value
        # The trusted guest also advertises the two permanent items seeded above.
        # Capture the host loadout after that separate transaction has settled.
        foreach ($id in 'ToolStraightPin','ThreadStorm') {
            [void](Wait-Log $HostProfile "\[progress\] popup slot=$HostSlot id=$id(?: |$)")
        }
        $hostBeforeClingGrip = Read-Unlocks $HostProfile $HostSlot
    }
    foreach ($source in $sources) {
        $id = $source.id
        $guestSource = $GuestClingGrip -and $id -ceq 'ClingGrip'
        $sourceProfile, $sourceSlot, $receiver, $receiverSlot = if ($guestSource) {
            $GuestProfile, $GuestSlot, $HostProfile, $HostSlot
        } else {
            $HostProfile, $HostSlot, $GuestProfile, $GuestSlot
        }
        $hasPreviousReceipt = (Read-Unlocks $sourceProfile $sourceSlot).receipts -ccontains $id
        if (!$ResumeHost -or !$hasPreviousReceipt) {
            $before = Visit $sourceProfile $sourceSlot $source.scene $source.gate
            $before | ConvertTo-Json -Depth 12 -Compress | Out-Host
            if ($before.shrineState -cne 'Idle' -or $before.receipts -ccontains $id) { throw "Native fixture unavailable for $id." }
            Read-Unlocks $sourceProfile $sourceSlot 'Progress-Unlock-Grant' | ConvertTo-Json -Depth 12 -Compress | Out-Host
        }
        $ledger = Wait-Log $HostProfile "\[progress\] ledger player=\d+ id=$id`$"
        if ($guestSource -and $ledger.Line -notmatch "\[progress\] ledger player=$guestPlayer id=$id`$") {
            throw 'The room credited Cling Grip to the host instead of the guest.'
        }
        $commit = Wait-Log $receiver "\[progress\] committed slot=$receiverSlot ids=(?:[^, ]+,)*$id(?:,|$)"
        $popup = Wait-Log $receiver "\[progress\] popup slot=$receiverSlot id=$id(?: |$)"
        if ($popup.LineNumber -le $commit.LineNumber -or $popup.Line -notmatch 'name="[^"]+" sprite=(?!<missing>)\S+$') {
            throw "Expected a localized popup with a native sprite after saving $id."
        }
        if ((Read-Unlocks $receiver $receiverSlot).receipts -cnotcontains $id) { throw "Missing shared unlock $id on $receiver." }
        if ($id -ceq 'Silkspear') {
            $hostAbility = Query-PlayerData $HostProfile
            $guestAbility = Query-PlayerData $GuestProfile
            if (!$hostAbility.playerData.hasNeedleThrow -or !$guestAbility.playerData.hasNeedleThrow) {
                throw 'Silkspear did not set hasNeedleThrow on both the source and receiving client.'
            }
            $hostAbility | ConvertTo-Json -Depth 8 -Compress | Out-Host
            $guestAbility | ConvertTo-Json -Depth 8 -Compress | Out-Host
        }
        Assert-Loadout (Read-Unlocks $GuestProfile $GuestSlot) $guestBefore
        if ($guestSource) { Assert-Loadout (Read-Unlocks $HostProfile $HostSlot) $hostBeforeClingGrip }
    }
    Assert-Settled (Read-Unlocks $GuestProfile $GuestSlot) $guestBefore
    if ($GuestClingGrip) { [void](Visit $GuestProfile $GuestSlot 'Tut_02' 'right1') }
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    $beforeRejoin = @(Get-Content -LiteralPath $runs[$GuestProfile].liveBepInExLog).Count
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile $guestMemberPattern -afterLine $beforeRejoin)
    foreach ($source in $sources) {
        $guestState = Visit $GuestProfile $GuestSlot $source.scene $source.gate
        Assert-Settled $guestState $guestBefore
        $finalState = $guestState.shrineState -ceq $source.revisited
        $disabled = $source.canDeactivate -and $guestState.shrineActive -eq $false
        if ((!$finalState -and !$disabled) -or !$guestState.heroCanInput) {
            throw "Unexpected native return state for $($source.id)."
        }
        $receiver, $receiverSlot = if ($GuestClingGrip -and $source.id -ceq 'ClingGrip') { $HostProfile, $HostSlot } else { $GuestProfile, $GuestSlot }
        if (@(Select-String -LiteralPath $runs[$HostProfile].liveBepInExLog -Pattern "\[progress\] ledger .*id=$($source.id)$").Count -ne 1 -or
            @(Select-String -LiteralPath $runs[$receiver].liveBepInExLog -Pattern "\[progress\] popup slot=$receiverSlot id=$($source.id)(?: |$)").Count -ne 1) {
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
