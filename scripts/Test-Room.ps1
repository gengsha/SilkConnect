[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'smoke-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'smoke-b',
    [ValidateRange(1024, 65535)][int]$Port = 27163,
    [switch]$NewGame,
    [switch]$Hud,
    [switch]$Pose
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Room smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$manifests = @{}
$started = [Collections.Generic.List[string]]::new()

function Wait-Log([string]$profile, [string]$pattern, [int]$count = 1) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) { throw "Profile $profile exited early." }
        $found = @(Select-String -LiteralPath $manifest.liveBepInExLog -Pattern $pattern)
        if ($found.Count -ge $count) { return $found[-1].Line }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile for $pattern. Log: $($manifest.liveBepInExLog)"
}

function Read-Hud([string]$action = 'Hud') {
    $file = & $debug -Profile $HostProfile -RoomAction $action
    $state = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
    if (!$state.audioMuted -or !$state.statusEnabled) { throw "HUD probe requires audio mute and the status switch. Evidence: $file" }
    return $state
}

function Wait-Hud([scriptblock]$condition, [string]$description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $state = Read-Hud
        if (& $condition $state) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "HUD condition did not settle: $description ($($state | ConvertTo-Json -Compress -Depth 4))"
}

function Read-Pose([string]$profile, [string]$action = 'Pose') {
    $file = & $debug -Profile $profile -RoomAction $action
    Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
}

function Test-Pose([string]$source, [string]$observer) {
    $initial = (Read-Pose $source).local
    $target = (Read-Pose $source 'Pose-Step').local
    if ($target.x - $initial.x -lt 0.75 -or $target.scaleSign -ne -$initial.scaleSign) {
        throw "$source did not move and change native facing."
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $row = (Read-Pose $observer).teammates | Select-Object -First 1
        $settled = (Read-Pose $source).local
        if ($row -and $row.scaleSign -eq $target.scaleSign -and $settled.scaleSign -eq $target.scaleSign -and
            [Math]::Abs($row.x - $settled.x) -lt 0.25 -and [Math]::Abs($row.y - $settled.y) -lt 0.25 -and
            $settled.x - $initial.x -ge 0.75) {
            Write-Host "$observer received $source pose at ($($row.x), $($row.y)) and scale sign $($row.scaleSign)."
            return
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The avatar in $observer did not converge to the moved and turned pose of $source."
}

try {
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $launch = & $start -Profile $profile -RoomTest -Configuration Release -TeammateStatus:$Hud
        $launch | Out-Host
        $started.Add($profile)
        $manifestLine = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        $manifests[$profile] = Get-Content -Raw -LiteralPath $manifestLine.Substring('Run manifest: '.Length) | ConvertFrom-Json
        $slot = if ($profile -eq $HostProfile) { 1 } else { 2 }
        if ($NewGame) {
            & $debug -Profile $profile -NewGame -Slot $slot | Out-Host
            & $debug -Profile $profile -Save | Out-Host
        } else { & $debug -Profile $profile -Load -Slot $slot | Out-Host }
        Wait-Log $profile 'event=hero\.ready .*scene="Tut_01" .*ready=true' | Out-Host
    }
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) { throw 'Room test isolation or build identity mismatch.' }

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $HostProfile '\[room\] server\.visit .*generation=1 .*slot=1 scene=Tut_01$' | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $HostProfile '\[room\] member .*generation=2 .*slot=2 scene=Tut_01 present=True' | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        Wait-Log $profile '\[room\] native\.enter .*active=True' | Out-Host
        Wait-Log $profile '\[room\] avatar .*scene=Tut_01 visible=True' | Out-Host
    }
    if ($Hud) {
        $presence = { param($state) !$state.suppressed -and ($state.teammates | Where-Object {
            $_.name -eq 'SilkGuest' -and $_.state -eq '' -and $_.capacity -eq 5 -and $_.health -ge 1 -and $_.health -le $_.capacity
        }) }
        Wait-Hud $presence 'valid guest presence'
        $beforeComposition = (Read-Hud).compositionEvents
        $null = Read-Hud 'Hud-Ime-Start'
        Wait-Hud { param($state) $state.suppressed -eq 'composition' -and
            $state.compositionEvents -gt $beforeComposition -and $state.compositionLength -eq 3 } 'HUD yields to Unity IME composition'
        $null = Read-Hud 'Hud-Ime-End'
        Wait-Hud $presence 'HUD returns after composition ends'
        $null = Read-Hud 'Hud-Open-Chat'
        Wait-Hud { param($state) $state.suppressed -eq 'chat' -and $state.chatOpen -and $state.inputFocused } 'native chat input focus'
        $null = Read-Hud 'Hud-Ime-Start'
        Wait-Hud { param($state) $state.compositionLength -eq 3 -and $state.chatDraft -ceq 'room-smoke-ime-接收' } 'active composition and chat draft'
        $null = Read-Hud 'Hud-Ime-Enter'
        Wait-Hud { param($state) $state.chatSubmitDecision -eq 'blocked' -and $state.chatOpen -and
            $state.inputFocused -and $state.chatDraft -ceq 'room-smoke-ime-接收' } 'Enter preserves chat draft during composition'
        if (Select-String -LiteralPath $manifests[$GuestProfile].liveBepInExLog -SimpleMatch 'room-smoke-ime-' -Quiet) { throw 'Chat sent during composition.' }
        $null = Read-Hud 'Hud-Ime-Commit'
        Wait-Hud { param($state) $state.compositionLength -eq 0 -and $state.chatSubmitDecision -eq 'blocked' -and
            $state.chatOpen -and $state.inputFocused -and $state.chatDraft -ceq 'room-smoke-ime-接收' } 'composition commit preserves chat draft'
        if (Select-String -LiteralPath $manifests[$GuestProfile].liveBepInExLog -SimpleMatch 'room-smoke-ime-' -Quiet) { throw 'Chat sent on the composition commit.' }
        $null = Read-Hud 'Hud-Ime-Enter'
        Wait-Log $GuestProfile '\[room\] chat\.received \[SilkHost\]: room-smoke-ime-接收$' | Out-Host
        Wait-Hud $presence 'HUD returns after chat submit'
        $null = Read-Hud 'Hud-Toggle-Pause'
        Wait-Hud { param($state) $state.suppressed -eq 'menu' -and $state.paused } 'native pause menu'
        $null = Read-Hud 'Hud-Toggle-Pause'
        Wait-Hud $presence 'HUD returns after unpausing'
        Write-Host 'HUD status, native chat focus, Unity IME events, chat submission and native pause passed.'
    }
    & $debug -Profile $HostProfile -RoomAction Chat -RoomArgument 'room-smoke-A' | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument 'room-smoke-B' | Out-Host
    Wait-Log $GuestProfile '\[room\] chat\.received .*room-smoke-A' | Out-Host
    Wait-Log $HostProfile '\[room\] chat\.received .*room-smoke-B' | Out-Host
    if ($Pose) {
        Test-Pose $HostProfile $GuestProfile
        Test-Pose $GuestProfile $HostProfile
    }
    & $debug -Profile $HostProfile -Screenshot | Out-Host
    & $debug -Profile $GuestProfile -Screenshot | Out-Host

    & $debug -Profile $GuestProfile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot 2 | Out-Host
    Wait-Log $HostProfile '\[room\] native\.leave .*active=False' | Out-Host
    Wait-Log $HostProfile '\[room\] member .*generation=2 .*slot=2 scene=Tut_02 present=True' | Out-Host
    & $debug -Profile $GuestProfile -FromScene Tut_02 -Scene Tut_01 -Gate right1 -Slot 2 | Out-Host
    Wait-Log $HostProfile '\[room\] avatar .*scene=Tut_01 visible=True' 2 | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    Wait-Log $HostProfile '\[room\] member .*generation=2 .*present=False' | Out-Host
    if ($Hud) {
        Wait-Hud { param($state) !$state.suppressed -and ($state.teammates | Where-Object {
            $_.name -eq 'SilkGuest' -and $_.state -eq 'Disconnected' -and $null -eq $_.health
        }) } 'disconnected guest row'
    }
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $GuestProfile '\[room\] client\.connected localConnection=2' | Out-Host
    Wait-Log $HostProfile '\[room\] member .*generation=3 .*slot=2 scene=Tut_01 present=True' | Out-Host
    Wait-Log $HostProfile '\[room\] avatar .*scene=Tut_01 visible=True' 3 | Out-Host
    Wait-Log $GuestProfile '\[room\] avatar localConnection=2 .*scene=Tut_01 visible=True' | Out-Host
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/scroom' | Out-Host
    Wait-Log $GuestProfile '\[room\] chat\.received SilkConnect: 2 connected, 1 teammate\(s\) here$' | Out-Host
    if ($Hud) {
        Wait-Hud { param($state) !$state.suppressed -and @($state.teammates | Where-Object name -EQ 'SilkGuest').Count -eq 1 -and
            ($state.teammates | Where-Object { $_.name -eq 'SilkGuest' -and $_.state -eq '' -and $_.capacity -eq 5 -and $_.health -ge 1 -and $_.health -le $_.capacity }) } 'reconnected guest row'
        Write-Host 'HUD disconnect and reconnect passed.'
    }
} finally {
    $started.Reverse()
    foreach ($profile in $started) {
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { Write-Warning "Profile $profile failed to quit cleanly. $($_.Exception.Message)" }
    }
}
