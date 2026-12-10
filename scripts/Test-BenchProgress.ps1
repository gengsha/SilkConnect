[CmdletBinding()]
param(
    [string]$HostProfile = 'p8-progress-a',
    [string]$GuestProfile = 'p8-progress-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 3,
    [ValidateRange(1024, 65535)][int]$Port = 28310,
    [ValidateSet('Remote', 'Present', 'Confirm', 'Cancel')][string]$Mode = 'Remote',
    [switch]$ResumeHost
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Bench test requires two isolated profiles.' }
$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$probe = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$runs = @{}
$id = 'BenchMossGrotto'
$scene = 'Bone_01c'

function Open-BenchSave([string]$Profile, [int]$Slot) {
    $output = & $launch -Profile $Profile -RoomTest -Configuration Release -DebugMod
    $output | Out-Host
    $line = $output | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    if (!$line) { throw "Run manifest missing for $Profile." }
    $manifestPath = $line.Substring('Run manifest: '.Length)
    $run = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    Add-Member -InputObject $run -NotePropertyName manifestPath -NotePropertyValue $manifestPath
    $runs[$Profile] = $run
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) { throw "Isolation failed for $Profile." }
    & $probe -Profile $Profile -Slot $Slot -Load | Out-Host
}

function Close-BenchSave([string]$Profile) {
    $run = $runs[$Profile]
    & $probe -Profile $Profile -Quit | Out-Host
    [void]$runs.Remove($Profile)
    if ($run.manifestPath) {
        $closed = Get-Content -LiteralPath $run.manifestPath -Raw | ConvertFrom-Json
        if ($null -eq $closed.exitCode -or $closed.exitCode -ne 0) { throw "Missing clean exit record for $Profile." }
    }
}

function Read-Bench([string]$Profile, [int]$Slot, [string]$Command = 'Progress-Benches') {
    $path = & $probe -Profile $Profile -Slot $Slot -ProgressProbe $Command
    Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Write-State($State) { $State | ConvertTo-Json -Depth 5 -Compress | Out-Host }

function Wait-Bench([string]$Profile, [int]$Slot, [scriptblock]$Condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $state = Read-Bench $Profile $Slot
        if (& $Condition $state) { return $state }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-State $state
    throw "Unexpected native bench state for $Profile slot $Slot. Condition: $Condition"
}

function Wait-BenchLog([string]$Profile, [string]$Pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        if (!(Get-Process -Id $runs[$Profile].pid -ErrorAction SilentlyContinue)) { throw "$Profile exited early." }
        $match = Select-String -LiteralPath $runs[$Profile].liveBepInExLog -Pattern $Pattern -Encoding UTF8 | Select-Object -First 1
        if ($match) { Write-Host "$Profile $($match.LineNumber) $($match.Line)"; return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $Profile log marker $Pattern."
}

function Enter-BenchScene([string]$Profile, [int]$Slot, [string]$Target, [string]$Gate) {
    $state = Read-Bench $Profile $Slot
    if ($state.scene -cne $Target) {
        & $probe -Profile $Profile -Slot $Slot -FromScene $state.scene -Scene $Target -Gate $Gate | Out-Host
    }
    Read-Bench $Profile $Slot
}

function Set-BenchMoney([string]$Profile, [int]$Slot, [int]$Rosaries) {
    $path = Join-Path (Split-Path $runs[$Profile].archivedBepInExLog) 'bench-local-fixture.json'
    @{ stats = @{ rosaries = $Rosaries } } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $path -Encoding utf8
    & $probe -Profile $Profile -Slot $Slot -StateFile $path | Out-Host
}

function Open-BenchConfirmation([string]$Profile, [int]$Slot, [bool]$CanAfford) {
    [void](Wait-Bench $Profile $Slot { param($s) $s.tollActive -and $s.tollState -ceq 'Inert' -and $s.cost -eq 30 -and !$s.benchBroken })
    [void](Read-Bench $Profile $Slot 'Progress-Bench-Open')
    Wait-Bench $Profile $Slot { param($s) $s.childState -ceq 'Confirm' -and $s.nativeYesReady -eq $CanAfford }
}

function Assert-BenchLocalState($State, $Before, [int]$Cost = 0) {
    if ($State.rosaries -ne ($Before.rosaries - $Cost) -or $State.respawnScene -cne $Before.respawnScene -or
        $State.respawnMarker -cne $Before.respawnMarker -or $State.respawnType -ne $Before.respawnType) {
        Write-State $Before
        Write-State $State
        throw 'Unexpected local currency or respawn change.'
    }
    if ((($Before.owned | Where-Object { $_ -cne $id }) -join '|') -cne (($State.owned | Where-Object { $_ -cne $id }) -join '|')) {
        throw 'Unexpected ownership change at a different bench.'
    }
}

try {
    Open-BenchSave $HostProfile $HostSlot
    Open-BenchSave $GuestProfile $GuestSlot
    if ($runs[$HostProfile].storage -ceq $runs[$GuestProfile].storage -or
        $runs[$HostProfile].pluginSha256 -cne $runs[$GuestProfile].pluginSha256) { throw 'Storage or build mismatch.' }
    if (!$ResumeHost) { Set-BenchMoney $HostProfile $HostSlot 30 }
    $promptRace = $Mode -in 'Confirm', 'Cancel'
    $guestMoney = if ($promptRace) { 0 } else { 30 }
    Set-BenchMoney $GuestProfile $GuestSlot $guestMoney
    $hostBefore = Enter-BenchScene $HostProfile $HostSlot $scene 'left1'
    if (($hostBefore.owned -ccontains $id) -ne $ResumeHost.IsPresent) { throw 'Host bench differs from the requested fixture.' }
    $guestBefore = if ($Mode -eq 'Remote') { Enter-BenchScene $GuestProfile $GuestSlot 'Tut_02' 'right1' }
        else { Enter-BenchScene $GuestProfile $GuestSlot $scene 'left1' }
    Write-State $hostBefore
    Write-State $guestBefore
    if ($guestBefore.owned -ccontains $id) { throw 'Guest already owns the bench. Use a different isolated slot.' }
    if ($guestBefore.respawnScene -ceq $scene) { throw 'Guest must start with a different local respawn.' }
    & $probe -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    if (!$promptRace) { & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host }
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-BenchLog $GuestProfile '\[progress\] sharing enabled=True'
    if ($promptRace) {
        Write-State (Open-BenchConfirmation $GuestProfile $GuestSlot $false)
        & $probe -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    }
    Wait-BenchLog $HostProfile '\[progress\] sharing enabled=True'
    if (!$ResumeHost) {
        Write-State (Open-BenchConfirmation $HostProfile $HostSlot $true)
        [void](Read-Bench $HostProfile $HostSlot 'Progress-Bench-Confirm')
        $bought = Wait-Bench $HostProfile $HostSlot { param($s) $s.owned -ccontains $id -and !$s.tollActive -and $s.restState -ceq 'Idle' }
        Write-State $bought
        Assert-BenchLocalState $bought $hostBefore 30
    }
    Wait-BenchLog $HostProfile "\[progress\] ledger .*id=$id$"
    Wait-BenchLog $GuestProfile "\[progress\] received id=$id$"
    if ($promptRace) {
        $holding = Wait-Bench $GuestProfile $GuestSlot { param($s) $s.nativeYesReady -and $s.childState -ceq 'Confirm' }
        Write-State $holding
        if ($holding.owned -ccontains $id) { throw 'Guest opened the bench before handling the existing confirmation.' }
        $command = if ($Mode -eq 'Confirm') { 'Progress-Bench-Confirm' } else { 'Progress-Bench-Cancel' }
        [void](Read-Bench $GuestProfile $GuestSlot $command)
    }
    if ($Mode -eq 'Confirm') { Wait-BenchLog $GuestProfile "\[progress\] skipped same-source bench fee .*id=$id amount=30$" }
    else { Wait-BenchLog $GuestProfile "\[progress\] applied bench .*id=$id$" }
    if ($Mode -in 'Present','Cancel') { Wait-BenchLog $GuestProfile "\[progress\] refreshed bench .*id=$id tollActive=False$" }
    Wait-BenchLog $GuestProfile "\[progress\] committed .*ids=\S*\b$id\b"
    if ($Mode -eq 'Remote') {
        $remote = Read-Bench $GuestProfile $GuestSlot
        Write-State $remote
        if ($remote.owned -cnotcontains $id -or $remote.scene -cne 'Tut_02') { throw 'Guest did not get an unlock in place.' }
        Assert-BenchLocalState $remote $guestBefore
        [void](Enter-BenchScene $GuestProfile $GuestSlot $scene 'left1')
    }
    $owned = Wait-Bench $GuestProfile $GuestSlot { param($s) $s.owned -ccontains $id -and !$s.tollActive -and $s.restState -ceq 'Idle' }
    Write-State $owned
    Assert-BenchLocalState $owned $guestBefore
    [void](Read-Bench $GuestProfile $GuestSlot 'Progress-Bench-Sit')
    # The hidden probe fires the native rest event from the scene entry. The hero can get back up before sampling.
    $sat = Wait-Bench $GuestProfile $GuestSlot { param($s)
        $s.respawnScene -ceq $scene -and $s.respawnMarker -ceq 'RestBench' -and $s.respawnType -eq 1 -and
            ($s.restState -ceq 'Resting' -or ($s.restState -ceq 'Idle' -and !$s.heroControlRelinquished))
    }
    Write-State $sat
    if ($sat.rosaries -ne $owned.rosaries) { throw 'Native bench rest unexpectedly charged currency.' }
    # Persist the guest's separate respawn checkpoint before sending the quit request.
    & $probe -Profile $GuestProfile -Save | Out-Host
    Assert-BenchLocalState (Read-Bench $HostProfile $HostSlot) $hostBefore $(if ($ResumeHost) { 0 } else { 30 })
    Close-BenchSave $GuestProfile
    Open-BenchSave $GuestProfile $GuestSlot
    $reloaded = Read-Bench $GuestProfile $GuestSlot
    Write-State $reloaded
    if ($reloaded.owned -cnotcontains $id) { throw 'Guest bench was not restored from disk.' }
    Assert-BenchLocalState $reloaded $sat
    & $probe -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-BenchLog $GuestProfile "\[progress\] received id=$id$"
    $replayed = Wait-Bench $GuestProfile $GuestSlot { param($s) $s.scene -ceq $scene -and $s.owned -ccontains $id -and !$s.tollActive }
    Write-State $replayed
    Assert-BenchLocalState $replayed $sat
    if (Select-String -LiteralPath $runs[$GuestProfile].liveBepInExLog -Pattern "\[progress\] applied bench .*id=$id$" -Encoding UTF8) {
        throw 'Replay applied an already saved unlock.'
    }
    Close-BenchSave $GuestProfile
    Close-BenchSave $HostProfile
    "Moss Grotto bell bench $Mode, native rest and replay passed. Native host payment tested: $(!$ResumeHost.IsPresent)."
} finally {
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$runs.ContainsKey($profile)) { continue }
        try { Close-BenchSave $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
