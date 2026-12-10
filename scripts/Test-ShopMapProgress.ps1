[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65535)][int]$Port = 28287,
    [switch]$ConfirmWhileShared,
    [switch]$ResumeHost
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$probe = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$id = 'MapMossGrotto'

function Open-Save([string]$profile, [int]$slot) {
    $output = & $launch -Profile $profile -RoomTest -Configuration Release
    $output | Out-Host
    $line = $output | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    if (!$line) { throw "Run manifest missing for $profile." }
    $manifest = $line.Substring('Run manifest: '.Length)
    $run = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    & $probe -Profile $profile -Slot $slot -Load | Out-Host
}

function Close-Save([string]$profile) {
    & $probe -Profile $profile -Quit | Out-Host
    [void]$runs.Remove($profile)
}

function Read-Maps([string]$profile, [int]$slot, [string]$command = 'Progress-Maps') {
    $path = & $probe -Profile $profile -Slot $slot -ProgressProbe $command
    Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Write-State($state) {
    $state | Select-Object * -ExcludeProperty assets | ConvertTo-Json -Depth 6 -Compress | Out-Host
}

function Wait-Maps([string]$profile, [int]$slot, [scriptblock]$condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $state = Read-Maps $profile $slot
        if (& $condition $state) { return $state }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-State $state
    throw "Unexpected native state for $profile / slot $slot. Condition: $condition"
}

function Wait-Log([string]$profile, [string]$pattern, [int]$afterLine = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $match = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern -Encoding UTF8 |
            Where-Object LineNumber -GT $afterLine | Select-Object -First 1
        if ($match) { Write-Host "$profile $($match.LineNumber) $($match.Line)"; return $match.LineNumber }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Go-To([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $state = Read-Maps $profile $slot
    if ($state.scene -cne $scene) { & $probe -Profile $profile -Slot $slot -FromScene $state.scene -Scene $scene -Gate $gate | Out-Host }
    Read-Maps $profile $slot
}

function Open-Confirmation([string]$profile, [int]$slot) {
    [void](Read-Maps $profile $slot 'Progress-Map-Open')
    [void](Wait-Maps $profile $slot { param($s) $s.shopControl -ceq 'Open' -and $s.list -ceq 'Idle' -and $s.mossInMenu })
    [void](Read-Maps $profile $slot 'Progress-Map-Select')
    Wait-Maps $profile $slot { param($s) $s.confirm -ceq 'Listen' -and $s.selection -ceq 'Mapper Moss Grotto Map' }
}

function Owns-Moss($state) { [bool]($state.assets | Where-Object id -CEQ $id | Select-Object -ExpandProperty owned) }
function Assert-LocalFields($state, $baseline) {
    if ($state.rosaries -ne $baseline.rosaries -or (($state.scenesMapped -join '|') -cne ($baseline.scenesMapped -join '|'))) {
        Write-State $baseline
        Write-State $state
        throw 'Guest rosaries or explored map rooms changed.'
    }
}

try {
    Open-Save $HostProfile $HostSlot
    Open-Save $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -ceq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    $hostBefore = Go-To $HostProfile $HostSlot 'Bone_04' 'bot2'
    if ((Owns-Moss $hostBefore) -ne $ResumeHost.IsPresent) { throw 'Host map receipt differs from the requested fixture.' }
    $guestScene = if ($ConfirmWhileShared) { 'Bone_04' } else { 'Tut_02' }
    $guestGate = if ($ConfirmWhileShared) { 'bot2' } else { 'right1' }
    $guestBefore = Go-To $GuestProfile $GuestSlot $guestScene $guestGate
    if (Owns-Moss $guestBefore) { throw 'Guest already has a Moss Grotto map. Use an unresolved slot.' }
    $atlas = Wait-Maps $GuestProfile $GuestSlot { param($s) $s.assets.Count -eq 14 -and !($s.assets | Where-Object { !$_.name -or !$_.sprite }) }
    $atlas.assets | ConvertTo-Json -Depth 4 -Compress | Out-Host
    & $probe -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    if (!$ConfirmWhileShared) { & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host }
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile '\[progress\] sharing enabled=True')
    if ($ConfirmWhileShared) {
        $guestBefore = Open-Confirmation $GuestProfile $GuestSlot
        Write-State $guestBefore
        & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    }
    [void](Wait-Log $HostProfile '\[progress\] sharing enabled=True')
    if (!$ResumeHost) {
        $hostBefore = Open-Confirmation $HostProfile $HostSlot
        Write-State $hostBefore
        [void](Read-Maps $HostProfile $HostSlot 'Progress-Map-Confirm')
        $purchased = Wait-Maps $HostProfile $HostSlot { param($s) (Owns-Moss $s) -and !$s.mossInMerchantStock }
        Write-State $purchased
        $mapCost = ($hostBefore.assets | Where-Object id -CEQ $id).cost
        if (($hostBefore.rosaries - $purchased.rosaries) -ne $mapCost -or $mapCost -ne 40) { throw 'Host did not pay the native 40-rosary price.' }
    }
    [void](Wait-Log $HostProfile "\[progress\] ledger .*id=$id$")
    [void](Wait-Log $GuestProfile "\[progress\] received id=$id$")
    if ($ConfirmWhileShared) {
        $holding = Read-Maps $GuestProfile $GuestSlot
        Write-State $holding
        if ((Owns-Moss $holding) -or $holding.confirm -cne 'Listen' -or !$holding.shopOpenGuard) { throw 'Expected an unowned map with the same native confirmation still open.' }
        [void](Read-Maps $GuestProfile $GuestSlot 'Progress-Map-Confirm')
        [void](Wait-Log $GuestProfile "\[progress\] queued map confirmation .*id=$id ")
        [void](Wait-Log $GuestProfile "\[progress\] completed map confirmation .*id=$id$")
        $rebuilt = Wait-Maps $GuestProfile $GuestSlot { param($s) (Owns-Moss $s) -and $s.list -ceq 'Idle' -and !$s.mossInMenu }
        Write-State $rebuilt
        Assert-LocalFields $rebuilt $guestBefore
        [void](Read-Maps $GuestProfile $GuestSlot 'Progress-Map-Close')
        $closed = Wait-Maps $GuestProfile $GuestSlot { param($s) !$s.shopOpenGuard -and !$s.confirm }
        Write-State $closed
        # The test enters at Shakra's Shop Up state. Leave the merchant before waiting for the pickup message.
        [void](Go-To $GuestProfile $GuestSlot 'Tut_02' 'right1')
    }
    $commit = Wait-Log $GuestProfile "\[progress\] committed .*ids=\S*\b$id\b"
    $popup = "\[progress\] popup .*id=$id .*sprite=Shop_map_icon__0003_moss$"
    [void](Wait-Log $GuestProfile $popup $commit)
    $owned = Read-Maps $GuestProfile $GuestSlot
    Write-State $owned
    if (!(Owns-Moss $owned)) { throw 'Guest map is not owned.' }
    Assert-LocalFields $owned $guestBefore
    if (@(Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern $popup -Encoding UTF8).Count -ne 1) { throw 'Expected a single popup.' }
    Close-Save $GuestProfile
    Open-Save $GuestProfile $GuestSlot
    $reloaded = Read-Maps $GuestProfile $GuestSlot
    if (!(Owns-Moss $reloaded)) { throw 'Guest map was not restored from disk.' }
    Assert-LocalFields $reloaded $guestBefore
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile "\[progress\] received id=$id$")
    Start-Sleep -Milliseconds 1500
    $replayed = Read-Maps $GuestProfile $GuestSlot
    Write-State $replayed
    if (!(Owns-Moss $replayed)) { throw 'Guest map lost after replay.' }
    Assert-LocalFields $replayed $guestBefore
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern $popup -Encoding UTF8) { throw 'Replay displayed a duplicate map popup.' }
    Close-Save $GuestProfile
    Close-Save $HostProfile
    Write-Output "Moss Grotto map shared save, native popup and replay passed. Native host purchase tested: $(!$ResumeHost.IsPresent). Confirmation race tested: $($ConfirmWhileShared.IsPresent)."
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Close-Save $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
