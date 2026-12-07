<#
.SYNOPSIS
    Removes generated SilkConnect test artifacts without touching source, fixtures, or the selected baseline release.
.DESCRIPTION
    Dry-run by default. Use -Apply to delete generated test output. -IncludeMachineArtifacts additionally removes the known SilkConnect test archive created on 2026-12-07, narrowly named SilkConnect test temp folders, and installer log files under LocalAppData. It intentionally does not clear Windows Event Logs, PowerShell history, Prefetch, Recycle Bin, restore points, or user/game saves.
#>
[CmdletBinding()]
param(
    [string[]]$ProjectRoot = @((Split-Path -Path $PSScriptRoot -Parent)),
    [switch]$IncludeMachineArtifacts,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$targets = [Collections.Generic.List[object]]::new()
$resolvedRoots = [Collections.Generic.List[string]]::new()
$baselineZip = 'SilkConnect-0.1.0-test-coop-performance-fix-windows.zip'
$baselineSum = "$baselineZip.sha256"

function Remove-TreeWithoutFollowingReparsePoint {
    param([Parameter(Mandatory)][string]$LiteralPath)
    $item = Get-Item -LiteralPath $LiteralPath -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName, $false) }
        else { [IO.File]::Delete($item.FullName) }
        return
    }
    if ($item.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) {
            Remove-TreeWithoutFollowingReparsePoint -LiteralPath $child.FullName
        }
        [IO.Directory]::Delete($item.FullName, $false)
    } else {
        [IO.File]::Delete($item.FullName)
    }
}
function Add-CleanupTarget {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$ScopeRoot,
        [Parameter(Mandatory)][string]$Reason,
        [switch]$ExactScope
    )
    if (!(Test-Path -LiteralPath $Path)) { return }
    $full = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $Path).Path)
    $scope = [IO.Path]::GetFullPath($ScopeRoot).TrimEnd('\')
    $inside = $full.StartsWith($scope + '\', [StringComparison]::OrdinalIgnoreCase)
    if ($ExactScope) { $inside = $full.Equals($scope, [StringComparison]::OrdinalIgnoreCase) }
    if (!$inside) { throw "Refusing cleanup path outside its declared scope: $full (scope=$scope)" }
    $item = Get-Item -LiteralPath $full -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to remove a reparse-point target: $full" }
    if (!($targets | Where-Object { $_.Path.Equals($full, [StringComparison]::OrdinalIgnoreCase) })) {
        $targets.Add([pscustomobject]@{ Path=$full; Scope=$scope; Reason=$Reason; IsDirectory=$item.PSIsContainer; ExactScope=[bool]$ExactScope })
    }
}

foreach ($candidateRoot in $ProjectRoot) {
    if (!(Test-Path -LiteralPath $candidateRoot -PathType Container)) { throw "Project root not found: $candidateRoot" }
    $root = (Resolve-Path -LiteralPath $candidateRoot).Path
    if ((Split-Path -Path $root -Leaf) -notin @('SilkConnect', 'SilkConnect-perf-fix')) {
        throw "Unexpected project root name; refusing broad cleanup: $root"
    }
    $resolvedRoots.Add($root)
    $artifactRoot = Join-Path $root 'artifacts'
    if (Test-Path -LiteralPath $artifactRoot -PathType Container) {
        foreach ($child in Get-ChildItem -LiteralPath $artifactRoot -Force) {
            if ($child.Name -eq 'fixtures') { continue }
            if ($child.Name -eq 'releases' -and $child.PSIsContainer) {
                foreach ($release in Get-ChildItem -LiteralPath $child.FullName -Force) {
                    if ($release.Name -in @($baselineZip, $baselineSum)) { continue }
                    Add-CleanupTarget -Path $release.FullName -ScopeRoot $child.FullName -Reason 'non-baseline release output'
                }
                continue
            }
            Add-CleanupTarget -Path $child.FullName -ScopeRoot $artifactRoot -Reason 'generated test artifact'
        }
    }
    foreach ($scopeName in @('src', 'tests', 'scripts')) {
        $scopePath = Join-Path $root $scopeName
        if (!(Test-Path -LiteralPath $scopePath -PathType Container)) { continue }
        foreach ($cache in Get-ChildItem -LiteralPath $scopePath -Directory -Recurse -Force | Where-Object { $_.Name -in @('bin', 'obj', '__pycache__') }) {
            Add-CleanupTarget -Path $cache.FullName -ScopeRoot $scopePath -Reason 'disposable build/cache output'
        }
    }
    $runtimeRoot = Join-Path $root 'test-runtime'
    if (Test-Path -LiteralPath $runtimeRoot -PathType Container) {
        foreach ($slot in Get-ChildItem -LiteralPath $runtimeRoot -Directory -Force | Where-Object Name -in @('Host', 'Guest', 'ThirdClient')) {
            foreach ($log in Get-ChildItem -LiteralPath $slot.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -in @('LogOutput.log', 'Player.log', 'events.jsonl') -or $_.Extension -in @('.dmp', '.log') }) {
                Add-CleanupTarget -Path $log.FullName -ScopeRoot $slot.FullName -Reason 'bounded fixed-slot runtime log'
            }
        }
    }

}

if ($IncludeMachineArtifacts) {
    $projectsParent = Split-Path -Path $resolvedRoots[0] -Parent
    $archiveRoot = Join-Path $projectsParent 'SilkConnect-workspace-archive'
    $expectedArchive = 'E:\projects\SilkConnect-workspace-archive'
    if ([IO.Path]::GetFullPath($archiveRoot) -ine [IO.Path]::GetFullPath($expectedArchive)) {
        throw "Archive path is not the known cleanup archive: $archiveRoot"
    }
    if (Test-Path -LiteralPath $archiveRoot -PathType Container) {
        $children = @(Get-ChildItem -LiteralPath $archiveRoot -Force)
        $expectedChildren = @('20261207-cleanup', '20261207-main-worktree')
        $actualNames = @($children | Select-Object -ExpandProperty Name | Sort-Object)
        $wantedNames = @($expectedChildren | Sort-Object)
        if (($actualNames -join '|') -cne ($wantedNames -join '|')) { throw "Archive contains unexpected items; refusing purge: $($actualNames -join ', ')" }
        $cleanupReadme = Join-Path $archiveRoot '20261207-cleanup\README.txt'
        $mainReadme = Join-Path $archiveRoot '20261207-main-worktree\README.txt'
        if (!(Test-Path -LiteralPath $cleanupReadme) -or !(Test-Path -LiteralPath $mainReadme)) { throw 'Cleanup archive sentinels are missing; refusing purge.' }
        if ((Get-Content -LiteralPath $cleanupReadme -Raw) -notmatch 'SilkConnect workspace cleanup archive') { throw 'Cleanup archive sentinel mismatch.' }
        if ((Get-Content -LiteralPath $mainReadme -Raw) -notmatch 'Generated SilkConnect test profiles archive') { throw 'Main-worktree archive sentinel mismatch.' }
        Add-CleanupTarget -Path $archiveRoot -ScopeRoot $archiveRoot -Reason 'assistant-created SilkConnect test archive' -ExactScope
    }

    $tempRoot = [IO.Path]::GetFullPath($env:TEMP)
    foreach ($temp in Get-ChildItem -LiteralPath $tempRoot -Directory -Force -ErrorAction SilentlyContinue) {
        if ($temp.Name -match '^SilkConnect tools [0-9a-f]{32}$' -or $temp.Name -match '^SilkConnect-p[0-9]+-incomplete-profile-[0-9a-f-]+$') {
            Add-CleanupTarget -Path $temp.FullName -ScopeRoot $tempRoot -Reason 'known SilkConnect test temp directory'
        }
    }
    $installerLogs = Join-Path $env:LOCALAPPDATA 'SilkConnect\Installer'
    if (Test-Path -LiteralPath $installerLogs -PathType Container) {
        foreach ($log in Get-ChildItem -LiteralPath $installerLogs -File -Filter '*.log' -Force) {
            Add-CleanupTarget -Path $log.FullName -ScopeRoot $installerLogs -Reason 'SilkConnect installer test log'
        }
    }
}

if ($Apply) { $modeText = 'APPLY: deleting generated test artifacts' } else { $modeText = 'DRY RUN: no files will be changed; rerun with -Apply to delete' }
Write-Output $modeText
$targets | Sort-Object Path | ForEach-Object {
    if ($_.IsDirectory) { $typeText = 'DIR' } else { $typeText = 'FILE' }
    Write-Output ("{0} | {1} | {2}" -f $typeText, $_.Reason, $_.Path)
}
Write-Output ("Target count: {0}" -f $targets.Count)
if (!$Apply) { return }

$gameProcesses = @(Get-Process -Name '*Silksong*' -ErrorAction SilentlyContinue | Where-Object { $_.Path })
foreach ($target in $targets) {
    $resolved = (Resolve-Path -LiteralPath $target.Path).Path
    if ($target.ExactScope) {
        if (-not $resolved.Equals($target.Scope, [StringComparison]::OrdinalIgnoreCase)) { throw "Exact-scope check failed: $resolved" }
    } elseif (-not $resolved.StartsWith($target.Scope.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Containment check failed: $resolved (scope=$($target.Scope))"
    }
    $item = Get-Item -LiteralPath $resolved -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point appeared before deletion: $resolved" }
    foreach ($process in $gameProcesses) {
        if ($process.Path.StartsWith($resolved.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "A Silksong process is using a cleanup target; stop it first: $($process.Path)"
        }
    }
    Write-Output ("Deleting: {0}" -f $resolved)
    Remove-TreeWithoutFollowingReparsePoint -LiteralPath $resolved
}
Write-Output 'Cleanup complete. Windows system logs, PowerShell history, Prefetch, Recycle Bin, user/game saves, and restore points were intentionally not touched.'
