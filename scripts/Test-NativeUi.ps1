[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile = 'native-ui',
    [switch]$UsePrebuilt,
    [switch]$HostSelectionOnly,
    [string]$GamePath = $env:SILKSONG_PATH
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')
$repo = Get-RepoRoot
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
if (!$UsePrebuilt) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP -GamePath $GamePath | Out-Host }
$identity = Get-CandidateIdentity $repo $GamePath
$outDir = Join-Path $repo ('artifacts/native-ui/run-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
[void](New-Item -ItemType Directory -Path $outDir)
$checks = [Collections.Generic.List[object]]::new()
$owned = [Collections.Generic.List[string]]::new()
$runData = $null
$report = [ordered]@{ status = 'running'; candidate = $identity; checks = @(); screenshots = @(); error = $null }

function Assert-Ui([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw "Native UI assertion failed: $Name" }
    $checks.Add([ordered]@{ name = $Name; status = 'passed' })
}
function Invoke-Ui([string]$Action) {
    $reply = Invoke-RoomRpc $runData 'legacy' @{ target = '@native-ui'; argument = $Action } 20
    return $reply.data
}
function Wait-Ui([string]$Screen = '') {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $state = Invoke-Ui 'status'
        $visibleScreens = @($state.screens | Where-Object { $_.groups[0].alpha -gt 0.01 })
        $ready = !$state.fading -and @($visibleScreens | Where-Object { $_.groups[0].alpha -lt 0.99 }).Count -eq 0
        if ($Screen -eq 'Title') {
            $ready = $ready -and $state.menuState -eq 'MAIN_MENU' -and $state.mainMenuAlpha -ge 0.99 -and $visibleScreens.Count -eq 0 -and
                'SilkConnectSteamButton' -in $state.titleButtons.name -and $state.selected -in $state.titleButtons.name
        } elseif ($Screen) {
            $target = @($visibleScreens | Where-Object name -EQ $Screen)
            $ready = $ready -and $target.Count -eq 1 -and @($target[0].selectables | Where-Object name -EQ $state.selected).Count -gt 0
        }
        if ($ready -and (!$HostSelectionOnly -or $state.mouseReady)) { return $state }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $state | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $outDir "settle-failed.json") -Encoding UTF8
    throw "Native menu failed to settle: $Screen, selected=$($state.selected), fading=$($state.fading)"
}
function Get-SettingsScroll($State) {
    @($State.scrolls | Where-Object name -EQ 'ScrollViewport')[0]
}
function Submit-Ui([string]$Name) {
    $null = Invoke-Ui "select:$Name"
    $null = Invoke-Ui 'submit'
}
function Capture-Ui([string]$Name, [string]$Screen = '') {
    $state = Wait-Ui $Screen
    $state | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $outDir "$Name.json") -Encoding UTF8
    if ($Screen) {
        $target = @($state.screens | Where-Object name -EQ $Screen)[0]
        Assert-Ui (@($target.labels | Where-Object { $_.name -eq 'Title' -and $_.enabled -and $_.text.Trim().Length -gt 0 -and $_.canvasAlpha -ge 0.99 }).Count -eq 1) "$Name title visible"
        Assert-Ui (@($target.options | Where-Object { $_.type -ne 'UnityEngine.UI.MenuOptionHorizontal' -or [string]::IsNullOrWhiteSpace($_.valueText) }).Count -eq 0) "$Name base options have values"
        Assert-Ui ($state.mainMenuAlpha -le 0.01) "$Name main menu hidden"
    }
    $reply = Invoke-RoomRpc $runData 'legacy' @{ target = '@screenshot' } 20
    if ($reply.reply -notmatch 'path="([^"]+)"') { throw "Missing screenshot path: $($reply.reply)" }
    $destination = Join-Path $outDir "$Name.png"
    Copy-Item -LiteralPath $Matches[1] -Destination $destination
    $report.screenshots += $destination
    return $state
}

function Wait-Profiles {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $state = Invoke-Ui 'save-status'
        if ($state.menu -eq 'SAVE_PROFILES' -and !$state.fading -and $state.mouseReady -and $state.selected -and
            $state.slots[3].enabled -and $state.slots[0].enabled -and $state.slots[0].state -eq 'LoadedStats') { return $state }
        Start-Sleep -Milliseconds 75
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Profile selection unavailable: $($state | ConvertTo-Json -Compress -Depth 4)"
}
function Open-HostSelection {
    $null = Wait-Ui 'Title'
    $null = Invoke-Ui 'click:SilkConnectSteamButton'
    $null = Wait-Ui 'SilkConnectSteamRoom'
    $null = Invoke-Ui 'steam-preview'
    $null = Wait-Ui 'SilkConnectSteamRoom'
    $null = Invoke-Ui 'click:SteamHost'
    $null = Wait-Ui 'SilkConnectSteamRoom'
    $null = Invoke-Ui 'host-select'
    $state = Wait-Profiles
    Assert-Ui ($state.armed -and $state.ssmpSelection -and !$state.connected -and $state.slots[3].state -eq 'Empty') 'Host picker opens with an empty fourth slot'
    $null = Invoke-Ui 'click:SlotFour'
    return $state
}
function Test-HostSelection {
    # Use an initialized disposable host profile with an existing user1 and an empty user4.
    $save = Join-Path $runData.storage 'default/user1.dat'
    Assert-Ui ($runData.runtimeSlot -eq 'Host' -and (Test-Path -LiteralPath $save -PathType Leaf) -and
        !(Test-Path -LiteralPath (Join-Path $runData.storage 'default/user4.dat'))) 'Isolated host save layout'
    Copy-Item -LiteralPath $save -Destination (Join-Path (Split-Path -Parent $runData.eventLog) 'before-test.dat')
    $null = Invoke-RoomRpc $runData 'legacy' @{ target='@room-join-calibrated-display' } 5
    $picker = Open-HostSelection
    Assert-Ui ($picker.slots[0].state -eq 'LoadedStats') 'Existing solo slot is readable'
    if (!(Invoke-Ui 'save-status').prompt) {
        $null = Wait-Ui 'PlaymodeMenuScreen'
        $null = Invoke-Ui 'click:NormalButton'
    }
    $null = Wait-Ui 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'click:HostCancelButton'
    $state = Wait-Profiles
    Assert-Ui ($state.armed -and !$state.prompt) 'Cancel config returns to host picker'
    $null = Invoke-Ui 'select:SlotFour'
    $null = Invoke-Ui 'cancel'
    $null = Wait-Ui 'Title'
    $state = Invoke-Ui 'save-status'
    Assert-Ui (!$state.armed -and !$state.ssmpSelection) 'Slot cancel clears both host selectors'
    $null = Invoke-Ui 'click:StartGameButton'
    $state = Wait-Profiles
    Assert-Ui (!$state.armed -and !$state.ssmpSelection) 'Native single player is not armed'
    $null = Invoke-Ui 'click:SlotOne'
    $solo = Invoke-RoomRpc $runData 'wait.until' @{ timeoutMs=25000; ready=$true; slot=1; hosting=$false; connected=$false; roomReady=$false } 30
    $hud = (Invoke-RoomRpc $runData 'legacy' @{ target='@room-hud' } 5).data
    Assert-Ui ($solo.data.matched -and $hud.suppressed -eq 'session' -and $hud.renderedStatusCount -eq 0) 'Solo loaded with no connection or room HUD'
    $null = Invoke-RoomRpc $runData 'session.reset' @{} 15
    $null = Invoke-RoomRpc $runData 'wait.until' @{ timeoutMs=20000; menuReady=$true; scene='Menu_Title' } 25
    $null = Invoke-RoomRpc $runData 'legacy' @{ target='@room-join-calibrated-display' } 5
    $null = Invoke-RoomRpc $runData 'legacy' @{ target='@room-join-mode-enable' } 5
    $null = Open-HostSelection
    $null = Wait-Ui 'PlaymodeMenuScreen'
    $null = Invoke-Ui 'click:NormalButton'
    $null = Wait-Ui 'SilkConnectSettingsMenuScreen'
    $state = Invoke-Ui 'save-status'
    Assert-Ui ($state.prompt -and $state.profile -eq 4) 'Normal mode prompts on the intended empty slot'
    $null = Invoke-Ui 'click:HostConfirmButton'
    $new = Invoke-RoomRpc $runData 'wait.until' @{ timeoutMs=25000; sceneNot='Menu_Title'; slot=4; hosting=$true; roomReady=$true; connected=$true } 30
    $report.newGame = $new.data.snapshot
    Assert-Ui ($new.data.matched -and $report.newGame.scene -in @('Opening_Sequence','Tut_01')) 'New game entered the opening as a connected host'
}

try {
    $launch = & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $Profile -GamePath $GamePath -Configuration Release -RoomTest -DebugMod:$HostSelectionOnly -PrebuiltPluginSha256 $identity.pluginSha256 -PrebuiltHarnessSha256 $identity.testHarnessSha256
    $owned.Add($Profile)
    $runData = (Get-RoomTestRun $Profile $identity.pluginSha256 $identity.testHarnessSha256).Data
    $report.run = $runData
    if ($HostSelectionOnly) {
        Test-HostSelection
        $report.status = 'passed'
        return
    }
    Start-Sleep -Seconds 3
    $state = Capture-Ui '01-main-menu'
    $lanRows = @($state.titleButtons | Where-Object name -EQ 'StartMultiplayerButton')
    $steamRows = @($state.titleButtons | Where-Object name -EQ 'SilkConnectSteamButton')
    Assert-Ui ($lanRows.Count -eq 1 -and $steamRows.Count -eq 1 -and $steamRows[0].text -match '^Steam') 'Title menu shows one LAN entry and one labeled Steam entry'
    $optionsRow = @($state.titleButtons | Where-Object name -EQ 'OptionsButton')
    Assert-Ui ($optionsRow.Count -eq 1 -and $lanRows[0].y -gt $steamRows[0].y -and $steamRows[0].y -gt $optionsRow[0].y) 'Steam is visually between LAN and Options'
    $null = Invoke-Ui 'select:StartMultiplayerButton'
    $state = Invoke-Ui 'move:Down'
    Assert-Ui ($state.selected -eq 'SilkConnectSteamButton') 'Down from LAN focuses Steam'
    $state = Invoke-Ui 'move:Down'
    Assert-Ui ($state.selected -eq $optionsRow[0].name) 'Down from Steam focuses Options'
    $state = Invoke-Ui 'move:Up'
    Assert-Ui ($state.selected -eq 'SilkConnectSteamButton') 'Up from Options focuses Steam'
    $null = Invoke-Ui 'submit'
    $state = Capture-Ui '02b-steam-offline' 'SilkConnectSteamRoom'
    $steamControls = @($state.screens | Where-Object name -EQ 'SilkConnectSteamRoom')[0].selectables
    $steamActions = @($steamControls | Where-Object name -In @('SteamHost', 'SteamJoinInvite'))
    Assert-Ui ($steamActions.Count -eq 2 -and @($steamActions | Where-Object interactable).Count -eq 0) 'Offline Steam Host and Join are disabled'
    Assert-Ui (@($steamControls | Where-Object name -In @('SteamPublicTab', 'SteamFriendsTab', 'SteamRefresh')).Count -eq 3) 'Lobby browser shows public, friends and refresh'
    $null = Invoke-Ui 'steam-preview'
    $state = Capture-Ui '02c-steam-browser' 'SilkConnectSteamRoom'
    $steamControls = @($state.screens | Where-Object name -EQ 'SilkConnectSteamRoom')[0].selectables
    Assert-Ui (@($steamControls | Where-Object name -EQ 'SteamRoomRow').Count -eq 14) 'Lobby scroll list contains all fixture rows'
    Assert-Ui (@($steamControls | Where-Object { $_.name -eq 'SteamRoomRow' -and !$_.interactable }).Count -eq 2) 'Full and incompatible lobby buttons are disabled'
    Submit-Ui 'SteamHost'
    $state = Capture-Ui '02d-steam-create' 'SilkConnectSteamRoom'
    $steamControls = @($state.screens | Where-Object name -EQ 'SilkConnectSteamRoom')[0].selectables
    Assert-Ui (@($steamControls | Where-Object name -In @('SteamRoomName', 'SteamCreatePassword', 'SteamCreatePublic', 'SteamCreateFriends')).Count -eq 4) 'Inline form exposes name, masked password and both lobby scopes'
    Submit-Ui 'SteamCollapseForm'
    Submit-Ui 'SteamRoomRow'
    $state = Capture-Ui '02e-steam-password' 'SilkConnectSteamRoom'
    $steamControls = @($state.screens | Where-Object name -EQ 'SilkConnectSteamRoom')[0].selectables
    Assert-Ui (@($steamControls | Where-Object interactable).Count -eq 3 -and 'SteamJoinPassword' -in $steamControls.name) 'Password dialog exclusively owns input and does not expose create inputs'
    $null = Invoke-Ui 'cancel'
    $state = Wait-Ui 'SilkConnectSteamRoom'
    Assert-Ui ('SteamJoinPassword' -notin $state.screens.selectables.name) 'Password cancel restores the lobby list'
    $null = Invoke-Ui 'steam-preview-end'
    $null = Wait-Ui 'SilkConnectSteamRoom'
    Submit-Ui 'SteamBack'
    $state = Wait-Ui 'Title'
    Assert-Ui ('SilkConnectSteamRoom' -notin $state.screens.name) 'Steam Back returns directly to the title menu'
    $null = Invoke-Ui 'click:SilkConnectSteamButton'
    $null = Wait-Ui 'SilkConnectSteamRoom'
    $null = Invoke-Ui 'cancel'
    $null = Wait-Ui 'Title'
    Submit-Ui 'StartMultiplayerButton'
    $state = Capture-Ui '02-lan-menu' 'SilkConnectLanMenuScreen'
    Assert-Ui ('LanSteamButton' -notin $state.screens.selectables.name) 'LAN only shows its Steam entry when explicitly enabled'
    Submit-Ui 'LanJoinButton'
    $state = Wait-Ui 'SilkConnectLanMenuScreen'
    Assert-Ui (@($state.screens.labels | Where-Object { $_.name -eq 'LanFeedbackText' -and $_.text -match '玩家名|name' }).Count -gt 0) 'LAN validates empty username'
    $null = Invoke-Ui 'click:LanSettingsButton'
    $null = Capture-Ui '03-settings-zh' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'select:SkinManagerEntry'
    $state = Invoke-Ui 'move:Up'
    Assert-Ui ($state.selected -eq 'SkinManagerEntry') 'Settings first row does not wrap upward'

    $null = Invoke-Ui 'select:Setting_room.teammateStatus'
    $state = Invoke-Ui 'status'
    $before = @($state.screens.options | Where-Object name -EQ 'Setting_room.teammateStatus')[0].valueText
    $state = Invoke-Ui 'move:Right'
    $after = @($state.screens.options | Where-Object name -EQ 'Setting_room.teammateStatus')[0].valueText
    Assert-Ui ($before -ne $after) 'Native right-arrow changes a setting'
    $null = Invoke-Ui 'move:Left'
    $state = Capture-Ui '03b-settings-ornament' 'SilkConnectSettingsMenuScreen'
    Assert-Ui (@($state.ornaments | Where-Object { $_.outsideText -and [Math]::Abs($_.y) -lt 1 }).Count -eq 2 -and $state.ornaments[0].x -lt 0 -and $state.ornaments[1].x -gt 0) 'Both native ornaments are centered in the side gutters'

    $null = Invoke-Ui 'select:SkinManagerEntry'
    $null = Invoke-Ui 'click:SkinManagerEntry'
    $null = Capture-Ui '04-skins-menu' 'SilkConnectSkinsMenuScreen'
    $null = Invoke-Ui 'click:BackButton'
    $state = Wait-Ui 'SilkConnectSettingsMenuScreen'
    Assert-Ui ($state.settingsOpen) 'Skin Back preserves Settings open state'
    Assert-Ui ('SilkConnectSkinsMenuScreen' -notin $state.screens.name) 'Closed Skin Manager is inactive after mouse Back'
    $null = Invoke-Ui 'select:SkinManagerEntry'
    $start = Get-SettingsScroll (Invoke-Ui 'status')
    $null = Invoke-Ui 'settings-pointer:wheel-down'
    $wheel = Get-SettingsScroll (Invoke-Ui 'status')
    Assert-Ui ($wheel.offset -gt $start.offset -and $wheel.offset -lt $start.offset + 100 -and $wheel.selectedVisible) "Wheel moves a short distance and keeps focus in view (start=$($start.offset), after=$($wheel.offset), visible=$($wheel.selectedVisible))"
    $null = Invoke-Ui 'settings-pointer:hover-top'
    $top = Invoke-Ui 'status'
    $null = Invoke-Ui 'settings-pointer:hover-bottom'
    $bottom = Invoke-Ui 'status'
    $topOffset = (Get-SettingsScroll $top).offset
    $bottomOffset = (Get-SettingsScroll $bottom).offset
    Assert-Ui ($top.selected -ne $bottom.selected -and [Math]::Abs($wheel.offset - $topOffset) -lt 1 -and [Math]::Abs($wheel.offset - $bottomOffset) -lt 1) 'Hovering top and bottom rows changes focus without scrolling'
    $down = @($bottom.screens.selectables | Where-Object name -EQ $bottom.selected)[0].down
    $state = Invoke-Ui 'move:Down'
    $next = Get-SettingsScroll $state
    Assert-Ui ($state.selected -eq $down -and $next.selectedVisible -and $next.offset -gt $wheel.offset -and $next.offset -lt $wheel.offset + 155) 'Down moves one row and scrolls only enough to reveal it'
    $up = @($state.screens.selectables | Where-Object name -EQ $state.selected)[0].up
    $state = Invoke-Ui 'move:Up'
    Assert-Ui ($state.selected -eq $up) 'Up moves back by one row'
    $null = Invoke-Ui 'settings-pointer:content-drag'
    $afterDrag = Get-SettingsScroll (Invoke-Ui 'status')
    Assert-Ui ([Math]::Abs($next.offset - $afterDrag.offset) -lt 1) 'Dragging the list itself does not scroll'
    $null = Invoke-Ui 'settings-pointer:track-press'
    $thumb = Get-SettingsScroll (Invoke-Ui 'settings-pointer:thumb-drag')
    Assert-Ui ($thumb.normalizedY -lt 0.05 -and $thumb.offset -gt $next.offset + $next.height) 'Dragging the scrollbar thumb reaches the bottom'
    $null = Invoke-Ui 'select:AuthorGithubButton'
    $state = Capture-Ui '05-settings-bottom' 'SilkConnectSettingsMenuScreen'
    $final = Get-SettingsScroll $state
    Assert-Ui ($final.selectedInContent -and $final.selectedVisible -and $final.normalizedY -lt 0.1) 'Final row is fully visible after dragging to the bottom'
    $null = Invoke-Ui 'move:Down'
    $state = Invoke-Ui 'move:Down'
    Assert-Ui ($state.selected -eq 'BackButton' -and (Get-SettingsScroll $state).normalizedY -lt 0.05) 'Settings footer does not wrap to the top'
    $null = Invoke-Ui 'cancel'
    $null = Wait-Ui 'SilkConnectLanMenuScreen'
    Submit-Ui 'BackButton'
    $state = Wait-Ui
    Assert-Ui ($state.menuState -eq 'MAIN_MENU') 'LAN Back returns to main menu'
    Start-Sleep -Seconds 2

    $null = Invoke-Ui 'options-open'
    Start-Sleep -Seconds 2
    Submit-Ui 'SilkConnectOptionsButton'
    $null = Capture-Ui '06-options-settings' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'cancel'
    $state = Wait-Ui
    Assert-Ui ($state.menuState -eq 'OPTIONS_MENU') 'Settings Cancel returns to native Options'
    $null = Invoke-Ui 'options-close'
    Start-Sleep -Seconds 2

    $null = Invoke-Ui 'settings-open'
    $null = Wait-Ui 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'language:En'
    $null = Capture-Ui '07-settings-en' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'language:Ja'
    $null = Capture-Ui '08-settings-ja' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'language:Auto'
    $null = Invoke-Ui 'settings-close'
    $null = Invoke-Ui 'settings-open'
    $null = Invoke-Ui 'settings-close'
    $null = Invoke-Ui 'settings-open'
    $null = Capture-Ui '09-rapid-reopen' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'settings-close'
    $null = Wait-Ui
    Start-Sleep -Seconds 2

    $null = Invoke-Ui 'host-open'
    $null = Capture-Ui '10-host-prompt' 'SilkConnectSettingsMenuScreen'
    $null = Invoke-Ui 'cancel'
    $state = Wait-Ui
    Assert-Ui (!$state.settingsOpen) 'Host Cancel closes the configuration prompt'

    Assert-Ui ([bool](Select-String -LiteralPath $runData.liveBepInExLog -Pattern '\[steam\] installed')) 'Steam hooks install without starting native Steam in isolation'
    $bad = @(Select-String -LiteralPath $runData.liveBepInExLog -Pattern 'native-menu\..*Failed|NullReferenceException|CancelAction not implemented|IndexOutOfRangeException')
    Assert-Ui ($bad.Count -eq 0) 'No native menu initialization, cancel or runtime exceptions'
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.ToString()
    throw
} finally {
    try { if ($owned.Count) { Stop-RoomTestClients $owned } }
    finally {
        $report.checks = @($checks.ToArray())
        if ($runData -and (Test-Path -LiteralPath $runData.archivedBepInExLog)) {
            Copy-Item -LiteralPath $runData.archivedBepInExLog -Destination (Join-Path $outDir 'BepInEx.log')
        }
        $report | ConvertTo-Json -Depth 45 | Set-Content -LiteralPath (Join-Path $outDir 'report.json') -Encoding UTF8
        Write-Host "Native UI: $($report.status), $($checks.Count) checks. Report: $(Join-Path $outDir 'report.json')"
    }
}
