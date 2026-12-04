[CmdletBinding()]
param(
    [ValidateSet('Status', 'GameCopies', 'OldRuns', 'Full')][string]$Mode = 'Status',
    [string[]]$KeepProfiles = @('p22-song04-a', 'p22-song04-b', 'final-room-a', 'final-room-b'),
    [ValidateRange(0, 100)][int]$KeepRecentRuns = 3,
    [ValidateRange(0, 365)][int]$OlderThanDays = 0,
    [switch]$DryRun,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$profilesRoot = Join-Path $repo 'artifacts\profiles'
$drive = (Split-Path -Qualifier $repo).TrimEnd(':')
$beforeFreeGB = [math]::Round((Get-PSDrive -Name $drive).Free / 1GB, 2)

$runningPaths = @(Get-Process -Name 'Hollow Knight Silksong*' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path } | ForEach-Object { $_.Path.ToLowerInvariant() })

$keepSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in $KeepProfiles) { [void]$keepSet.Add($name) }

$cutoff = if ($OlderThanDays -gt 0) { [DateTime]::UtcNow.AddDays(-$OlderThanDays) } else { [DateTime]::MaxValue }
$rows = @()
$removedGameDirs = 0
$removedRuns = 0
$removedProfiles = 0
$skippedRunning = @()

if (Test-Path -LiteralPath $profilesRoot) {
    foreach ($dir in (Get-ChildItem -LiteralPath $profilesRoot -Directory | Sort-Object Name)) {
        $name = $dir.Name
        $gameDir = Join-Path $dir.FullName 'game'
        $runsDir = Join-Path $dir.FullName 'runs'
        $exePath = (Join-Path $gameDir 'Hollow Knight Silksong.exe').ToLowerInvariant()
        $isRunning = $runningPaths -contains $exePath
        $hasGame = Test-Path -LiteralPath $gameDir
        $runDirs = if (Test-Path -LiteralPath $runsDir) {
            @(Get-ChildItem -LiteralPath $runsDir -Directory | Sort-Object Name)
        } else { @() }

        $gameMB = if ($hasGame) {
            [math]::Round(((Get-ChildItem -LiteralPath $gameDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1MB, 1)
        } else { 0.0 }
        $runsMB = if ($runDirs.Count -gt 0) {
            [math]::Round(((Get-ChildItem -LiteralPath $runsDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1MB, 2)
        } else { 0.0 }

        $action = 'kept'
        if ($isRunning -and $Mode -ne 'Status') {
            $skippedRunning += $name
            $action = 'skipped-running'
        } elseif ($Mode -eq 'GameCopies' -and $hasGame -and !$keepSet.Contains($name)) {
            $item = Get-Item -LiteralPath $gameDir -Force
            if (!($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                if (!$DryRun) {
                    $liveLog = Join-Path $gameDir 'BepInEx\LogOutput.log'
                    if ((Test-Path -LiteralPath $liveLog) -and $runDirs.Count -gt 0) {
                        $destLog = Join-Path $runDirs[-1].FullName 'BepInEx.log'
                        if (!(Test-Path -LiteralPath $destLog)) { Copy-Item -LiteralPath $liveLog -Destination $destLog }
                    }
                    [IO.Directory]::Delete($gameDir, $true)
                }
                $removedGameDirs++
                $action = if ($DryRun) { 'would-remove-game' } else { 'removed-game' }
            }
        } elseif ($Mode -eq 'OldRuns' -and $runDirs.Count -gt $KeepRecentRuns) {
            $candidates = $runDirs | Select-Object -First ($runDirs.Count - $KeepRecentRuns)
            $deletedHere = 0
            foreach ($oldRun in $candidates) {
                if ($OlderThanDays -gt 0 -and $oldRun.LastWriteTimeUtc -gt $cutoff) { continue }
                # Preserve pinned reference runs in final-room-a/b.
                if ($name -in @('final-room-a', 'final-room-b') -and
                    $oldRun.Name -in @('20261128-203500-046-9d721b92', '20261128-203555-260-ef75d811')) { continue }
                if (!$DryRun) { [IO.Directory]::Delete($oldRun.FullName, $true) }
                $removedRuns++
                $deletedHere++
            }
            if ($deletedHere -gt 0) { $action = if ($DryRun) { "would-prune-$deletedHere-runs" } else { "pruned-$deletedHere-runs" } }
        } elseif ($Mode -eq 'Full' -and !$keepSet.Contains($name)) {
            if ($OlderThanDays -eq 0 -or $dir.LastWriteTimeUtc -le $cutoff) {
                if (!$DryRun) { [IO.Directory]::Delete($dir.FullName, $true) }
                $removedProfiles++
                $action = if ($DryRun) { 'would-remove-profile' } else { 'removed-profile' }
            }
        }

        $rows += [ordered]@{
            profile = $name
            running = $isRunning
            hasGame = $hasGame
            gameMB = $gameMB
            runs = $runDirs.Count
            runsMB = $runsMB
            action = $action
        }
    }
}

$afterFreeGB = [math]::Round((Get-PSDrive -Name $drive).Free / 1GB, 2)
$summary = [ordered]@{
    mode = $Mode
    dryRun = [bool]$DryRun
    drive = $drive
    freeBeforeGB = $beforeFreeGB
    freeAfterGB = $afterFreeGB
    reclaimedGB = [math]::Round($afterFreeGB - $beforeFreeGB, 2)
    totalProfiles = $rows.Count
    removedGameDirs = $removedGameDirs
    removedRuns = $removedRuns
    removedProfiles = $removedProfiles
    skippedRunning = $skippedRunning
    profiles = $rows
}

if ($Json) {
    Write-Output ($summary | ConvertTo-Json -Depth 5 -Compress)
} else {
    Write-Output "Clean-DebugProfiles [$Mode] DryRun=$DryRun | Profiles=$($rows.Count) | RemovedGame=$removedGameDirs RemovedRuns=$removedRuns RemovedProfiles=$removedProfiles | Drive ${drive}: ${beforeFreeGB}GB -> ${afterFreeGB}GB free"
    $rows | Where-Object { $_.hasGame -or $_.action -ne 'kept' } | ForEach-Object {
        Write-Output ("  {0,-28} running={1,-5} gameMB={2,7} runs={3,3} ({4,6} MB) {5}" -f $_.profile, $_.running, $_.gameMB, $_.runs, $_.runsMB, $_.action)
    }
}
