[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'progress-race-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'progress-race-b',
    [ValidateRange(1, 4)][int]$GuestSlot = 3,
    [ValidateRange(1024, 65535)][int]$Port = 28241,
    [switch]$AfterNativeWrite
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Save recovery requires two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$running = @{}
$blocked = $null

function Start-Profile([string]$profile) {
    $output = & $start -Profile $profile -RoomTest -Configuration Release
    $output | Out-Host
    $line = $output | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $path = $line.Substring('Run manifest: '.Length)
    $run = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $running[$profile] = $run
    $run | Add-Member -NotePropertyName 'manifestPath' -NotePropertyValue $path
    if (!$run.storageVerified -or !$run.windowVisibleAtStartup -or !$run.audioMutedAtStartup) {
        throw "$profile failed isolation, visible-window or audio checks."
    }
    $run
}

function Quit-Profile([string]$profile) {
    & $debug -Profile $profile -Quit | Out-Host
    $running.Remove($profile)
}

function Read-Progress([string]$profile, [int]$slot) {
    $reply = & $debug -Profile $profile -Slot $slot -ProgressProbe Progress
    Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
}

function Assert-Key([string]$profile, [int]$slot, [bool]$claimed) {
    $state = Read-Progress $profile $slot
    if ($state.simpleKeys -ne [int]$claimed -or $state.coralKeyReceipt -ne $claimed) {
        throw "Unexpected key state for $profile/$slot. $($state | ConvertTo-Json -Compress)"
    }
    Write-Host "$profile/$slot scene=$($state.scene) key=$($state.simpleKeys) receipt=$($state.coralKeyReceipt)"
    $state
}

function Wait-Log([string]$profile, [string]$pattern) {
    $run = $running[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        if (!(Get-Process -Id $run.pid -ErrorAction SilentlyContinue)) { throw "$profile exited early." }
        $found = Select-String -LiteralPath $run.liveBepInExLog -Pattern $pattern | Select-Object -First 1
        if ($found) { Write-Host $found.Line; return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing $profile log marker $pattern."
}

function Block-NativeWrite([string]$savePath) {
    $path = "$savePath.new"
    if (Test-Path -LiteralPath $path) { throw "The native temporary save path already exists. $path" }
    (New-Item -Path $path -ItemType Directory).FullName
}

function Join-WithBlock($guest, [string]$fromScene, [string]$savePath, [string]$expectedHash) {
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($fromScene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    $cutoff = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $errorLine = Select-String -LiteralPath $guest.unityLog -Pattern "UnauthorizedAccessException:.*user$GuestSlot\.dat\.new" | Select-Object -First 1
        if ($errorLine) {
            $state = Read-Progress $GuestProfile $GuestSlot
            if ($state.messageActive) { break }
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $cutoff)
    if (!$errorLine -or !$state.messageActive) { throw 'The actual write failure did not open a native save error.' }
    Write-Host $errorLine.Line
    Wait-Log $GuestProfile '\[progress\] received id=CoralBellshrineKey'
    [void](Assert-Key $GuestProfile $GuestSlot $true)
    if ((Get-FileHash -LiteralPath $savePath).Hash -cne $expectedHash -or
        (Select-String -LiteralPath $guest.liveBepInExLog -Quiet -Pattern '\[progress\] (applied|popup|committed) .*CoralBellshrineKey')) {
        throw 'The failing write altered the saved bytes or acknowledged the grant.'
    }
    Write-Host "Blocked save retained SHA-256 $expectedHash."
}

function Stop-IsolatedGuest($guest, [string]$saveHash, [string]$phase) {
    # Only the exact, verified guest process in this isolated run is interrupted.
    $exe = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "../artifacts/profiles/$GuestProfile/game/Hollow Knight Silksong.exe")).Path
    $process = Get-Process -Id $guest.pid
    if ($process.Path -ne $exe -or $process.MainWindowHandle -ne [IntPtr]::Zero) { throw 'Unexpected process for intentional interruption.' }
    Stop-Process -InputObject $process
    if (!$process.WaitForExit(15000)) { throw 'Interrupted guest did not exit.' }
    Copy-Item -LiteralPath $guest.liveBepInExLog -Destination $guest.archivedBepInExLog -Force
    [ordered]@{ forced = $true; pid = $process.Id; exitCode = $process.ExitCode; slot = $GuestSlot; saveSha256 = $saveHash; phase = $phase; atUtc = [DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path (Split-Path $guest.manifestPath) 'interrupted.json') -Encoding utf8
    $running.Remove($GuestProfile)
    Write-Host "Interrupted $GuestProfile pid=$($process.Id) code=$($process.ExitCode) phase=$phase hash=$saveHash"
}

try {
    $hostRun = Start-Profile $HostProfile
    & $debug -Profile $HostProfile -Slot 1 -Load | Out-Host
    $hostState = Assert-Key $HostProfile 1 $true
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($hostState.scene -eq 'Tut_01') {
        & $debug -Profile $HostProfile -Slot 1 -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    Wait-Log $HostProfile '\[progress\] ledger .*id=CoralBellshrineKey'

    $guest = Start-Profile $GuestProfile
    $save = Join-Path $guest.storage "default/user$GuestSlot.dat"
    if ($hostRun.pluginSha256 -ne $guest.pluginSha256 -or $hostRun.storage -eq $guest.storage) { throw 'Isolation or build mismatch.' }
    if (Test-Path -LiteralPath $save) { throw "Guest slot $GuestSlot must be empty." }
    & $debug -Profile $GuestProfile -Slot $GuestSlot -NewGame | Out-Host
    & $debug -Profile $GuestProfile -Save | Out-Host
    $before = (Get-FileHash -LiteralPath $save).Hash
    $state = Assert-Key $GuestProfile $GuestSlot $false
    if ($AfterNativeWrite) {
        if ($state.scene -eq 'Tut_01') {
            & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
        }
        & $debug -Profile $GuestProfile -Slot $GuestSlot -RoomAction Progress-Interrupt-After-Write | Out-Host
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
        Wait-Log $GuestProfile "\[progress\] probe\.nativeWriteComplete slot=$GuestSlot id=CoralBellshrineKey"
        $written = (Get-FileHash -LiteralPath $save).Hash
        if ($written -ceq $before -or (Select-String -LiteralPath $guest.liveBepInExLog -Quiet -Pattern '\[progress\] (applied|committed|popup) .*CoralBellshrineKey')) {
            throw 'Expected newly written save bytes without a local acknowledgement or popup.'
        }
        Stop-IsolatedGuest $guest $written 'after-native-write-before-ack'
        if ((Get-FileHash -LiteralPath $save).Hash -cne $written) { throw 'Interruption changed the written save.' }
        $restart = Start-Profile $GuestProfile
        if ($restart.pluginSha256 -ne $hostRun.pluginSha256) { throw 'Restart build mismatch.' }
        & $debug -Profile $GuestProfile -Slot $GuestSlot -Load | Out-Host
        $state = Assert-Key $GuestProfile $GuestSlot $true
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
        if ($state.scene -eq 'Tut_01') {
            & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
        }
        Wait-Log $GuestProfile '\[progress\] received id=CoralBellshrineKey'
        Wait-Log $GuestProfile "\[progress\] committed slot=$GuestSlot ids=.*CoralBellshrineKey"
        [void](Assert-Key $GuestProfile $GuestSlot $true)
        if (Select-String -LiteralPath $restart.liveBepInExLog -Quiet -Pattern '\[progress\] (applied|popup) .*CoralBellshrineKey') {
            throw 'A durable source granted or displayed again after restart.'
        }
        Quit-Profile $GuestProfile
        Quit-Profile $HostProfile
        Write-Output 'Progress interruption after native write passed.'
        return
    }
    $blocked = Block-NativeWrite $save
    Join-WithBlock $guest $state.scene $save $before

    Stop-IsolatedGuest $guest $before 'native-write-failed'
    Remove-Item -LiteralPath $blocked
    $blocked = $null
    if ((Get-FileHash -LiteralPath $save).Hash -cne $before) { throw 'The prior save changed during interruption.' }

    $guest = Start-Profile $GuestProfile
    & $debug -Profile $GuestProfile -Slot $GuestSlot -Load | Out-Host
    $state = Assert-Key $GuestProfile $GuestSlot $false
    $before = (Get-FileHash -LiteralPath $save).Hash
    $blocked = Block-NativeWrite $save
    Join-WithBlock $guest $state.scene $save $before
    Remove-Item -LiteralPath $blocked
    $blocked = $null
    & $debug -Profile $GuestProfile -Slot $GuestSlot -ProgressProbe Progress-Acknowledge-Save-Failure | Out-Host
    Wait-Log $GuestProfile "\[progress\] save failed slot=$GuestSlot"
    Wait-Log $GuestProfile "\[progress\] applied slot=$GuestSlot fact=CoralBellshrineKey keys=1"
    Wait-Log $GuestProfile "\[progress\] popup slot=$GuestSlot id=CoralBellshrineKey"
    if ((Get-FileHash -LiteralPath $save).Hash -ceq $before) { throw 'Successful retry did not write new save bytes.' }
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile '\[room\] client\.connected localConnection=2'
    [void](Assert-Key $GuestProfile $GuestSlot $true)
    if (@(Select-String -LiteralPath $guest.liveBepInExLog -Pattern '\[progress\] popup .*CoralBellshrineKey').Count -ne 1) {
        throw 'Expected exactly one native popup after the successful retry and reconnect.'
    }
    Quit-Profile $GuestProfile

    $guest = Start-Profile $GuestProfile
    & $debug -Profile $GuestProfile -Slot $GuestSlot -Load | Out-Host
    $state = Assert-Key $GuestProfile $GuestSlot $true
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    if ($state.scene -eq 'Tut_01') {
        & $debug -Profile $GuestProfile -Slot $GuestSlot -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Host
    }
    Wait-Log $GuestProfile '\[progress\] received id=CoralBellshrineKey'
    [void](Assert-Key $GuestProfile $GuestSlot $true)
    if (Select-String -LiteralPath $guest.liveBepInExLog -Quiet -Pattern '\[progress\] (applied|popup) .*CoralBellshrineKey') {
        throw 'The committed source granted or displayed again after restart.'
    }
    Quit-Profile $GuestProfile
    Quit-Profile $HostProfile
    Write-Output 'Progress save failure and recovery passed.'
} finally {
    if ($blocked -and (Test-Path -LiteralPath $blocked -PathType Container)) { Remove-Item -LiteralPath $blocked }
    foreach ($profile in @($GuestProfile, $HostProfile)) {
        if (!$running.ContainsKey($profile)) { continue }
        try { Quit-Profile $profile }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
}
