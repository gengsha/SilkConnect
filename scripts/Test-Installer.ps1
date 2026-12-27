<#
.SYNOPSIS
    Automated end-to-end verification suite for the SilkConnect one-click Windows installer
    (一键安装.exe, SilkConnectInstaller.exe, GamePath.ps1, Install.ps1, Uninstall.ps1).
.DESCRIPTION
    Tests every installer path through the compiled net472 EXE (invoking Windows PowerShell 5.1
    with a deliberately broken parent PSModulePath and special characters in paths):
    1. Steam library detection (modern + legacy libraryfolders.vdf, appmanifest_1030300.acf,
       Chinese/spaces/brackets/apostrophes/ampersands, multi-copy dedup, exe resolution).
    2. Vanilla Silksong (no BepInEx) -> auto-installs BepInEx 5.4.22.0 + SilkConnect + SSMP,
       backs up saves recursively -> uninstall restores vanilla while preserving current saves.
    3. Matching BepInEx 5.4.22.0 + existing third-party mod + custom skin + loose SSMP.dll ->
       install preserves BepInEx & mods, removes duplicate loose SSMP -> in-place update with
       open skin file preserves baseline & configs -> uninstall restores pre-install state.
    4. Mismatched BepInEx 5 (compiled real PE DLL 5.4.23.2) + old mods -> default install MUST
       fail with [BEPINEX_VERSION_MISMATCH] leaving files untouched -> --force-replace-bepinex
       backs up & forcibly deletes old BepInEx/mods and installs 5.4.22.0 -> uninstall restores
       original 5.4.23.2 and old mods!
    5. BepInEx 6 (BepInEx.Unity.Mono.dll + .doorstop_version) -> refused without force,
       replaced with --force-replace-bepinex, restored on uninstall.
    6. Partial / corrupted / disabled BepInEx (missing winhttp.dll, enabled=false, Doorstop 4
       artifact .doorstop_version) -> all refused without force.
    7. Security & resilience: tampered payload rejected, manifest path traversal rejected,
       mismatched Assembly-CSharp warns by default and fails with --strict-game-version,
       locked DLL during update triggers full rollback, manual-install uninstall fallback,
       and SilkConnectInstaller.exe alias parity.
    8. Optional -WithRealGameSmoke: extracts actual packaged SilkConnect-*-windows.zip, installs
       into a pure-vanilla isolated Silksong clone, launches hidden/muted Silksong, verifies
       BepInEx 5.4.22.0 + SSMP 0.3.1.0 + all 9 SilkConnect plugins load with 0 errors, then
       uninstalls back to pure vanilla.
#>
[CmdletBinding()]
param(
    [string]$PackageZip,
    [string]$OutputRoot,
    [switch]$WithRealGameSmoke,
    [string]$GamePath = $env:SILKSONG_PATH
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
if (!$OutputRoot) {
    $OutputRoot = Join-Path $repo ('artifacts\installer-tests\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
}
[void][IO.Directory]::CreateDirectory($OutputRoot)
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).ProviderPath

. (Join-Path $PSScriptRoot 'GamePath.ps1')

$script:passed = 0
function Assert($Condition, [string]$Message) {
    if (!$Condition) { throw "ASSERTION FAILED: $Message" }
}
function Pass([string]$Message) {
    $script:passed++
    Write-Output "PASS [$script:passed] $Message"
}
function Write-Text([string]$Path, [string]$Text) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}
function New-MockGame([string]$Path, [string]$AssemblyContent = 'verified silksong assembly fixture') {
    Write-Text (Join-Path $Path 'Hollow Knight Silksong.exe') 'fixture executable, never launched'
    Write-Text (Join-Path $Path 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') $AssemblyContent
}
function New-VersionedPeDll([string]$OutPath, [string]$FileVersion, [string]$ProductVersion = $null) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $OutPath))
    if (!$ProductVersion) { $ProductVersion = $FileVersion }
    $typeName = 'DummyPe_' + ([guid]::NewGuid().ToString('N'))
    $code = @"
using System.Reflection;
[assembly: AssemblyVersion("$FileVersion")]
[assembly: AssemblyFileVersion("$FileVersion")]
[assembly: AssemblyInformationalVersion("$ProductVersion")]
public static class $typeName { }
"@
    $ps51 = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $csPath = [IO.Path]::ChangeExtension($OutPath, '.cs')
    Write-Text $csPath $code
    try {
        # Compile tiny real PE DLL with version resource via .NET Framework csc/Add-Type in Windows PowerShell 5.1.
        $cmd = "Add-Type -TypeDefinition ([IO.File]::ReadAllText('$($csPath.Replace("'","''"))')) -OutputAssembly '$($OutPath.Replace("'","''"))' -OutputType Library"
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
        $out = & $ps51 -NoLogo -NoProfile -NonInteractive -EncodedCommand $encoded 2>&1
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $OutPath -PathType Leaf)) {
            throw "Failed to compile dummy versioned PE DLL ($OutPath): $out"
        }
    } finally {
        if (Test-Path -LiteralPath $csPath) { Remove-Item -LiteralPath $csPath -Force }
    }
}

$mockSaveDir = Join-Path $OutputRoot 'mock-saves'
Write-Text (Join-Path $mockSaveDir '1422985855\user1.dat') 'save-slot-1-before'
Write-Text (Join-Path $mockSaveDir '1422985855\Restore_Points1\restoreData1.dat') 'restore-point-1'
Write-Text (Join-Path $mockSaveDir 'default\user2.dat') 'default-slot-2'
Write-Text (Join-Path $mockSaveDir 'Player.log') 'transient-unity-log-should-skip'

function Invoke-InstallerExe {
    param(
        [string]$PackageDir,
        [string[]]$ArgList,
        [string]$ExeName = '一键安装.exe'
    )
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $PackageDir $ExeName
    $escaped = @($ArgList | ForEach-Object {
        if ($_ -match '[\s"&]' -or $_ -eq '') { '"' + $_.Replace('"', '\"') + '"' } else { $_ }
    })
    $start.Arguments = $escaped -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    # Deliberately poison parent PSModulePath to prove installer isolates Windows PowerShell 5.1 modules.
    $start.EnvironmentVariables['PSModulePath'] = Join-Path $OutputRoot 'nonexistent-ps7-modules'
    # Isolate saves to disposable mock save directory so real personal saves are never touched.
    $start.EnvironmentVariables['SILKCONNECT_INSTALLER_SAVE_DIR'] = $mockSaveDir
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.WorkingDirectory = $OutputRoot
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(45000)) {
            $proc.Kill()
            throw "Installer timed out: $($start.FileName) $($start.Arguments)"
        }
        $combined = $stdoutTask.GetAwaiter().GetResult() + $stderrTask.GetAwaiter().GetResult()
        Assert (!$combined.Contains('#< CLIXML')) 'PowerShell serialized CLIXML leaked into installer output'
        ("`r`n--- [$ExeName $($start.Arguments)] exit=$($proc.ExitCode) ---`r`n" + $combined) |
            Add-Content -LiteralPath (Join-Path $OutputRoot 'operations.log') -Encoding UTF8
        return [pscustomobject]@{ Code = $proc.ExitCode; Output = $combined }
    } finally {
        $proc.Dispose()
    }
}

# ==============================================================================
# 1. Steam library detection & GamePath.ps1 unit checks
# ==============================================================================
$steam = Join-Path $OutputRoot 'Steam custom'
$library = Join-Path $OutputRoot "另一个游戏库 [1] O'Brien & Co"
$game1 = Join-Path $library 'steamapps\common\Silksong 中文 [1]'
New-MockGame $game1
$escapedLib = $library.Replace('\', '\\')
Write-Text (Join-Path $steam 'steamapps\libraryfolders.vdf') ('"libraryfolders" { "1" { "path" "' + $escapedLib + '" "apps" { "1030300" "1" } } }')
Write-Text (Join-Path $library 'steamapps\appmanifest_1030300.acf') '"AppState" { "appid" "1030300" "installdir" "Silksong 中文 [1]" }'
$found = @(Get-SilksongInstallations -SteamRoots @($steam))
Assert ($found.Count -eq 1 -and $found[0] -eq $game1) 'Modern Steam library discovery with Chinese/brackets/apostrophes failed'
Pass 'Steam modern libraryfolders.vdf + appmanifest_1030300.acf finds custom Chinese/bracket/apostrophe path'

Write-Text (Join-Path $steam 'steamapps\libraryfolders.vdf') ('"LibraryFolders" { "1" "' + $escapedLib + '" }')
Assert (@(Get-SilksongInstallations -SteamRoots @($steam)).Count -eq 1) 'Legacy Steam library format failed'
Pass 'Legacy numbered Steam libraryfolders.vdf format supported'

$game2 = Join-Path $steam 'steamapps\common\Hollow Knight Silksong'
New-MockGame $game2
Assert (@(Get-SilksongInstallations -SteamRoots @($steam, $steam)).Count -eq 2) 'Multi-copy detection or deduplication failed'
Pass 'Multiple Silksong installations detected without duplicates'

Assert ((Resolve-SilksongDirectory (Join-Path $game1 'Hollow Knight Silksong.exe')) -eq $game1) 'Selecting exe did not resolve game directory'
$rejectedInvalid = $false
try { Resolve-SilksongDirectory $OutputRoot | Out-Null } catch { $rejectedInvalid = $true }
Assert $rejectedInvalid 'Invalid game folder was accepted'
Pass 'Manual exe selection resolves directory and invalid folders are rejected'

# ==============================================================================
# Build fixture installer package (using REAL compiled EXE + REAL BepInEx 5.4.22.0 zip!)
# ==============================================================================
& (Join-Path $PSScriptRoot 'Build.ps1') -Installer -Configuration Release | Out-Null
$realBepZip = (& (Join-Path $PSScriptRoot 'Get-BepInEx.ps1')) | Select-Object -Last 1
$installerBin = Join-Path $repo 'src\SilkConnect.Installer\bin\Release\net472'

$pkg = Join-Path $OutputRoot "安装包 [2] O'Brien & Co"
[void][IO.Directory]::CreateDirectory((Join-Path $pkg 'dependencies'))
[void][IO.Directory]::CreateDirectory((Join-Path $pkg 'payload\BepInEx\plugins\SSMP'))
foreach ($s in @('GamePath.ps1', 'Install.ps1', 'Uninstall.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $s) -Destination (Join-Path $pkg $s) -Force
}
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe') -Destination (Join-Path $pkg '一键安装.exe') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe.config') -Destination (Join-Path $pkg '一键安装.exe.config') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe') -Destination (Join-Path $pkg 'SilkConnectInstaller.exe') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe.config') -Destination (Join-Path $pkg 'SilkConnectInstaller.exe.config') -Force
Copy-Item -LiteralPath $realBepZip -Destination (Join-Path $pkg 'dependencies\BepInEx_x64_5.4.22.0.zip') -Force

$pSc = Join-Path $pkg 'payload\BepInEx\plugins\SilkConnect.dll'
$pSsmp = Join-Path $pkg 'payload\BepInEx\plugins\SSMP\SSMP.dll'
$pBc = Join-Path $pkg 'payload\BepInEx\plugins\SSMP\BouncyCastle.Cryptography.dll'
$pCoopOpt = Join-Path $pkg 'payload-optional\coop-actions\BepInEx\plugins\SilkConnect.CoopActions.dll'
Write-Text $pSc 'silkconnect-v1-payload'
Write-Text $pSsmp 'ssmp-v1-payload'
Write-Text $pBc 'bouncycastle-v1-payload'
Write-Text $pCoopOpt 'coop-actions-v1-payload'

$fixtureAssemblyHash = Get-Sha256Hex (Join-Path $game1 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll')
$manifestPath = Join-Path $pkg 'manifest.json'
function Write-FixtureManifest([string]$Version = '0.1.0', [string]$ArchiveName = 'BepInEx_x64_5.4.22.0.zip') {
    $m = [ordered]@{
        schemaVersion      = 1
        product            = 'SilkConnect'
        version            = $Version
        displayVersion     = "$Version-test"
        gameVersion        = '1.1.33502'
        steamBuild         = '27590378'
        gameAssemblySha256 = $fixtureAssemblyHash
        bepinexVersion     = '5.4.22.0'
        bepinexArchive     = $ArchiveName
        bepinexZipSha256   = (Get-Sha256Hex (Join-Path $pkg 'dependencies\BepInEx_x64_5.4.22.0.zip'))
        files              = @(
            [ordered]@{ path = 'BepInEx/plugins/SilkConnect.dll'; sha256 = (Get-Sha256Hex $pSc) },
            [ordered]@{ path = 'BepInEx/plugins/SSMP/SSMP.dll'; sha256 = (Get-Sha256Hex $pSsmp) },
            [ordered]@{ path = 'BepInEx/plugins/SSMP/BouncyCastle.Cryptography.dll'; sha256 = (Get-Sha256Hex $pBc) }
        )
        optionalPackages   = @(
            [ordered]@{
                id              = 'coop-actions'
                name            = 'SilkConnect.CoopActions'
                version         = '0.1.0'
                protocol        = 4
                defaultSelected = $false
                files           = @(
                    [ordered]@{
                        path   = 'BepInEx/plugins/SilkConnect.CoopActions.dll'
                        source = 'payload-optional/coop-actions/BepInEx/plugins/SilkConnect.CoopActions.dll'
                        sha256 = (Get-Sha256Hex $pCoopOpt)
                    }
                )
            }
        )
    }
    $m | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
Write-FixtureManifest

$det = Invoke-InstallerExe $pkg @('--detect')
Assert ($det.Code -eq 0) "EXE --detect failed: $($det.Output)"
Pass 'Standalone 一键安装.exe --detect succeeds through Windows PS 5.1 with broken parent PSModulePath'

# ==============================================================================
# 2. Scenario 1: Vanilla Silksong (NO BepInEx) -> auto-install BepInEx 5.4.22.0 -> uninstall
# ==============================================================================
$ins = Invoke-InstallerExe $pkg @('--inspect', $game1)
Assert ($ins.Code -eq 0) "Inspect vanilla failed: $($ins.Output)"
$insObj = $ins.Output | ConvertFrom-Json
Assert ($insObj.Status -eq 'None') "Expected vanilla Status=None, got $($insObj.Status)"

$res = Invoke-InstallerExe $pkg @('--install', $game1)
Assert ($res.Code -eq 0) "Vanilla install failed: $($res.Output)"
Assert ($res.Output.Contains('BepInEx 5.4.22.0 action: installed')) "Expected action=installed: $($res.Output)"
Assert (Test-Path -LiteralPath (Join-Path $game1 'winhttp.dll') -PathType Leaf) 'Missing winhttp.dll after vanilla install'
Assert (Test-Path -LiteralPath (Join-Path $game1 'doorstop_config.ini') -PathType Leaf) 'Missing doorstop_config.ini after vanilla install'
Assert (Test-Path -LiteralPath (Join-Path $game1 'BepInEx\core\BepInEx.dll') -PathType Leaf) 'Missing BepInEx.dll after vanilla install'
Assert ((Get-Sha256Hex (Join-Path $game1 'BepInEx\plugins\SilkConnect.dll')) -eq (Get-Sha256Hex $pSc)) 'SilkConnect.dll mismatch'
Assert ((Get-Sha256Hex (Join-Path $game1 'BepInEx\plugins\SSMP\SSMP.dll')) -eq (Get-Sha256Hex $pSsmp)) 'SSMP.dll mismatch'
Assert ((Get-Sha256Hex (Join-Path $game1 'BepInEx\plugins\SSMP\BouncyCastle.Cryptography.dll')) -eq (Get-Sha256Hex $pBc)) 'BouncyCastle mismatch'
Assert (!(Test-Path -LiteralPath (Join-Path $game1 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Default install must NOT install optional SilkConnect.CoopActions.dll!'

$insAfter = (Invoke-InstallerExe $pkg @('--inspect', $game1)).Output | ConvertFrom-Json
Assert ($insAfter.Status -eq 'Matching' -and $insAfter.DetectedVersion -eq '5.4.22.0' -and $insAfter.HasSilkConnect -and $insAfter.HasSsmp -and !$insAfter.HasCoopActions -and $insAfter.PackageHasCoopActions) 'Post-vanilla-install inspect did not report Matching + SilkConnect + SSMP + PackageHasCoopActions'

# Verify recursive save backup (including subdirectories, excluding Player.log)
$pointer1 = Join-Path $game1 '.SilkConnectBackups\latest.txt'
$bak1 = (Get-Content -LiteralPath $pointer1 -Raw -Encoding UTF8).Trim()
Assert (Test-Path -LiteralPath (Join-Path $bak1 'saves\1422985855\user1.dat') -PathType Leaf) 'Recursive SteamID save backup missing'
Assert (Test-Path -LiteralPath (Join-Path $bak1 'saves\1422985855\Restore_Points1\restoreData1.dat') -PathType Leaf) 'Recursive Restore_Points save backup missing'
Assert (Test-Path -LiteralPath (Join-Path $bak1 'saves\default\user2.dat') -PathType Leaf) 'Default profile save backup missing'
Assert (!(Test-Path -LiteralPath (Join-Path $bak1 'saves\Player.log'))) 'Transient Player.log should not be copied into saves backup'
Pass 'Vanilla Silksong (no BepInEx) auto-installs BepInEx 5.4.22.0 + SilkConnect + SSMP with recursive save backup'

# Mutate save after install and verify uninstall restores vanilla while NOT rolling back saves
Write-Text (Join-Path $mockSaveDir '1422985855\user1.dat') 'save-slot-1-after-coop-session'
$un1 = Invoke-InstallerExe $pkg @('--uninstall', $game1)
Assert ($un1.Code -eq 0) "Vanilla uninstall failed: $($un1.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $game1 'BepInEx'))) 'Uninstall left BepInEx folder on vanilla game'
Assert (!(Test-Path -LiteralPath (Join-Path $game1 'winhttp.dll'))) 'Uninstall left winhttp.dll on vanilla game'
Assert (!(Test-Path -LiteralPath (Join-Path $game1 'doorstop_config.ini'))) 'Uninstall left doorstop_config.ini on vanilla game'
Assert (!(Test-Path -LiteralPath $pointer1)) 'Uninstall should archive latest.txt pointer'
Assert ((Get-Content -LiteralPath (Join-Path $mockSaveDir '1422985855\user1.dat') -Raw) -eq 'save-slot-1-after-coop-session') 'Uninstall rolled back current save!'
$un1Again = Invoke-InstallerExe $pkg @('--uninstall', $game1)
Assert ($un1Again.Code -eq 0 -and $un1Again.Output.Contains('Nothing to uninstall')) 'Second uninstall should cleanly report nothing to uninstall'
Pass 'Vanilla uninstall cleanly removes installer-managed BepInEx, preserves current saves, and is idempotent'

# ==============================================================================
# 3. Scenario 2: Matching BepInEx 5.4.22.0 + third-party mod + custom skin + loose SSMP.dll -> update -> uninstall
# ==============================================================================
$gameMatch = Join-Path $OutputRoot 'matching-bepinex-game'
New-MockGame $gameMatch
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameMatch
Write-Text (Join-Path $gameMatch 'BepInEx\plugins\OtherMod.dll') 'third-party-mod-binary'
Write-Text (Join-Path $gameMatch 'BepInEx\config\OtherMod.cfg') 'setting=true'
Write-Text (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect\Skins\HornetCustom.png') 'player-custom-skin'
Write-Text (Join-Path $gameMatch 'BepInEx\plugins\SSMP.dll') 'old-loose-ssmp'

$insMatch = (Invoke-InstallerExe $pkg @('--inspect', $gameMatch)).Output | ConvertFrom-Json
Assert ($insMatch.Status -eq 'Matching' -and $insMatch.OtherModCount -eq 1) "Matching inspect wrong: $($insMatch | ConvertTo-Json -Compress)"

$resMatch = Invoke-InstallerExe $pkg @('--install', $gameMatch)
Assert ($resMatch.Code -eq 0 -and $resMatch.Output.Contains('BepInEx 5.4.22.0 action: preserved')) "Matching install failed: $($resMatch.Output)"
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'third-party-mod-binary') 'OtherMod.dll modified'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\config\OtherMod.cfg') -Raw) -eq 'setting=true') 'OtherMod.cfg lost'
Assert (!(Test-Path -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\SSMP.dll'))) 'Loose duplicate SSMP.dll was not moved aside'
Assert ((Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll')) -eq (Get-Sha256Hex $pSc)) 'SilkConnect.dll not installed'
Pass 'Matching BepInEx 5.4.22.0 preserves BepInEx/OtherMod/skins and eliminates duplicate loose SSMP.dll'

# In-place update with user runtime config and open custom skin handle
$ptrMatch = Join-Path $gameMatch '.SilkConnectBackups\latest.txt'
$ptrMatchHash = Get-Sha256Hex $ptrMatch
Write-Text (Join-Path $gameMatch 'BepInEx\plugins\SSMP\authorized.json') '{"admins":["host"]}'
Write-Text $pSc 'silkconnect-v2-updated-payload'
Write-FixtureManifest -Version '0.1.1'
$skinFile = Join-Path $gameMatch 'BepInEx\plugins\SilkConnect\Skins\HornetCustom.png'
$skinStream = [IO.File]::Open($skinFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $resUpd = Invoke-InstallerExe $pkg @('--install', $gameMatch)
} finally { $skinStream.Dispose() }
Assert ($resUpd.Code -eq 0) "In-place update failed: $($resUpd.Output)"
Assert ((Get-Sha256Hex $ptrMatch) -eq $ptrMatchHash) 'Update overwrote original uninstall baseline pointer'
Assert ((Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll')) -eq (Get-Sha256Hex $pSc)) 'Update did not replace SilkConnect.dll'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\SSMP\authorized.json') -Raw) -eq '{"admins":["host"]}') 'Update lost SSMP authorized.json'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'third-party-mod-binary') 'Update lost OtherMod.dll'
Pass 'In-place update succeeds with open skin file and preserves baseline pointer, SSMP config, and other mods'

# Locked SilkConnect.dll during update triggers complete rollback
Write-Text $pSc 'silkconnect-v3-will-fail-locked'
Write-Text $pSsmp 'ssmp-v3-will-rollback'
Write-FixtureManifest -Version '0.1.2'
$prevScHash = Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll')
$prevSsmpHash = Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SSMP\SSMP.dll')
$lockStream = [IO.File]::Open((Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $resLocked = Invoke-InstallerExe $pkg @('--install', $gameMatch)
} finally { $lockStream.Dispose() }
Assert ($resLocked.Code -ne 0 -and $resLocked.Output.Contains('Pre-install files restored.')) "Locked update did not fail+rollback cleanly: $($resLocked.Output)"
Assert ((Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll')) -eq $prevScHash) 'Locked SilkConnect.dll changed'
Assert ((Get-Sha256Hex (Join-Path $gameMatch 'BepInEx\plugins\SSMP\SSMP.dll')) -eq $prevSsmpHash) 'SSMP.dll not rolled back after locked failure'
Assert ((Get-Sha256Hex $ptrMatch) -eq $ptrMatchHash) 'Failed locked update modified baseline pointer'
Pass 'Locked DLL during update fails cleanly and rolls back all payload writes'

# Restore manifest payload to v1 for remaining tests, then uninstall matching game
Write-Text $pSc 'silkconnect-v1-payload'
Write-Text $pSsmp 'ssmp-v1-payload'
Write-FixtureManifest -Version '0.1.0'
$unMatch = Invoke-InstallerExe $pkg @('--uninstall', $gameMatch)
Assert ($unMatch.Code -eq 0) "Matching uninstall failed: $($unMatch.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\SilkConnect.dll'))) 'Uninstall left SilkConnect.dll'
Assert (!(Test-Path -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\SSMP'))) 'Uninstall left SSMP folder'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\SSMP.dll') -Raw) -eq 'old-loose-ssmp') 'Uninstall did not restore original loose SSMP.dll'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'third-party-mod-binary') 'Uninstall damaged OtherMod.dll'
Assert ((Get-Content -LiteralPath (Join-Path $gameMatch 'BepInEx\config\OtherMod.cfg') -Raw) -eq 'setting=true') 'Uninstall damaged OtherMod.cfg'
Assert (Test-Path -LiteralPath (Join-Path $gameMatch 'BepInEx\core\BepInEx.dll') -PathType Leaf) 'Uninstall removed pre-existing BepInEx 5.4.22.0!'
Pass 'Matching-mode uninstall removes SilkConnect/SSMP, restores original loose SSMP, and keeps BepInEx 5.4.22.0 + OtherMod intact'

# ==============================================================================
# 4. Scenario 3: Mismatched BepInEx 5 (real PE DLL 5.4.23.2) + old mods -> error -> force-replace -> uninstall restores old!
# ==============================================================================
$gameWrongVer = Join-Path $OutputRoot 'mismatch-bepinex-5423'
New-MockGame $gameWrongVer
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameWrongVer
New-VersionedPeDll -OutPath (Join-Path $gameWrongVer 'BepInEx\core\BepInEx.dll') -FileVersion '5.4.23.2'
Write-Text (Join-Path $gameWrongVer 'BepInEx\plugins\OldVersionMod.dll') 'old-mod-for-5423'
Write-Text (Join-Path $gameWrongVer 'BepInEx\patchers\OldPatcher.dll') 'old-patcher-for-5423'
$oldCoreHash = Get-Sha256Hex (Join-Path $gameWrongVer 'BepInEx\core\BepInEx.dll')

$insWrong = (Invoke-InstallerExe $pkg @('--inspect', $gameWrongVer)).Output | ConvertFrom-Json
Assert ($insWrong.Status -eq 'Mismatch' -and $insWrong.DetectedVersion -eq '5.4.23.2' -and $insWrong.Reason -eq 'VersionMismatch' -and $insWrong.OtherModCount -eq 2) "Mismatch 5.4.23.2 inspect failed: $($insWrong | ConvertTo-Json -Compress)"

$failWrong = Invoke-InstallerExe $pkg @('--install', $gameWrongVer)
Assert ($failWrong.Code -ne 0) 'Mismatched BepInEx 5.4.23.2 was NOT rejected by default!'
Assert ($failWrong.Output.Contains('[BEPINEX_VERSION_MISMATCH]') -and $failWrong.Output.Contains('detected=5.4.23.2') -and $failWrong.Output.Contains('otherMods=2') -and $failWrong.Output.Contains('forcibly delete')) "Missing mismatch header/warning: $($failWrong.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameWrongVer '.SilkConnectBackups'))) 'Rejected mismatch install should not create backup directory'
Assert ((Get-Sha256Hex (Join-Path $gameWrongVer 'BepInEx\core\BepInEx.dll')) -eq $oldCoreHash) 'Rejected mismatch install modified BepInEx.dll'
Assert (Test-Path -LiteralPath (Join-Path $gameWrongVer 'BepInEx\plugins\OldVersionMod.dll') -PathType Leaf) 'Rejected mismatch install touched OldVersionMod.dll'
Pass 'Mismatched BepInEx 5.4.23.2 is rejected by default with structured error/warning and leaves files untouched'

$forceRes = Invoke-InstallerExe $pkg @('--install', $gameWrongVer, '--force-replace-bepinex')
Assert ($forceRes.Code -eq 0 -and $forceRes.Output.Contains('BepInEx 5.4.22.0 action: replaced')) "Force-replace failed: $($forceRes.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameWrongVer 'BepInEx\plugins\OldVersionMod.dll'))) 'Force-replace did not delete OldVersionMod.dll!'
Assert (!(Test-Path -LiteralPath (Join-Path $gameWrongVer 'BepInEx\patchers\OldPatcher.dll'))) 'Force-replace did not delete OldPatcher.dll!'
$insAfterForce = (Invoke-InstallerExe $pkg @('--inspect', $gameWrongVer)).Output | ConvertFrom-Json
Assert ($insAfterForce.Status -eq 'Matching' -and $insAfterForce.DetectedVersion -eq '5.4.22.0' -and $insAfterForce.OtherModCount -eq 0 -and $insAfterForce.HasSilkConnect) 'Post-force-replace inspect did not report clean 5.4.22.0'
Pass '--force-replace-bepinex backs up and deletes old BepInEx 5.4.23.2 + mods, installing clean BepInEx 5.4.22.0 + SilkConnect'

$unForce = Invoke-InstallerExe $pkg @('--uninstall', $gameWrongVer)
Assert ($unForce.Code -eq 0) "Uninstall after force-replace failed: $($unForce.Output)"
Assert ((Get-Sha256Hex (Join-Path $gameWrongVer 'BepInEx\core\BepInEx.dll')) -eq $oldCoreHash) 'Uninstall did not restore original 5.4.23.2 BepInEx.dll'
Assert ((Get-Content -LiteralPath (Join-Path $gameWrongVer 'BepInEx\plugins\OldVersionMod.dll') -Raw) -eq 'old-mod-for-5423') 'Uninstall did not restore OldVersionMod.dll'
Assert ((Get-Content -LiteralPath (Join-Path $gameWrongVer 'BepInEx\patchers\OldPatcher.dll') -Raw) -eq 'old-patcher-for-5423') 'Uninstall did not restore OldPatcher.dll'
Assert (!(Test-Path -LiteralPath (Join-Path $gameWrongVer 'BepInEx\plugins\SilkConnect.dll'))) 'Uninstall left SilkConnect.dll after restoring old BepInEx'
Pass 'Uninstall after force-replace completely restores original BepInEx 5.4.23.2 and its old mods'

# ==============================================================================
# 5. Scenario 4: BepInEx 6 (BepInEx.Unity.Mono.dll + .doorstop_version)
# ==============================================================================
$gameBep6 = Join-Path $OutputRoot 'mismatch-bepinex-6'
New-MockGame $gameBep6
New-VersionedPeDll -OutPath (Join-Path $gameBep6 'BepInEx\core\BepInEx.Unity.Mono.dll') -FileVersion '6.0.0.733' -ProductVersion '6.0.0-be.733'
Write-Text (Join-Path $gameBep6 '.doorstop_version') '4.3.0'
Write-Text (Join-Path $gameBep6 'winhttp.dll') 'doorstop4-placeholder'
Write-Text (Join-Path $gameBep6 'doorstop_config.ini') "[General]`r`nenabled = true`r`ntarget_assembly = BepInEx\core\BepInEx.Unity.Mono.Preloader.dll`r`n"
Write-Text (Join-Path $gameBep6 'BepInEx\plugins\Bep6Mod.dll') 'bep6-mod'

$ins6 = (Invoke-InstallerExe $pkg @('--inspect', $gameBep6)).Output | ConvertFrom-Json
Assert ($ins6.Status -eq 'Mismatch' -and $ins6.Reason -eq 'BepInEx6Detected') "BepInEx 6 not detected: $($ins6 | ConvertTo-Json -Compress)"
$fail6 = Invoke-InstallerExe $pkg @('--install', $gameBep6)
Assert ($fail6.Code -ne 0 -and $fail6.Output.Contains('[BEPINEX_VERSION_MISMATCH]') -and $fail6.Output.Contains('BepInEx6Detected')) 'BepInEx 6 not rejected without force'
$force6 = Invoke-InstallerExe $pkg @('--install', $gameBep6, '--force-replace-bepinex')
Assert ($force6.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $gameBep6 '.doorstop_version')) -and !(Test-Path -LiteralPath (Join-Path $gameBep6 'BepInEx\plugins\Bep6Mod.dll'))) 'BepInEx 6 force-replace failed'
$un6 = Invoke-InstallerExe $pkg @('--uninstall', $gameBep6)
Assert ($un6.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $gameBep6 '.doorstop_version')) -and (Test-Path -LiteralPath (Join-Path $gameBep6 'BepInEx\plugins\Bep6Mod.dll'))) 'BepInEx 6 uninstall restore failed'
Pass 'BepInEx 6 + Doorstop 4 rejected by default, cleanly replaced with force, and fully restored on uninstall'

# ==============================================================================
# 6. Scenario 5: Incomplete / Disabled / Doorstop-4-mixed BepInEx cases
# ==============================================================================
$gameNoWinhttp = Join-Path $OutputRoot 'partial-no-winhttp'
New-MockGame $gameNoWinhttp
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameNoWinhttp
Remove-Item -LiteralPath (Join-Path $gameNoWinhttp 'winhttp.dll') -Force
$rNoW = Invoke-InstallerExe $pkg @('--install', $gameNoWinhttp)
Assert ($rNoW.Code -ne 0 -and $rNoW.Output.Contains('MissingWinhttpDll')) "Missing winhttp.dll not caught: $($rNoW.Output)"

$gameDisabledIni = Join-Path $OutputRoot 'partial-disabled-ini'
New-MockGame $gameDisabledIni
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameDisabledIni
$iniDisabled = (Get-Content -LiteralPath (Join-Path $gameDisabledIni 'doorstop_config.ini') -Raw) -replace 'enabled=true', 'enabled=false'
Write-Text (Join-Path $gameDisabledIni 'doorstop_config.ini') $iniDisabled
$rDis = Invoke-InstallerExe $pkg @('--install', $gameDisabledIni)
Assert ($rDis.Code -ne 0 -and $rDis.Output.Contains('DoorstopConfigInvalid')) "Disabled doorstop_config.ini not caught: $($rDis.Output)"

$gameDoorstop4 = Join-Path $OutputRoot 'partial-doorstop4-marker'
New-MockGame $gameDoorstop4
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameDoorstop4
Write-Text (Join-Path $gameDoorstop4 '.doorstop_version') '4.3.0'
$rD4 = Invoke-InstallerExe $pkg @('--install', $gameDoorstop4)
Assert ($rD4.Code -ne 0 -and $rD4.Output.Contains('Doorstop4ArtifactPresent')) "Doorstop 4 marker not caught: $($rD4.Output)"
Pass 'Incomplete BepInEx (missing winhttp.dll, disabled doorstop_config.ini, .doorstop_version) rejected without force'

# ==============================================================================
# 7. Scenario 6: Security, checksums, game version warning/strict, manual fallback, alias EXE
# ==============================================================================
# 7a. Tampered payload rejected before creating backups
$origScBytes = [IO.File]::ReadAllText($pSc)
Write-Text $pSc 'tampered-payload'
$gameTamper = Join-Path $OutputRoot 'tamper-game'
New-MockGame $gameTamper
$rTamper = Invoke-InstallerExe $pkg @('--install', $gameTamper)
Write-Text $pSc $origScBytes
Assert ($rTamper.Code -ne 0 -and $rTamper.Output.Contains('Payload checksum mismatch') -and !(Test-Path -LiteralPath (Join-Path $gameTamper '.SilkConnectBackups'))) 'Tampered payload not rejected cleanly'

# 7b. Manifest path traversal rejected
Write-FixtureManifest -ArchiveName '../escape.zip'
$rTrav = Invoke-InstallerExe $pkg @('--install', $gameTamper)
Write-FixtureManifest
Assert ($rTrav.Code -ne 0 -and $rTrav.Output.Contains('Invalid BepInEx archive filename')) 'Archive path traversal not rejected'

# 7c. Different Assembly-CSharp.dll hash -> warns by default, fails under --strict-game-version
$gameOtherVer = Join-Path $OutputRoot 'other-game-version'
New-MockGame $gameOtherVer -AssemblyContent 'different-patch-assembly-csharp'
$rStrict = Invoke-InstallerExe $pkg @('--install', $gameOtherVer, '--strict-game-version')
Assert ($rStrict.Code -ne 0 -and $rStrict.Output.Contains('Unsupported game assembly') -and !(Test-Path -LiteralPath (Join-Path $gameOtherVer '.SilkConnectBackups'))) '--strict-game-version did not reject different assembly'
$rWarn = Invoke-InstallerExe $pkg @('--install', $gameOtherVer) -ExeName 'SilkConnectInstaller.exe'
Assert ($rWarn.Code -eq 0 -and $rWarn.Output.Contains('[GAME_VERSION_WARNING]')) "Default install on different game hash did not emit warning: $($rWarn.Output)"

# 7d. Manual-unzip uninstall fallback (no .SilkConnectBackups\latest.txt)
$gameManual = Join-Path $OutputRoot 'manual-extracted-game'
New-MockGame $gameManual
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameManual
Write-Text (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.dll') 'manual-sc'
Write-Text (Join-Path $gameManual 'BepInEx\plugins\SSMP\SSMP.dll') 'manual-ssmp'
Write-Text (Join-Path $gameManual 'BepInEx\plugins\OtherMod.dll') 'keep-me'
$rManUn = Invoke-InstallerExe $pkg @('--uninstall', $gameManual) -ExeName 'SilkConnectInstaller.exe'
Assert ($rManUn.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.dll')) -and !(Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\plugins\SSMP')) -and (Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\plugins\OtherMod.dll')) -and (Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\core\BepInEx.dll'))) 'Manual fallback uninstall failed'
Pass 'Tamper check, path-traversal guard, game version warning/strict mode, SilkConnectInstaller.exe alias, and manual-install uninstall all verified'

# ==============================================================================
# 7.5. Scenario 7: Optional bundled SilkConnect.CoopActions (default off, opt-in, update, single-removal, rollback, uninstall)
# ==============================================================================
# 7.5a. CLI mutual exclusion
$rMutex = Invoke-InstallerExe $pkg @('--install', $game1, '--with-coop-actions', '--without-coop-actions')
Assert ($rMutex.Code -eq 2) "Expected exit code 2 for mutually exclusive CoopActions flags, got $($rMutex.Code)"

# 7.5b. Vanilla install WITH --with-coop-actions -> installs CoopActions -> uninstall restores pure vanilla
$gameOptVan = Join-Path $OutputRoot 'optional-coop-vanilla'
New-MockGame $gameOptVan
$rOptVan = Invoke-InstallerExe $pkg @('--install', $gameOptVan, '--with-coop-actions')
Assert ($rOptVan.Code -eq 0 -and $rOptVan.Output.Contains('CoopActions action: installed')) "Vanilla --with-coop-actions failed: $($rOptVan.Output)"
Assert ((Get-Sha256Hex (Join-Path $gameOptVan 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq (Get-Sha256Hex $pCoopOpt)) 'CoopActions DLL hash mismatch on vanilla opt-in'
$insOptVan = (Invoke-InstallerExe $pkg @('--inspect', $gameOptVan)).Output | ConvertFrom-Json
Assert ($insOptVan.HasCoopActions -and $insOptVan.OtherModCount -eq 0) "Inspect after opt-in wrong: $($insOptVan | ConvertTo-Json -Compress)"
$uOptVan = Invoke-InstallerExe $pkg @('--uninstall', $gameOptVan)
Assert ($uOptVan.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $gameOptVan 'BepInEx'))) 'Vanilla opt-in uninstall did not restore pure vanilla'
Pass 'Vanilla install with --with-coop-actions installs CoopActions cleanly and uninstall restores pure vanilla'

# 7.5c. Matching BepInEx: first install WITHOUT CoopActions -> later add WITH --with-coop-actions -> single-remove WITH --without-coop-actions -> re-add & uninstall cleans BOTH!
$gameOptMatch = Join-Path $OutputRoot 'optional-coop-matching'
New-MockGame $gameOptMatch
Expand-ZipSafe -ZipPath $realBepZip -DestinationDir $gameOptMatch
Write-Text (Join-Path $gameOptMatch 'BepInEx\plugins\OtherMod.dll') 'keep-other-mod'

$rStep1 = Invoke-InstallerExe $pkg @('--install', $gameOptMatch)
Assert ($rStep1.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Default matching install should NOT install CoopActions'

# Add nested duplicate before opting in
$nestedOldCoop = Join-Path $gameOptMatch 'BepInEx\plugins\LegacyCoop\SilkConnect.CoopActions.dll'
Write-Text $nestedOldCoop 'legacy-nested-coop'
$rStep2 = Invoke-InstallerExe $pkg @('--install', $gameOptMatch, '--with-coop-actions')
Assert ($rStep2.Code -eq 0 -and !(Test-Path -LiteralPath $nestedOldCoop) -and (Get-Sha256Hex (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq (Get-Sha256Hex $pCoopOpt)) 'Opt-in update did not install CoopActions and move nested duplicate'

# Single-remove CoopActions via --without-coop-actions while keeping SilkConnect + SSMP + OtherMod!
$rStep3 = Invoke-InstallerExe $pkg @('--install', $gameOptMatch, '--without-coop-actions')
Assert ($rStep3.Code -eq 0 -and $rStep3.Output.Contains('CoopActions action: removed')) "Single removal via --without-coop-actions failed: $($rStep3.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) '--without-coop-actions left CoopActions DLL behind'
Assert (Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.dll') -PathType Leaf) '--without-coop-actions removed SilkConnect!'
Assert ((Get-Content -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'keep-other-mod') '--without-coop-actions touched OtherMod!'

# Re-add CoopActions, test locked rollback on CoopActions update, then full uninstall removes SilkConnect + CoopActions and restores original nested duplicate!
$rStep4 = Invoke-InstallerExe $pkg @('--install', $gameOptMatch, '--with-coop-actions')
Assert ($rStep4.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll') -PathType Leaf)) 'Re-adding CoopActions failed'

$prevCoopHash = Get-Sha256Hex (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll')
Write-Text $pCoopOpt 'coop-actions-v2-locked-rollback'
Write-FixtureManifest -Version '0.1.3'
$coopLock = [IO.File]::Open((Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $rCoopLocked = Invoke-InstallerExe $pkg @('--install', $gameOptMatch, '--with-coop-actions')
} finally { $coopLock.Dispose() }
Assert ($rCoopLocked.Code -ne 0 -and $rCoopLocked.Output.Contains('Pre-install files restored.')) "Locked CoopActions update did not roll back cleanly: $($rCoopLocked.Output)"
Assert ((Get-Sha256Hex (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq $prevCoopHash) 'Locked CoopActions DLL was corrupted!'

# Tampered optional payload rejected before backup
Write-Text $pCoopOpt 'tampered-optional-coop'
$rOptTamper = Invoke-InstallerExe $pkg @('--install', $gameOptMatch, '--with-coop-actions')
Assert ($rOptTamper.Code -ne 0 -and $rOptTamper.Output.Contains('Optional payload checksum mismatch')) 'Tampered optional payload not rejected!'
Write-Text $pCoopOpt 'coop-actions-v1-payload'
Write-FixtureManifest -Version '0.1.0'

$uOptMatch = Invoke-InstallerExe $pkg @('--uninstall', $gameOptMatch)
Assert ($uOptMatch.Code -eq 0) "Uninstall after post-baseline CoopActions failed: $($uOptMatch.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.dll'))) 'Uninstall left SilkConnect.dll'
Assert (!(Test-Path -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Uninstall left post-baseline SilkConnect.CoopActions.dll behind!'
Assert ((Get-Content -LiteralPath $nestedOldCoop -Raw) -eq 'legacy-nested-coop') 'Uninstall did not restore original nested CoopActions duplicate'
Assert ((Get-Content -LiteralPath (Join-Path $gameOptMatch 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'keep-other-mod') 'Uninstall damaged OtherMod.dll'
Pass 'Optional CoopActions lifecycle verified (default-off, opt-in update, single-remove, locked rollback, tamper guard, full baseline uninstall)'

# ==============================================================================
# 8. Optional Real Silksong End-to-End Smoke Test (vanilla isolated clone -> packaged ZIP installer -> launch -> uninstall)
# ==============================================================================
if ($WithRealGameSmoke) {
    if (!$PackageZip) {
        $PackageZip = Join-Path $repo 'artifacts\releases\SilkConnect-0.1.0-test-windows.zip'
    }
    Assert (Test-Path -LiteralPath $PackageZip -PathType Leaf) "Release ZIP not found for smoke test: $PackageZip"

    $extractedPkg = Join-Path $OutputRoot 'extracted-release-package'
    Expand-ZipSafe -ZipPath $PackageZip -DestinationDir $extractedPkg

    # Provision a clean isolated Silksong clone via Start-Debug.ps1 -NoHarness? Better: clone directly from Steam
    # with hardlinked Data assets + isolated globalgamemanagers company redirect, and NO BepInEx at all!
    $smokeRoot = Join-Path $OutputRoot 'real-vanilla-smoke'
    $smokeGame = Join-Path $smokeRoot 'game'
    $smokeSave = Join-Path $smokeRoot 'saves'
    [void][IO.Directory]::CreateDirectory($smokeGame)
    [void][IO.Directory]::CreateDirectory($smokeSave)

    # Copy top-level vanilla Unity runtime files (explicitly excluding BepInEx/doorstop/logs/backups/steam_api64.dll)
    $skipRootNames = @('BepInEx', 'winhttp.dll', 'doorstop_config.ini', 'changelog.txt', '.doorstop_version', '.SilkConnectBackups', 'steam_api64.dll')
    foreach ($item in @(Get-ChildItem -LiteralPath $GamePath)) {
        if ($skipRootNames -icontains $item.Name) { continue }
        if ($item.Name -like 'doorstop*' -or $item.Name -like '*.log') { continue }
        $dst = Join-Path $smokeGame $item.Name
        if ($item.PSIsContainer) {
            if ($item.Name -ieq 'Hollow Knight Silksong_Data') {
                # Use NTFS hardlinks for fast zero-extra-disk copy of read-only Unity assets
                if (!('SilkConnectInstallerHardLink' -as [type])) {
                    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SilkConnectInstallerHardLink {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
"@
                }
                $srcData = $item.FullName
                foreach ($dir in @(Get-ChildItem -LiteralPath $srcData -Directory -Recurse)) {
                    $relDir = $dir.FullName.Substring($srcData.Length + 1)
                    [void][IO.Directory]::CreateDirectory((Join-Path $dst $relDir))
                }
                [void][IO.Directory]::CreateDirectory($dst)
                foreach ($f in @(Get-ChildItem -LiteralPath $srcData -File -Recurse)) {
                    if ($f.Name -ieq 'steam_api64.dll') { continue }
                    $relF = $f.FullName.Substring($srcData.Length + 1)
                    $targetF = Join-Path $dst $relF
                    if ($relF -ieq 'globalgamemanagers' -or $relF -ieq 'boot.config') {
                        [IO.File]::Copy($f.FullName, $targetF, $true)
                    } else {
                        if (![SilkConnectInstallerHardLink]::CreateHardLinkW($targetF, $f.FullName, [IntPtr]::Zero)) {
                            [IO.File]::Copy($f.FullName, $targetF, $true)
                        }
                    }
                }
            } else {
                Copy-Tree -SourceDir $item.FullName -DestDir $dst -ExcludeFileNames @('steam_api64.dll')
            }
        } else {
            [IO.File]::Copy($item.FullName, $dst, $true)
        }
    }

    # Isolate Unity LocalLow save path ('Team Cherry' -> 'SilkInstSmk', exact 11 ASCII bytes) and remove single-instance
    $isolatedCompany = 'SilkInstSmk'
    $ggmPath = Join-Path $smokeGame 'Hollow Knight Silksong_Data\globalgamemanagers'
    $ggmBytes = [IO.File]::ReadAllBytes($ggmPath)
    $ggmView = [Text.Encoding]::ASCII.GetString($ggmBytes)
    $tcOffset = $ggmView.IndexOf('Team Cherry', [StringComparison]::Ordinal)
    Assert ($tcOffset -ge 4 -and $ggmView.LastIndexOf('Team Cherry', [StringComparison]::Ordinal) -eq $tcOffset -and [BitConverter]::ToInt32($ggmBytes, $tcOffset - 4) -eq 11) 'Unexpected globalgamemanagers company layout'
    $isoCompanyBytes = [Text.Encoding]::ASCII.GetBytes($isolatedCompany)
    [Array]::Copy($isoCompanyBytes, 0, $ggmBytes, $tcOffset, $isoCompanyBytes.Length)
    [IO.File]::WriteAllBytes($ggmPath, $ggmBytes)
    $bootPath = Join-Path $smokeGame 'Hollow Knight Silksong_Data\boot.config'
    [IO.File]::WriteAllText($bootPath, ([IO.File]::ReadAllText($bootPath) -replace '(?m)^single-instance=\r?\n', ''), (New-Object Text.UTF8Encoding $false))

    # Verify our isolated game starts pure vanilla (Status == None)
    $smokeInspectBefore = (Invoke-InstallerExe $extractedPkg @('--inspect', $smokeGame)).Output | ConvertFrom-Json
    Assert ($smokeInspectBefore.Status -eq 'None') "Isolated vanilla game was not clean (Status=$($smokeInspectBefore.Status))"

    # Install using the REAL packaged 一键安装.exe!
    $smokeInst = Invoke-InstallerExe $extractedPkg @('--install', $smokeGame)
    Assert ($smokeInst.Code -eq 0 -and $smokeInst.Output.Contains('BepInEx 5.4.22.0 action: installed') -and !$smokeInst.Output.Contains('[GAME_VERSION_WARNING]')) "Packaged installer failed on real isolated Silksong: $($smokeInst.Output)"

    $bepLog = Join-Path $smokeGame 'BepInEx\LogOutput.log'
    $launchPsi = New-Object Diagnostics.ProcessStartInfo
    $launchPsi.FileName = Join-Path $smokeGame 'Hollow Knight Silksong.exe'
    $launchPsi.Arguments = '-screen-fullscreen 0 -screen-width 1280 -screen-height 720'
    $launchPsi.WorkingDirectory = $smokeGame
    $launchPsi.UseShellExecute = $false
    $launchPsi.WindowStyle = [Diagnostics.ProcessWindowStyle]::Normal
    $launchPsi.EnvironmentVariables['SILKCONNECT_MUTE_AUDIO'] = '1'
    $gameProc = [Diagnostics.Process]::Start($launchPsi)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        $loadedOk = $false
        while ([DateTime]::UtcNow -lt $deadline) {
            if ($gameProc.HasExited) { throw "Silksong smoke process exited early with code $($gameProc.ExitCode)." }
            if (Test-Path -LiteralPath $bepLog -PathType Leaf) {
                $logText = ''
                try {
                    $fs = [IO.File]::Open($bepLog, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
                    try {
                        $sr = New-Object IO.StreamReader $fs
                        $logText = $sr.ReadToEnd()
                    } finally { $fs.Dispose() }
                } catch { }
                if ($logText -match 'Chainloader startup complete') {
                    Start-Sleep -Seconds 2
                    $loadedOk = $true
                    break
                }
            }
            Start-Sleep -Milliseconds 300
        }
        Assert $loadedOk 'Timed out waiting for BepInEx Chainloader startup complete in real Silksong smoke test.'
    } finally {
        if (!$gameProc.HasExited) {
            $gameProc.Kill()
            [void]$gameProc.WaitForExit(8000)
        }
        $gameProc.Dispose()
        $isolatedLocalLow = Join-Path ([Environment]::GetFolderPath('UserProfile')) ("AppData\LocalLow\$isolatedCompany")
        if (Test-Path -LiteralPath $isolatedLocalLow) {
            Remove-Item -LiteralPath $isolatedLocalLow -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # Verify zero leftover Silksong processes before reading final log & uninstalling
    . (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')
    Assert-NoLeftoverSilksongProcesses

    $finalLog = Get-Content -LiteralPath $bepLog -Raw -Encoding UTF8
    [IO.File]::WriteAllText((Join-Path $OutputRoot 'real-smoke-BepInEx.log'), $finalLog, (New-Object Text.UTF8Encoding $false))
    Assert ($finalLog -match 'BepInEx 5\.4\.22\.0') 'BepInEx 5.4.22.0 banner missing from real Silksong log'
    Assert ($finalLog -match 'Loading \[SSMP 0\.3\.1\.0\]') 'SSMP 0.3.1.0 did not load in real Silksong'
    $smokeManifest = Get-Content -LiteralPath (Join-Path $extractedPkg 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $expectedPluginVersion = ([regex]::Match([string]$smokeManifest.version, '^\d+\.\d+\.\d+')).Value
    Assert (![string]::IsNullOrEmpty($expectedPluginVersion)) "Manifest version missing major.minor.patch: $($smokeManifest.version)"
    $scLoaded = @([regex]::Matches($finalLog, ('Loading \[SilkConnect[^\]]+' + [regex]::Escape($expectedPluginVersion) + '\]')))
    Assert ($scLoaded.Count -eq 9) "Expected all 9 SilkConnect $expectedPluginVersion plugins to load, got $($scLoaded.Count)"
    $scErrors = @($finalLog -split "`r?`n" | Where-Object { $_ -match '^\[Error\s*:' -and $_ -match 'SilkConnect|SSMP' })
    Assert ($scErrors.Count -eq 0) ("Unexpected SilkConnect/SSMP errors during real smoke boot: " + ($scErrors -join ' | '))
    Pass "Real Silksong vanilla-clone boot via packaged 一键安装.exe loaded BepInEx 5.4.22.0 + SSMP 0.3.1.0 + all 9 SilkConnect $expectedPluginVersion plugins with 0 errors"

    # Now uninstall from the real isolated clone and verify pure vanilla restoration!
    $smokeUn = Invoke-InstallerExe $extractedPkg @('--uninstall', $smokeGame)
    Assert ($smokeUn.Code -eq 0) "Real smoke uninstall failed: $($smokeUn.Output)"
    $smokeInspectAfter = (Invoke-InstallerExe $extractedPkg @('--inspect', $smokeGame)).Output | ConvertFrom-Json
    Assert ($smokeInspectAfter.Status -eq 'None') "Real smoke game not restored to vanilla (Status=$($smokeInspectAfter.Status))"
    Remove-Item -LiteralPath $smokeRoot -Recurse -Force -ErrorAction SilentlyContinue
    Pass 'Real Silksong uninstall via packaged 一键安装.exe cleanly restored isolated vanilla game directory'
}

Write-Output "RESULT $script:passed passed, 0 failed"
Write-Output "Evidence: $OutputRoot"
