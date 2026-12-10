[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 4,
    [ValidateRange(1024, 65535)][int]$Port = 28268,
    [switch]$ResumeHost,
    [switch]$NewGuest
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Fixed pickup smoke requires isolated host and guest profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$sources = @(
    @{ id = 'AqueductCraftmetal'; scene = 'Aqueduct_05'; gate = 'left1'; item = 'Tool Metal'; marker = 'Collectable Item Pickup - Tool Metal' }
    @{ id = 'BonebottomCraftmetal'; scene = 'Bone_07'; gate = 'left1'; item = 'Tool Metal'; marker = 'Collectable Item Pickup - Tool Metal' }
    @{ id = 'WispThicketCraftmetal'; scene = 'Wisp_05'; gate = 'left1'; item = 'Tool Metal'; marker = 'Collectable Item Pickup - Tool Metal' }
    @{ id = 'MemoryLocketHalfway_01'; scene = 'Halfway_01'; gate = 'left1'; item = 'Crest Socket Unlocker'; marker = 'Collectable Item Pickup' }
    @{ id = 'MemoryLocketArborium_05'; scene = 'Arborium_05'; gate = 'right1'; item = 'Crest Socket Unlocker'; marker = 'Collectable Item Pickup' }
)

function Start-Profile([string]$profile, [int]$slot, [bool]$newGame = $false) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    if ($newGame) {
        if (Test-Path -LiteralPath (Join-Path $run.storage "default/user$slot.dat")) { throw "$profile/$slot must be empty." }
        & $debug -Profile $profile -Slot $slot -NewGame | Out-Host
    } else {
        & $debug -Profile $profile -Slot $slot -Load | Out-Host
    }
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
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern | Select-Object -First 1
        if ($line) { Write-Host "$($line.LineNumber) $($line.Line)"; return $line }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Read-Visit([string]$profile, [int]$slot, $source, $state) {
    if ($state.scene -cne $source.scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $state.scene -Scene $source.scene -Gate $source.gate | Out-Host
    }
    Read-Progress $profile $slot
}

function Find-Pickup($state, $source, [switch]$CheckMarker) {
    $native = @($state.pickups | Where-Object item -CEQ $source.item)
    if ($native.Count -ne 1 -or ($CheckMarker -and ($native[0].markerScene -cne $source.scene -or
        $native[0].markerId -cne $source.marker -or $native[0].semiPersistent))) {
        throw "Unexpected native source $($source.id). $($native | ConvertTo-Json -Compress)"
    }
    $native[0]
}

function Get-Amount($state, $source) {
    if ($source.item -ceq 'Tool Metal') { $state.craftmetal } else { $state.memoryLockets }
}

function Assert-Settled($state, [int]$metal, [int]$lockets) {
    $state | Select-Object scene,craftmetal,memoryLockets,metalAndLocketReceipts | ConvertTo-Json -Compress | Out-Host
    if ($state.craftmetal -ne $metal -or $state.memoryLockets -ne $lockets -or
        @($sources | Where-Object { $state.metalAndLocketReceipts -cnotcontains $_.id }).Count -ne 0) {
        throw 'Expected both item totals and all five receipts.'
    }
}

try {
    Start-Profile $HostProfile $HostSlot
    $hostState = Read-Progress $HostProfile $HostSlot
    if ($hostState.scene -ceq 'Tut_01') {
        & $debug -Profile $HostProfile -Slot $HostSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
        $hostState = Read-Progress $HostProfile $HostSlot
    }
    Start-Profile $GuestProfile $GuestSlot $NewGuest.IsPresent
    $guestState = Read-Progress $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    if ($guestState.metalAndLocketReceipts | Where-Object { ($sources | ForEach-Object id) -ccontains $_ }) { throw 'Guest already has one of the five receipts.' }
    $guestMetal = $guestState.craftmetal + 3
    $guestLockets = $guestState.memoryLockets + 2
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    if ($guestState.scene -ceq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    foreach ($source in $sources) {
        if ($hostState.metalAndLocketReceipts -ccontains $source.id) {
            if (!$ResumeHost) { throw "Host already has $($source.id)." }
        } else {
            $hostState = Read-Visit $HostProfile $HostSlot $source $hostState
            $amount = Get-Amount $hostState $source
            $probe = 'Progress-Locket-Pickup'
            if ($source.item -ceq 'Tool Metal') {
                $probe = 'Progress-Metal-Pickup'
                $native = Find-Pickup $hostState $source
                if (!$native.active) {
                    [void](Read-Progress $HostProfile $HostSlot 'Progress-Metal-Break')
                    if ($source.scene -ceq 'Bone_07') {
                        # The hidden deposit becomes eligible for its native BREAK action after ACTIVATE.
                        Start-Sleep -Milliseconds 350
                        [void](Read-Progress $HostProfile $HostSlot 'Progress-Metal-Break')
                    }
                }
                $deadline = [DateTime]::UtcNow.AddSeconds(8)
                do {
                    $hostState = Read-Progress $HostProfile $HostSlot
                    $native = Find-Pickup $hostState $source
                    if ($native.active) { break }
                    Start-Sleep -Milliseconds 150
                } while ([DateTime]::UtcNow -lt $deadline)
            }
            $native = Find-Pickup $hostState $source -CheckMarker
            if (!$native.active -or $native.saved -or (Get-Amount $hostState $source) -ne $amount) { throw "Pickup $($source.id) was unavailable before collection." }
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $hostState = Read-Progress $HostProfile $HostSlot $probe
                if ($hostState.metalAndLocketReceipts -ccontains $source.id) { break }
                Start-Sleep -Milliseconds 150
            } while ([DateTime]::UtcNow -lt $deadline)
            if ((Get-Amount $hostState $source) -ne ($amount + 1) -or $hostState.metalAndLocketReceipts -cnotcontains $source.id) {
                throw "Native pickup $($source.id) did not grant one item and set the matching receipt. $($hostState | ConvertTo-Json -Depth 5 -Compress)"
            }
        }
        [void](Wait-Log $HostProfile "\[progress\] ledger .*id=$($source.id)$")
        $commit = Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*$($source.id)(?:,|$)"
        $popup = Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=$($source.id)$"
        if ($popup.LineNumber -le $commit.LineNumber) { throw "Popup for $($source.id) appeared before saving." }
        Write-Host "source=$($source.id) savedLine=$($commit.LineNumber) popupLine=$($popup.LineNumber)"
    }
    $guestState = Read-Progress $GuestProfile $GuestSlot
    Assert-Settled $guestState $guestMetal $guestLockets
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile '\[room\] client\.connected localConnection=2')
    [void](Wait-Log $GuestProfile "\[room\] member localConnection=2 .+ generation=3 .+slot=$GuestSlot scene=.+ present=True")
    foreach ($source in $sources) {
        $guestState = Read-Visit $GuestProfile $GuestSlot $source $guestState
        $native = Find-Pickup $guestState $source
        if ($native.active) { throw "Settled source $($source.id) was active on native scene entry." }
        Assert-Settled $guestState $guestMetal $guestLockets
        if (@(Select-String -LiteralPath $runs[$HostProfile].liveBepInExLog -Pattern "\[progress\] ledger .*id=$($source.id)$").Count -ne 1 -or
            @(Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] popup slot=$GuestSlot id=$($source.id)$").Count -ne 1) {
            throw "Duplicate ledger entry or popup for $($source.id)."
        }
    }
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    Assert-Settled (Read-Progress $GuestProfile $GuestSlot) $guestMetal $guestLockets
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($source in $sources) { [void](Wait-Log $GuestProfile "\[progress\] received id=$($source.id)$") }
    Assert-Settled (Read-Progress $GuestProfile $GuestSlot) $guestMetal $guestLockets
    foreach ($source in $sources) {
        if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] (?:applied|popup).*\b(?:fact|id)=$($source.id)(?: |$)") {
            throw "Restart and replay issued $($source.id) again."
        }
    }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Fixed Craftmetal and Memory Locket smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
