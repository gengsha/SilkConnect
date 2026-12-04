[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile,
    [Parameter(Mandatory)][ValidatePattern('^[^@"\p{Cc}][^"\p{Cc}]{0,159}$')][string]$Scene,
    [Parameter(Mandatory)][ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$Gate,
    [Parameter(Mandatory)][ValidateRange(1, 4)][int]$Slot,
    [ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$FromScene,
    [ValidateRange(0, 30)][int]$SettleSeconds = 0,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$StateFile,
    [switch]$ProbeAbilities,
    [switch]$NewGame,
    [switch]$Native
)

$ErrorActionPreference = 'Stop'
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$command = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
& $start -Profile $Profile -Configuration Release -Silent -QuickWarp:(!$Native) -DebugMod:([bool]$StateFile) | Out-Host
$testError = $null

try {
    if ($NewGame) {
        & $command -Profile $Profile -NewGame -Slot $Slot | Out-Host
        & $command -Profile $Profile -Save | Out-Host
    } else {
        & $command -Profile $Profile -Load -Slot $Slot | Out-Host
    }

    if ($StateFile) { & $command -Profile $Profile -Slot $Slot -StateFile $StateFile | Out-Host }

    $warp = @{ Profile = $Profile; Slot = $Slot; Scene = $Scene; Gate = $Gate }
    if ($FromScene) { $warp.FromScene = $FromScene }
    & $command @warp | Out-Host
    if ($SettleSeconds) { Start-Sleep -Seconds $SettleSeconds }
    if ($StateFile) { & $command -Profile $Profile -Slot $Slot -VerifyState | Out-Host }
    $image = & $command -Profile $Profile -Screenshot
    if ($ProbeAbilities) { & $command -Profile $Profile -Slot $Slot -ProbeAbilities | Out-Host }
} catch {
    $testError = $_
    throw
} finally {
    try {
        & $command -Profile $Profile -Quit | Out-Host
    } catch {
        if (!$testError) { throw }
        Write-Warning "Could not close the test profile. $($_.Exception.Message)"
    }
}
Write-Output $image
