[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile = 'native-ui',
    [switch]$UsePrebuilt,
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
        $visible = @($state.screens | Where-Object { $_.groups[0].alpha -gt 0.01 })
        $ready = !$state.fading -and @($visible | Where-Object { $_.groups[0].alpha -lt 0.99 }).Count -eq 0
        if ($Screen) {
            $target = @($visible | Where-Object name -EQ $Screen)
            $ready = $ready -and $target.Count -eq 1 -and @($target[0].selectables | Where-Object name -EQ $state.selected).Count -gt 0
        }
        if ($ready) { return $state }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Native menu failed to settle: $Screen, selected=$($state.selected), fading=$($state.fading)"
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

try {
    $launch = & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $Profile -GamePath $GamePath -Configuration Release -RoomTest -PrebuiltPluginSha256 $identity.pluginSha256 -PrebuiltHarnessSha256 $identity.testHarnessSha256
    $owned.Add($Profile)
    $runData = (Get-RoomTestRun $Profile $identity.pluginSha256 $identity.testHarnessSha256).Data
    $report.run = $runData
    Start-Sleep -Seconds 3
    $null = Capture-Ui '01-main-menu'

    Submit-Ui 'StartMultiplayerButton'
    $null = Capture-Ui '02-lan-menu' 'SilkConnectLanMenuScreen'
    Submit-Ui 'LanJoinButton'
    $state = Wait-Ui 'SilkConnectLanMenuScreen'
    Assert-Ui (@($state.screens.labels | Where-Object { $_.name -eq 'LanFeedbackText' -and $_.text -match '玩家名|name' }).Count -gt 0) 'LAN validates empty username'
    $null = Invoke-Ui 'click:LanSettingsButton'
    $null = Capture-Ui '03-settings-zh' 'SilkConnectSettingsMenuScreen'

    $null = Invoke-Ui 'select:Setting_room.teammateStatus'
    $state = Invoke-Ui 'status'
    $before = @($state.screens.options | Where-Object name -EQ 'Setting_room.teammateStatus')[0].valueText
    $state = Invoke-Ui 'move:Right'
    $after = @($state.screens.options | Where-Object name -EQ 'Setting_room.teammateStatus')[0].valueText
    Assert-Ui ($before -ne $after) 'Native right-arrow changes a setting'
    $null = Invoke-Ui 'move:Left'

    $null = Invoke-Ui 'select:SkinManagerEntry'
    $null = Invoke-Ui 'click:SkinManagerEntry'
    $null = Capture-Ui '04-skins-menu' 'SilkConnectSkinsMenuScreen'
    $null = Invoke-Ui 'click:BackButton'
    $state = Wait-Ui 'SilkConnectSettingsMenuScreen'
    Assert-Ui ($state.settingsOpen) 'Skin Back preserves Settings open state'
    Assert-Ui ('SilkConnectSkinsMenuScreen' -notin $state.screens.name) 'Closed Skin Manager is inactive after mouse Back'
    $null = Invoke-Ui 'select:AuthorGithubButton'
    $state = Capture-Ui '05-settings-bottom' 'SilkConnectSettingsMenuScreen'
    Assert-Ui (@($state.scrolls | Where-Object { $_.selectedInContent -and $_.selectedVisible -and $_.normalizedY -lt 0.1 }).Count -eq 1) 'Keyboard focus scrolls the final row into view'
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
