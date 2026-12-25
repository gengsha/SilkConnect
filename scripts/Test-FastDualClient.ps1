<#
.SYNOPSIS
    Short, targeted two-client room probe with bounded evidence capture.
.DESCRIPTION
    Reuses already-running visible, default-muted RoomTest clients when -ReuseClients is supplied,
    otherwise starts isolated clients through Initialize-RoomTestCase. Each probe
    has one bounded window, stops on the first failed assertion, validates structured
    room/motion evidence, and emits a machine-readable report plus logs/screenshots.
    This is a smoke gate, not a replacement for Test-Comprehensive.ps1 acceptance tiers.
    -ReuseClients leaves reused clients running; the report identifies this cleanup state.
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-FastDualClient.ps1 -Probe Room -SkipBuild
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-FastDualClient.ps1 -Probe Room -KeepClients
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-FastDualClient.ps1 -Probe Reconnect -ReuseClients -WindowSeconds 15
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-FastDualClient.ps1 -DryRun -Probe Motion
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-FastDualClientContracts.ps1
.EXAMPLE
    pwsh -NoProfile -File scripts/Test-Comprehensive.ps1 -Suite FastDualClient -FailFast -SkipBuild
#>
[CmdletBinding()]
param(
    [ValidateSet('Room', 'Reconnect', 'Motion')][string]$Probe = 'Room',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'fast-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'fast-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [ValidateRange(0, 3)][int]$PortRetries = 2,
    [ValidateRange(3, 60)][int]$WindowSeconds = 12,
    [string]$BenchPackZip,
    [switch]$ReuseClients,
    [switch]$SkipBuild,
    [switch]$KeepClients,
    [switch]$Chat,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -ceq $GuestProfile) { throw 'Fast dual-client probe requires two distinct isolated profiles.' }
if ($ReuseClients) { $SkipBuild = $true }
$benchPackTest = $null
if ($BenchPackZip) {
    if ($ReuseClients -or $KeepClients) { throw 'Bench pack checks require fresh clients and automatic shutdown.' }
    $PortRetries = 0
    $benchPackTest = @{ Path = (Get-Item -LiteralPath $BenchPackZip).FullName; Links = @{} }
}

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
$portWasAutoSelected = ($Port -eq 0)
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$stamp = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8)
$artifact = Join-Path $repo "artifacts/fast-tests/dual-client-$stamp"
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
[void](New-Item -ItemType Directory -Path $artifact -Force)

$report = [ordered]@{
    schemaVersion = 2
    kind = 'fast-dual-client'
    probe = $Probe
    windowSeconds = $WindowSeconds
    reuseClients = [bool]$ReuseClients
    chat = [bool]$Chat
    skipBuild = [bool]$SkipBuild
    hostProfile = $HostProfile
    guestProfile = $GuestProfile
    port = $Port
    portWasAutoSelected = $portWasAutoSelected
    portRetries = $PortRetries
    portAttempts = @()
    startedUtc = [DateTime]::UtcNow.ToString('o')
    status = 'failed'
    failure = $null
    failureKind = $null
    failedStep = $null
    cleanupStatus = 'not-required'
    evidenceCompleteness = 'not-captured'
    candidate = $null
    diagnostics = [ordered]@{}
    timings = [ordered]@{}
    evidence = [ordered]@{}
}
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$failureMessage = $null
$cleanupError = $null
$failureBundle = $null
$script:runStartUtc = [DateTime]::UtcNow
$script:currentStep = 'preflight'
$script:timeline = [Collections.Generic.List[object]]::new()
$script:portAttemptRecords = [Collections.Generic.List[object]]::new()

function Write-JsonEvidence([string]$Name, $Value) {
    $path = Join-Path $artifact $Name
    [IO.File]::WriteAllText($path, ($Value | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
    return $path
}

function Add-FastTimeline([string]$Event, $Details = $null) {
    $entry = [ordered]@{
        ts = [DateTime]::UtcNow.ToString('o')
        elapsedMs = [Math]::Round(([DateTime]::UtcNow - $script:runStartUtc).TotalMilliseconds, 1)
        event = $Event
    }
    if ($null -ne $Details) { $entry.details = $Details }
    $script:timeline.Add($entry)
}

function Set-FastStep([string]$Step) {
    $script:currentStep = $Step
}

function Set-FastTiming([string]$Name, [DateTime]$StartedUtc) {
    if ($StartedUtc) {
        $report.timings[$Name] = [Math]::Round(([DateTime]::UtcNow - $StartedUtc).TotalMilliseconds, 1)
    }
}

function Assert-Fast([string]$Label, $Condition, [string]$Details = '') {
    Set-FastStep $Label
    if (!$Condition) {
        $suffix = if ($Details) { ": $Details" } else { '' }
        throw "Fast probe assertion failed [$Label]$suffix"
    }
}

function Get-RemainingSeconds([DateTime]$Deadline) {
    return [Math]::Max(0, [Math]::Ceiling(($Deadline - [DateTime]::UtcNow).TotalSeconds))
}

function Find-FastLog([string]$Profile, [string]$Pattern, [DateTime]$Deadline, [string]$Label) {
    Set-FastStep $Label
    $run = $roomCase.Runs | Where-Object { $_.Data.profile -ceq $Profile } | Select-Object -First 1
    if (!$run) { throw "Unknown fast-probe profile '$Profile'." }
    $logPath = $run.Data.liveBepInExLog
    $offset = if ($roomCase.LogOffsets.ContainsKey($logPath)) { [int]$roomCase.LogOffsets[$logPath] } else { 0 }
    do {
        if (!(Get-Process -Id $run.Data.pid -ErrorAction SilentlyContinue)) {
            throw "$Profile exited while waiting for '$Label'."
        }
        $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8 -ErrorAction SilentlyContinue)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $Pattern) {
                return [pscustomobject]@{ Profile = $Profile; Line = $lines[$i]; LineNumber = ($i + 1); LogPath = $logPath }
            }
        }
        Start-Sleep -Milliseconds 75
    } while ([DateTime]::UtcNow -lt $Deadline)
    throw "Timed out waiting for $Profile '$Label' within the $($report.windowSeconds)s probe window. Log: $logPath"
}

function Wait-FastLog([string]$Profile, [string]$Pattern, [DateTime]$Deadline, [string]$Label) {
    return (Find-FastLog $Profile $Pattern $Deadline $Label).Line
}

function Wait-RoomState($RunData, [hashtable]$Params, [DateTime]$Deadline, [string]$Label) {
    Set-FastStep $Label
    $remaining = [int](Get-RemainingSeconds $Deadline)
    if ($remaining -lt 1) { throw "Fast probe window expired before '$Label'." }
    $request = @{} + $Params
    $request.timeoutMs = [Math]::Min(5000, $remaining * 1000)
    $reply = Invoke-RoomRpc $RunData 'wait.until' $request ([Math]::Min(8, $remaining + 2))
    Assert-Fast $Label ([bool]$reply.data.matched) (($reply.data | ConvertTo-Json -Compress -Depth 8))
    return $reply.data
}

function Convert-RoomMemberLine([string]$Profile, $Match, [bool]$ExpectedPresent) {
    $groups = $Match.Line -match '\[room\] member localConnection=(?<connection>\d+) player=(?<player>\d+) generation=(?<generation>\d+) rev=(?<revision>\d+) visit=(?<visit>\d+) slot=(?<slot>\d+) scene=(?<scene>\S*) present=(?<present>True|False)'
    if (!$groups) { throw "Could not parse room membership evidence for '$Profile': $($Match.Line)" }
    $present = $Matches.present -eq 'True'
    Assert-Fast "${Profile}-membership-present" ($present -eq $ExpectedPresent) $Match.Line
    $result = [ordered]@{
        profile = $Profile
        lineNumber = $Match.LineNumber
        line = $Match.Line
        connection = [uint64]$Matches.connection
        player = [uint16]$Matches.player
        generation = [uint64]$Matches.generation
        revision = [uint64]$Matches.revision
        visit = [uint64]$Matches.visit
        slot = [uint16]$Matches.slot
        scene = $Matches.scene
        present = $present
    }
    if ($ExpectedPresent) {
        Assert-Fast "${Profile}-membership-generation" ($result.generation -gt 0) ($Match.Line)
        Assert-Fast "${Profile}-membership-revision" ($result.revision -gt 0) ($Match.Line)
        Assert-Fast "${Profile}-membership-visit" ($result.visit -gt 0) ($Match.Line)
    }
    return $result
}

function Wait-FastMember([string]$Profile, [int]$ExpectedSlot, [bool]$ExpectedPresent, [DateTime]$Deadline, [string]$Label) {
    $presentText = if ($ExpectedPresent) { 'True' } else { 'False' }
    $slotPattern = if ($ExpectedSlot -ge 0) { "slot=$ExpectedSlot " } else { 'slot=\d+ ' }
    $pattern = "\[room\] member .*${slotPattern}.*present=$presentText"
    $match = Find-FastLog $Profile $pattern $Deadline $Label
    $result = Convert-RoomMemberLine $Profile $match $ExpectedPresent
    if ($ExpectedSlot -ge 0) {
        Assert-Fast "${Profile}-membership-slot" ($result.slot -eq $ExpectedSlot) $match.Line
    }
    return $result
}

function Save-ProfileLogs {
    foreach ($run in $roomCase.Runs) {
        $name = [string]$run.Data.profile
        foreach ($source in @(
            @{ Path = $run.Data.liveBepInExLog; Name = "$name-bepinex.log" },
            @{ Path = $run.Data.unityLog; Name = "$name-player.log" }
        )) {
            if ($source.Path -and (Test-Path -LiteralPath $source.Path -PathType Leaf)) {
                Copy-Item -LiteralPath $source.Path -Destination (Join-Path $artifact $source.Name) -Force
                $report.evidence[$source.Name] = Join-Path $artifact $source.Name
            }
        }
    }
}

function Save-ProfileScreenshots {
    $rpcScript = Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1'
    foreach ($run in $roomCase.Runs) {
        $name = [string]$run.Data.profile
        $shot = Join-Path $artifact "$name.png"
        try {
            & $rpcScript -Profile $name -Method 'screenshot' -Params @{ returnBinary = $true } -SaveBinaryPath $shot -Timeout 8 | Out-Null
            if (Test-Path -LiteralPath $shot -PathType Leaf) { $report.evidence["$name-screenshot"] = $shot }
        } catch {
            Write-Warning "Could not capture $name screenshot: $($_.Exception.Message)"
        }
    }
}

function Assert-FastEvidenceComplete {
    Set-FastStep 'evidence-capture'
    $hostName = [string]$roomCase.Runs[0].Data.profile
    $guestName = [string]$roomCase.Runs[1].Data.profile
    $required = @(Get-FastRequiredEvidenceNames $hostName $guestName)
    $missing = @(Get-FastMissingEvidence $report.evidence $required)
    $report.diagnostics.missingEvidence = $missing
    if ($missing.Count -gt 0) {
        throw "Evidence capture incomplete; missing: $($missing -join ', ')"
    }
    $report.evidenceCompleteness = 'complete'
    Add-FastTimeline 'evidence.complete' @{ required = $required.Count }
}

function Get-FastFailureKind([string]$Message, [string]$Step = $script:currentStep) {
    $step = [string]$Step
    if ($step -eq 'evidence-capture' -or $Message -match '(?i)evidence capture incomplete') { return 'evidence-capture-failure' }
    if ($step -match '(?i)reconnect|rejoin|leave') { return 'reconnect-timeout-or-mismatch' }
    if ($step -match '(?i)motion|trace') { return 'motion-invalid-or-timeout' }
    if ($step -match '(?i)membership') { return 'membership-timeout-or-mismatch' }
    if ($step -match '(?i)ready|room-ready') { return 'ready-timeout' }
    if ($Message -match '(?i)exited while waiting|process') { return 'process-exited' }
    if ($Message -match '(?i)RPC.*timed|timeout') { return 'rpc-timeout' }
    if ($Message -match '(?i)port|bind|address.*use|already.*use') { return 'port-conflict' }
    return 'assertion-failure'
}

function Get-FastRequiredEvidenceNames([string]$HostName, [string]$GuestName) {
    return @(
        "$HostName-bepinex.log", "$HostName-player.log", "$GuestName-bepinex.log", "$GuestName-player.log",
        "$HostName-screenshot", "$GuestName-screenshot"
    )
}

function Get-FastMissingEvidence($Evidence, [string[]]$RequiredNames) {
    return @($RequiredNames | Where-Object {
        !$Evidence.Contains($_) -or !(Test-Path -LiteralPath ([string]$Evidence[$_]) -PathType Leaf)
    })
}

function Get-FastFailureEvidenceCompleteness([string]$FailureKind, [bool]$BundleExists) {
    if ($FailureKind -eq 'evidence-capture-failure' -or !$BundleExists) { return 'partial' }
    return 'complete'
}

function Test-FastPortBindConflict([string]$Message, [bool]$PortWasAutoSelected, [bool]$ReusingClients) {
    if (!$PortWasAutoSelected -or $ReusingClients) { return $false }
    return $Message -match '(?i)(address already in use|only one usage of each socket address|addressalreadyinuse|\b10048\b|failed to bind.{0,80}(udp|port)|bind.{0,80}(address|port).{0,40}(in use|already))'
}

function Get-FastPortAttemptLimit([bool]$PortWasAutoSelected, [bool]$ReusingClients, [int]$Retries) {
    if ($PortWasAutoSelected -and !$ReusingClients) { return $Retries + 1 }
    return 1
}

function Complete-FastPortAttempt($Record, [string]$Status, [DateTime]$StartedUtc, [bool]$Retryable, [string]$ErrorMessage = $null) {
    $Record.status = $Status
    $Record.retryable = $Retryable
    $Record.error = $ErrorMessage
    $finished = [DateTime]::UtcNow
    $Record.finishedUtc = $finished.ToString('o')
    $Record.durationMs = [Math]::Round(($finished - $StartedUtc).TotalMilliseconds, 1)
}

function Get-FastProfileRunData([string[]]$Profiles) {
    foreach ($profile in $Profiles) {
        $runsRoot = Join-Path $repo "artifacts/profiles/$profile/runs"
        $run = Get-ChildItem -LiteralPath $runsRoot -Directory -ErrorAction SilentlyContinue |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } |
            Sort-Object Name | Select-Object -Last 1
        if (!$run) { throw "Cannot verify cleanup for '$profile': no run manifest was written." }
        $data = Get-Content -LiteralPath (Join-Path $run.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($data.profile -cne $profile -or !$data.pid) { throw "Cannot verify cleanup for '$profile': run manifest identity is invalid." }
        $data
    }
}

function Get-FastProcessState($RunData) {
    $process = Get-Process -Id ([int]$RunData.pid) -ErrorAction SilentlyContinue
    if (!$process) { return 'stopped' }
    if ([string]::IsNullOrWhiteSpace([string]$process.Path)) { return 'unknown-path' }
    try { $actualPath = [IO.Path]::GetFullPath([string]$process.Path) } catch { return 'unknown-path' }
    $expectedPath = [IO.Path]::GetFullPath((Join-Path $repo "artifacts/profiles/$($RunData.profile)/game/Hollow Knight Silksong.exe"))
    if ($actualPath -ieq $expectedPath) { return 'running' }
    return 'pid-reused'
}

function Wait-FastClientsStopped($Runs, [int]$TimeoutSeconds = 5) {
    $runData = @($Runs | ForEach-Object { if ($_.PSObject.Properties['Data']) { $_.Data } else { $_ } })
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $states = @($runData | ForEach-Object {
            [pscustomobject]@{ profile = $_.profile; pid = [int]$_.pid; state = (Get-FastProcessState $_) }
        })
        $pending = @($states | Where-Object { $_.state -in 'running', 'unknown-path' })
        if ($pending.Count -eq 0) { return $states }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw ('Test client process(es) did not stop within ' + $TimeoutSeconds + 's: ' + ($pending | ConvertTo-Json -Compress))
}

function Assert-FastClientsRunning($Runs) {
    $runData = @($Runs | ForEach-Object { if ($_.PSObject.Properties['Data']) { $_.Data } else { $_ } })
    $states = @($runData | ForEach-Object {
        [pscustomobject]@{ profile = $_.profile; pid = [int]$_.pid; state = (Get-FastProcessState $_) }
    })
    $notRunning = @($states | Where-Object { $_.state -ne 'running' })
    if ($notRunning.Count) { throw ('Expected retained test clients to remain running: ' + ($notRunning | ConvertTo-Json -Compress)) }
    return $states
}

function Validate-MotionTrace([string]$Path, [int]$Side) {
    Set-FastStep "motion-trace-$Side-validation"
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Motion trace $Side is missing: $Path" }
    $trace = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    $frameTimes = @($trace.frameTimes)
    $framePhases = @($trace.framePhases)
    $events = @($trace.roomEventTrace.events)
    $eventColumns = @($trace.roomEventTrace.eventColumns)
    $channelIndex = [array]::IndexOf($eventColumns, 'channel')
    $stageIndex = [array]::IndexOf($eventColumns, 'stage')
    $worldPoseEvents = @($events | Where-Object {
        ("$($_[$stageIndex])" -match '(?i)WorldPose|PlayerMotion') -or
        ("$($_[$channelIndex])" -match '(?i)WorldPose|PlayerMotion')
    }).Count
    $motionEvents = @($events | Where-Object { "$($_[$stageIndex])" -match '(?i)PlayerMotion' }).Count
    Assert-Fast "motion-$Side-frame-count" ($frameTimes.Count -ge 10) "frameTimes=$($frameTimes.Count)"
    Assert-Fast "motion-$Side-phase-count" ($framePhases.Count -ge 10) "framePhases=$($framePhases.Count)"
    Assert-Fast "motion-$Side-event-count" ($events.Count -gt 0) "events=$($events.Count)"
    Assert-Fast "motion-$Side-world-pose-events" ($worldPoseEvents -gt 0) "worldPoseEvents=$worldPoseEvents"
    Assert-Fast "motion-$Side-overwritten-events" ([int]$trace.roomEventTrace.overwrittenEvents -eq 0) "overwritten=$($trace.roomEventTrace.overwrittenEvents)"
    Assert-Fast "motion-$Side-target-fps" ([double]$trace.targetFrameRate -ge 30) "targetFrameRate=$($trace.targetFrameRate)"
    $previous = $null
    foreach ($value in $frameTimes) {
        $number = [double]$value
        Assert-Fast "motion-$Side-finite-frame-time" (![double]::IsNaN($number) -and ![double]::IsInfinity($number)) "value=$value"
        if ($null -ne $previous) { Assert-Fast "motion-$Side-monotonic-frame-time" ($number -gt $previous) "previous=$previous current=$number" }
        $previous = $number
    }
    $summary = [ordered]@{
        side = $Side
        path = $Path
        frameSamples = $frameTimes.Count
        phaseSamples = $framePhases.Count
        firstFrameTime = if ($frameTimes.Count) { [double]$frameTimes[0] } else { $null }
        lastFrameTime = if ($frameTimes.Count) { [double]$frameTimes[-1] } else { $null }
        traceSeconds = [double]$trace.seconds
        windowSeconds = [double]$trace.windowTiming.window.seconds
        roomEvents = $events.Count
        worldPoseEvents = $worldPoseEvents
        playerMotionEvents = $motionEvents
        overwrittenEvents = [int]$trace.roomEventTrace.overwrittenEvents
        targetFrameRate = [double]$trace.targetFrameRate
        entities = @($trace.entities).Count
        rows = @($trace.rows).Count
    }
    return $summary
}

function Run-RoomProbe([DateTime]$Deadline) {
    $hostRun = $roomCase.Runs[0].Data
    $guestRun = $roomCase.Runs[1].Data
    Set-FastStep 'room-ready'
    Wait-RoomState $hostRun @{ connected = $true; roomReady = $true } $Deadline 'host room ready' | Out-Null
    Wait-RoomState $guestRun @{ connected = $true; roomReady = $true } $Deadline 'guest room ready' | Out-Null
    Set-FastStep 'baseline-query'
    $hostBaseline = (Invoke-RoomRpc $hostRun 'scene.query' @{ playerDataFields = @('health', 'maxHealthBase'); components = @('TransitionPoint'); limit = 10 } 8).data
    $guestBaseline = (Invoke-RoomRpc $guestRun 'scene.query' @{ playerDataFields = @('health', 'maxHealthBase'); components = @('TransitionPoint'); limit = 10 } 8).data
    Write-JsonEvidence 'baseline-host.json' $hostBaseline | Out-Null
    Write-JsonEvidence 'baseline-guest.json' $guestBaseline | Out-Null
    Assert-Fast 'host-ready' ($hostBaseline.ready -and $hostBaseline.audioMuted -and $hostBaseline.vSyncCount -eq 0) ($hostBaseline | ConvertTo-Json -Compress -Depth 8)
    Assert-Fast 'guest-ready' ($guestBaseline.ready -and $guestBaseline.audioMuted -and $guestBaseline.vSyncCount -eq 0) ($guestBaseline | ConvertTo-Json -Compress -Depth 8)
    $hostMember = Wait-FastMember $HostProfile 2 $true $Deadline 'host sees guest membership'
    $guestMember = Wait-FastMember $GuestProfile 1 $true $Deadline 'guest sees host membership'
    $report.evidence.membership = [ordered]@{ hostSeesGuest = $hostMember; guestSeesHost = $guestMember }
    Add-FastTimeline 'room.membership-ready' @{ hostGeneration = $hostMember.generation; hostRevision = $hostMember.revision; guestGeneration = $guestMember.generation; guestRevision = $guestMember.revision; visit = $hostMember.visit }
    $report.evidence.roomMembership = $true
    if ($Chat) {
        $nonce = [guid]::NewGuid().ToString('N').Substring(0, 8)
        $hostMessage = "fast-room-host-$nonce"
        $guestMessage = "fast-room-guest-$nonce"
        Set-FastStep 'host-to-guest-chat'
        & $debug -Profile $HostProfile -RoomAction Chat -RoomArgument $hostMessage | Out-Null
        $null = Wait-FastLog $GuestProfile ([regex]::Escape($hostMessage)) $Deadline 'host-to-guest chat'
        Set-FastStep 'guest-to-host-chat'
        & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument $guestMessage | Out-Null
        $null = Wait-FastLog $HostProfile ([regex]::Escape($guestMessage)) $Deadline 'guest-to-host chat'
        $report.evidence.chatNonce = $nonce
        $report.evidence.bidirectionalChat = $true
    }
}

function Run-ReconnectProbe([DateTime]$Deadline) {
    Run-RoomProbe $Deadline
    $guestRun = $roomCase.Runs[1].Data
    Set-FastStep 'reconnect.leave'
    $null = Invoke-RoomRpc $guestRun 'legacy' @{ target = '@room-leave' } 8
    Wait-RoomState $guestRun @{ connected = $false; roomReady = $false } $Deadline 'guest leave' | Out-Null
    $beforeHost = $report.evidence.membership.hostSeesGuest
    $beforeGuest = $report.evidence.membership.guestSeesHost
    $hostAbsent = Wait-FastMember $HostProfile -1 $false $Deadline 'host observes guest departure'
    Assert-Fast 'reconnect-departure-identity' (
        $hostAbsent.connection -eq $beforeHost.connection -and
        $hostAbsent.player -eq $beforeHost.player -and
        $hostAbsent.generation -eq $beforeHost.generation -and
        $hostAbsent.visit -eq $beforeHost.visit -and
        $hostAbsent.revision -gt $beforeHost.revision
    ) (([ordered]@{ before = $beforeHost; departure = $hostAbsent } | ConvertTo-Json -Compress -Depth 8))
    $guestDisconnected = Wait-FastLog $GuestProfile '\[room\] client\.disconnected' $Deadline 'guest client disconnected'
    Add-FastTimeline 'reconnect.departed' @{ hostMember = $hostAbsent; guestEvent = $guestDisconnected }
    foreach ($run in $roomCase.Runs) {
        $log = $run.Data.liveBepInExLog
        $roomCase.LogOffsets[$log] = @(Get-Content -LiteralPath $log -Encoding UTF8).Count
    }
    Set-FastStep 'reconnect.join'
    $null = Invoke-RoomRpc $guestRun 'legacy' @{ target = '@room-join'; argument = [string]$Port } 8
    Wait-RoomState $guestRun @{ connected = $true; roomReady = $true } $Deadline 'guest rejoin' | Out-Null
    $hostRejoined = Wait-FastMember $HostProfile 2 $true $Deadline 'host sees rejoined guest'
    $guestRejoined = Wait-FastMember $GuestProfile 1 $true $Deadline 'guest sees rejoined host'
    $changed = ($hostRejoined.generation -gt $beforeHost.generation) -or ($hostRejoined.revision -gt $beforeHost.revision) -or ($hostRejoined.visit -gt $beforeHost.visit)
    Assert-Fast 'reconnect-identity-advanced' $changed (([ordered]@{ before = $beforeHost; after = $hostRejoined } | ConvertTo-Json -Compress -Depth 8))
    Assert-Fast 'reconnect-visit-agreement' ($hostRejoined.visit -eq $guestRejoined.visit) (([ordered]@{ host = $hostRejoined.visit; guest = $guestRejoined.visit } | ConvertTo-Json -Compress))
    Write-JsonEvidence 'reconnect-evidence.json' ([ordered]@{
        port = $Port; departed = $true; rejoined = $true; hostDeparture = $hostAbsent; guestDisconnected = $guestDisconnected
        beforeHost = $beforeHost; beforeGuest = $beforeGuest; afterHost = $hostRejoined; afterGuest = $guestRejoined
    }) | Out-Null
    $report.evidence.reconnect = [ordered]@{ departed = $true; rejoined = $true; identityAdvanced = $changed; host = $hostRejoined; guest = $guestRejoined }
    Add-FastTimeline 'reconnect.complete' @{ identityAdvanced = $changed; visit = $hostRejoined.visit }
    if ($Chat) {
        Set-FastStep 'post-reconnect-chat'
        & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/scroom' | Out-Null
        $replyLine = Wait-FastLog $GuestProfile '\[room\] chat\.received SilkConnect: 2 connected' $Deadline 'post-reconnect /scroom'
        Write-JsonEvidence 'reconnect-chat.json' ([ordered]@{ reply = $replyLine }) | Out-Null
    }
}

function Run-MotionProbe([DateTime]$Deadline) {
    $hostRun = $roomCase.Runs[0].Data
    $guestRun = $roomCase.Runs[1].Data
    Set-FastStep 'motion-start'
    $traceSeconds = [Math]::Max(1, $WindowSeconds - 2)
    $null = Invoke-RoomRpc $hostRun 'debug.motion' @{ seconds = $traceSeconds; roomEvents = $true } 8
    $null = Invoke-RoomRpc $guestRun 'debug.motion' @{ seconds = $traceSeconds; roomEvents = $true } 8
    Set-FastStep 'motion-input'
    $null = Invoke-RoomRpc $hostRun 'input.route' @{ scene = 'Tut_01'; steps = @(@{ ms = 450; keys = @('Left') }, @{ ms = 180; keys = @('Jump', 'Left') }, @{ ms = 300; keys = @('Right') }) } 8
    $sampleMs = [Math]::Max(900, ($WindowSeconds * 1000) - 2200)
    if ([DateTime]::UtcNow.AddMilliseconds($sampleMs) -gt $Deadline) { throw 'Fast probe window expired before motion sample completed.' }
    Start-Sleep -Milliseconds $sampleMs
    foreach ($side in 0, 1) {
        Set-FastStep "motion-stop-$side"
        $response = Invoke-RoomRpc $roomCase.Runs[$side].Data 'debug.motion' @{ stop = $true } 8
        Assert-Fast "motion-trace-$side-path" ($response.data.path -and (Test-Path -LiteralPath $response.data.path -PathType Leaf)) ($response | ConvertTo-Json -Compress -Depth 8)
        $dest = Join-Path $artifact ("motion-{0}.json" -f $side)
        Copy-Item -LiteralPath $response.data.path -Destination $dest -Force
        $report.evidence["motion-$side"] = $dest
        $report.evidence["motionSummary-$side"] = Validate-MotionTrace $dest $side
    }
    $report.evidence.motion = $true
}
function Initialize-FastRoomCase {
    $maxAttempts = Get-FastPortAttemptLimit $portWasAutoSelected $ReuseClients $PortRetries
    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
        if ($attempt -gt 1) {
            $script:Port = Get-FreeUdpPort
            $report.port = $Port
        }
        $attemptStarted = [DateTime]::UtcNow
        $attemptRecord = [ordered]@{ attempt = $attempt; port = $Port; startedUtc = $attemptStarted.ToString('o'); finishedUtc = $null; durationMs = $null; status = 'failed'; error = $null; retryable = $false }
        Add-FastTimeline 'port.attempt' @{ attempt = $attempt; port = $Port }
        try {
            $attemptSkipBuild = $SkipBuild -or ($attempt -gt 1)
            $result = Initialize-RoomTestCase `
                -Profiles @($HostProfile, $GuestProfile) `
                -Fixtures @($HostFixture, $GuestFixture) `
                -Port $Port `
                -Case "fast-$($Probe.ToLowerInvariant())" `
                -FixtureState @{ cheats = @{ invincible = $true } } `
                -Reuse:$ReuseClients.IsPresent `
                -Started $started `
                -AllowAudio:$false `
                -BenchPackTest $benchPackTest -SkipBuild:$attemptSkipBuild
            Complete-FastPortAttempt $attemptRecord 'passed' $attemptStarted $false
            $script:portAttemptRecords.Add($attemptRecord)
            return $result
        } catch {
            $message = $_.Exception.Message
            $retryable = Test-FastPortBindConflict $message $portWasAutoSelected $ReuseClients
            Complete-FastPortAttempt $attemptRecord 'failed' $attemptStarted $retryable $message
            $script:portAttemptRecords.Add($attemptRecord)
            if ($started.Count -gt 0) {
                try {
                    Stop-RoomTestClients $started
                    $stopped = Wait-FastClientsStopped (Get-FastProfileRunData @($started)) 5
                    Add-FastTimeline 'port.retry.cleanup-complete' @{ processes = $stopped }
                } catch {
                    Add-FastTimeline 'port.retry.cleanup-failed' @{ error = $_.Exception.Message }
                    throw
                }
                $started.Clear()
            }
            if (!$retryable -or $attempt -ge $maxAttempts) { throw }
            Add-FastTimeline 'port.retry' @{ previousPort = $Port; error = $message }
            Start-Sleep -Milliseconds 250
        }
    }
    throw 'Fast room initialization exhausted its port attempts.'
}

try {
    Add-FastTimeline 'run.started' @{ probe = $Probe; windowSeconds = $WindowSeconds; reuseClients = [bool]$ReuseClients }
    if ($DryRun) {
        $report.status = 'dry-run'
        $report.evidenceCompleteness = 'plan-only'
        Add-FastTimeline 'dry-run.complete'
        $report.dryRun = [ordered]@{
            fixtures = @($HostFixture, $GuestFixture)
            helpers = @((Join-Path $PSScriptRoot 'RoomTestSession.ps1'), (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1'))
            plannedSteps = @('verify isolated dual-client identity', "run $Probe probe", 'validate structured evidence', 'capture success/failure evidence', 'stop only clients started by this invocation', 'retry automatically selected UDP port on bind conflict')
            acceptancePath = 'scripts/Test-Comprehensive.ps1 -Tier Fast/Core/Full'
        }
    } else {
        Set-FastStep 'initialization'
        $initStarted = [DateTime]::UtcNow
        $roomCase = Initialize-FastRoomCase
        Set-FastTiming 'initializationMs' $initStarted
        Add-FastTimeline 'clients.initialized' @{ port = $Port; attempts = $script:portAttemptRecords.Count }
        $report.candidate = try {
            $gamePath = if ($env:SILKSONG_PATH) { $env:SILKSONG_PATH } else { $null }
            if ($gamePath) { Get-CandidateIdentity $repo $gamePath } else { Get-CandidateIdentity $repo }
        } catch {
            $report.diagnostics.candidateIdentityError = $_.Exception.Message
            $null
        }
        if ($report.candidate) { Add-FastTimeline 'candidate.identity-captured' @{ gameVersion = $report.candidate.gameVersion; steamBuild = $report.candidate.steamBuild } }
        else { Add-FastTimeline 'candidate.identity-unavailable' @{ error = $report.diagnostics.candidateIdentityError } }
        Write-JsonEvidence 'case.json' $roomCase | Out-Null
        $probeStarted = [DateTime]::UtcNow
        $deadline = [DateTime]::UtcNow.AddSeconds($WindowSeconds)
        switch ($Probe) {
            'Room' { Run-RoomProbe $deadline }
            'Reconnect' { Run-ReconnectProbe $deadline }
            'Motion' { Run-MotionProbe $deadline }
        }
        if ($benchPackTest) {
            Set-FastStep 'bench-template'
            foreach ($run in $roomCase.Runs) {
                $template = Select-String -LiteralPath $run.Data.liveBepInExLog -Pattern '\[compat\] bench\.template removedTweens=\d+ inactive=True restBench=True'
                Assert-Fast "bench-$($run.Data.profile)-clone" ($null -ne $template) "$($template.Line)"
                $fault = Select-String -LiteralPath $run.Data.unityLog -Pattern 'iTween\.RetrieveArgs|AcquireBenchPrefabFromSceneBundle.*MoveNext'
                Assert-Fast "bench-$($run.Data.profile)-no-fault" (!$fault) "$($fault.Line)"
            }
        }
        Set-FastTiming 'probeMs' $probeStarted
        Add-FastTimeline 'probe.complete' @{ probe = $Probe }
        $evidenceStarted = [DateTime]::UtcNow
        Set-FastStep 'evidence-capture'
        Save-ProfileScreenshots
        Save-ProfileLogs
        Assert-FastEvidenceComplete
        Set-FastTiming 'evidenceMs' $evidenceStarted
        $report.status = 'passed'
    }
} catch {
    $failureMessage = $_.Exception.Message
    $report.failure = $failureMessage
    $report.failureKind = Get-FastFailureKind $failureMessage
    $report.failedStep = $script:currentStep
    $report.status = 'failed'
    Write-Warning "Fast dual-client probe failed [$($report.failureKind)] at $($report.failedStep): $failureMessage"
    Add-FastTimeline 'probe.failed' @{ failureKind = $report.failureKind; failedStep = $report.failedStep; message = $failureMessage }
    if ($roomCase) {
        try {
            $failureDir = Join-Path $artifact 'failure'
            $failureBundle = Export-RoomFailureBundle $roomCase.Runs $failureDir "fast-$($Probe.ToLowerInvariant())" $failureMessage $roomCase.StartedUtc $roomCase.LogOffsets
            $report.evidence.failureBundle = $failureBundle.BundlePath
            $failureBundleExists = Test-Path -LiteralPath $failureBundle.BundlePath -PathType Leaf
            $report.evidenceCompleteness = Get-FastFailureEvidenceCompleteness $report.failureKind $failureBundleExists
            $report.diagnostics.failureBundleCaptured = $failureBundleExists
        } catch {
            $report.evidenceCompleteness = 'partial'
            $report.diagnostics.failureEvidenceError = $_.Exception.Message
            Write-Warning "Failure evidence capture was incomplete: $($_.Exception.Message)"
        }
    }
} finally {
    $cleanupStarted = [DateTime]::UtcNow
    if ($roomCase -and !$failureMessage) {
        try { Save-ProfileLogs } catch { $report.diagnostics.finalLogCopyError = $_.Exception.Message; Write-Warning "Final log copy failed: $($_.Exception.Message)" }
    }
    if (!$ReuseClients -and (!$KeepClients -or $failureMessage) -and $started.Count -gt 0) {
        $report.cleanupStatus = 'running'
        try {
            Stop-RoomTestClients $started
            $stopped = Wait-FastClientsStopped (Get-FastProfileRunData @($started)) 5
            $report.diagnostics.cleanupProcesses = $stopped
            $report.cleanupStatus = 'passed'
            Add-FastTimeline 'cleanup.complete' @{ processes = $stopped }
        } catch {
            $cleanupError = $_.Exception.Message
            $report.cleanupStatus = 'failed'
            $report.diagnostics.cleanupError = $cleanupError
            Add-FastTimeline 'cleanup.failed' @{ error = $cleanupError }
        }
    } elseif ($ReuseClients -and $roomCase) {
        try {
            $report.diagnostics.retainedClientProcesses = @(Assert-FastClientsRunning $roomCase.Runs)
            $report.cleanupStatus = 'reused-clients-left-running'
            Add-FastTimeline 'cleanup.skipped-reused-clients' @{ processes = $report.diagnostics.retainedClientProcesses }
        } catch {
            $cleanupError = $_.Exception.Message
            $report.cleanupStatus = 'failed'
            $report.diagnostics.cleanupError = $cleanupError
            Add-FastTimeline 'cleanup.failed' @{ error = $cleanupError }
        }
    } elseif ($KeepClients -and $roomCase -and !$failureMessage) {
        try {
            $report.diagnostics.retainedClientProcesses = @(Assert-FastClientsRunning $roomCase.Runs)
            $report.cleanupStatus = 'kept-by-request'
            Add-FastTimeline 'cleanup.skipped-kept-clients' @{ processes = $report.diagnostics.retainedClientProcesses }
        } catch {
            $cleanupError = $_.Exception.Message
            $report.cleanupStatus = 'failed'
            $report.diagnostics.cleanupError = $cleanupError
            Add-FastTimeline 'cleanup.failed' @{ error = $cleanupError }
        }
    }
    Set-FastTiming 'cleanupMs' $cleanupStarted
    $report.portAttempts = @($script:portAttemptRecords)
    if ($benchPackTest -and !$cleanupError) {
        foreach ($link in $benchPackTest.Links.Keys) {
            try {
                $item = Get-Item -LiteralPath $link -Force
                if ($item.LinkType -ne 'Junction' -or [string]$item.Target -ne $benchPackTest.Links[$link]) { throw "Unexpected bench link: $link" }
                [IO.Directory]::Delete($link, $false) # detach only, retain fixtures in the isolated run
            } catch { $cleanupError = $_.Exception.Message }
        }
    }
    if ($cleanupError) {
        if ($failureMessage) { $failureMessage = "$failureMessage; cleanup failed: $cleanupError" } else { $failureMessage = "Cleanup failed: $cleanupError" }
        $report.failure = $failureMessage
        $report.failureKind = if ($report.failureKind) { "$($report.failureKind)+cleanup-failure" } else { 'cleanup-failure' }
        $report.failedStep = if ($report.failedStep) { $report.failedStep } else { 'cleanup' }
        $report.status = 'failed'
    } elseif ($report.status -ne 'dry-run' -and !$failureMessage) {
        $report.status = 'passed'
    }
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $report.timings.totalMs = [Math]::Round(([DateTime]::UtcNow - $script:runStartUtc).TotalMilliseconds, 1)
    $timelinePath = Write-JsonEvidence 'timeline.json' @($script:timeline)
    $report.evidence.timeline = $timelinePath
    $report.artifactDirectory = $artifact
    $reportPath = Write-JsonEvidence 'report.json' $report
    $summaryPath = Join-Path $artifact 'summary.md'
    $failureKindText = if ($null -ne $report.failureKind) { $report.failureKind } else { 'none' }
    $failedStepText = if ($null -ne $report.failedStep) { $report.failedStep } else { 'none' }
    $summary = @(
        "# Fast dual-client probe ($stamp)",
        '',
        ("- Status: **{0}**" -f $report.status),
        ("- Probe: {0} / window {1}s / reuse {2}" -f $Probe, $WindowSeconds, [bool]$ReuseClients),
        ("- Profiles: {0} + {1}" -f $HostProfile, $GuestProfile),
        ("- Failure kind/step: {0} / {1}" -f $failureKindText, $failedStepText),
        ("- Cleanup: {0}; evidence: {1}" -f $report.cleanupStatus, $report.evidenceCompleteness),
        ("- Timings: {0}" -f (($report.timings | ConvertTo-Json -Compress))),
        ("- Report: {0}" -f $reportPath),
        "- Acceptance path: scripts/Test-Comprehensive.ps1 -Tier Fast/Core/Full"
    )
    if ($failureMessage) { $summary += "- Failure: $failureMessage" }
    [IO.File]::WriteAllLines($summaryPath, [string[]]$summary, [Text.UTF8Encoding]::new($false))
    $report.evidence.summary = $summaryPath
    [IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
    Write-Host "FastDualClient [$($report.status)] -> $reportPath"
}

if ($failureMessage) { exit 1 }
