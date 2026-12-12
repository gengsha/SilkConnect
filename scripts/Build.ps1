param(
    [string]$GamePath = $env:SILKSONG_PATH,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$WithSSMP,
    [switch]$NoHarness,
    [switch]$Installer
)

$ErrorActionPreference = 'Stop'
if ($Installer) {
    $installerProject = Join-Path $PSScriptRoot '..\src\SilkConnect.Installer\SilkConnect.Installer.csproj'
    & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'dotnet' -Arguments @('build', $installerProject, '-c', $Configuration, '--nologo')
    return
}
if (-not $GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
if ($env:SILKCONNECT_SKIP_BUILD -match '^(?i:true|1|yes)$') {
    $repo = Split-Path -Parent $PSScriptRoot
    $required = @(Join-Path $repo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll")
    if (-not $NoHarness) { $required += Join-Path $repo "src\SilkConnect.TestHarness\bin\$Configuration\netstandard2.1\SilkConnect.TestHarness.dll" }
    $missing = @($required | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })
    if ($missing.Count) { throw "-SkipBuild requested but prebuilt outputs are missing: $($missing -join ', ')" }
    Write-Output "BUILD_SKIPPED: using existing $Configuration outputs."
    return
}

$project = if ($NoHarness) {
    Join-Path $PSScriptRoot '..\src\SilkConnect\SilkConnect.csproj'
} else {
    Join-Path $PSScriptRoot '..\src\SilkConnect.TestHarness\SilkConnect.TestHarness.csproj'
}
$buildArguments = @('build', $project, '-c', $Configuration, "-p:SilksongPath=$GamePath")
if ($WithSSMP) {
    $ssmp = & (Join-Path $PSScriptRoot 'Get-SSMP.ps1') -GamePath $GamePath
    $buildArguments += "-p:SsmpPath=$ssmp"
}
& (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'dotnet' -Arguments $buildArguments
