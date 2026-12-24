# Provenance: Adapted from HollowConnect v0.3.3 (scripts/Install.ps1, GPL-3.0-only)
# for Hollow Knight: Silksong with BepInEx 5.4.22.0 auto-install, version validation,
# force-replace backup/rollback, and in-place payload updates.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [string]$GamePath,
    [switch]$ForceReplaceBepInEx,
    [switch]$StrictGameVersion
)

$ErrorActionPreference = 'Stop'
$package = $PSScriptRoot
. (Join-Path $PSScriptRoot 'GamePath.ps1')

$game = Resolve-SilksongDirectory $GamePath
Assert-SilksongStopped $game

$manifestPath = Join-Path $package 'manifest.json'
if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw 'Package manifest.json is missing. Extract the full archive before running the installer.'
}
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$displayVersion = if ($manifest.displayVersion) { [string]$manifest.displayVersion } else { [string]$manifest.version }
$expectedBepInExVersion = if ($manifest.bepinexVersion) { [string]$manifest.bepinexVersion } else { '5.4.22.0' }
$bepinexArchive = if ($manifest.bepinexArchive) { [string]$manifest.bepinexArchive } else { 'BepInEx_x64_5.4.22.0.zip' }
if ($bepinexArchive -notmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]*\.zip$') {
    throw 'Invalid BepInEx archive filename in manifest.json.'
}

$bepZipPath = Join-Path (Join-Path $package 'dependencies') $bepinexArchive
if (!(Test-Path -LiteralPath $bepZipPath -PathType Leaf)) {
    throw "Missing bundled BepInEx archive: dependencies\$bepinexArchive"
}
if ((Get-Sha256Hex $bepZipPath) -cne [string]$manifest.bepinexZipSha256) {
    throw "BepInEx archive checksum mismatch: $bepinexArchive"
}

if (!$manifest.files -or @($manifest.files).Count -lt 1) {
    throw 'Manifest contains no payload files.'
}
foreach ($entry in $manifest.files) {
    $rel = [string]$entry.path
    if ($rel -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $rel.Contains('..')) {
        throw "Invalid payload path in manifest.json: $rel"
    }
    $srcFile = Join-Path (Join-Path $package 'payload') ($rel.Replace('/', '\'))
    if (!(Test-Path -LiteralPath $srcFile -PathType Leaf)) {
        throw "Missing package payload file: $rel"
    }
    if ((Get-Sha256Hex $srcFile) -cne [string]$entry.sha256) {
        throw "Payload checksum mismatch: $rel"
    }
}

$assemblyPath = Join-Path $game 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
$assemblyHash = Get-Sha256Hex $assemblyPath
$targetGameVersion = if ($manifest.gameVersion) { [string]$manifest.gameVersion } else { '1.1.33502' }
$targetSteamBuild = if ($manifest.steamBuild) { [string]$manifest.steamBuild } else { '27590378' }
if ($manifest.gameAssemblySha256 -and ($assemblyHash -cne [string]$manifest.gameAssemblySha256)) {
    if ($StrictGameVersion) {
        throw "Unsupported game assembly ($assemblyHash). This package targets Silksong $targetGameVersion (Steam build $targetSteamBuild)."
    }
    Write-Output "[GAME_VERSION_WARNING] Assembly-CSharp.dll ($assemblyHash) differs from verified Silksong $targetGameVersion (build $targetSteamBuild). Continuing because BepInEx does not overwrite game assemblies."
} else {
    Write-Output "Verified target game assembly: Silksong $targetGameVersion (Steam build $targetSteamBuild)."
}

# Inspect existing BepInEx state before modifying anything or creating backups.
$bepStatus = Get-BepInExStatus -Path $game -ExpectedVersion $expectedBepInExVersion
$bepinexAction = 'preserved'
if ($bepStatus.Status -eq 'None') {
    $bepinexAction = 'installed'
    Write-Output "No BepInEx installation detected; bundled BepInEx $expectedBepInExVersion will be installed automatically."
} elseif ($bepStatus.Status -eq 'Matching') {
    $bepinexAction = 'preserved'
    Write-Output "Matching BepInEx $expectedBepInExVersion detected; existing BepInEx and third-party mods will be preserved."
} else {
    $modSample = if ($bepStatus.OtherModCount -gt 0) {
        ($bepStatus.OtherMods | Select-Object -First 8) -join ', '
    } else {
        'none'
    }
    if (!$ForceReplaceBepInEx) {
        $safeSample = $modSample.Replace(';', ',').Replace("`r", ' ').Replace("`n", ' ')
        $header = "[BEPINEX_VERSION_MISMATCH] detected=$($bepStatus.DetectedVersion); expected=$expectedBepInExVersion; reason=$($bepStatus.Reason); otherMods=$($bepStatus.OtherModCount); modList=$safeSample"
        $detail = $header + "`r`n" +
            "Incompatible BepInEx detected in '$game' (detected: '$($bepStatus.DetectedVersion)', reason: $($bepStatus.Reason), required: $expectedBepInExVersion).`r`n" +
            "Existing other mod entries under BepInEx: $($bepStatus.OtherModCount) ($modSample).`r`n" +
            "WARNING: Force-continuing (-ForceReplaceBepInEx) will forcibly delete the existing BepInEx directory and ALL mods installed under it, then install a clean BepInEx $expectedBepInExVersion (backed up under .SilkConnectBackups)."
        throw $detail
    }
    $bepinexAction = 'replaced'
    Write-Output "Force-replacing incompatible BepInEx ($($bepStatus.DetectedVersion), reason: $($bepStatus.Reason)) with BepInEx $expectedBepInExVersion."
}

# Check existing uninstall baseline pointer (if already installed by SilkConnect).
$backupRoot = Join-Path $game '.SilkConnectBackups'
$pointerPath = Join-Path $backupRoot 'latest.txt'
$originalBackup = $null
if (Test-Path -LiteralPath $pointerPath -PathType Leaf) {
    $originalBackup = (Get-Content -LiteralPath $pointerPath -Raw -Encoding UTF8).Trim()
    if (!(Test-Path -LiteralPath $originalBackup -PathType Container)) {
        throw 'The original installation backup referenced by .SilkConnectBackups\latest.txt is missing. Restore or repair backups before updating.'
    }
    $originalBackup = (Resolve-Path -LiteralPath $originalBackup).ProviderPath
    $backupRootFull = (Resolve-Path -LiteralPath $backupRoot).ProviderPath.TrimEnd('\') + '\'
    if (!$originalBackup.StartsWith($backupRootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The backup pointer is outside this game directory.'
    }
    $originalRecordPath = Join-Path $originalBackup 'install-record.json'
    if (!(Test-Path -LiteralPath $originalRecordPath -PathType Leaf)) {
        throw 'The original installation backup is missing install-record.json.'
    }
    $originalRecord = Get-Content -LiteralPath $originalRecordPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($originalRecord.game -ine $game) {
        throw 'The original backup belongs to another game directory.'
    }
}

# Validate reparse points before touching game directory.
$bepRootCandidates = @('BepInEx', 'winhttp.dll', 'doorstop_config.ini', 'changelog.txt', '.doorstop_version')
foreach ($itemName in $bepRootCandidates) {
    $full = Join-Path $game $itemName
    if (Test-ReparsePoint $full) {
        throw "Refusing to modify linked BepInEx path (reparse point): $full"
    }
}
$pluginsDir = Join-Path $game 'BepInEx\plugins'
if (Test-ReparsePoint $pluginsDir) {
    throw "Refusing to modify linked plugins directory (reparse point): $pluginsDir"
}

# Create unique timestamped backup directory.
[void][IO.Directory]::CreateDirectory($backupRoot)
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$backup = Join-Path $backupRoot $stamp
$suffix = 1
while (Test-Path -LiteralPath $backup) {
    $backup = Join-Path $backupRoot ($stamp + '-' + $suffix)
    $suffix++
}
[void][IO.Directory]::CreateDirectory($backup)

# Back up Silksong saves recursively (allows test override via env var so real user saves are never touched in tests).
$savePath = if ($env:SILKCONNECT_INSTALLER_SAVE_DIR) {
    $env:SILKCONNECT_INSTALLER_SAVE_DIR
} else {
    Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow\Team Cherry\Hollow Knight Silksong'
}
if (Test-Path -LiteralPath $savePath -PathType Container) {
    Copy-Tree -SourceDir $savePath -DestDir (Join-Path $backup 'saves') -ExcludeFileNames @('Player.log', 'Player-prev.log')
}

$bepStage = Join-Path $backup 'bepinex-stage'
$replacedDir = Join-Path $backup 'replaced-bepinex'
$origPluginsDir = Join-Path $backup 'original-plugins'
$movedReplacedItems = New-Object 'System.Collections.Generic.List[string]'
$createdBepRootItems = New-Object 'System.Collections.Generic.List[string]'
$writtenPayloadRecords = New-Object 'System.Collections.Generic.List[object]'
$movedLooseFiles = New-Object 'System.Collections.Generic.List[string]'
$phase = 'Prepare installation'

try {
    if ($bepinexAction -eq 'installed' -or $bepinexAction -eq 'replaced') {
        $phase = 'Extract bundled BepInEx archive'
        Expand-ZipSafe -ZipPath $bepZipPath -DestinationDir $bepStage
        $stageItems = @(Get-ChildItem -LiteralPath $bepStage)
        if ($stageItems.Count -eq 0) { throw 'Bundled BepInEx archive extracted no files.' }
    }

    if ($bepinexAction -eq 'replaced') {
        $phase = 'Back up and remove incompatible BepInEx'
        [void][IO.Directory]::CreateDirectory($replacedDir)
        foreach ($itemName in $bepRootCandidates) {
            $src = Join-Path $game $itemName
            if (Test-Path -LiteralPath $src) {
                Move-Item -LiteralPath $src -Destination (Join-Path $replacedDir $itemName)
                $movedReplacedItems.Add($itemName)
            }
        }
    }

    if ($bepinexAction -eq 'installed' -or $bepinexAction -eq 'replaced') {
        $phase = 'Install BepInEx ' + $expectedBepInExVersion
        foreach ($item in @(Get-ChildItem -LiteralPath $bepStage)) {
            $dst = Join-Path $game $item.Name
            $createdBepRootItems.Add($item.Name)
            if ($item.PSIsContainer) {
                Copy-Tree -SourceDir $item.FullName -DestDir $dst
            } else {
                [IO.File]::Copy($item.FullName, $dst, $true)
            }
        }
    }

    if ($bepinexAction -eq 'preserved') {
        $phase = 'Back up existing SilkConnect/SSMP files'
        [void][IO.Directory]::CreateDirectory($pluginsDir)
        # Move any loose duplicate SSMP DLLs out of BepInEx\plugins\ root so BepInEx never double-loads SSMP.
        foreach ($looseName in @('SSMP.dll', 'BouncyCastle.Cryptography.dll')) {
            $loosePath = Join-Path $pluginsDir $looseName
            if (Test-Path -LiteralPath $loosePath -PathType Leaf) {
                $looseBackupDir = Join-Path $origPluginsDir 'loose'
                [void][IO.Directory]::CreateDirectory($looseBackupDir)
                Move-Item -LiteralPath $loosePath -Destination (Join-Path $looseBackupDir $looseName)
                $movedLooseFiles.Add($looseName)
            }
        }
        foreach ($entry in $manifest.files) {
            $relWin = ([string]$entry.path).Replace('/', '\')
            $dst = Join-Path $game $relWin
            $existingItem = Get-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
            if ($existingItem) {
                if ($existingItem.PSIsContainer -or (($existingItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
                    throw "Package file conflicts with an existing directory or link: $dst"
                }
                $bakFile = Join-Path $origPluginsDir $relWin
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $bakFile))
                [IO.File]::Copy($dst, $bakFile, $true)
            }
        }
    }

    $phase = 'Install SilkConnect payload'
    [void][IO.Directory]::CreateDirectory($pluginsDir)
    foreach ($entry in $manifest.files) {
        $rel = [string]$entry.path
        $relWin = $rel.Replace('/', '\')
        $src = Join-Path (Join-Path $package 'payload') $relWin
        $dst = Join-Path $game $relWin
        $dstParent = Split-Path -Parent $dst
        $existed = Test-Path -LiteralPath $dst -PathType Leaf
        [void][IO.Directory]::CreateDirectory($dstParent)
        $writtenPayloadRecords.Add([pscustomobject]@{
            path            = $rel
            existed         = $existed
            installedSha256 = [string]$entry.sha256
        })
        [IO.File]::Copy($src, $dst, $true)
    }

    $phase = 'Verify installed files and BepInEx status'
    foreach ($entry in $manifest.files) {
        $rel = [string]$entry.path
        $dst = Join-Path $game ($rel.Replace('/', '\'))
        if (!(Test-Path -LiteralPath $dst -PathType Leaf)) {
            throw "Installed payload missing after copy: $rel"
        }
        $actualHash = Get-Sha256Hex $dst
        if ($actualHash -cne [string]$entry.sha256) {
            throw "Installed payload checksum mismatch for $rel (actual: $actualHash, expected: $($entry.sha256))."
        }
    }
    $postStatus = Get-BepInExStatus -Path $game -ExpectedVersion $expectedBepInExVersion
    if ($postStatus.Status -ne 'Matching') {
        throw "Post-install BepInEx verification failed (status=$($postStatus.Status), detected=$($postStatus.DetectedVersion), reason=$($postStatus.Reason))."
    }

    $phase = 'Write installation record'
    $record = [pscustomobject]@{
        schemaVersion    = 1
        game             = $game
        version          = [string]$manifest.version
        displayVersion   = $displayVersion
        bepinexVersion   = $expectedBepInExVersion
        bepinexAction    = $bepinexAction
        bepinexRootItems = $createdBepRootItems.ToArray()
        replacedItems    = $movedReplacedItems.ToArray()
        installedFiles   = $writtenPayloadRecords.ToArray()
        movedLooseFiles  = $movedLooseFiles.ToArray()
        originalBackup   = $originalBackup
        installedUtc     = [DateTime]::UtcNow.ToString('o')
    }
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $backup 'install-record.json') -Encoding UTF8
    if (!$originalBackup) {
        Set-Content -LiteralPath $pointerPath -Value $backup -Encoding UTF8
    }
    if (Test-Path -LiteralPath $bepStage) {
        Remove-Item -LiteralPath $bepStage -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Output "Installed SilkConnect $displayVersion (BepInEx $expectedBepInExVersion action: $bepinexAction). Backup: $backup"
    if ($originalBackup) {
        Write-Output "Original uninstall baseline retained: $originalBackup"
    }
} catch {
    $installError = $_
    $rollbackErrors = New-Object 'System.Collections.Generic.List[string]'

    if ($bepinexAction -eq 'installed' -or $bepinexAction -eq 'replaced') {
        $failedDir = Join-Path $backup 'failed-install'
        foreach ($itemName in $createdBepRootItems) {
            $dst = Join-Path $game $itemName
            if (Test-Path -LiteralPath $dst) {
                try {
                    [void][IO.Directory]::CreateDirectory($failedDir)
                    Move-Item -LiteralPath $dst -Destination (Join-Path $failedDir $itemName)
                } catch {
                    $rollbackErrors.Add("Remove partial $itemName : $($_.Exception.Message)")
                }
            }
        }
        if ($bepinexAction -eq 'replaced') {
            foreach ($itemName in $movedReplacedItems) {
                $srcBak = Join-Path $replacedDir $itemName
                $dst = Join-Path $game $itemName
                if (Test-Path -LiteralPath $srcBak) {
                    try {
                        if (Test-Path -LiteralPath $dst) {
                            throw "Target still occupied by partial file; original remains in $srcBak"
                        }
                        Move-Item -LiteralPath $srcBak -Destination $dst
                    } catch {
                        $rollbackErrors.Add("Restore original $itemName : $($_.Exception.Message)")
                    }
                }
            }
        }
    } else {
        # Roll back preserved-mode payload writes.
        for ($i = $writtenPayloadRecords.Count - 1; $i -ge 0; $i--) {
            $rec = $writtenPayloadRecords[$i]
            $relWin = ([string]$rec.path).Replace('/', '\')
            $dst = Join-Path $game $relWin
            $bak = Join-Path $origPluginsDir $relWin
            try {
                if ($rec.existed -and (Test-Path -LiteralPath $bak -PathType Leaf)) {
                    if (!(Test-Path -LiteralPath $dst -PathType Leaf) -or (Get-Sha256Hex $dst) -cne (Get-Sha256Hex $bak)) {
                        [IO.File]::Copy($bak, $dst, $true)
                    }
                } elseif (!$rec.existed -and (Test-Path -LiteralPath $dst -PathType Leaf)) {
                    Remove-Item -LiteralPath $dst -Force
                }
            } catch {
                $rollbackErrors.Add("Restore $($rec.path) : $($_.Exception.Message)")
            }
        }
        foreach ($looseName in $movedLooseFiles) {
            $srcBak = Join-Path (Join-Path $origPluginsDir 'loose') $looseName
            $dst = Join-Path $pluginsDir $looseName
            if (Test-Path -LiteralPath $srcBak -PathType Leaf) {
                try {
                    Move-Item -LiteralPath $srcBak -Destination $dst -Force
                } catch {
                    $rollbackErrors.Add("Restore loose $looseName : $($_.Exception.Message)")
                }
            }
        }
    }

    if (Test-Path -LiteralPath $bepStage) {
        try { Remove-Item -LiteralPath $bepStage -Recurse -Force } catch { }
    }

    $recoveryMessage = "Installation failed: [$phase] $($installError.Exception.Message)`r`nBackup: $backup"
    if ($rollbackErrors.Count -gt 0) {
        $recoveryMessage += "`r`nRecovery incomplete; close any program holding game files before restoring from backup:`r`n" + ($rollbackErrors -join "`r`n")
    } else {
        $recoveryMessage += "`r`nPre-install files restored."
    }
    try {
        [IO.File]::WriteAllText((Join-Path $backup 'install-failure.txt'), $recoveryMessage, (New-Object Text.UTF8Encoding $true))
    } catch {
        $recoveryMessage += "`r`nCould not save recovery report: $($_.Exception.Message)"
    }
    throw $recoveryMessage
}
