[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-race-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-a',
    [ValidateRange(1, 4)][int]$HostSlot = 2,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [ValidateRange(1024, 65535)][int]$Port = 28265,
    [switch]$ResumeHost
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Fragment smoke requires isolated host and guest profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$nativeSources = @(
    @('Crawl_02', 'left1', 'MaskCrawl_02'),
    @('Bone_East_20', 'right1', 'MaskBone_East_20'),
    @('Dock_08', 'left1', 'MaskDock_08'),
    @('Peak_04c', 'right1', 'MaskPeak_04c'),
    @('Peak_06', 'left1', 'MaskPeak_06'),
    @('Shellwood_14', 'left1', 'MaskShellwood_14'),
    @('Dock_03c', 'top1', 'SpoolDock_03c'),
    @('Bone_11b', 'right1', 'SpoolBone_11b'),
    @('Greymoor_02', 'right2', 'SpoolGreymoor_02')
)
$sourceIds = @($nativeSources | ForEach-Object { $_[2] })

function Start-Profile([string]$profile, [int]$slot, [bool]$load) {
    $runtimeSlot = if ($profile -ceq $HostProfile) { 'Host' } else { 'Guest' }
    $launch = & $start -Profile $profile -RuntimeSlot $runtimeSlot -RoomTest -Configuration Release
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) {
        throw "$profile failed storage, window or audio isolation."
    }
    if ($load) {
        & $debug -Profile $profile -Slot $slot -Load | Out-Host
    } else {
        if (Test-Path -LiteralPath (Join-Path $run.storage "default/user$slot.dat")) { throw "$profile/$slot must be empty." }
        & $debug -Profile $profile -Slot $slot -NewGame | Out-Host
    }
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Frag([string]$profile, [int]$slot, [string]$command = 'Progress-Fragments') {
    Get-Content -LiteralPath (& $debug -Profile $profile -Slot $slot -ProgressProbe $command) -Raw | ConvertFrom-Json
}

function Expect-Frag($state, [int]$masks, [int]$maskParts, [int]$silk, [int]$spoolParts, [string[]]$receipts) {
    $state | ConvertTo-Json -Compress | Out-Host
    if ($state.limit -ne $masks -or $state.maskParts -ne $maskParts -or $state.silkMax -ne $silk -or
        $state.spoolParts -ne $spoolParts -or @($state.receipts).Count -ne $receipts.Count -or
        ($state.receipts | Where-Object { $receipts -cnotcontains $_ })) { throw 'Unexpected fragment state.' }
}

function Wait-Log([string]$profile, [string]$pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (!(Get-Process -Id $runs[$profile].pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $line = Select-String -LiteralPath $runs[$profile].liveBepInExLog -Pattern $pattern | Select-Object -Last 1
        if ($line) { $line.Line | Out-Host; return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "$profile did not produce $pattern."
}

function Check-Popups([string]$profile, [int]$slot, [string[]]$expected) {
    $shown = [System.Collections.Generic.HashSet[string]]::new()
    $committed = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($line in (Get-Content -LiteralPath $runs[$profile].liveBepInExLog)) {
        if ($line -match "\[progress\] committed slot=$slot ids=(\S+)") {
            foreach ($id in ($Matches[1] -split ',')) { [void]$committed.Add($id) }
        }
        if ($line -match "\[progress\] popup slot=$slot id=((?:Mask|Spool)\S+) name=`"([^`"]+)`" sprite=(\S+)") {
            $id = $Matches[1]
            if ($expected -cnotcontains $id -or !$committed.Contains($id) -or !$shown.Add($id) -or
                $Matches[2].StartsWith('!!') -or $Matches[3] -notlike 'Hornet_Spool_Upgrade_Shop_Icon*') {
                throw "Unexpected fragment popup. $line"
            }
            $line | Out-Host
        }
    }
    if ($shown.Count -ne $expected.Count) { throw "Expected $($expected.Count) committed fragment popups, saw $($shown.Count)." }
}

function Start-Guest([bool]$load) {
    Start-Profile $GuestProfile $GuestSlot $load
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Build or storage isolation mismatch.' }
    $state = Read-Frag $GuestProfile $GuestSlot
    if ($state.scene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
}

try {
    Start-Profile $HostProfile $HostSlot $ResumeHost.IsPresent
    $hostState = Read-Frag $HostProfile $HostSlot
    if ($ResumeHost) { Expect-Frag $hostState 6 2 10 1 $sourceIds }
    else { Expect-Frag $hostState 5 0 9 0 @() }
    if ($hostState.scene -eq 'Tut_01') {
        & $debug -Profile $HostProfile -Slot $HostSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $HostProfile '\[progress\] sharing enabled=True'
    if (!$ResumeHost) {
        foreach ($source in $nativeSources) {
            $scene, $gate, $id = $source
            $from = (Read-Frag $HostProfile $HostSlot).scene
            & $debug -Profile $HostProfile -Slot $HostSlot -FromScene $from -Scene $scene -Gate $gate | Out-Host
            [void](Read-Frag $HostProfile $HostSlot 'Progress-Fragment-Pickup')
            Wait-Log $HostProfile "\[progress\] ledger player=0 id=$id$"
            $state = Read-Frag $HostProfile $HostSlot
            if ($state.localPickupState -ne 'End' -or !$state.localNativeMarker -or $state.receipts -cnotcontains $id) {
                throw "Expected the completed native pickup for $id."
            }
        }
        Expect-Frag (Read-Frag $HostProfile $HostSlot) 6 2 10 1 $sourceIds
    }
    Wait-Log $HostProfile '\[progress\] ledger player=0 id=MaskShellwood_14$'

    Start-Guest $false
    Expect-Frag (Read-Frag $GuestProfile $GuestSlot) 5 0 9 0 @()
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=MaskShellwood_14 "
    Check-Popups $GuestProfile $GuestSlot $sourceIds
    Expect-Frag (Read-Frag $GuestProfile $GuestSlot) 6 2 10 1 $sourceIds

    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile "\[room\] member localConnection=2 .+ generation=3 .+slot=$GuestSlot scene=Tut_02 present=True"
    Expect-Frag (Read-Frag $GuestProfile $GuestSlot) 6 2 10 1 $sourceIds
    & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_02 -Scene Crawl_02 -Gate left1 | Out-Host
    $state = Read-Frag $GuestProfile $GuestSlot
    if ($state.localPickupState -eq 'Idle') { throw 'A shared fragment remained claimable at its native source.' }
    Expect-Frag $state 6 2 10 1 $sourceIds
    Check-Popups $GuestProfile $GuestSlot $sourceIds

    Quit-Profile $GuestProfile
    Start-Guest $true
    Expect-Frag (Read-Frag $GuestProfile $GuestSlot) 6 2 10 1 $sourceIds
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile '\[progress\] received id=MaskShellwood_14$'
    Expect-Frag (Read-Frag $GuestProfile $GuestSlot) 6 2 10 1 $sourceIds
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Quiet -Pattern '\[progress\] applied fragment ') {
        throw 'The restarted guest applied a saved source again.'
    }
    Check-Popups $GuestProfile $GuestSlot @()
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
} finally {
    foreach ($profile in @($runs.Keys)) {
        try { Quit-Profile $profile }
        catch { Write-Warning "Could not cleanly quit $profile. $($_.Exception.Message)" }
    }
}
