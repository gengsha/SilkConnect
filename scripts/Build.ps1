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
$project = if ($NoHarness) {
    Join-Path $PSScriptRoot '..\src\SilkConnect\SilkConnect.csproj'
} else {
    Join-Path $PSScriptRoot '..\src\SilkConnect.TestHarness\SilkConnect.TestHarness.csproj'
}
$buildArguments = @('build', $project, '-c', $Configuration, "-p:SilksongPath=$GamePath")
if ($WithSSMP) {
    $ssmp = & (Join-Path $PSScriptRoot 'Get-SSMP.ps1')
    $buildArguments += "-p:SsmpPath=$ssmp"
}
& (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'dotnet' -Arguments $buildArguments
