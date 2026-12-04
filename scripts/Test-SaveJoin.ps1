[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'src10-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'src10-b',
    [ValidateRange(1024, 65535)][int]$Port = 28235,
    [ValidateRange(1, 4)][int]$ExistingSlot = 2,
    [ValidateRange(1, 4)][int]$EmptySlot = 4,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile -or $ExistingSlot -eq $EmptySlot) { throw 'Join smoke needs isolated profiles and different guest slots.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$manifests = @{}
$running = [Collections.Generic.List[string]]::new()
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot ('../artifacts/save-join/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
[void](New-Item -ItemType Directory -Path $OutputDirectory -Force)
$evidence = [ordered]@{ status = 'running'; runs = @(); warnings = @(); error = $null }

function Start-Profile([string]$profile) {
    $launch = & $start -Profile $profile -RoomTest -Configuration Release
    $running.Add($profile)
    $launch | Out-Host
    $record = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
    $manifests[$profile] = Get-Content -LiteralPath $record.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
    $evidence.runs += $manifests[$profile]
}

function Join-Action([string]$name, [int]$slot = 1) {
    $arguments = @{ Profile = $GuestProfile; RoomAction = $name; Slot = $slot }
    if ($name -eq 'Join-Menu') { $arguments.RoomArgument = [string]$Port }
    $output = & $debug @arguments
    Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
}

function Wait-Selection {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $state = Join-Action 'Join-Probe'
        if ($state.connected -and $state.armed -and $state.menu -eq 'SAVE_PROFILES' -and !$state.fading) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "SSMP slot menu did not settle. $($state | ConvertTo-Json -Compress)"
}

function Wait-GuestLog([string]$pattern, [int]$after = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $found = Select-String -LiteralPath $manifests[$GuestProfile].liveBepInExLog -Pattern $pattern |
            Where-Object LineNumber -GT $after | Select-Object -First 1
        if ($found) { $found.Line | Out-Host; return }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing guest log marker $pattern."
}

function Assert-Warning($state) {
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    while ($state.warning -and !$state.cancelSelected -and [DateTime]::UtcNow -lt $deadline) {
        $state = Join-Action 'Join-Probe'
    }
    Write-Host ($state | ConvertTo-Json -Compress)
    if (!$state.connected -or !$state.warning -or !$state.cancelSelected -or
        ($state.text -join ' ') -notmatch 'permanently change|永久改变' -or
        ($state.text -join ' ') -notmatch 'existing room progress|房间原有进度') {
        throw "Wrong warning or focus. $($state | ConvertTo-Json -Compress)"
    }
    $index = $evidence.warnings.Count + 1
    $snapshot = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = '@native-ui'; argument = 'status' } 20
    $snapshot.data | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $OutputDirectory "warning-$index.json") -Encoding UTF8
    $capture = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = '@screenshot' } 20
    if ($capture.reply -notmatch 'path="([^"]+)"') { throw 'Missing save-join screenshot path.' }
    $shot = Join-Path $OutputDirectory "warning-$index.png"
    Copy-Item -LiteralPath $Matches[1] -Destination $shot
    $evidence.warnings += [ordered]@{ state = $state; screenshot = $shot }
}

function Save-Hashes {
    $manifest = $manifests[$GuestProfile]
    $existing = Join-Path $manifest.storage "default/user$ExistingSlot.dat"
    $empty = Join-Path $manifest.storage "default/user$EmptySlot.dat"
    if (!(Test-Path -LiteralPath $existing) -or (Test-Path -LiteralPath $empty)) { throw 'Expected one existing and one empty guest slot before confirmation.' }
    (Get-FileHash -LiteralPath $existing).Hash
}

try {
    Start-Profile $HostProfile
    & $debug -Profile $HostProfile -Slot 1 -Load | Out-Host
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Start-Profile $GuestProfile
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) { throw 'Wrong isolation or build identity.' }
    [void](Join-Action 'Join-Calibrated-Display')
    $original = Save-Hashes
    [void](Join-Action 'Join-Menu')
    Wait-Selection
    Assert-Warning (Join-Action 'Join-Slot' $ExistingSlot)
    $state = Join-Action 'Join-Cancel'
    if (!$state.connected -or !$state.armed -or $state.warning) { throw 'Cancel did not keep the guest connected and ready to reselect.' }
    Assert-Warning (Join-Action 'Join-Slot' $EmptySlot)
    $state = Join-Action 'Join-Disconnect'
    [void](Join-Action 'Join-Stale-Confirm')
    if ($state.connected -or $state.armed -or $state.warning) { throw 'Disconnect did not invalidate the pending confirmation.' }
    if ((Save-Hashes) -ne $original -or (Select-String -LiteralPath $manifests[$GuestProfile].liveBepInExLog -Pattern '\[progress\] (sharing enabled|received|committed)|active=[1-4]')) {
        throw 'Guest made save or progress changes before confirmation.'
    }
    [void](Join-Action 'Join-Menu')
    Wait-Selection
    $back = Join-Action 'Join-Back'
    if ($back.connected -or $back.armed -or $back.warning) { throw 'Native back did not clear pending selection and disconnect.' }
    [void](Join-Action 'Join-Menu')
    Wait-Selection
    Assert-Warning (Join-Action 'Join-Slot' $ExistingSlot)
    [void](Join-Action 'Join-Confirm')
    Wait-GuestLog "event=hero\.ready .*slot=$ExistingSlot ready=true"
    Wait-GuestLog '\[progress\] sharing enabled=True'
    $after = @(Get-Content -LiteralPath $manifests[$GuestProfile].liveBepInExLog).Count
    & $debug -Profile $GuestProfile -Slot $ExistingSlot -ProgressProbe Return-Title | Out-Host
    Wait-GuestLog 'event=debug\.menuReady .*scene="Menu_Title"' $after
    & $debug -Profile $GuestProfile -Quit | Out-Host
    [void]$running.Remove($GuestProfile)
    Start-Profile $GuestProfile
    [void](Join-Action 'Join-Calibrated-Display')
    [void](Join-Action 'Join-Mode-Enable')
    [void](Join-Action 'Join-Menu')
    Wait-Selection
    $mode = Join-Action 'Join-Slot' $EmptySlot
    if ($mode.warning) { throw 'Warning appeared before selecting a native game mode.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $mode = Join-Action 'Join-Probe'
        if ($mode.menu -eq 'PLAY_MODE_MENU' -and !$mode.fading) { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    Assert-Warning (Join-Action 'Join-Mode')
    [void](Join-Action 'Join-Cancel')
    Wait-Selection
    [void](Join-Action 'Join-Slot' $EmptySlot)
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $mode = Join-Action 'Join-Probe'
        if ($mode.menu -eq 'PLAY_MODE_MENU' -and !$mode.fading) { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    Assert-Warning (Join-Action 'Join-Mode')
    [void](Join-Action 'Join-Confirm')
    Wait-GuestLog 'event=native\.gameState .*scene="Opening_Sequence" .*state=CUTSCENE'
    & $debug -Profile $GuestProfile -Slot $EmptySlot -ProgressProbe Skip-Opening | Out-Host
    Wait-GuestLog "event=hero\.ready .*slot=$EmptySlot ready=true"
    & $debug -Profile $GuestProfile -Save | Out-Host
    $fresh = Join-Path $manifests[$GuestProfile].storage "default/user$EmptySlot.dat"
    if (!(Test-Path -LiteralPath $fresh)) { throw 'Confirmed native new game did not save the new slot.' }
    $evidence.status = 'passed'
    Write-Output 'Save join smoke passed.'
} catch {
    $evidence.status = 'failed'
    $evidence.error = $_.Exception.ToString()
    throw
} finally {
    $running.Reverse()
    foreach ($profile in $running) {
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { Write-Warning "Profile $profile quit failed. $($_.Exception.Message)" }
    }
    foreach ($manifest in $evidence.runs) {
        if (Test-Path -LiteralPath $manifest.archivedBepInExLog) {
            Copy-Item -LiteralPath $manifest.archivedBepInExLog -Destination (Join-Path $OutputDirectory ($manifest.profile + '-' + $manifest.run + '-BepInEx.log'))
        }
    }
    $evidence | ConvertTo-Json -Depth 45 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'report.json') -Encoding UTF8
    Write-Host "Save-join evidence: $OutputDirectory"
}
