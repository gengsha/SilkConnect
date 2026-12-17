<#
.SYNOPSIS
    Unified Comprehensive Integration Test Suite orchestrator for SilkConnect.
.DESCRIPTION
    Executes the 6-stage comprehensive test plan defined in docs/archive/PRE-INTEGRATION-20261202.md
    and docs/archive/COMPREHENSIVE-TEST-PLAN.md against a single pinned candidate build, verifies
    game-target.json hashes, collects unified machine-readable reports (report.json) and
    a human-readable Markdown summary (summary.md), classifies BepInEx log anomalies, and
    enforces clean Silksong process shutdown after every suite.
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -List
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Tier Fast
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Stage 0,1,5 -FailFast
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Suite ConnectionLifecycle,CrossSystemIntegration,ThreeClientIntegration
#>
[CmdletBinding()]
param(
    [ValidateSet('Preflight', 'Fast', 'Core', 'Full')][string]$Tier = 'Fast',
    [ValidateRange(0, 5)][int[]]$Stage,
    [string[]]$Suite,
    [switch]$List,
    [switch]$SkipBuild,
    [switch]$FailFast,
    [switch]$IncludeSkins,
    [string]$GamePath = $env:SILKSONG_PATH
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }

# Ordered registry matching docs/archive/PRE-INTEGRATION-20261202.md Stages 0-5.
$suiteCatalog = @(
    # --- Stage 0: Build, Rules, Static Assets & DevTools Preflight ---
    [ordered]@{
        name        = 'Preflight'
        stage       = 0
        tiers       = @('Preflight', 'Fast', 'Core', 'Full')
        kind        = 'builtin'
        description = 'Candidate target hashes, Release WITH_SSMP + non-SSMP builds, 9 C# rule suites, 66+ script syntax, Test-DevTools -WithGameAssets, MCP syntax'
    },

    # --- Stage 1: Core Room, Progress, Policy Boundaries, Quests & Story Gates ---
    [ordered]@{
        name        = 'FastDualClient'
        stage       = 1
        tiers       = @('Fast')
        script      = 'Test-FastDualClient.ps1'
        args        = @('-Probe', 'Room', '-SkipBuild')
        description = 'Bounded two-client room/membership smoke probe with structured evidence and automatic UDP bind-conflict retry'
    },
    [ordered]@{
        name        = 'PolicyBoundaries'
        stage       = 1
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-PolicyBoundaries.ps1'
        args        = @('-HostProfile', 'comp-pb-a', '-GuestProfile', 'comp-pb-b', '-UsePrebuilt')
        description = 'Boundaries 1-5: SaveJoinSummary (Act 1/2), BrokenSilkShot/ToolPouchCaravan/CurveClaws, Route B 6 abilities + TimePasses guard, restart idempotency'
    },
    [ordered]@{
        name        = 'RoomSuiteAll'
        stage       = 1
        tiers       = @('Core', 'Full')
        script      = 'Test-RoomSuite.ps1'
        args        = @('-HostProfile', 'comp-rm-a', '-GuestProfile', 'comp-rm-b', '-Tag', 'all')
        description = 'Core room smoke, Wanderer, Song_04 (save retry/reconnect/stale/exit), Flea, ItemFragment spot check, CoopUi & /tp'
    },
    [ordered]@{
        name        = 'QuestSync'
        stage       = 1
        tiers       = @('Core', 'Full')
        script      = 'Test-QuestSync.ps1'
        args        = @('-HostProfile', 'comp-qs-a', '-GuestProfile', 'comp-qs-b', '-UsePrebuilt')
        description = '6-case quest sync: pre/post accept settle, cross-Act guard, exclusive branch, offline reconnect, restart idempotency'
    },
    [ordered]@{
        name        = 'StoryGates'
        stage       = 1
        tiers       = @('Core', 'Full')
        script      = 'Test-StoryGates.ps1'
        args        = @('-HostProfile', 'comp-sg-a', '-GuestProfile', 'comp-sg-b', '-UsePrebuilt')
        description = '6-case story gates: Diving Bell/Abyss_08, Needolin, Slab Keys A/B/C + Cloakless capture protection, Melodies/Act 3 isolation'
    },
    [ordered]@{
        name        = 'ProgressRecovery'
        stage       = 1
        tiers       = @('Full')
        script      = 'Test-ProgressRecovery.ps1'
        args        = @('-HostProfile', 'comp-pr-a', '-GuestProfile', 'comp-pr-b', '-AfterNativeWrite')
        description = 'Interrupted native write & save failure recovery regression'
    },

    # --- Stage 2: Combat, Hit-Silk Matrix, Library Dual-Controllers, Cog 500 & Shrine 501 ---
    [ordered]@{
        name        = 'HitSilkModes'
        stage       = 2
        tiers       = @('Core', 'Full')
        script      = 'Test-HitSilk.ps1'
        args        = @('-HostProfile', 'comp-hs-a', '-GuestProfile', 'comp-hs-b', '-CrestId', 'Hunter_v2', '-Modes')
        description = 'Hunter_v2 paired native hits + 7 silk-mode scenarios (Full, FirstHit, None, forbidden, duplicate, delayed, zeroDamage)'
    },
    [ordered]@{
        name        = 'LibraryEntry'
        stage       = 2
        tiers       = @('Core', 'Full')
        script      = 'Test-LibraryEncounters.ps1'
        args        = @('-HostProfile', 'comp-lib-a', '-GuestProfile', 'comp-lib-b', '-ApproachFixture')
        description = 'Library_02 dual-controller Entry Battle (controller 3)'
    },
    [ordered]@{
        name        = 'LibraryAcolyte'
        stage       = 2
        tiers       = @('Core', 'Full')
        script      = 'Test-LibraryEncounters.ps1'
        args        = @('-HostProfile', 'comp-lib-a', '-GuestProfile', 'comp-lib-b', '-ApproachFixture', '-Acolyte')
        description = 'Library_02 dual-controller Acolyte Battle (controller 4)'
    },
    [ordered]@{
        name        = 'NativeBossCog'
        stage       = 2
        tiers       = @('Core', 'Full')
        script      = 'Test-NativeBoss.ps1'
        args        = @('-HostProfile', 'comp-cog-a', '-GuestProfile', 'comp-cog-b', '-MidPhaseHandoff', '-Finish')
        description = 'Cog_Dancers (500): native left1 entry, phase-2 handoff, completion, native floor exit to Cog_04'
    },
    [ordered]@{
        name        = 'NativeBossShrine'
        stage       = 2
        tiers       = @('Full')
        script      = 'Test-ShrineBoss.ps1'
        args        = @('-Run', '-HostProfile', 'comp-sh-a', '-GuestProfile', 'comp-sh-b',
                        '-HostFixture', (Join-Path $repo 'artifacts/fixtures/host-default.dat'),
                        '-GuestFixture', (Join-Path $repo 'artifacts/fixtures/guest-default.dat'),
                        '-Handoff', '-Finish')
        description = 'Belltown_Shrine (501): native combat, core handoff, 3x Bind, native Needolin grant & Memory_Needolin'
    },

    # --- Stage 3: Coop Subsystems (Dynamic Health, Targeting, Rescue/Watch, UX, Visuals, Skins) ---
    [ordered]@{
        name        = 'NativeMenus'
        stage       = 3
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-NativeUi.ps1'
        args        = @('-Profile', 'comp-ui', '-UsePrebuilt')
        description = 'Native LAN/Options/Settings/Skins/host prompt screenshots, keyboard values, nested Back, scrolling, ZH/EN/JA and rapid reopening'
    },
    [ordered]@{
        name             = 'DynamicHealth'
        stage            = 3
        tiers            = @('Core', 'Full')
        script           = 'Test-DynamicHealth.ps1'
        needsProvisioned = @('comp-ux-a', 'comp-ux-b')
        args             = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b')
        description      = 'Dynamic Boss & ordinary enemy health scaling, host lock, F8 settings & live damage rounding'
    },
    [ordered]@{
        name             = 'FlexibleTargeting'
        stage            = 3
        tiers            = @('Core', 'Full')
        script           = 'Test-Targeting.ps1'
        needsProvisioned = @('comp-ux-a', 'comp-ux-b')
        args             = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b')
        description      = 'Flexible enemy targeting selection, host sync & dead/offscreen exclusion'
    },
    [ordered]@{
        name             = 'RescueWatchLink'
        stage            = 3
        tiers            = @('Core', 'Full')
        script           = 'Test-RescueWatchLink.ps1'
        needsProvisioned = @('comp-ux-a', 'comp-ux-b')
        args             = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b')
        description      = 'Rescue budget, cocoon revive, death spectate & voluntary /watch interaction'
    },
    [ordered]@{
        name             = 'VoluntaryWatch'
        stage            = 3
        tiers            = @('Core', 'Full')
        script           = 'Test-Watch.ps1'
        needsProvisioned = @('comp-ux-a', 'comp-ux-b')
        args             = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b')
        description      = 'Voluntary /watch & /unwatch same-scene, cross-scene follow, target switch & PlayerId=0 bidirectional'
    },
    [ordered]@{
        name        = 'UxAndDiagnostics'
        stage       = 3
        tiers       = @('Core', 'Full')
        script      = 'Test-Ux.ps1'
        args        = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b', '-UsePrebuilt')
        description = 'i18n, F8 settings, chat completion, offscreen/cross-room locator, diagnostics & emergency bench return'
    },
    [ordered]@{
        name        = 'VisualsAndEffects'
        stage       = 3
        tiers       = @('Core', 'Full')
        script      = 'Test-Visuals.ps1'
        args        = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b', '-UsePrebuilt')
        description = 'Unified teammate opacity (100/75/50/25/0%) & pooled lite red tool effects'
    },
    [ordered]@{
        name             = 'SkinsManager'
        stage            = 3
        tiers            = @('Full')
        optional         = $true
        script           = 'Test-Skins.ps1'
        needsProvisioned = @('comp-ux-a', 'comp-ux-b')
        args             = @('-HostProfile', 'comp-ux-a', '-GuestProfile', 'comp-ux-b')
        description      = 'Skin Manager pack scanning, live swap & teammate sync (enabled with -IncludeSkins when local skin archives exist)'
    },

    # --- Stage 4: Special Crests Hit-Silk Matrix & Shrine Edge Cases ---
    [ordered]@{
        name        = 'ShrineAndCrestMatrix'
        stage       = 4
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-ShrineAndCrestMatrix.ps1'
        args        = @('-HostProfile', 'comp-sc-a', '-GuestProfile', 'comp-sc-b', '-UsePrebuilt')
        description = 'Special crests (Reaper/Wanderer/Warrior) hit-silk matrix + Belltown_Shrine early-Needolin & right1 anti-misentry edges'
    },

    # --- Stage 5: Cross-System, 3-Client & Connection Lifecycle Integration ---
    [ordered]@{
        name        = 'ConnectionLifecycle'
        stage       = 5
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-ConnectionLifecycle.ps1'
        args        = @('-HostProfile', 'comp-life-a', '-GuestProfile', 'comp-life-b', '-UsePrebuilt')
        description = 'Cold connect, 3x rapid reconnect cycles, host stop/rehost recovery & classified log hygiene audit'
    },
    [ordered]@{
        name        = 'CrossSystemIntegration'
        stage       = 5
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-CrossSystemIntegration.ps1'
        args        = @('-HostProfile', 'comp-xsys-a', '-GuestProfile', 'comp-xsys-b', '-UsePrebuilt')
        description = 'Continuous coop journey: JoinSummary + Route B + Parry/SilkBomb/SilkBossNeedle + Bone_East_08 & Peak_08b + Scaling + Targeting + /watch + /tp + Visuals + Restart'
    },
    [ordered]@{
        name        = 'ThreeClientIntegration'
        stage       = 5
        tiers       = @('Fast', 'Core', 'Full')
        script      = 'Test-ThreeClientIntegration.ps1'
        args        = @('-HostProfile', 'comp3-a', '-Guest1Profile', 'comp3-b', '-Guest2Profile', 'comp3-c', '-UsePrebuilt')
        description = '3-client isolated integration (Host + Guest1 + Guest2): 3-way late-join union, 3->2 scaling on /watch, 3-way targeting & log audit'
    }
)

if ($List) {
    Write-Host "SilkConnect Comprehensive Integration Test Catalog:"
    foreach ($item in $suiteCatalog) {
        $tiersStr = ($item.tiers -join ',')
        Write-Host ("  [Stage {0}] {1,-24} tiers=[{2,-20}] {3}" -f $item.stage, $item.name, $tiersStr, $item.description)
    }
    return
}

# Select suites by -Suite, -Stage, or -Tier (accept comma-separated values from pwsh -File)
$expandedSuites = @($Suite | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$selected = [Collections.Generic.List[object]]::new()
if ($expandedSuites.Count -gt 0) {
    foreach ($req in $expandedSuites) {
        $hit = $suiteCatalog | Where-Object { $_.name -ieq $req } | Select-Object -First 1
        if (!$hit) { throw "Unknown comprehensive suite '$req'. Use -List to inspect valid suite names." }
        if (!($selected | Where-Object { $_.name -ceq $hit.name })) { $selected.Add($hit) }
    }
} elseif ($Stage -and $Stage.Count -gt 0) {
    foreach ($item in $suiteCatalog) {
        if ($Stage -contains $item.stage) {
            if ($item.optional -and !$IncludeSkins) { continue }
            $selected.Add($item)
        }
    }
} else {
    foreach ($item in $suiteCatalog) {
        if ($item.tiers -contains $Tier) {
            if ($item.optional -and !$IncludeSkins) { continue }
            $selected.Add($item)
        }
    }
}

if ($selected.Count -eq 0) { throw 'No comprehensive test suites matched the requested selection.' }

function Ensure-ProvisionedProfile([string]$profile, [string]$pluginHash, [string]$harnessHash) {
    $runsRoot = Join-Path $repo "artifacts\profiles\$profile\runs"
    if (Test-Path -LiteralPath $runsRoot -PathType Container) {
        $hasRun = @(Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') }).Count -gt 0
        if ($hasRun) { return }
    }
    Write-Host "Provisioning isolated profile '$profile' via Start-Debug.ps1..."
    & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Null
    $run = Get-RoomTestRun $profile $pluginHash $harnessHash
    try { $null = Invoke-RoomRpc $run.Data 'legacy' @{ target = '@quit' } 15 }
    catch { try { Stop-Process -Id $run.Data.pid -Force -ErrorAction SilentlyContinue } catch {} }
    Start-Sleep -Milliseconds 600
}

$totalTimer = [Diagnostics.Stopwatch]::StartNew()
$stamp = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8)
$artifactDir = Join-Path $repo "artifacts/comprehensive/run-$stamp"
[void](New-Item -ItemType Directory -Path $artifactDir -Force)

$masterReport = [ordered]@{
    schemaVersion = 1
    startedUtc    = [DateTime]::UtcNow.ToString('o')
    tier          = $Tier
    stageFilter   = $Stage
    suiteFilter   = $Suite
    status        = 'failed'
    candidate     = $null
    preflight     = $null
    suites        = @()
    totals        = [ordered]@{ total = $selected.Count; passed = 0; failed = 0; skipped = 0 }
}

$suiteResults = [Collections.Generic.List[object]]::new()

try {
    Assert-NoLeftoverSilksongProcesses

    foreach ($item in $selected) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $entry = [ordered]@{
            name        = $item.name
            stage       = $item.stage
            status      = 'failed'
            seconds     = 0
            log         = (Join-Path $artifactDir ("stage{0}-{1}.log" -f $item.stage, $item.name))
            description = $item.description
        }
        Write-Host "`n================================================================================"
        Write-Host ("[Stage {0}] Running {1}: {2}" -f $item.stage, $item.name, $item.description)
        Write-Host "================================================================================"

        try {
            if ($item.kind -eq 'builtin' -and $item.name -eq 'Preflight') {
                $pre = [ordered]@{}
                $lines = [Collections.Generic.List[string]]::new()
                try {
                    if (!$SkipBuild) {
                        Write-Host '  [Preflight] Building Release WITH_SSMP + TestHarness...'
                        $b1 = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP 2>&1
                        $b1 | ForEach-Object { $lines.Add([string]$_) }
                        if ($LASTEXITCODE -ne 0) { throw "Release WITH_SSMP build failed (exit $LASTEXITCODE)." }
                        $pre.withSsmpBuild = 'passed'

                        Write-Host '  [Preflight] Building Release non-SSMP standalone plugin...'
                        $b2 = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Build.ps1') -NoHarness -Configuration Release 2>&1
                        $b2 | ForEach-Object { $lines.Add([string]$_) }
                        if ($LASTEXITCODE -ne 0) { throw "Release non-SSMP build failed (exit $LASTEXITCODE)." }
                        $pre.nonSsmpBuild = 'passed'

                        # Restore WITH_SSMP DLL as active Release output for runtime tests
                        $b3 = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP 2>&1
                        $b3 | ForEach-Object { $lines.Add([string]$_) }
                        if ($LASTEXITCODE -ne 0) { throw "Release WITH_SSMP restore build failed (exit $LASTEXITCODE)." }
                    } else {
                        $pre.withSsmpBuild = 'skipped (-SkipBuild)'
                        $pre.nonSsmpBuild = 'skipped (-SkipBuild)'
                    }

                    Write-Host '  [Preflight] Verifying game-target.json & candidate identity...'
                    $masterReport.candidate = Get-CandidateIdentity $repo $GamePath
                    $pre.candidateVerified = $true

                    Write-Host '  [Preflight] Running all C# rule suites...'
                    $rulesRaw = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Test-Rules.ps1') -Suite All -Configuration Release
                    $rulesCode = $LASTEXITCODE
                    $lines.Add(($rulesRaw -join "`n"))
                    if ($rulesCode -ne 0) { throw "Rule suites failed (exit $rulesCode)." }
                    $rulesJson = ($rulesRaw -join "`n") | ConvertFrom-Json
                    if ($rulesJson.status -ne 'passed') { throw 'Rule suites reported non-passed status.' }
                    $pre.rules = $rulesJson

                    Write-Host '  [Preflight] Running offline FastDualClient contracts...'
                    $contractOut = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Test-FastDualClientContracts.ps1') 2>&1
                    $contractCode = $LASTEXITCODE
                    $contractOut | ForEach-Object { $lines.Add([string]$_) }
                    if ($contractCode -ne 0) { throw "Fast dual-client contracts failed (exit $contractCode)." }
                    $pre.fastDualClientContracts = 'passed'

                    Write-Host '  [Preflight] Running Test-ScriptSyntax & Test-DevTools -WithGameAssets...'
                    $devOut = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Test-DevTools.ps1') -WithGameAssets 2>&1
                    $devCode = $LASTEXITCODE
                    $devOut | ForEach-Object { $lines.Add([string]$_) }
                    if ($devCode -ne 0) { throw "Test-DevTools -WithGameAssets failed (exit $devCode)." }
                    $pre.devTools = 'passed'

                    Write-Host '  [Preflight] Checking Python MCP syntax...'
                    $pyOut = & python -m py_compile (Join-Path $PSScriptRoot 'silkconnect_mcp.py') 2>&1
                    $pyCode = $LASTEXITCODE
                    $pyOut | ForEach-Object { $lines.Add([string]$_) }
                    if ($pyCode -ne 0) { throw "silkconnect_mcp.py py_compile failed (exit $pyCode)." }
                    $pre.mcpSyntax = 'passed'

                    $masterReport.preflight = $pre
                    $entry.status = 'passed'
                    $masterReport.totals.passed++
                    Write-Host ("  [PASS] Preflight passed: plugin={0} rules={1} assertions across {2} suites" -f `
                        $masterReport.candidate.pluginSha256.Substring(0, 12), $rulesJson.passed, $rulesJson.selectedSuites.Count)
                } finally {
                    $lines | Set-Content -LiteralPath $entry.log -Encoding UTF8
                }
            } else {
                if (!$masterReport.candidate) {
                    $masterReport.candidate = Get-CandidateIdentity $repo $GamePath
                }
                if ($item.needsProvisioned) {
                    foreach ($prof in $item.needsProvisioned) {
                        Ensure-ProvisionedProfile $prof $masterReport.candidate.pluginSha256 $masterReport.candidate.testHarnessSha256
                    }
                }
                $scriptPath = Join-Path $PSScriptRoot $item.script
                $callArgs = @($item.args)
                $previousSkipBuild = $env:SILKCONNECT_SKIP_BUILD
                try {
                    if ($SkipBuild) { $env:SILKCONNECT_SKIP_BUILD = 'true' }
                    & pwsh -NoProfile -File $scriptPath @callArgs *> $entry.log
                    $code = $LASTEXITCODE
                } finally {
                    if ($null -eq $previousSkipBuild) { Remove-Item Env:SILKCONNECT_SKIP_BUILD -ErrorAction SilentlyContinue }
                    else { $env:SILKCONNECT_SKIP_BUILD = $previousSkipBuild }
                }
                $entry.exitCode = $code
                if ($code -ne 0) {
                    $tail = @(Get-Content -LiteralPath $entry.log -Tail 15 -ErrorAction SilentlyContinue) -join "`n"
                    throw "$($item.name) exited with code $code. Tail:`n$tail"
                }
                Assert-NoLeftoverSilksongProcesses
                $entry.status = 'passed'
                $masterReport.totals.passed++
                Write-Host ("  [PASS] {0} passed ({1}s) -> {2}" -f $item.name, [Math]::Round($sw.Elapsed.TotalSeconds, 1), $entry.log)
            }
        } catch {
            $entry.status = 'failed'
            $entry.error = $_.Exception.Message
            $masterReport.totals.failed++
            Write-Warning ("  [FAIL] {0}: {1}" -f $item.name, ($_.Exception.Message -split '\r?\n', 2)[0])
            try {
                Get-Process -Name '*Silksong*' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            } catch {}
            if ($FailFast) {
                $entry.seconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
                $suiteResults.Add($entry)
                break
            }
        } finally {
            $sw.Stop()
            $entry.seconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
        }

        if (!($suiteResults | Where-Object { $_.name -ceq $entry.name })) {
            $suiteResults.Add($entry)
        }
    }

    if ($masterReport.totals.failed -eq 0 -and $masterReport.totals.passed -eq $selected.Count) {
        $masterReport.status = 'passed'
    }
} finally {
    $totalTimer.Stop()
    $masterReport.suites = @($suiteResults)
    $masterReport.totalSeconds = [Math]::Round($totalTimer.Elapsed.TotalSeconds, 1)
    $masterReport.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $masterReport.leftoverProcesses = @(Get-Process -Name '*Silksong*' -ErrorAction SilentlyContinue | Select-Object Id, ProcessName)

    $reportPath = Join-Path $artifactDir 'report.json'
    $masterReport | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $reportPath -Encoding UTF8

    # Generate concise human-readable Markdown summary
    $md = [Collections.Generic.List[string]]::new()
    $md.Add("# SilkConnect Comprehensive Test Run ($stamp)")
    $md.Add("")
    $md.Add("- **Status**: ``$($masterReport.status)`` ($($masterReport.totals.passed)/$($masterReport.totals.total) passed, $($masterReport.totals.failed) failed, $($masterReport.totalSeconds)s)")
    if ($masterReport.candidate) {
        $c = $masterReport.candidate
        $md.Add("- **Game**: Silksong ``$($c.gameVersion)`` (Steam build ``$($c.steamBuild)``, MVID ``$($c.gameAssemblyMvid)``)")
        $md.Add("- **Plugin SHA-256**: ``$($c.pluginSha256)`` (MVID ``$($c.pluginMvid)``)")
        $md.Add("- **TestHarness SHA-256**: ``$($c.testHarnessSha256)`` (MVID ``$($c.testHarnessMvid)``)")
        $md.Add("- **Source Input Digest**: ``$($c.sourceInputDigest)`` ($($c.sourceInputCount) files)")
    }
    $md.Add("")
    $md.Add("| Stage | Suite | Status | Seconds | Log |")
    $md.Add("| ---: | --- | --- | ---: | --- |")
    foreach ($r in $suiteResults) {
        $md.Add("| $($r.stage) | ``$($r.name)`` | **$($r.status)** | $($r.seconds) | ``$($r.log)`` |")
    }
    $summaryPath = Join-Path $artifactDir 'summary.md'
    $md | Set-Content -LiteralPath $summaryPath -Encoding UTF8

    Write-Host "`n================================================================================"
    Write-Host ("COMPREHENSIVE RUN [{0}] passed={1}/{2} failed={3} time={4}s" -f `
        $masterReport.status.ToUpperInvariant(), $masterReport.totals.passed, $masterReport.totals.total, $masterReport.totals.failed, $masterReport.totalSeconds)
    Write-Host "Report:  $reportPath"
    Write-Host "Summary: $summaryPath"
    Write-Host "================================================================================"
}

if ($masterReport.status -ne 'passed') { exit 1 }

