# Provenance: Adapted from HollowConnect v0.3.3 (scripts/Install.ps1, GPL-3.0-only)
# for Hollow Knight: Silksong with BepInEx 5.4.22.0 auto-install, version validation,
# force-replace backup/rollback, and in-place payload updates.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [string]$GamePath,
    [switch]$ForceReplaceBepInEx,
    [switch]$StrictGameVersion,
    [switch]$WithCoopActions,
    [switch]$WithoutCoopActions
)

$ErrorActionPreference = 'Stop'
if ($WithCoopActions -and $WithoutCoopActions) {
    throw 'Cannot specify both -WithCoopActions and -WithoutCoopActions.'
}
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

# Validate optional SilkConnect.CoopActions package metadata when present / requested.
$coopOptSpec = $null
if ($manifest.optionalPackages) {
    foreach ($opt in @($manifest.optionalPackages)) {
        if ([string]$opt.id -ieq 'coop-actions') {
            $coopOptSpec = $opt
            break
        }
    }
}
$optionalPayloadEntries = New-Object 'System.Collections.Generic.List[object]'
if ($WithCoopActions) {
    if ($null -eq $coopOptSpec -or !$coopOptSpec.files -or @($coopOptSpec.files).Count -lt 1) {
        throw 'This package does not include the optional SilkConnect.CoopActions expansion.'
    }
    foreach ($optEntry in $coopOptSpec.files) {
        $optRel = [string]$optEntry.path
        $optSrcRel = [string]$optEntry.source
        if ($optRel -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $optRel.Contains('..')) {
            throw "Invalid optional payload path in manifest.json: $optRel"
        }
        if ($optSrcRel -notmatch '^payload-optional/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $optSrcRel.Contains('..')) {
            throw "Invalid optional source path in manifest.json: $optSrcRel"
        }
        $optSrcFile = Join-Path $package ($optSrcRel.Replace('/', '\'))
        if (!(Test-Path -LiteralPath $optSrcFile -PathType Leaf)) {
            throw "Missing optional package payload file: $optSrcRel"
        }
        if ((Get-Sha256Hex $optSrcFile) -cne [string]$optEntry.sha256) {
            throw "Optional payload checksum mismatch: $optRel"
        }
        $optionalPayloadEntries.Add([pscustomobject]@{
            path       = $optRel
            sourceFile = $optSrcFile
            sha256     = [string]$optEntry.sha256
        })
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
$movedDuplicateCoopFiles = New-Object 'System.Collections.Generic.List[string]'
$removedOptionalFiles = New-Object 'System.Collections.Generic.List[string]'
$coopActionsAction = 'skipped'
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
        if ($WithCoopActions) {
            # Move aside any nested duplicate SilkConnect.CoopActions.dll under BepInEx\plugins\*\
            $canonicalCoopPath = [IO.Path]::GetFullPath((Join-Path $pluginsDir 'SilkConnect.CoopActions.dll'))
            $gameRootPrefix = $game.TrimEnd('\') + '\'
            foreach ($dupPath in @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')) {
                if ([IO.Path]::GetFullPath($dupPath) -ieq $canonicalCoopPath) { continue }
                if (Test-ReparsePoint $dupPath) {
                    throw "Refusing to move linked duplicate plugin file (reparse point): $dupPath"
                }
                $dupRel = $dupPath.Substring($gameRootPrefix.Length).Replace('\', '/')
                $dupBak = Join-Path (Join-Path $origPluginsDir 'duplicates') ($dupRel.Replace('/', '\'))
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dupBak))
                Move-Item -LiteralPath $dupPath -Destination $dupBak
                $movedDuplicateCoopFiles.Add($dupRel)
            }
            foreach ($optEntry in $optionalPayloadEntries) {
                $relWin = ([string]$optEntry.path).Replace('/', '\')
                $dst = Join-Path $game $relWin
                $existingItem = Get-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
                if ($existingItem) {
                    if ($existingItem.PSIsContainer -or (($existingItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
                        throw "Optional package file conflicts with an existing directory or link: $dst"
                    }
                    $bakFile = Join-Path $origPluginsDir $relWin
                    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $bakFile))
                    [IO.File]::Copy($dst, $bakFile, $true)
                }
            }
        } elseif ($WithoutCoopActions) {
            # Explicitly unchecked: remove any existing SilkConnect.CoopActions.dll (backed up for rollback/uninstall).
            $gameRootPrefix = $game.TrimEnd('\') + '\'
            foreach ($existingCoop in @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')) {
                if (Test-ReparsePoint $existingCoop) {
                    throw "Refusing to remove linked CoopActions plugin file (reparse point): $existingCoop"
                }
                $coopRel = $existingCoop.Substring($gameRootPrefix.Length).Replace('\', '/')
                $coopBak = Join-Path $origPluginsDir ($coopRel.Replace('/', '\'))
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $coopBak))
                Move-Item -LiteralPath $existingCoop -Destination $coopBak
                $removedOptionalFiles.Add($coopRel)
                $coopActionsAction = 'removed'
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
            optionalId      = ''
        })
        [IO.File]::Copy($src, $dst, $true)
    }

    if ($WithCoopActions) {
        $phase = 'Install optional SilkConnect.CoopActions payload'
        foreach ($optEntry in $optionalPayloadEntries) {
            $rel = [string]$optEntry.path
            $relWin = $rel.Replace('/', '\')
            $dst = Join-Path $game $relWin
            $dstParent = Split-Path -Parent $dst
            $existed = Test-Path -LiteralPath $dst -PathType Leaf
            [void][IO.Directory]::CreateDirectory($dstParent)
            $writtenPayloadRecords.Add([pscustomobject]@{
                path            = $rel
                existed         = $existed
                installedSha256 = [string]$optEntry.sha256
                optionalId      = 'coop-actions'
            })
            [IO.File]::Copy($optEntry.sourceFile, $dst, $true)
        }
        $coopActionsAction = 'installed'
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
    if ($WithCoopActions) {
        foreach ($optEntry in $optionalPayloadEntries) {
            $rel = [string]$optEntry.path
            $dst = Join-Path $game ($rel.Replace('/', '\'))
            if (!(Test-Path -LiteralPath $dst -PathType Leaf)) {
                throw "Installed optional payload missing after copy: $rel"
            }
            $actualHash = Get-Sha256Hex $dst
            if ($actualHash -cne [string]$optEntry.sha256) {
                throw "Installed optional payload checksum mismatch for $rel (actual: $actualHash, expected: $($optEntry.sha256))."
            }
        }
    }
    $postStatus = Get-BepInExStatus -Path $game -ExpectedVersion $expectedBepInExVersion
    if ($postStatus.Status -ne 'Matching') {
        throw "Post-install BepInEx verification failed (status=$($postStatus.Status), detected=$($postStatus.DetectedVersion), reason=$($postStatus.Reason))."
    }

    $phase = 'Write installation record'
    $record = [pscustomobject]@{
        schemaVersion           = 1
        game                    = $game
        version                 = [string]$manifest.version
        displayVersion          = $displayVersion
        bepinexVersion          = $expectedBepInExVersion
        bepinexAction           = $bepinexAction
        bepinexRootItems        = $createdBepRootItems.ToArray()
        replacedItems           = $movedReplacedItems.ToArray()
        installedFiles          = $writtenPayloadRecords.ToArray()
        movedLooseFiles         = $movedLooseFiles.ToArray()
        movedDuplicateCoopFiles = $movedDuplicateCoopFiles.ToArray()
        removedOptionalFiles    = $removedOptionalFiles.ToArray()
        coopActionsAction       = $coopActionsAction
        originalBackup          = $originalBackup
        installedUtc            = [DateTime]::UtcNow.ToString('o')
    }
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $backup 'install-record.json') -Encoding UTF8
    if (!$originalBackup) {
        Set-Content -LiteralPath $pointerPath -Value $backup -Encoding UTF8
    } else {
        # Track optional files added or removed during subsequent updates so uninstall cleans them up cleanly.
        $optTrackPath = Join-Path $originalBackup 'managed-optional.json'
        $trackedMap = @{}
        if (Test-Path -LiteralPath $optTrackPath -PathType Leaf) {
            try {
                $existingTracked = Get-Content -LiteralPath $optTrackPath -Raw -Encoding UTF8 | ConvertFrom-Json
                foreach ($tf in @($existingTracked.files)) {
                    $trackedMap[[string]$tf.path] = $tf
                }
            } catch { }
        }
        $origBaselinePaths = @{}
        foreach ($bf in @($originalRecord.installedFiles)) {
            $origBaselinePaths[[string]$bf.path] = $true
        }
        foreach ($rec in $writtenPayloadRecords) {
            if ([string]::IsNullOrEmpty($rec.optionalId)) { continue }
            $p = [string]$rec.path
            if (!$origBaselinePaths.ContainsKey($p) -and !$trackedMap.ContainsKey($p)) {
                $origBakDst = Join-Path (Join-Path $originalBackup 'original-plugins') ($p.Replace('/', '\'))
                $curBakSrc = Join-Path $origPluginsDir ($p.Replace('/', '\'))
                if ($rec.existed -and (Test-Path -LiteralPath $curBakSrc -PathType Leaf) -and !(Test-Path -LiteralPath $origBakDst -PathType Leaf)) {
                    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $origBakDst))
                    [IO.File]::Copy($curBakSrc, $origBakDst, $true)
                }
                $trackedMap[$p] = [pscustomobject]@{
                    path       = $p
                    existed    = [bool]$rec.existed
                    optionalId = [string]$rec.optionalId
                }
            }
        }
        foreach ($dupRel in $movedDuplicateCoopFiles) {
            $dupSrc = Join-Path (Join-Path $origPluginsDir 'duplicates') ($dupRel.Replace('/', '\'))
            $dupOrigDst = Join-Path (Join-Path $originalBackup 'original-plugins\duplicates') ($dupRel.Replace('/', '\'))
            if ((Test-Path -LiteralPath $dupSrc -PathType Leaf) -and !(Test-Path -LiteralPath $dupOrigDst -PathType Leaf)) {
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dupOrigDst))
                [IO.File]::Copy($dupSrc, $dupOrigDst, $true)
            }
            if (!$trackedMap.ContainsKey($dupRel)) {
                $trackedMap[$dupRel] = [pscustomobject]@{
                    path       = $dupRel
                    existed    = $true
                    optionalId = 'coop-actions-duplicate'
                }
            }
        }
        foreach ($remRel in $removedOptionalFiles) {
            if (!$origBaselinePaths.ContainsKey($remRel) -and !$trackedMap.ContainsKey($remRel)) {
                $remSrc = Join-Path $origPluginsDir ($remRel.Replace('/', '\'))
                $remOrigDst = Join-Path (Join-Path $originalBackup 'original-plugins') ($remRel.Replace('/', '\'))
                if ((Test-Path -LiteralPath $remSrc -PathType Leaf) -and !(Test-Path -LiteralPath $remOrigDst -PathType Leaf)) {
                    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $remOrigDst))
                    [IO.File]::Copy($remSrc, $remOrigDst, $true)
                }
                $trackedMap[$remRel] = [pscustomobject]@{
                    path       = $remRel
                    existed    = $true
                    optionalId = 'coop-actions-removed'
                }
            }
        }
        if ($trackedMap.Count -gt 0) {
            [pscustomobject]@{
                schemaVersion = 1
                files         = @($trackedMap.Values)
            } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $optTrackPath -Encoding UTF8
        }
    }
    if (Test-Path -LiteralPath $bepStage) {
        Remove-Item -LiteralPath $bepStage -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Output "Installed SilkConnect $displayVersion (BepInEx $expectedBepInExVersion action: $bepinexAction; CoopActions action: $coopActionsAction). Backup: $backup"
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
        foreach ($dupRel in $movedDuplicateCoopFiles) {
            $dupWin = $dupRel.Replace('/', '\')
            $srcBak = Join-Path (Join-Path $origPluginsDir 'duplicates') $dupWin
            $dst = Join-Path $game $dupWin
            if (Test-Path -LiteralPath $srcBak -PathType Leaf) {
                try {
                    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
                    Move-Item -LiteralPath $srcBak -Destination $dst -Force
                } catch {
                    $rollbackErrors.Add("Restore duplicate $dupRel : $($_.Exception.Message)")
                }
            }
        }
        foreach ($remRel in $removedOptionalFiles) {
            $remWin = $remRel.Replace('/', '\')
            $srcBak = Join-Path $origPluginsDir $remWin
            $dst = Join-Path $game $remWin
            if (Test-Path -LiteralPath $srcBak -PathType Leaf) {
                try {
                    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
                    Move-Item -LiteralPath $srcBak -Destination $dst -Force
                } catch {
                    $rollbackErrors.Add("Restore optional $remRel : $($_.Exception.Message)")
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
