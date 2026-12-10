[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 3,
    [ValidateRange(1024, 65535)][int]$Port = 28277,
    [switch]$ResumeHost,
    [switch]$ConsumeBeforeDialogue,
    [switch]$ResumeGuestKey
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Diving bell smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}

function Start-Profile([string]$profile, [int]$slot) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release -DebugMod
    $launch | Out-Host
    $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $run = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $runs[$profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $profile." }
    & $debug -Profile $profile -Slot $slot -Load | Out-Host
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $runs.Remove($profile)
}

function Read-Key([string]$profile, [int]$slot, [string]$probe = 'Progress-Dock-Key') {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe $probe
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Visit([string]$profile, [int]$slot, [string]$scene, [string]$gate) {
    $before = Read-Key $profile $slot
    if ($before.scene -cne $scene) {
        & $debug -Profile $profile -Slot $slot -FromScene $before.scene -Scene $scene -Gate $gate | Out-Host
    }
    Read-Key $profile $slot
}

function Set-LocalBallowFixture([string]$profile, [int]$slot) {
    $path = Join-Path (Split-Path $runs[$profile].archivedBepInExLog) 'ballow-native-prerequisite.json'
    '{"playerFlags":{"BallowMovedToDivingBell":true}}' | Set-Content -LiteralPath $path -Encoding utf8
    & $debug -Profile $profile -Slot $slot -StateFile $path | Out-Host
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

function Complete-NativeReward([string]$profile, [int]$slot) {
    $before = Visit $profile $slot 'Dock_12' 'left1'
    $before | ConvertTo-Json -Compress | Out-Host
    if ($before.ballowState -cne 'Idle' -or $before.givenKey -or $before.hasSuperJump) { throw 'The Ballow reward state is unavailable.' }
    Read-Key $profile $slot 'Progress-Dock-Key-Grant' | ConvertTo-Json -Compress | Out-Host
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $result = Read-Key $profile $slot
        if ($result.givenKey -and $result.claim -and $result.ballowState -ceq 'Idle') { return $result }
        Start-Sleep -Milliseconds 125
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Ballow did not finish his original reward state.'
}

try {
    Start-Profile $HostProfile $HostSlot
    Start-Profile $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -eq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    $hostBefore = Visit $HostProfile $HostSlot 'Tut_02' 'right1'
    $guestBefore = Visit $GuestProfile $GuestSlot 'Tut_02' 'right1'
    $guestBefore | ConvertTo-Json -Compress | Out-Host
    $initialKeys = if ($ResumeGuestKey) { 1 } else { 0 }
    if ($guestBefore.claim -ne $ResumeGuestKey.IsPresent -or $guestBefore.keys -ne $initialKeys -or
        $guestBefore.givenKey -or $guestBefore.ballowMoved -or $guestBefore.hasSuperJump) {
        throw 'Guest needs an unresolved first dive and no diving bell key.'
    }
    if (!$ResumeHost -and ($hostBefore.claim -or $hostBefore.keys -ne 0)) { throw 'Host already has the diving bell key.' }
    if ($ResumeHost -and !$hostBefore.claim) { throw 'Host fixture lacks the saved native key receipt.' }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) { [void](Wait-Log $profile '\[progress\] sharing enabled=True') }
    if (!$ResumeHost) {
        Set-LocalBallowFixture $HostProfile $HostSlot
        $earned = Complete-NativeReward $HostProfile $HostSlot
        $earned | ConvertTo-Json -Compress | Out-Host
        if ($earned.keys -ne 1) { throw 'Native reward did not grant one diving bell key.' }
    }
    [void](Wait-Log $HostProfile '\[progress\] ledger .*id=DivingBellKey$')
    if ($ResumeGuestKey) {
        [void](Wait-Log $GuestProfile '\[progress\] received id=DivingBellKey$')
    } else {
        $commit = Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=(?:[^, ]+,)*DivingBellKey(?:,|$)"
        $popup = Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=DivingBellKey$"
        if ($popup.LineNumber -le $commit.LineNumber) { throw 'The diving bell key popup preceded the save.' }
    }
    $shared = Read-Key $GuestProfile $GuestSlot
    $shared | ConvertTo-Json -Compress | Out-Host
    if ($shared.keys -ne 1 -or !$shared.claim -or $shared.givenKey -or $shared.ballowMoved -or $shared.hasSuperJump) {
        throw 'Receiving the key changed the guest story or failed to grant the item.'
    }
    Set-LocalBallowFixture $GuestProfile $GuestSlot
    $remaining = 1
    if ($ConsumeBeforeDialogue) {
        [void](Visit $GuestProfile $GuestSlot 'Dock_12' 'left1')
        Read-Key $GuestProfile $GuestSlot 'Progress-Dock-Key-Open' | ConvertTo-Json -Compress | Out-Host
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            $opened = Read-Key $GuestProfile $GuestSlot
            if ($opened.keys -eq 0 -and $opened.doorUnlocked) { break }
            Start-Sleep -Milliseconds 125
        } while ([DateTime]::UtcNow -lt $deadline)
        $opened | ConvertTo-Json -Compress | Out-Host
        if ($opened.keys -ne 0 -or !$opened.doorUnlocked -or !$opened.claim -or $opened.givenKey) {
            throw 'The native lock must spend the shared key and preserve its source receipt.'
        }
        $remaining = 0
    }
    $settled = Complete-NativeReward $GuestProfile $GuestSlot
    $settled | ConvertTo-Json -Compress | Out-Host
    if ($settled.keys -ne $remaining -or !$settled.givenKey -or !$settled.ballowMoved -or $settled.hasSuperJump) {
        throw 'The guest native dialogue must complete without granting a second key.'
    }
    & $debug -Profile $GuestProfile -Save | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile "\[room\] member localConnection=2 .+ generation=3 .+slot=$GuestSlot scene=Dock_12 present=True")
    Quit-Profile $GuestProfile
    Start-Profile $GuestProfile $GuestSlot
    $reloaded = Read-Key $GuestProfile $GuestSlot
    $reloaded | ConvertTo-Json -Compress | Out-Host
    if (!$reloaded.claim -or !$reloaded.givenKey -or $reloaded.keys -ne $remaining -or $reloaded.hasSuperJump) { throw 'Key and story state did not survive restart.' }
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    [void](Wait-Log $GuestProfile '\[progress\] received id=DivingBellKey$')
    $replayed = Visit $GuestProfile $GuestSlot 'Tut_02' 'right1'
    $replayed | ConvertTo-Json -Compress | Out-Host
    if (!$replayed.claim -or !$replayed.givenKey -or $replayed.keys -ne $remaining -or
        (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern '\[progress\] popup .*id=DivingBellKey$')) {
        throw 'Replay issued the diving bell key again.'
    }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Diving bell key progress smoke passed.'
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
