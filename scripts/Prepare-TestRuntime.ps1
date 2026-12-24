[CmdletBinding()]
param(
    [string]$Source = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong',
    [string]$RuntimeRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'test-runtime'),
    [switch]$RefreshGameData,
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
# Replace the entire Data directory as one unit. Never overwrite a hard link in place:
# that could change the Steam installation too. Keep profile identity and BepInEx intact.
function Update-SlotGameData([string]$SlotName, [string]$SlotPath) {
    $dataName = 'Hollow Knight Silksong_Data'
    $current = Join-Path $SlotPath $dataName
    $lease = [IO.File]::Open((Join-Path $runtimeRoot "$SlotName.lock"), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        foreach ($path in @($runtimeRoot, $SlotPath, $current)) {
            if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing linked runtime path: $path" }
        }
        if ((Get-Content -LiteralPath (Join-Path $SlotPath '.silkconnect-test-slot') -Raw).Trim() -ne $SlotName) { throw "Wrong slot marker: $SlotPath" }
        $exe = Join-Path $SlotPath 'Hollow Knight Silksong.exe'
        if (Get-Process -Name 'Hollow Knight Silksong' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) { throw "Slot is running: $SlotPath" }
        $target = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw | ConvertFrom-Json
        foreach ($entry in $target.expectedHashes.PSObject.Properties) {
            if ((Get-FileHash -LiteralPath (Join-Path $source $entry.Name)).Hash -ne $entry.Value) { throw "Unsupported Steam build: $($entry.Name)" }
        }
        if ((Get-FileHash -LiteralPath (Join-Path $SlotPath 'UnityPlayer.dll')).Hash -ne $target.expectedHashes.'UnityPlayer.dll') {
            throw 'UnityPlayer changed. Prepare a fresh runtime slot instead of refreshing only game data.'
        }
        $id = [guid]::NewGuid().ToString('N')
        $next = Join-Path $SlotPath ".data-next-$id"
        $previous = Join-Path $SlotPath ".data-previous-$id"
        $copyArgs = @((Join-Path $source $dataName), $next, '/E', '/XJ', '/XD', $streaming, '/XF', 'steam_api64.dll', '/R:0', '/W:0', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
        & robocopy @copyArgs | Out-Null
        if ($LASTEXITCODE -gt 7) { throw "Data copy failed for $SlotName (exit $LASTEXITCODE)." }
        Add-HardLinkTree $streaming (Join-Path $next 'StreamingAssets')
        $boot = Join-Path $next 'boot.config'
        [IO.File]::WriteAllText($boot, ([IO.File]::ReadAllText($boot) -replace '(?m)^single-instance=\r?\n', ''))
        $marker = Join-Path $SlotPath '.silkconnect-profile'
        if (Test-Path -LiteralPath $marker) {
            $company = (Get-Content -LiteralPath $marker -Raw).Trim()
            if ($company -cnotmatch '^SC[0-9a-f]{9}$') { throw "Invalid profile marker: $marker" }
            $settings = Join-Path $next 'globalgamemanagers'
            $bytes = [IO.File]::ReadAllBytes($settings)
            $offset = [Text.Encoding]::ASCII.GetString($bytes).IndexOf('Team Cherry', [StringComparison]::Ordinal)
            if ($offset -lt 4 -or [BitConverter]::ToInt32($bytes, $offset - 4) -ne $company.Length) { throw 'Unrecognized PlayerSettings.' }
            [Array]::Copy([Text.Encoding]::ASCII.GetBytes($company), 0, $bytes, $offset, $company.Length)
            [IO.File]::WriteAllBytes($settings, $bytes)
        }
        [IO.Directory]::Move($current, $previous)
        try { [IO.Directory]::Move($next, $current) }
        catch { [IO.Directory]::Move($previous, $current); throw }
        Write-Output "Refreshed $SlotName to $($target.gameVersion). Previous data: $previous"
    } finally { $lease.Dispose() }
}
foreach ($slot in $Slots) {
    $dest = Join-Path $runtimeRoot $slot
    if (Test-Path -LiteralPath $dest) {
        if (!(Test-Path -LiteralPath (Join-Path $dest '.silkconnect-test-slot') -PathType Leaf)) { throw "Refusing to reuse an unmarked existing directory: $dest" }
        if ($RefreshGameData) { Update-SlotGameData $slot $dest }
        else { Write-Output "Keeping existing runtime slot: $dest" }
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
