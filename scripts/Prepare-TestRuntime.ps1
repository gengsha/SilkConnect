[CmdletBinding()]
param(
    [string]$Source = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong',
    [string]$RuntimeRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'test-runtime'),
    [ValidateSet('Host', 'Guest', 'ThirdClient')][string[]]$Slots = @('Host', 'Guest', 'ThirdClient')
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $Source).Path
$streaming = Join-Path $source 'Hollow Knight Silksong_Data\StreamingAssets'
if (!(Test-Path -LiteralPath $streaming -PathType Container)) { throw "Missing StreamingAssets: $streaming" }
$runtimeRoot = [IO.Path]::GetFullPath($RuntimeRoot)
New-Item -ItemType Directory -Path $runtimeRoot -Force | Out-Null
if (-not ('SilkConnectNativeLink' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SilkConnectNativeLink {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
"@
}
function Add-HardLinkTree([string]$SourceDir, [string]$DestDir) {
    $sourcePrefix = $SourceDir.TrimEnd('\').Length + 1
    New-Item -ItemType Directory -Path $DestDir -Force | Out-Null
    foreach ($dir in Get-ChildItem -LiteralPath $SourceDir -Recurse -Directory -Force) {
        New-Item -ItemType Directory -Path (Join-Path $DestDir $dir.FullName.Substring($sourcePrefix)) -Force | Out-Null
    }
    foreach ($file in Get-ChildItem -LiteralPath $SourceDir -Recurse -File -Force) {
        $dest = Join-Path $DestDir $file.FullName.Substring($sourcePrefix)
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        if (![SilkConnectNativeLink]::CreateHardLinkW('\\?\' + $dest, '\\?\' + $file.FullName, [IntPtr]::Zero)) {
            $errorCode = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "CreateHardLinkW failed for $($file.FullName) (Win32 error $errorCode)."
        }
    }
}
foreach ($slot in $Slots) {
    $dest = Join-Path $runtimeRoot $slot
    if (Test-Path -LiteralPath $dest) {
        if (!(Test-Path -LiteralPath (Join-Path $dest '.silkconnect-test-slot') -PathType Leaf)) { throw "Refusing to reuse an unmarked existing directory: $dest" }
        Write-Output "Keeping existing runtime slot: $dest"
        continue
    }
    $stage = Join-Path $runtimeRoot ('.staging-' + $slot + '-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    try {
        $copyArgs = @($source, $stage, '/E', '/XJ', '/XD', (Join-Path $source '.SilkConnectBackups'), $streaming, (Join-Path $source 'BepInEx\plugins'), (Join-Path $source 'BepInEx\config'), (Join-Path $source 'BepInEx\cache'), '/XF', 'steam_api64.dll', 'LogOutput.log', '*.log', '*.tmp', '/R:0', '/W:0', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
        & robocopy @copyArgs | Out-Null
        if ($LASTEXITCODE -gt 7) { throw "robocopy failed for $slot (exit $LASTEXITCODE)." }
        Add-HardLinkTree $streaming (Join-Path $stage 'Hollow Knight Silksong_Data\StreamingAssets')
        $boot = Join-Path $stage 'Hollow Knight Silksong_Data\boot.config'
        $bootText = [IO.File]::ReadAllText($boot)
        $bootText = $bootText -replace '(?m)^single-instance=\r?\n', ''
        [IO.File]::WriteAllText($boot, $bootText)
        New-Item -ItemType Directory -Path (Join-Path $stage 'BepInEx') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $stage '.silkconnect-test-slot') -Value $slot -Encoding ASCII
        Move-Item -LiteralPath $stage -Destination $dest
        Write-Output "Created runtime slot $slot."
    } catch {
        if (Test-Path -LiteralPath $stage) { [IO.Directory]::Delete($stage, $true) }
        throw
    }
}
