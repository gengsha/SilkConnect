[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('build', 'session-up', 'session-down', 'status', 'rpc', 'suite', 'static-il', 'static-scene', 'profiles')]
    [string]$Action,

    [string]$Profile = 'p22-song04-a',
    [string]$HostProfile = 'p22-song04-a',
    [string]$GuestProfile = 'p22-song04-b',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$NoRules,
    [string]$RuleFilter,
    [string[]]$RuleSuite = @('All'),
    [switch]$ForceRestart,

    # RPC options
    [string]$Method,
    [string]$ParamsJson,
    [int]$Timeout = 30,
    [string]$SaveBinaryPath,

    # Suite options
    [string[]]$Case,
    [string[]]$Tag,
    [int]$Port = 0,
    [switch]$ReuseClients,
    [switch]$KeepRunning,
    [switch]$FailFast,

    # Static IL options
    [string[]]$Type,
    [string[]]$IlMethod,
    [string]$Callers,
    [string]$FieldRefs,
    [switch]$Decompile,
    [int]$Limit = 100,

    # Static scene options
    [string]$Scene,
    [int[]]$ObjectId,
    [switch]$TypeTree,
    [string]$FindName,
    [string]$FindScript,
    [string]$FindFsm,
    [string]$FindFlag,
    [string]$IndexPath,
    [switch]$BuildIndex,
    [int]$LimitScenes = 0,

    # Profile GC options
    [ValidateSet('Status', 'GameCopies', 'OldRuns', 'Full')][string]$CleanMode = 'Status',
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$sw = [Diagnostics.Stopwatch]::StartNew()
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path

function Emit-Json($Obj) {
    Write-Output ($Obj | ConvertTo-Json -Depth 12 -Compress)
}

switch ($Action) {
    'build' {
        $syntaxOut = & (Join-Path $PSScriptRoot 'Test-ScriptSyntax.ps1')
        $buildOut = & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration -WithSSMP
        $plugin = Join-Path $repo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll"
        $harness = Join-Path $repo "src\SilkConnect.TestHarness\bin\$Configuration\netstandard2.1\SilkConnect.TestHarness.dll"
        if ($NoRules -and ($RuleFilter -or $PSBoundParameters.ContainsKey('RuleSuite'))) {
            throw '-NoRules cannot be combined with rule selection.'
        }
        $rulesObj = [ordered]@{ status = 'skipped'; scope = 'none'; reason = '-NoRules' }
        if (!$NoRules) {
            $selection = $RuleSuite
            # Preserve the established RoomRules group filter as an explicit partial run.
            if ($RuleFilter -and !$PSBoundParameters.ContainsKey('RuleSuite')) { $selection = @('RoomRules') }
            $rulesRaw = & (Join-Path $PSScriptRoot 'Test-Rules.ps1') -Suite $selection -Configuration $Configuration -Filter $RuleFilter
            $rulesObj = ($rulesRaw -join "`n") | ConvertFrom-Json
        }
        Emit-Json ([ordered]@{
            status = 'passed'
            action = 'build'
            configuration = $Configuration
            syntax = ($syntaxOut -join ' ')
            pluginSha256 = (Get-FileHash -LiteralPath $plugin).Hash
            testHarnessSha256 = (Get-FileHash -LiteralPath $harness).Hash
            rules = $rulesObj
            seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        })
    }

    'session-up' {
        . (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
        $buildLog = & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP
        $hash = Get-RoomTestPluginHash
        $harnessHash = Get-RoomTestHarnessHash
        $profiles = @($HostProfile, $GuestProfile)
        $toStart = [Collections.Generic.List[string]]::new()
        $reused = [Collections.Generic.List[string]]::new()

        foreach ($p in $profiles) {
            $ok = $false
            if (!$ForceRestart) {
                try { $null = Get-RoomTestRun $p $hash $harnessHash; $ok = $true; $reused.Add($p) }
                catch { $ok = $false }
            }
            if (!$ok) {
                # Quit stale instance cleanly if alive.
                try { & (Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1') -Profile $p -Quit | Out-Null } catch { }
                $toStart.Add($p)
            }
        }

        if ($toStart.Count -gt 0) {
            $launcher = Join-Path $PSScriptRoot 'Start-Debug.ps1'
            $jobs = @(foreach ($p in $toStart) {
                Start-Job -ArgumentList $launcher,$p,$hash,$harnessHash -ScriptBlock {
                    param($script, $name, $h1, $h2)
                    $ErrorActionPreference = 'Stop'
                    & $script -Profile $name -RoomTest -DebugMod -Configuration Release -PrebuiltPluginSha256 $h1 -PrebuiltHarnessSha256 $h2
                }
            })
            $errors = @()
            try {
                [void](Wait-Job -Job $jobs -Timeout 75)
                for ($i = 0; $i -lt $jobs.Count; $i++) {
                    try {
                        $null = Receive-Job -Job $jobs[$i]
                        if ($jobs[$i].State -ne 'Completed') { throw "Job state: $($jobs[$i].State)" }
                    } catch { $errors += "$($toStart[$i]): $($_.Exception.Message)" }
                }
                if ($errors.Count) {
                    foreach ($p in $toStart) {
                        try { & (Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1') -Profile $p -Quit | Out-Null } catch { }
                    }
                    throw ($errors -join ' | ')
                }
            } finally { Remove-Job -Job $jobs -Force }
        }

        $clients = @(foreach ($p in $profiles) {
            $r = Get-RoomTestRun $p $hash $harnessHash
            [ordered]@{
                profile = $r.Data.profile
                pid = $r.Data.pid
                rpcPort = $r.Data.rpcPort
                streamingAssetsMode = $r.Data.streamingAssetsMode
                manifest = $r.File
            }
        })
        Emit-Json ([ordered]@{
            status = 'ready'
            action = 'session-up'
            reused = @($reused)
            started = @($toStart)
            pluginSha256 = $hash
            testHarnessSha256 = $harnessHash
            clients = $clients
            seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        })
    }

    'session-down' {
        $targets = @($HostProfile, $GuestProfile) | Select-Object -Unique
        $stopped = @()
        $errors = @()
        foreach ($p in $targets) {
            try {
                $null = & (Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1') -Profile $p -Quit
                $stopped += $p
            } catch {
                if ($_.Exception.Message -notmatch 'is not running|has no recorded launch') {
                    $errors += "${p}: $($_.Exception.Message)"
                }
            }
        }
        Emit-Json ([ordered]@{
            status = if ($errors.Count -eq 0) { 'stopped' } else { 'partial' }
            action = 'session-down'
            stopped = $stopped
            errors = $errors
            seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        })
        if ($errors.Count -gt 0) { exit 1 }
    }

    'status' {
        $live = @(Get-Process -Name 'Hollow Knight Silksong*' -ErrorAction SilentlyContinue | ForEach-Object {
            [ordered]@{ pid = $_.Id; path = $_.Path; visible = ($_.MainWindowHandle -ne [IntPtr]::Zero); hidden = ($_.MainWindowHandle -eq [IntPtr]::Zero) }
        })
        $rpcStatus = $null
        if ($PSBoundParameters.ContainsKey('Profile')) {
            try {
                $rpcStatus = (& (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $Profile -Method 'scene.query' -Timeout 10 -AsObject).data
            } catch {
                $rpcStatus = [ordered]@{ error = $_.Exception.Message }
            }
        }
        Emit-Json ([ordered]@{
            status = 'ok'
            action = 'status'
            runningProcesses = $live
            profileQuery = $rpcStatus
        })
    }

    'rpc' {
        if (!$Method) { throw 'Action "rpc" requires -Method.' }
        $rpcArgs = @{ Profile = $Profile; Method = $Method; Timeout = $Timeout }
        if ($ParamsJson) { $rpcArgs.ParamsJson = $ParamsJson }
        if ($SaveBinaryPath) { $rpcArgs.SaveBinaryPath = $SaveBinaryPath }
        & (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') @rpcArgs
    }

    'suite' {
        $suiteArgs = @{
            HostProfile = $HostProfile
            GuestProfile = $GuestProfile
            Port = $Port
        }
        if ($Case -and $Case.Count -gt 0) { $suiteArgs.Case = $Case }
        if ($Tag -and $Tag.Count -gt 0) { $suiteArgs.Tag = $Tag }
        if ($ReuseClients) { $suiteArgs.ReuseClients = $true }
        if ($KeepRunning) { $suiteArgs.KeepRunning = $true }
        if ($FailFast) { $suiteArgs.FailFast = $true }
        & (Join-Path $PSScriptRoot 'Test-RoomSuite.ps1') @suiteArgs
    }

    'static-il' {
        $ilArgs = @{ Json = $true; Limit = $Limit }
        if ($Callers) { $ilArgs.Callers = $Callers }
        elseif ($FieldRefs) { $ilArgs.FieldRefs = $FieldRefs }
        else {
            if (!$Type -or $Type.Count -eq 0) { throw 'Action "static-il" requires -Type, -Callers, or -FieldRefs.' }
            $ilArgs.Type = $Type
            if ($IlMethod -and $IlMethod.Count -gt 0) { $ilArgs.Method = $IlMethod }
            if ($Decompile) { $ilArgs.Decompile = $true }
        }
        & (Join-Path $PSScriptRoot 'Read-GameIL.ps1') @ilArgs
    }

    'static-scene' {
        $pyArgs = @((Join-Path $PSScriptRoot 'silksong_assets.py'))
        if ($Scene) { $pyArgs += $Scene }
        if ($BuildIndex) {
            if (!$IndexPath) { $IndexPath = Join-Path $repo 'artifacts\scene-index.sqlite' }
            $pyArgs += @('--build-index', $IndexPath)
            if ($LimitScenes -gt 0) { $pyArgs += @('--limit-scenes', [string]$LimitScenes) }
        } elseif ($IndexPath) {
            $pyArgs += @('--query-index', $IndexPath)
        }
        foreach ($oid in $ObjectId) { $pyArgs += @('--object-id', [string]$oid) }
        if ($TypeTree) { $pyArgs += '--typetree' }
        if ($FindName) { $pyArgs += @('--find-name', $FindName) }
        if ($FindScript) { $pyArgs += @('--find-script', $FindScript) }
        if ($FindFsm) { $pyArgs += @('--find-fsm', $FindFsm) }
        if ($FindFlag) { $pyArgs += @('--find-flag', $FindFlag) }
        $pyArgs += @('--limit', [string]$Limit)
        & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'python' -Arguments $pyArgs
    }

    'profiles' {
        $cleanArgs = @{ Mode = $CleanMode; Json = $true }
        if ($DryRun) { $cleanArgs.DryRun = $true }
        & (Join-Path $PSScriptRoot 'Clean-DebugProfiles.ps1') @cleanArgs
    }
}
