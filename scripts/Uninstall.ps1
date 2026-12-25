# Provenance: Adapted from HollowConnect v0.3.3 (scripts/Uninstall.ps1, GPL-3.0-only)
# for Hollow Knight: Silksong and BepInEx 5.4.22.0.
# Restores pre-install BepInEx/plugin state while preserving current saves.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [string]$GamePath,
    [string]$BackupPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'GamePath.ps1')

$game = Resolve-SilksongDirectory $GamePath
Assert-SilksongStopped $game

$backupRoot = Join-Path $game '.SilkConnectBackups'
$pointerPath = Join-Path $backupRoot 'latest.txt'
$explicitBackup = $PSBoundParameters.ContainsKey('BackupPath') -and ![string]::IsNullOrWhiteSpace($BackupPath)

if (!$explicitBackup) {
    if (Test-Path -LiteralPath $pointerPath -PathType Leaf) {
        $BackupPath = (Get-Content -LiteralPath $pointerPath -Raw -Encoding UTF8).Trim()
    } else {
        # Fallback: support uninstalling a manually extracted SilkConnect/SSMP/CoopActions installation.
        $pluginsDir = Join-Path $game 'BepInEx\plugins'
        $scDll = Join-Path $pluginsDir 'SilkConnect.dll'
        $ssmpDir = Join-Path $pluginsDir 'SSMP'
        $coopDll = Join-Path $pluginsDir 'SilkConnect.CoopActions.dll'
        $hasSc = Test-Path -LiteralPath $scDll -PathType Leaf
        $hasSsmp = Test-Path -LiteralPath $ssmpDir -PathType Container
        $hasCoop = Test-Path -LiteralPath $coopDll -PathType Leaf
        if (!$hasSc -and !$hasSsmp -and !$hasCoop) {
            Write-Output "SilkConnect is not currently installed in '$game'. Nothing to uninstall."
            return
        }
        $manualArchive = Join-Path $backupRoot ('manual-uninstall-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
        [void][IO.Directory]::CreateDirectory($manualArchive)
        if ($hasSc) {
            Move-Item -LiteralPath $scDll -Destination (Join-Path $manualArchive 'SilkConnect.dll')
        }
        if ($hasSsmp) {
            Move-Item -LiteralPath $ssmpDir -Destination (Join-Path $manualArchive 'SSMP')
        }
        if ($hasCoop) {
            Move-Item -LiteralPath $coopDll -Destination (Join-Path $manualArchive 'SilkConnect.CoopActions.dll')
        }
        Write-Output "Removed manually installed SilkConnect/SSMP files (archived to $manualArchive). Existing BepInEx, other mods, and saves were preserved."
        return
    }
}

if (!(Test-Path -LiteralPath $BackupPath -PathType Container)) {
    throw "Backup directory not found: $BackupPath"
}
$BackupPath = (Resolve-Path -LiteralPath $BackupPath).ProviderPath
if (!$explicitBackup) {
    $backupRootFull = (Resolve-Path -LiteralPath $backupRoot).ProviderPath.TrimEnd('\') + '\'
    if (!$BackupPath.StartsWith($backupRootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The backup pointer is outside this game directory.'
    }
}

$recordPath = Join-Path $BackupPath 'install-record.json'
if (!(Test-Path -LiteralPath $recordPath -PathType Leaf)) {
    throw "Backup is missing install-record.json: $recordPath"
}
$record = Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($record.game -ine $game) {
    throw 'Backup belongs to another game directory.'
}

$archiveDir = Join-Path $BackupPath ('uninstall-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
[void][IO.Directory]::CreateDirectory($archiveDir)

$bepAction = [string]$record.bepinexAction
$bepRootCandidates = @('BepInEx', 'winhttp.dll', 'doorstop_config.ini', 'changelog.txt', '.doorstop_version')

if ($bepAction -eq 'installed' -or $bepAction -eq 'replaced') {
    $removedBepDir = Join-Path $archiveDir 'removed-bepinex'
    [void][IO.Directory]::CreateDirectory($removedBepDir)
    foreach ($itemName in $bepRootCandidates) {
        $current = Join-Path $game $itemName
        if (Test-Path -LiteralPath $current) {
            if (Test-ReparsePoint $current) {
                throw "Refusing to move linked BepInEx path (reparse point): $current"
            }
            Move-Item -LiteralPath $current -Destination (Join-Path $removedBepDir $itemName)
        }
    }

    if ($bepAction -eq 'replaced') {
        $replacedBackupDir = Join-Path $BackupPath 'replaced-bepinex'
        if (!(Test-Path -LiteralPath $replacedBackupDir -PathType Container)) {
            throw "Original replaced BepInEx backup directory is missing: $replacedBackupDir"
        }
        foreach ($item in @(Get-ChildItem -LiteralPath $replacedBackupDir)) {
            $dst = Join-Path $game $item.Name
            if ($item.PSIsContainer) {
                Copy-Tree -SourceDir $item.FullName -DestDir $dst
            } else {
                [IO.File]::Copy($item.FullName, $dst, $true)
            }
        }
        Write-Output "Restored original pre-install BepInEx and its mods from $replacedBackupDir."
    } else {
        Write-Output "Removed installer-managed BepInEx and SilkConnect files (archived to $removedBepDir)."
    }
} else {
    # preserved mode: remove only SilkConnect/SSMP files and restore any pre-existing ones.
    $removedPluginsDir = Join-Path $archiveDir 'removed-plugins'
    $origPluginsDir = Join-Path $BackupPath 'original-plugins'
    $pluginsDir = Join-Path $game 'BepInEx\plugins'
    $hadOriginalSsmp = $false

    $filesToProcess = New-Object 'System.Collections.Generic.List[object]'
    $seenRelPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in @($record.installedFiles)) {
        $p = [string]$file.path
        if ($seenRelPaths.Add($p)) { $filesToProcess.Add($file) }
    }
    foreach ($remRel in @($record.removedOptionalFiles)) {
        if ([string]::IsNullOrWhiteSpace($remRel)) { continue }
        $p = [string]$remRel
        if ($seenRelPaths.Add($p)) {
            $filesToProcess.Add([pscustomobject]@{ path = $p; existed = $true; optionalId = 'coop-actions-removed' })
        }
    }
    $optTrackPath = Join-Path $BackupPath 'managed-optional.json'
    if (Test-Path -LiteralPath $optTrackPath -PathType Leaf) {
        $optTracked = Get-Content -LiteralPath $optTrackPath -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($tf in @($optTracked.files)) {
            $p = [string]$tf.path
            if ($seenRelPaths.Add($p)) { $filesToProcess.Add($tf) }
        }
    }

    foreach ($file in $filesToProcess) {
        $rel = [string]$file.path
        if ($rel -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $rel.Contains('..')) {
            throw "Invalid file path in install-record.json: $rel"
        }
        if ($rel.StartsWith('BepInEx/plugins/SSMP/', [StringComparison]::OrdinalIgnoreCase) -and $file.existed) {
            $hadOriginalSsmp = $true
        }
        $relWin = $rel.Replace('/', '\')
        $current = Join-Path $game $relWin
        if (Test-Path -LiteralPath $current -PathType Leaf) {
            $archFile = Join-Path $removedPluginsDir $relWin
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $archFile))
            Move-Item -LiteralPath $current -Destination $archFile
        }
        if ($file.existed) {
            $origFile = Join-Path $origPluginsDir $relWin
            if (!(Test-Path -LiteralPath $origFile -PathType Leaf) -and ([string]$file.optionalId -eq 'coop-actions-duplicate')) {
                $origFile = Join-Path (Join-Path $origPluginsDir 'duplicates') $relWin
            }
            if (Test-Path -LiteralPath $origFile -PathType Leaf) {
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $current))
                [IO.File]::Copy($origFile, $current, $true)
            }
        }
    }

    foreach ($dupRel in @($record.movedDuplicateCoopFiles)) {
        if ([string]::IsNullOrWhiteSpace($dupRel)) { continue }
        $dupStr = [string]$dupRel
        if ($dupStr -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $dupStr.Contains('..')) {
            throw "Invalid duplicate file path in install-record.json: $dupStr"
        }
        $dupWin = $dupStr.Replace('/', '\')
        $origDup = Join-Path (Join-Path $origPluginsDir 'duplicates') $dupWin
        $dst = Join-Path $game $dupWin
        if (Test-Path -LiteralPath $origDup -PathType Leaf) {
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
            [IO.File]::Copy($origDup, $dst, $true)
        }
    }

    # Clean up SSMP folder if no original SSMP existed (archive runtime certs/configs if any).
    $ssmpDir = Join-Path $pluginsDir 'SSMP'
    if (!$hadOriginalSsmp -and (Test-Path -LiteralPath $ssmpDir -PathType Container)) {
        $remaining = @(Get-ChildItem -LiteralPath $ssmpDir -Force)
        if ($remaining.Count -eq 0) {
            Remove-Item -LiteralPath $ssmpDir -Force
        } else {
            $extraDst = Join-Path $removedPluginsDir 'BepInEx\plugins\SSMP-runtime'
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $extraDst))
            Move-Item -LiteralPath $ssmpDir -Destination $extraDst
        }
    }

    foreach ($looseName in @($record.movedLooseFiles)) {
        if ($looseName -notmatch '^[a-zA-Z0-9_.-]+$') { throw "Invalid loose filename in backup record: $looseName" }
        $origLoose = Join-Path (Join-Path $origPluginsDir 'loose') $looseName
        if (Test-Path -LiteralPath $origLoose -PathType Leaf) {
            [void][IO.Directory]::CreateDirectory($pluginsDir)
            [IO.File]::Copy($origLoose, (Join-Path $pluginsDir $looseName), $true)
        }
    }

    Write-Output "Removed SilkConnect/SSMP and preserved existing BepInEx and other mods."
}

if (!$explicitBackup -and (Test-Path -LiteralPath $pointerPath -PathType Leaf)) {
    Move-Item -LiteralPath $pointerPath -Destination (Join-Path $archiveDir 'previous-latest.txt')
}

Write-Output "Uninstall complete (bepinexAction=$bepAction). Current saves were NOT rolled back; save backups remain in $BackupPath\saves."
