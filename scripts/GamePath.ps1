# Provenance: Adapted from HollowConnect v0.3.3 (scripts/GamePath.ps1, GPL-3.0-only)
# for Hollow Knight: Silksong and BepInEx 5.4.22.0.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [switch]$List,
    [string]$InspectBepInEx,
    [string]$ExpectedBepInExVersion = '5.4.22.0',
    [ValidateSet('Json', 'Pairs')][string]$Format = 'Json'
)

function Get-Sha256Hex {
    param([string]$FilePath)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::Open($FilePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        try {
            $bytes = $sha.ComputeHash($stream)
            return ([BitConverter]::ToString($bytes)).Replace('-', '')
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

function Test-ReparsePoint {
    param([string]$Path)
    if (!(Test-Path -LiteralPath $Path)) { return $false }
    $item = Get-Item -LiteralPath $Path -Force
    return (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Copy-Tree {
    param(
        [string]$SourceDir,
        [string]$DestDir,
        [string[]]$ExcludeFileNames = @()
    )
    if (!(Test-Path -LiteralPath $SourceDir -PathType Container)) { return }
    [void][IO.Directory]::CreateDirectory($DestDir)
    foreach ($file in [IO.Directory]::GetFiles($SourceDir)) {
        $name = [IO.Path]::GetFileName($file)
        if ($ExcludeFileNames.Count -gt 0 -and ($ExcludeFileNames -icontains $name)) { continue }
        $target = Join-Path $DestDir $name
        if ([IO.File]::Exists($target)) {
            $attrs = [IO.File]::GetAttributes($target)
            if (($attrs -band [IO.FileAttributes]::ReadOnly) -ne 0) {
                [IO.File]::SetAttributes($target, ($attrs -band (-bnot [IO.FileAttributes]::ReadOnly)))
            }
        }
        [IO.File]::Copy($file, $target, $true)
    }
    foreach ($sub in [IO.Directory]::GetDirectories($SourceDir)) {
        if (Test-ReparsePoint $sub) { continue }
        $name = [IO.Path]::GetFileName($sub)
        Copy-Tree -SourceDir $sub -DestDir (Join-Path $DestDir $name) -ExcludeFileNames $ExcludeFileNames
    }
}

function Expand-ZipSafe {
    param(
        [string]$ZipPath,
        [string]$DestinationDir
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [void][IO.Directory]::CreateDirectory($DestinationDir)
    $destRoot = [IO.Path]::GetFullPath($DestinationDir)
    if (!$destRoot.EndsWith('\')) { $destRoot = $destRoot + '\' }
    $zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $zip.Entries) {
            $rel = $entry.FullName.Replace('/', '\')
            if ([string]::IsNullOrWhiteSpace($rel)) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $DestinationDir $rel))
            if (!$target.StartsWith($destRoot, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Archive entry escapes target directory: $($entry.FullName)"
            }
            if ($entry.FullName.EndsWith('/')) {
                [void][IO.Directory]::CreateDirectory($target)
                continue
            }
            $parent = [IO.Path]::GetDirectoryName($target)
            if ($parent) { [void][IO.Directory]::CreateDirectory($parent) }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

function Test-SilksongDirectory {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path 'Hollow Knight Silksong.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $Path 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') -PathType Leaf)
}

function Get-SilksongInstallations {
    param([string[]]$SteamRoots)
    $roots = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    if ($PSBoundParameters.ContainsKey('SteamRoots')) {
        foreach ($candidate in $SteamRoots) {
            if ($candidate) { [void]$roots.Add($candidate) }
        }
    } else {
        foreach ($registry in @(
            @{ Path = 'HKCU:\Software\Valve\Steam'; Name = 'SteamPath' },
            @{ Path = 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name = 'InstallPath' },
            @{ Path = 'HKLM:\SOFTWARE\Valve\Steam'; Name = 'InstallPath' }
        )) {
            $value = Get-ItemProperty -LiteralPath $registry.Path -Name $registry.Name -ErrorAction SilentlyContinue
            if ($value -and $value.($registry.Name)) { [void]$roots.Add($value.($registry.Name)) }
        }
        foreach ($programs in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
            if ($programs) { [void]$roots.Add((Join-Path $programs 'Steam')) }
        }
        foreach ($process in @(Get-Process -Name steam -ErrorAction SilentlyContinue)) {
            try {
                if ($process.Path) { [void]$roots.Add((Split-Path -Parent $process.Path)) }
            } catch { }
        }
    }
    $libraries = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($steamRoot in $roots) {
        [void]$libraries.Add($steamRoot)
        foreach ($vdf in @(
            (Join-Path $steamRoot 'steamapps\libraryfolders.vdf'),
            (Join-Path $steamRoot 'config\libraryfolders.vdf')
        )) {
            if (!(Test-Path -LiteralPath $vdf -PathType Leaf)) { continue }
            $text = Get-Content -LiteralPath $vdf -Raw -Encoding UTF8
            foreach ($match in [regex]::Matches($text, '"(?:path|\d+)"\s*"((?:\\.|[^"\\])*)"')) {
                $library = $match.Groups[1].Value.Replace('\\', '\').Replace('\"', '"')
                if ([IO.Path]::IsPathRooted($library) -and (Test-Path -LiteralPath $library -PathType Container)) {
                    [void]$libraries.Add($library)
                }
            }
        }
    }
    $games = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($library in $libraries) {
        $common = Join-Path $library 'steamapps\common'
        $candidates = @((Join-Path $common 'Hollow Knight Silksong'))
        $appManifest = Join-Path $library 'steamapps\appmanifest_1030300.acf'
        if (Test-Path -LiteralPath $appManifest -PathType Leaf) {
            $match = [regex]::Match((Get-Content -LiteralPath $appManifest -Raw -Encoding UTF8), '"installdir"\s*"([^"\r\n]+)"')
            if ($match.Success) {
                $directory = $match.Groups[1].Value
                if ($directory -ne '.' -and $directory -ne '..' -and $directory -notmatch '[/\\:]') {
                    $candidates += Join-Path $common $directory
                }
            }
        }
        foreach ($candidate in $candidates) {
            if (Test-SilksongDirectory $candidate) {
                [void]$games.Add((Resolve-Path -LiteralPath $candidate).ProviderPath)
            }
        }
    }
    $games | Sort-Object
}

function Resolve-SilksongDirectory {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        $games = @(Get-SilksongInstallations)
        if ($games.Count -ne 1) {
            throw 'Game location is ambiguous or unavailable. Use the installer to choose Hollow Knight Silksong.exe, or supply -GamePath.'
        }
        $Path = $games[0]
    }
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        if ([IO.Path]::GetFileName($Path) -ine 'Hollow Knight Silksong.exe') {
            throw 'Select Hollow Knight Silksong.exe or its containing directory.'
        }
        $Path = Split-Path -Parent (Resolve-Path -LiteralPath $Path).ProviderPath
    }
    if (!(Test-SilksongDirectory $Path)) {
        throw 'This directory does not contain Hollow Knight Silksong and its Managed assemblies.'
    }
    (Resolve-Path -LiteralPath $Path).ProviderPath.TrimEnd('\')
}

function Assert-SilksongStopped {
    param([string]$Path)
    $executable = [IO.Path]::GetFullPath((Join-Path $Path 'Hollow Knight Silksong.exe'))
    $hasThreadCount = $true
    try {
        $candidates = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='Hollow Knight Silksong.exe'" -ErrorAction Stop)
    } catch {
        $hasThreadCount = $false
        $candidates = @(Get-Process -Name 'Hollow Knight Silksong' -ErrorAction SilentlyContinue)
    }
    foreach ($process in $candidates) {
        # Windows can retain an exited process handle while zero threads remain.
        if ($hasThreadCount -and $null -ne $process.ThreadCount -and $process.ThreadCount -eq 0) { continue }
        $processId = if ($hasThreadCount) { $process.ProcessId } else { $process.Id }
        if (!$hasThreadCount) {
            try { if ($process.HasExited -eq $true) { continue } } catch { }
        }
        $runningPath = $null
        if ($hasThreadCount) { $runningPath = $process.ExecutablePath }
        if (!$runningPath) {
            try { $runningPath = (Get-Process -Id $processId -ErrorAction Stop).Path } catch { }
        }
        if ($runningPath -and [IO.Path]::GetFullPath($runningPath) -ieq $executable) {
            throw "Close Hollow Knight: Silksong in the selected directory before installing or uninstalling. PID: $processId; executable: $runningPath"
        }
        if (!$runningPath) {
            throw "Cannot verify whether Silksong process PID $processId belongs to the selected directory. Check Task Manager and close it first (or run the installer as administrator). Selected executable: $executable"
        }
    }
}

function Get-FilePeVersion {
    param([string]$FilePath)
    if (!(Test-Path -LiteralPath $FilePath -PathType Leaf)) { return $null }
    try {
        $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($FilePath)
        if ($null -eq $vi) { return $null }
        $fourPart = '{0}.{1}.{2}.{3}' -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart, $vi.FilePrivatePart
        $product = if ($vi.ProductVersion) { $vi.ProductVersion.Trim() } else { '' }
        return [pscustomobject]@{
            FileVersion    = $fourPart
            Major          = [int]$vi.FileMajorPart
            Minor          = [int]$vi.FileMinorPart
            Build          = [int]$vi.FileBuildPart
            Private        = [int]$vi.FilePrivatePart
            ProductVersion = $product
        }
    } catch {
        return $null
    }
}

function Get-PackageOptionalCoopActionsSpec {
    $manifestPath = Join-Path $PSScriptRoot 'manifest.json'
    if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) { return $null }
    try {
        $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if (!$m.optionalPackages) { return $null }
        foreach ($opt in @($m.optionalPackages)) {
            if ([string]$opt.id -ieq 'coop-actions') {
                return $opt
            }
        }
    } catch { }
    return $null
}

function Find-FilesByNameSafe {
    param(
        [string]$RootDir,
        [string]$FileName
    )
    $found = New-Object 'System.Collections.Generic.List[string]'
    if (!(Test-Path -LiteralPath $RootDir -PathType Container)) { return @() }
    $stack = New-Object 'System.Collections.Generic.Stack[string]'
    $stack.Push($RootDir)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        try {
            foreach ($file in [IO.Directory]::GetFiles($dir)) {
                if ([IO.Path]::GetFileName($file) -ieq $FileName) {
                    $found.Add($file)
                }
            }
            foreach ($sub in [IO.Directory]::GetDirectories($dir)) {
                if (Test-ReparsePoint $sub) { continue }
                $stack.Push($sub)
            }
        } catch { }
    }
    return @($found | Sort-Object)
}

function Get-CleanAssemblyVersion {
    param([string]$FilePath)
    $vi = Get-FilePeVersion $FilePath
    if ($null -eq $vi) { return '' }
    if ($vi.ProductVersion) {
        $clean = $vi.ProductVersion.Split('+')[0].Trim()
        if ($clean -match '^\d+\.\d+') { return $clean }
    }
    if ($vi.Major -gt 0 -or $vi.Minor -gt 0 -or $vi.Build -gt 0 -or $vi.Private -gt 0) {
        if ($vi.Private -gt 0) { return $vi.FileVersion }
        return ('{0}.{1}.{2}' -f $vi.Major, $vi.Minor, $vi.Build)
    }
    return ''
}

function Get-BepInExStatus {
    param(
        [string]$Path,
        [string]$ExpectedVersion = '5.4.22.0'
    )
    $bepDir = Join-Path $Path 'BepInEx'
    $winhttp = Join-Path $Path 'winhttp.dll'
    $doorstopIni = Join-Path $Path 'doorstop_config.ini'
    $doorstopVer = Join-Path $Path '.doorstop_version'
    $hasBepDir = Test-Path -LiteralPath $bepDir -PathType Container
    $hasWinhttp = Test-Path -LiteralPath $winhttp -PathType Leaf
    $hasDoorstopIni = Test-Path -LiteralPath $doorstopIni -PathType Leaf
    $hasDoorstopVer = Test-Path -LiteralPath $doorstopVer -PathType Leaf
    $hasBackup = Test-Path -LiteralPath (Join-Path $Path '.SilkConnectBackups\latest.txt') -PathType Leaf

    $otherMods = New-Object 'System.Collections.Generic.List[string]'
    $hasSilkConnect = $false
    $hasSsmp = $false
    $hasCoopActions = $false
    $coopActionsVersion = ''
    $optCoopSpec = Get-PackageOptionalCoopActionsSpec
    $pkgHasCoopActions = ($null -ne $optCoopSpec)
    $pkgCoopActionsVersion = if ($optCoopSpec -and $optCoopSpec.version) { [string]$optCoopSpec.version } else { '' }

    if ($hasBepDir) {
        $pluginsDir = Join-Path $bepDir 'plugins'
        if (Test-Path -LiteralPath $pluginsDir -PathType Container) {
            foreach ($item in @(Get-ChildItem -LiteralPath $pluginsDir -ErrorAction SilentlyContinue)) {
                $n = $item.Name
                if ($n -ieq 'SilkConnect.dll') { $hasSilkConnect = $true; continue }
                if ($n -ieq 'SilkConnect') { continue }
                if ($n -ieq 'SilkConnect.CoopActions.dll') {
                    $hasCoopActions = $true
                    $coopActionsVersion = Get-CleanAssemblyVersion $item.FullName
                    continue
                }
                if ($n -ieq 'SSMP' -or $n -ieq 'SSMP.dll') { $hasSsmp = $true; continue }
                if ($n -ieq 'BouncyCastle.Cryptography.dll') { continue }
                $otherMods.Add('plugins/' + $n)
            }
            if (!$hasCoopActions) {
                $nestedCoop = @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')
                if ($nestedCoop.Count -gt 0) {
                    $hasCoopActions = $true
                    $coopActionsVersion = Get-CleanAssemblyVersion $nestedCoop[0]
                }
            }
        }
        $patchersDir = Join-Path $bepDir 'patchers'
        if (Test-Path -LiteralPath $patchersDir -PathType Container) {
            foreach ($item in @(Get-ChildItem -LiteralPath $patchersDir -ErrorAction SilentlyContinue)) {
                $otherMods.Add('patchers/' + $item.Name)
            }
        }
    }

    if (!$hasBepDir -and !$hasWinhttp -and !$hasDoorstopIni -and !$hasDoorstopVer) {
        return [pscustomobject]@{
            Status                    = 'None'
            DetectedVersion           = ''
            ExpectedVersion           = $ExpectedVersion
            Reason                    = 'NotInstalled'
            DoorstopVersion           = ''
            OtherMods                 = @()
            OtherModCount             = 0
            HasSilkConnect            = $false
            HasSsmp                   = $false
            HasCoopActions            = $false
            CoopActionsVersion        = ''
            PackageHasCoopActions     = $pkgHasCoopActions
            PackageCoopActionsVersion = $pkgCoopActionsVersion
            HasInstallerBackup        = $hasBackup
        }
    }

    $coreDir = Join-Path $bepDir 'core'
    $doorstopInfo = Get-FilePeVersion $winhttp
    $doorstopVersionStr = if ($doorstopInfo) { $doorstopInfo.FileVersion } else { '' }
    $detected = 'unknown'
    $reason = 'OK'
    $status = 'Matching'

    # Check for BepInEx 6 core assemblies first.
    $bep6Marker = $null
    foreach ($name in @('BepInEx.Core.dll', 'BepInEx.Unity.Mono.dll', 'BepInEx.Unity.IL2CPP.dll')) {
        $p = Join-Path $coreDir $name
        if (Test-Path -LiteralPath $p -PathType Leaf) { $bep6Marker = $p; break }
    }

    if ($bep6Marker) {
        $vi6 = Get-FilePeVersion $bep6Marker
        if ($vi6 -and $vi6.ProductVersion) {
            $detected = $vi6.ProductVersion
        } elseif ($vi6 -and $vi6.FileVersion -ne '0.0.0.0') {
            $detected = $vi6.FileVersion
        } else {
            $detected = '6.x'
        }
        $status = 'Mismatch'
        $reason = 'BepInEx6Detected'
    } else {
        $coreDll = Join-Path $coreDir 'BepInEx.dll'
        $preloaderDll = Join-Path $coreDir 'BepInEx.Preloader.dll'
        if (!(Test-Path -LiteralPath $coreDll -PathType Leaf)) {
            $status = 'Mismatch'
            $detected = 'incomplete'
            $reason = 'MissingBepInExCoreDll'
        } else {
            $viCore = Get-FilePeVersion $coreDll
            if ($null -eq $viCore -or $viCore.FileVersion -eq '0.0.0.0') {
                $status = 'Mismatch'
                $detected = 'corrupted'
                $reason = 'UnreadableBepInExDll'
            } else {
                $detected = if ($viCore.ProductVersion -and ($viCore.ProductVersion -imatch 'be|alpha|beta|rc')) {
                    $viCore.ProductVersion
                } else {
                    $viCore.FileVersion
                }
                if ($viCore.ProductVersion -imatch '-be|alpha|beta|rc') {
                    $status = 'Mismatch'
                    $reason = 'PrereleaseBepInEx'
                } elseif ($viCore.FileVersion -cne $ExpectedVersion) {
                    $status = 'Mismatch'
                    $reason = 'VersionMismatch'
                } elseif (!(Test-Path -LiteralPath $preloaderDll -PathType Leaf)) {
                    $status = 'Mismatch'
                    $reason = 'MissingPreloaderDll'
                } else {
                    $viPre = Get-FilePeVersion $preloaderDll
                    if ($null -eq $viPre -or $viPre.FileVersion -cne $ExpectedVersion) {
                        $status = 'Mismatch'
                        $reason = 'PreloaderVersionMismatch'
                    } elseif (!$hasWinhttp) {
                        $status = 'Mismatch'
                        $reason = 'MissingWinhttpDll'
                    } elseif ($null -eq $doorstopInfo -or $doorstopInfo.Major -ne 3) {
                        $status = 'Mismatch'
                        $reason = 'DoorstopVersionMismatch'
                    } elseif ($hasDoorstopVer) {
                        $status = 'Mismatch'
                        $reason = 'Doorstop4ArtifactPresent'
                    } elseif (!$hasDoorstopIni) {
                        $status = 'Mismatch'
                        $reason = 'MissingDoorstopConfig'
                    } else {
                        $iniText = Get-Content -LiteralPath $doorstopIni -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
                        $hasEnabled = ($iniText -imatch '(?m)^\s*enabled\s*=\s*true\s*$')
                        $hasTarget = ($iniText -imatch '(?m)^\s*targetAssembly\s*=\s*.*BepInEx[\\/]core[\\/]BepInEx\.Preloader\.dll\s*$')
                        if (!$hasEnabled -or !$hasTarget) {
                            $status = 'Mismatch'
                            $reason = 'DoorstopConfigInvalid'
                        }
                    }
                }
            }
        }
    }

    return [pscustomobject]@{
        Status                    = $status
        DetectedVersion           = $detected
        ExpectedVersion           = $ExpectedVersion
        Reason                    = $reason
        DoorstopVersion           = $doorstopVersionStr
        OtherMods                 = $otherMods.ToArray()
        OtherModCount             = $otherMods.Count
        HasSilkConnect            = $hasSilkConnect
        HasSsmp                   = $hasSsmp
        HasCoopActions            = $hasCoopActions
        CoopActionsVersion        = $coopActionsVersion
        PackageHasCoopActions     = $pkgHasCoopActions
        PackageCoopActionsVersion = $pkgCoopActionsVersion
        HasInstallerBackup        = $hasBackup
    }
}

if ($List) {
    Get-SilksongInstallations
}
if ($InspectBepInEx) {
    $resolved = Resolve-SilksongDirectory $InspectBepInEx
    $info = Get-BepInExStatus -Path $resolved -ExpectedVersion $ExpectedBepInExVersion
    if ($Format -eq 'Pairs') {
        Write-Output ("STATUS=" + $info.Status)
        Write-Output ("DETECTED=" + $info.DetectedVersion)
        Write-Output ("EXPECTED=" + $info.ExpectedVersion)
        Write-Output ("REASON=" + $info.Reason)
        Write-Output ("DOORSTOP=" + $info.DoorstopVersion)
        Write-Output ("OTHER_MOD_COUNT=" + $info.OtherModCount)
        Write-Output ("OTHER_MODS=" + ($info.OtherMods -join ', '))
        Write-Output ("HAS_SILKCONNECT=" + $info.HasSilkConnect)
        Write-Output ("HAS_SSMP=" + $info.HasSsmp)
        Write-Output ("HAS_COOPACTIONS=" + $info.HasCoopActions)
        Write-Output ("COOPACTIONS_VERSION=" + $info.CoopActionsVersion)
        Write-Output ("PACKAGE_HAS_COOPACTIONS=" + $info.PackageHasCoopActions)
        Write-Output ("PACKAGE_COOPACTIONS_VERSION=" + $info.PackageCoopActionsVersion)
        Write-Output ("HAS_BACKUP=" + $info.HasInstallerBackup)
    } else {
        $info | ConvertTo-Json -Depth 4 -Compress
    }
}
