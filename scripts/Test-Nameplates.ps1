[CmdletBinding()]
param([string]$Profile = 'lace-current-a', [switch]$UsePrebuilt, [string]$GamePath = $env:SILKSONG_PATH)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
if (!$UsePrebuilt) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP -GamePath $GamePath | Out-Host }
$identity = Get-CandidateIdentity (Get-RepoRoot) $GamePath
$owned = [Collections.Generic.List[string]]::new()
try {
    & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $Profile -RuntimeSlot Host -GamePath $GamePath -Configuration Release -RoomTest -PrebuiltPluginSha256 $identity.pluginSha256 -PrebuiltHarnessSha256 $identity.testHarnessSha256 | Out-Host
    $owned.Add($Profile)
    $run = Get-RoomTestRun $Profile $identity.pluginSha256 $identity.testHarnessSha256
    $null = Wait-RoomTestStatus $Profile { param($s) $s.menuReady -and $s.scene -eq 'Menu_Title' } 'Nameplate preview title'
    $result = (Invoke-RoomRpc $run.Data 'legacy' @{target='@native-ui'; argument='nameplates'} 20).data
    $result | ConvertTo-Json -Depth 8 | Tee-Object -FilePath (Join-Path (Split-Path -Parent $run.File) 'names.json') | Out-Host
    if (!$result.unchanged -or !$result.reuse -or $result.rows.Count -ne 5 -or @($result.rows | Where-Object { !$_.ok }).Count -or !(Test-Path -LiteralPath $result.path)) {
        throw 'Nameplate render, glyph materials, reuse or font isolation failed'
    }
} finally { if ($owned.Count) { Stop-RoomTestClients $owned } }
