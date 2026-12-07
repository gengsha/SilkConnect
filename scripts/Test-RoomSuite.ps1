[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'p22-song04-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'p22-song04-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateSet('Room', 'Song04', 'Wanderer', 'Flea', 'ItemFragment', 'UiAndTp')][string[]]$Case,
    [ValidateSet('all', 'smoke', 'room', 'progress', 'combat', 'ui')][string[]]$Tag,
    [ValidateRange(0,65534)][int]$Port = 0,
    [switch]$ReuseClients,
    [switch]$KeepRunning,
    [switch]$FailFast
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$caseRegistry = [ordered]@{
    Room         = @{ tags = @('all', 'smoke', 'room') }
    Wanderer     = @{ tags = @('all', 'combat') }
    Song04       = @{ tags = @('all', 'combat') }
    Flea         = @{ tags = @('all', 'smoke', 'progress') }
    ItemFragment = @{ tags = @('all', 'progress') }
    UiAndTp      = @{ tags = @('all', 'smoke', 'ui') }
}

if (!$Case -or $Case.Count -eq 0) {
    if ($Tag -and $Tag.Count -gt 0) {
        $selected = [Collections.Generic.List[string]]::new()
        foreach ($name in $caseRegistry.Keys) {
            foreach ($t in $Tag) {
                if ($caseRegistry[$name].tags -contains $t) {
                    if (!$selected.Contains($name)) { $selected.Add($name) }
                }
            }
        }
        $Case = @($selected)
    } else {
        $Case = @('Wanderer', 'Song04', 'Flea')
    }
}

$timer = [Diagnostics.Stopwatch]::StartNew()
$repo = Split-Path -Parent $PSScriptRoot
$stamp = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8)
$artifact = Join-Path $repo "artifacts/room-suites/$stamp"
[void](New-Item -ItemType Directory -Path $artifact -Force)
$report = Join-Path $artifact 'suite.json'
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$leases = [Collections.Generic.List[IO.FileStream]]::new()
$summary = [ordered]@{ status = 'failed'; seconds = 0; startupSeconds = 0; pluginSha256 = $null; testHarnessSha256 = $null; clients = @(); cases = @(); evidence = $report }
$phase = 'fixtures'
$transcript = Join-Path $artifact 'startup.log'

function Resolve-DefaultFixture([string]$Role, [string]$LegacyProfile, [string]$LegacyRun, [int]$LegacySlot) {
    $pinned = Join-Path $repo "artifacts/fixtures/$Role-default.dat"
    if (Test-Path -LiteralPath $pinned -PathType Leaf) {
        return (Resolve-Path -LiteralPath $pinned).Path
    }
    $base = Join-Path $repo "artifacts/profiles/$LegacyProfile"
    $runJson = Join-Path $base "runs/$LegacyRun/run.json"
    if (Test-Path -LiteralPath $runJson -PathType Leaf) {
        $manifest = Get-Content -Raw -LiteralPath $runJson | ConvertFrom-Json
        $identity = Get-Content -Raw -LiteralPath (Join-Path $base 'profile.json') | ConvertFrom-Json
        if ($identity.company -cmatch '^SC[0-9a-f]{9}$') {
            $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow/$($identity.company)/Hollow Knight Silksong"
            $candidate = Join-Path $storage "default/user$LegacySlot.dat"
            if ($manifest.profile -eq $LegacyProfile -and $manifest.storageVerified -and $manifest.storage -eq $storage -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
                return (Resolve-Path -LiteralPath $candidate).Path
            }
        }
    }
    throw "No default fixture found for '$Role'. Seed artifacts/fixtures/$Role-default.dat or pass -HostFixture and -GuestFixture."
}

$runs = @()
try {
    if (!$HostFixture) { $HostFixture = Resolve-DefaultFixture 'host' 'final-room-a' '20261128-203500-046-9d721b92' 1 }
    if (!$GuestFixture) { $GuestFixture = Resolve-DefaultFixture 'guest' 'final-room-b' '20261128-203555-260-ef75d811' 2 }
    $fixtureSources = @($HostFixture, $GuestFixture)
    $fixtureCopies = @()
    $summary.fixtures = @(
        for ($side = 0; $side -lt 2; $side++) {
            $source = (Resolve-Path -LiteralPath $fixtureSources[$side]).Path
            $copy = Join-Path $artifact "fixture-$($side + 1).dat"
            Copy-Item -LiteralPath $source -Destination $copy
            $fixtureCopies += $copy
            [ordered]@{ source = $source; snapshot = $copy; sha256 = (Get-FileHash -LiteralPath $copy).Hash }
        }
    )
    $phase = 'startup'
    foreach ($profile in ($profiles | Sort-Object)) {
        $root = Join-Path $repo "artifacts/profiles/$profile"
        [void](New-Item -ItemType Directory -Path $root -Force)
        try { $leases.Add([IO.File]::Open((Join-Path $root 'room-suite.lock'), 'OpenOrCreate', 'ReadWrite', 'None')) }
        catch [IO.IOException] { throw "Another room suite is using '$profile'." }
    }
    if (!$ReuseClients) {
        & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP *> $transcript
    }
    $hash = Get-RoomTestPluginHash
    $harnessHash = Get-RoomTestHarnessHash
    $summary.pluginSha256 = $hash
    $summary.testHarnessSha256 = $harnessHash
    if (!$ReuseClients) {
        $launcher = Join-Path $PSScriptRoot 'Start-Debug.ps1'
        $jobs = @(for ($profileIndex = 0; $profileIndex -lt $profiles.Count; $profileIndex++) {
            $profile = $profiles[$profileIndex]
            $runtimeSlot = @('Host', 'Guest')[$profileIndex]
            Start-Job -ArgumentList $launcher,$profile,$runtimeSlot,$hash,$harnessHash -ScriptBlock {
                param($script, $name, $slot, $expectedHash, $expectedHarness)
                $ErrorActionPreference = 'Stop'
                & $script -Profile $name -RuntimeSlot $slot -RoomTest -DebugMod -Configuration Release `
                    -PrebuiltPluginSha256 $expectedHash -PrebuiltHarnessSha256 $expectedHarness
            }
        })
        $launchErrors = @()
        try {
            [void](Wait-Job -Job $jobs -Timeout 70)
            for ($side = 0; $side -lt 2; $side++) {
                $result = @()
                try {
                    $result = @(Receive-Job -Job $jobs[$side])
                    $result | Add-Content -LiteralPath $transcript -Encoding UTF8
                    if ($jobs[$side].State -ne 'Completed') { throw "Launch job was $($jobs[$side].State)." }
                } catch { $launchErrors += "$($profiles[$side]): $($_.Exception.Message)" }
                if ($result -match '^Run manifest: ') {
                    try { $null = Get-RoomTestRun $profiles[$side] $hash $harnessHash; $started.Add($profiles[$side]) }
                    catch { $launchErrors += "$($profiles[$side]): $($_.Exception.Message)" }
                }
            }
            if ($launchErrors.Count) { throw ($launchErrors -join ' | ') }
        } finally { Remove-Job -Job $jobs -Force }
    }
    $runs = @($profiles | ForEach-Object { Get-RoomTestRun $_ $hash $harnessHash })
    $summary.clients = @($runs | ForEach-Object {
        [ordered]@{
            profile = $_.Data.profile
            pid = $_.Data.pid
            rpcPort = $_.Data.rpcPort
            streamingAssetsMode = $_.Data.streamingAssetsMode
            manifest = $_.File
        }
    })
    $summary.startupSeconds = [Math]::Round($timer.Elapsed.TotalSeconds, 1)
    $options = @{
        HostProfile = $HostProfile; GuestProfile = $GuestProfile; ReuseClients = $true
        HostFixture = $fixtureCopies[0]; GuestFixture = $fixtureCopies[1]
    }
    $attempt = 0
    foreach ($name in $Case) {
        $attempt++
        $phase = $name
        $transcript = Join-Path $artifact "$attempt-$name.log"
        $caseTimer = [Diagnostics.Stopwatch]::StartNew()
        $caseStartUtc = [DateTime]::UtcNow
        $caseLogOffsets = @{}
        foreach ($r in $runs) {
            if (Test-Path -LiteralPath $r.Data.liveBepInExLog) {
                $caseLogOffsets[$r.Data.liveBepInExLog] = @(Get-Content -LiteralPath $r.Data.liveBepInExLog).Count
            }
            if ($r.Data.unityLog -and (Test-Path -LiteralPath $r.Data.unityLog)) {
                $caseLogOffsets[$r.Data.unityLog] = @(Get-Content -LiteralPath $r.Data.unityLog).Count
            }
        }
        $casePort = if ($Port -eq 0) { Get-FreeUdpPort } else { $Port + (($attempt - 1) % 2) }
        $result = [ordered]@{ case = $name; status = 'failed'; port = $casePort; seconds = 0; log = $transcript }
        $summary.cases += $result
        try {
            switch ($name) {
                'Room'     { & (Join-Path $PSScriptRoot 'Test-RoomCase.ps1') @options -Port $casePort *> $transcript }
                'Song04'   { & (Join-Path $PSScriptRoot 'Test-Song04.ps1') @options -Port $casePort -ReadSaveRetry -ReconnectInBattle -StaleTraffic -NativeExit *> $transcript }
                'Wanderer' { & (Join-Path $PSScriptRoot 'Test-WandererEncounter.ps1') @options -Port $casePort *> $transcript }
                'Flea'         { & (Join-Path $PSScriptRoot 'Test-FleaRoomCase.ps1') @options -Port $casePort *> $transcript }
                'ItemFragment' { & (Join-Path $PSScriptRoot 'Test-ItemFragmentSpotCheck.ps1') @options -Port $casePort *> $transcript }
                'UiAndTp'      { & (Join-Path $PSScriptRoot 'Test-CoopUiAndTp.ps1') @options -Port $casePort *> $transcript }
            }
            foreach ($before in $runs) {
                $after = Get-RoomTestRun $before.Data.profile $hash $harnessHash
                if ($after.File -ne $before.File -or $after.Data.pid -ne $before.Data.pid) { throw 'Client identity changed during the suite.' }
            }
            $result.status = 'passed'
        } catch {
            $errMsg = $_.Exception.Message
            $result.failure = $errMsg
            $errMsg | Add-Content -LiteralPath $transcript -Encoding UTF8
            try {
                $bundleDir = Join-Path $artifact "$attempt-$name-failure"
                $diag = Export-RoomFailureBundle -Runs $runs -OutDir $bundleDir -CaseName $name `
                    -FailureMessage $errMsg -SinceUtc $caseStartUtc -LogOffsets $caseLogOffsets
                $result.failureKind = $diag.FailureKind
                $result.failureBundle = $diag.BundlePath
                $result.exceptionCount = $diag.ExceptionCount
                if ($diag.MergedTimelinePath) { $result.mergedTimeline = $diag.MergedTimelinePath }
            } catch {
                $result.diagnosticError = $_.Exception.Message
            }
            if ($FailFast) { break }
        } finally { $result.seconds = [Math]::Round($caseTimer.Elapsed.TotalSeconds, 1) }
    }
    if (!($summary.cases | Where-Object status -EQ 'failed')) { $summary.status = 'passed' }
} catch {
    $summary.failure = [ordered]@{ phase = $phase; message = $_.Exception.Message; log = $transcript }
    $_.Exception.Message | Add-Content -LiteralPath $transcript -Encoding UTF8
    if ($runs.Count -gt 0) {
        try {
            $diag = Export-RoomFailureBundle -Runs $runs -OutDir (Join-Path $artifact 'suite-failure') `
                -CaseName $phase -FailureMessage $_.Exception.Message -SinceUtc ([DateTime]::UtcNow.AddSeconds(-30))
            $summary.failure.failureKind = $diag.FailureKind
            $summary.failure.failureBundle = $diag.BundlePath
        } catch { }
    }
} finally {
    if (!$ReuseClients -and (!$KeepRunning -or $summary.status -ne 'passed')) {
        try { Stop-RoomTestClients $started *> (Join-Path $artifact 'shutdown.log') }
        catch { $summary.status = 'failed'; $summary.shutdownError = $_.Exception.Message }
    }
    foreach ($lease in $leases) { $lease.Dispose() }
    $summary.seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 1)
    $json = $summary | ConvertTo-Json -Depth 8 -Compress
    $json | Set-Content -LiteralPath $report -Encoding UTF8
    $brief = [ordered]@{
        status = $summary.status; seconds = $summary.seconds; startupSeconds = $summary.startupSeconds
        pids = @($summary.clients | ForEach-Object pid)
        rpcPorts = @($summary.clients | ForEach-Object rpcPort)
        cases = @($summary.cases | ForEach-Object {
            $caseSummary = [ordered]@{ case = $_.case; status = $_.status; port = $_.port; seconds = $_.seconds }
            if ($_.failure) { $caseSummary.failure = ($_.failure -split '\r?\n', 2)[0] }
            if ($_.failureKind) { $caseSummary.failureKind = $_.failureKind }
            if ($_.failureBundle) { $caseSummary.failureBundle = $_.failureBundle }
            if ($_.exceptionCount) { $caseSummary.exceptionCount = $_.exceptionCount }
            $caseSummary
        })
        evidence = $report
    }
    if ($summary.failure) {
        $brief.failure = [ordered]@{ phase = $summary.failure.phase; message = ($summary.failure.message -split '\r?\n', 2)[0] }
        if ($summary.failure.failureBundle) { $brief.failure.failureBundle = $summary.failure.failureBundle }
    }
    if ($summary.shutdownError) { $brief.shutdownError = $summary.shutdownError }
    Write-Output ($brief | ConvertTo-Json -Depth 5 -Compress)
}
if ($summary.status -ne 'passed') { exit 1 }
