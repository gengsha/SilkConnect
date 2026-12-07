[CmdletBinding(DefaultParameterSetName = 'Warp')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile,
    [Parameter(Mandatory, ParameterSetName = 'Warp')]
    [Parameter(Mandatory, ParameterSetName = 'List')]
    [ValidatePattern('^[^@"\p{Cc}][^"\p{Cc}]{0,159}$')][string]$Scene,
    [Parameter(Mandatory, ParameterSetName = 'Warp')][ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$Gate,
    [Parameter(Mandatory, ParameterSetName = 'List')][switch]$ListGates,
    [Parameter(ParameterSetName = 'Warp')]
    [Parameter(Mandatory, ParameterSetName = 'InputRoute')]
    [ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$FromScene,
    [Parameter(ParameterSetName = 'Warp')]
    [Parameter(Mandatory, ParameterSetName = 'Load')]
    [Parameter(Mandatory, ParameterSetName = 'New')]
    [Parameter(Mandatory, ParameterSetName = 'State')]
    [Parameter(Mandatory, ParameterSetName = 'Verify')]
    [Parameter(Mandatory, ParameterSetName = 'Catalog')]
    [Parameter(Mandatory, ParameterSetName = 'Inventory')]
    [Parameter(Mandatory, ParameterSetName = 'AbilityProbe')]
    [Parameter(Mandatory, ParameterSetName = 'Progress')]
    [Parameter(Mandatory, ParameterSetName = 'Combat')]
    [Parameter(Mandatory, ParameterSetName = 'CombatAttack')]
    [Parameter(Mandatory, ParameterSetName = 'EncounterStrike')]
    [Parameter(Mandatory, ParameterSetName = 'CocoonApproach')]
    [Parameter(Mandatory, ParameterSetName = 'OfflineFlySpike')]
    [Parameter(Mandatory, ParameterSetName = 'MotherApproach')]
    [Parameter(Mandatory, ParameterSetName = 'MotherExit')]
    [Parameter(Mandatory, ParameterSetName = 'SongExit')]
    [Parameter(Mandatory, ParameterSetName = 'SongWalk')]
    [Parameter(Mandatory, ParameterSetName = 'EncounterWalk')]
    [Parameter(Mandatory, ParameterSetName = 'InputRoute')]
    [Parameter(ParameterSetName = 'Room')]
    [ValidateRange(1, 4)][int]$Slot,
    [Parameter(Mandatory, ParameterSetName = 'State')][string]$StateFile,
    [Parameter(Mandatory, ParameterSetName = 'InputRoute')][string]$InputRouteFile,
    [Parameter(Mandatory, ParameterSetName = 'Verify')][switch]$VerifyState,
    [Parameter(Mandatory, ParameterSetName = 'Catalog')][switch]$Catalog,
    [Parameter(Mandatory, ParameterSetName = 'Inventory')][switch]$Inventory,
    [Parameter(Mandatory, ParameterSetName = 'AbilityProbe')][switch]$ProbeAbilities,
    [Parameter(Mandatory, ParameterSetName = 'Load')][switch]$Load,
    [Parameter(Mandatory, ParameterSetName = 'New')][switch]$NewGame,
    [Parameter(Mandatory, ParameterSetName = 'Shot')][switch]$Screenshot,
    [Parameter(Mandatory, ParameterSetName = 'Save')][switch]$Save,
    [Parameter(Mandatory, ParameterSetName = 'Quit')][switch]$Quit,
    [Parameter(Mandatory, ParameterSetName = 'ResetSession')][switch]$ResetSession,
    [Parameter(Mandatory, ParameterSetName = 'TestStatus')][switch]$TestStatus,
    [Parameter(Mandatory, ParameterSetName = 'Progress')]
    [ValidateSet('Progress', 'Progress-Items', 'Progress-Pickup', 'Progress-Spend', 'Progress-Metal-Break', 'Progress-Metal-Pickup', 'Progress-Oil-Pickup', 'Progress-Locket-Pickup', 'Progress-Fragments', 'Progress-Fragment-Pickup', 'Progress-Fleas', 'Progress-Flea-Rescue', 'Progress-Unlocks', 'Progress-Unlock-Grant', 'Progress-Dock-Key', 'Progress-Dock-Key-Grant', 'Progress-Dock-Key-Open', 'Progress-Soar', 'Progress-Soar-Grant', 'Progress-Soar-Sit', 'Progress-Soar-Travel', 'Progress-Soar-Skip-Dive-Film', 'Progress-Gated-Abilities', 'Progress-Clawline-Grant', 'Progress-Maps', 'Progress-Map-Open', 'Progress-Map-Select', 'Progress-Map-Confirm', 'Progress-Map-Close', 'Progress-Bellways', 'Progress-Bellway-Open', 'Progress-Bellway-Confirm', 'Progress-Bellway-Cancel', 'Progress-Benches', 'Progress-Bench-Open', 'Progress-Bench-Confirm', 'Progress-Bench-Cancel', 'Progress-Bench-Sit', 'Progress-Bench-Stand', 'Progress-Gourmand', 'Progress-Gourmand-Accept', 'Progress-Gourmand-Talk', 'Progress-Gourmand-Advance', 'Progress-Gourmand-Supply', 'Progress-Gourmand-Host-Finish', 'Progress-Gourmand-Pickup', 'Progress-Gourmand-Repeat-Pickup', 'Progress-Gourmand-Spend', 'Progress-Journal', 'Progress-Acknowledge-Save-Failure', 'Skip-Opening', 'Return-Title')][string]$ProgressProbe,
    [Parameter(Mandatory, ParameterSetName = 'Combat')][switch]$CombatInventory,
    [Parameter(Mandatory, ParameterSetName = 'CombatAttack')]
    [ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$CombatAttack,
    [Parameter(Mandatory, ParameterSetName = 'EncounterStrike')]
    [ValidatePattern('^[^"\p{Cc}]{1,160}$')][string]$EncounterStrike,
    [Parameter(ParameterSetName = 'EncounterStrike')][ValidateRange(1, 14)][int]$AttackCount,
    [Parameter(Mandatory, ParameterSetName = 'MotherApproach')][switch]$ApproachMother,
    [Parameter(Mandatory, ParameterSetName = 'CocoonApproach')][switch]$ApproachCocoon,
    [Parameter(Mandatory, ParameterSetName = 'OfflineFlySpike')][switch]$SpikeOfflineFly,
    [Parameter(Mandatory, ParameterSetName = 'MotherExit')][switch]$ExitMother,
    [Parameter(Mandatory, ParameterSetName = 'SongWalk')]
    [ValidateRange(15, 143)][float]$Song04WalkX,
    [Parameter(Mandatory, ParameterSetName = 'EncounterWalk')]
    [ValidateRange(0, 2000)][float]$EncounterWalkX,
    [Parameter(ParameterSetName = 'EncounterWalk')][switch]$JumpAtLedges,
    [Parameter(Mandatory, ParameterSetName = 'SongExit')]
    [switch]$Song04Exit,
    [Parameter(Mandatory, ParameterSetName = 'Room')]
    [ValidateSet('Host', 'Join', 'Join-Menu', 'Join-Probe', 'Join-Slot', 'Join-Cancel', 'Join-Confirm', 'Join-Calibrated-Display', 'Join-Mode-Enable', 'Join-Mode', 'Join-Stale-Confirm', 'Join-Back', 'Join-Disconnect', 'Leave', 'Stop', 'Chat', 'Hud', 'Hud-Status-On', 'Hud-Status-Off', 'Hud-Ranking-On', 'Hud-Ranking-Off', 'Hud-Map-Open', 'Hud-Map-Close', 'Hud-Ranking-Key', 'Hud-Open-Chat', 'Hud-Close-Chat', 'Hud-Ime-Start', 'Hud-Ime-End', 'Hud-Ime-Commit', 'Hud-Ime-Enter', 'Hud-Toggle-Pause', 'Pose', 'Pose-Step', 'Combat-Retire', 'Combat-Retired-Traffic', 'Song04-Bell', 'Song04-Stale-Traffic', 'Projectile-Spit', 'Projectile-Traffic', 'Projectile-Hold', 'Projectile-Contact', 'Projectiles', 'Progress-Interrupt-After-Write')][string]$RoomAction,
    [Parameter(ParameterSetName = 'Room')]
    [ValidatePattern('^[^\p{Cc}]{1,100}$')][string]$RoomArgument,
    [ValidatePattern('^[a-zA-Z0-9._-]{1,64}$')][string]$Label,
    [string]$ArchiveDir,
    [switch]$NoArchive,
    [switch]$UseFileTransport,
    [ValidateRange(10, 125)][int]$Timeout = 30,
    [ValidateRange(15, 200)][int]$ReplyPollMilliseconds = 25
)

$ErrorActionPreference = 'Stop'
$profileRoot = Join-Path $PSScriptRoot "..\artifacts\profiles\$Profile"
$run = Get-ChildItem -LiteralPath (Join-Path $profileRoot 'runs') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } |
    Sort-Object Name | Select-Object -Last 1
if (!$run) { throw "Profile '$Profile' has no recorded launch." }
$manifest = Get-Content -LiteralPath (Join-Path $run.FullName 'run.json') -Raw | ConvertFrom-Json
if (!$manifest.storageVerified -or !$manifest.warpEnabled) {
    throw "Start profile '$Profile' with Start-Debug.ps1 -EnableWarp first."
}
$runtimeRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\test-runtime'))
if ($manifest.runtimeSlot -notin @('Host', 'Guest', 'ThirdClient')) { throw "Profile '$Profile' has no recognized fixed runtime slot." }
$expectedGame = [IO.Path]::GetFullPath((Join-Path $runtimeRoot ([string]$manifest.runtimeSlot)))
$gameLink = Get-Item -LiteralPath (Join-Path $profileRoot 'game') -Force
if (!($gameLink.Attributes -band [IO.FileAttributes]::ReparsePoint) -or @($gameLink.Target).Count -ne 1 -or
    [IO.Path]::GetFullPath([string]$gameLink.Target) -ine $expectedGame -or
    !(Test-Path -LiteralPath (Join-Path $expectedGame '.silkconnect-test-slot') -PathType Leaf)) {
    throw "Profile '$Profile' game link does not match its fixed runtime slot."
}
$game = $expectedGame
$process = Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue
if (!$process -or $process.Path -ne (Join-Path $game 'Hollow Knight Silksong.exe')) {
    throw "Profile '$Profile' is not running."
}

if ($Quit) { [void]$process.Handle } # Retain access to the exit code after the process terminates.
if ($manifest.silent -and !$Quit -and $process.MainWindowHandle -ne [IntPtr]::Zero) {
    throw "Silent profile '$Profile' has a visible main window."
}

$loader = Join-Path $game 'BepInEx'
$log = Join-Path $loader 'LogOutput.log'
$runToken = if ($manifest.PSObject.Properties['run'] -and $manifest.run) { [string]$manifest.run } else { $null }
if (!$runToken) {
    $session = Select-String -LiteralPath $log -Pattern '\[probe\] event=warp\.enabled run=([0-9a-f]{32}) ' | Select-Object -Last 1
    if (!$session) { throw "Debug commands are not enabled in the running game. Log: $log" }
    $runToken = $session.Matches[0].Groups[1].Value
}
$rpcPort = if (!$UseFileTransport -and $manifest.PSObject.Properties['rpcPort'] -and $manifest.rpcPort) { [int]$manifest.rpcPort } else { 0 }

$target = $Scene
if ($RoomAction) { $target = '@room-' + $RoomAction.ToLowerInvariant() }
$commandArgument = if ($RoomAction) { $RoomArgument } else { $Gate }
if ($Load) { $target = '@load' }
if ($NewGame) { $target = '@new'; if (!$PSBoundParameters.ContainsKey('Timeout')) { $Timeout = 120 } }
if ($Screenshot) { $target = '@screenshot' }
if ($Save) { $target = '@save' }
if ($Quit) { $target = '@quit' }
if ($ResetSession) { $target = '@reset-session' }
if ($TestStatus) { $target = '@test-status' }
if ($Catalog) { $target = '@catalog' }
if ($Inventory) { $target = '@inventory' }
if ($VerifyState) { $target = '@verify-state' }
if ($EncounterStrike) {
    $target = '@encounter-strike'
    $commandArgument = $EncounterStrike
    $FromScene = [string]$AttackCount
}
if ($CombatAttack) { $target = '@combat-attack'; $commandArgument = $CombatAttack }
if ($ApproachMother) { $target = '@combat-approach-mother' }
if ($PSCmdlet.ParameterSetName -eq 'SongWalk') {
    $target = '@song04-walk'
    $commandArgument = $Song04WalkX.ToString([Globalization.CultureInfo]::InvariantCulture)
}
if ($PSCmdlet.ParameterSetName -eq 'EncounterWalk') {
    $target = if ($JumpAtLedges) { '@encounter-jump-walk' } else { '@encounter-walk' }
    $commandArgument = $EncounterWalkX.ToString([Globalization.CultureInfo]::InvariantCulture)
}
if ($Song04Exit) { $target = '@song04-exit' }
if ($ExitMother) { $target = '@combat-exit-mother' }
if ($ApproachCocoon) { $target = '@combat-approach-cocoon' }
if ($SpikeOfflineFly) { $target = '@combat-spike-offline-fly' }
if ($ProgressProbe) { $target = '@' + $ProgressProbe.ToLowerInvariant() }
if ($CombatInventory) { $target = '@combat' }
if ($ProbeAbilities) { $target = '@probe-abilities' }

$payload = $null
if ($StateFile) {
    $target = '@state'
    $statePath = (Resolve-Path -LiteralPath $StateFile).Path
    if ((Get-Item -LiteralPath $statePath).Length -gt 65536) { throw 'State JSON must be at most 64 KiB.' }
    $stateBytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($statePath))
    $payload = [Convert]::ToBase64String($stateBytes)
}
if ($InputRouteFile) {
    $target = '@input-route'
    $routePath = (Resolve-Path -LiteralPath $InputRouteFile).Path
    if ((Get-Item -LiteralPath $routePath).Length -gt 65536) { throw 'Input route JSON must be at most 64 KiB.' }
    $routeBytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($routePath))
    $payload = [Convert]::ToBase64String($routeBytes)
}

$destDir = if ($ArchiveDir) {
    [void](New-Item -ItemType Directory -Path $ArchiveDir -Force)
    $ArchiveDir
} else { $run.FullName }

function Get-EvidencePath([string]$RequestId, [string]$Extension) {
    if ($Label) {
        $existing = @(Get-ChildItem -LiteralPath $destDir -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d{3}-' }).Count
        $seq = ($existing + 1).ToString('000')
        return (Join-Path $destDir "${seq}-${Label}.${Extension}")
    }
    return (Join-Path $destDir "${RequestId}.${Extension}")
}

$errorStatuses = @('invalidState', 'stateError', 'stateMismatch', 'abilityProbeFailed', 'roomError', 'combatError', 'progressError', 'inputRouteError', 'rpcError')
$okStatuses = @('arrived', 'listed', 'captured', 'loaded', 'saved', 'quitting', 'skippedOpening', 'stateVerified', 'catalog', 'inventory', 'abilityProbePassed', 'roomAccepted', 'roomJoin', 'roomHud', 'roomPose', 'roomProjectiles', 'combatInventory', 'combatAttack', 'combatApproach', 'progressProbe', 'returningToTitle', 'testStatus', 'inputRoute', 'sessionReset')

function Complete-Quit([string]$Status, [string]$RequestId) {
    if ($Status -ne 'quitting') { throw "Unexpected quit acknowledgement '$Status'. Log: $log" }
    if (!$process.WaitForExit(15000)) { throw "Profile did not exit after the quit command. Log: $log" }
    $exitCode = $process.ExitCode
    $manifest | Add-Member -NotePropertyName exitCode -NotePropertyValue $exitCode -Force
    $manifest | Add-Member -NotePropertyName exitedUtc -NotePropertyValue ([DateTime]::UtcNow.ToString('o')) -Force
    $manifestPath = Join-Path $run.FullName 'run.json'
    $manifestTemp = Join-Path $run.FullName "run.$RequestId.tmp"
    try {
        [IO.File]::WriteAllText($manifestTemp, ($manifest | ConvertTo-Json))
        [IO.File]::Replace($manifestTemp, $manifestPath, [NullString]::Value)
    } finally {
        if (Test-Path -LiteralPath $manifestTemp) { Remove-Item -LiteralPath $manifestTemp }
    }
    Copy-Item -LiteralPath $log -Destination (Join-Path $run.FullName 'BepInEx.log') -Force
    if ($exitCode -ne 0) { throw "Profile exited with code $exitCode. Logs: $($run.FullName)" }
}

$requestId = [guid]::NewGuid().ToString('N')

# Fast path: Loopback HTTP JSON-RPC (no file writes, no LogOutput.log scans, sub-5ms round-trip).
if ($rpcPort -gt 0) {
    $rpcMethod = if ($Screenshot -and $manifest.silent) { 'screenshot' } else { 'legacy' }
    $rpcParams = if ($rpcMethod -eq 'screenshot') {
        @{ returnBinary = $true }
    } else {
        $p = [ordered]@{
            target = $target
            argument = [string]$commandArgument
            fromScene = [string]$FromScene
            slot = [int]$Slot
        }
        if ($null -ne $payload) { $p.payload = $payload }
        $p
    }
    $bodyJson = ([ordered]@{
        id = $requestId
        method = $rpcMethod
        params = $rpcParams
        timeoutMs = ($Timeout * 1000)
    } | ConvertTo-Json -Depth 10 -Compress)

    $httpRequest = [System.Net.HttpWebRequest]::Create("http://127.0.0.1:$rpcPort/rpc")
    $httpRequest.Method = 'POST'
    $httpRequest.ContentType = 'application/json; charset=utf-8'
    $httpRequest.Timeout = ($Timeout + 5) * 1000
    $httpRequest.ReadWriteTimeout = ($Timeout + 5) * 1000
    $httpRequest.Headers.Add('X-SilkConnect-Run', $runToken)
    $bodyBytes = [Text.Encoding]::UTF8.GetBytes($bodyJson)
    $httpRequest.ContentLength = $bodyBytes.Length
    $reqStream = $httpRequest.GetRequestStream()
    try { $reqStream.Write($bodyBytes, 0, $bodyBytes.Length) } finally { $reqStream.Dispose() }

    $httpResponse = $null
    try {
        try {
            $httpResponse = [System.Net.HttpWebResponse]$httpRequest.GetResponse()
        } catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $httpResponse = [System.Net.HttpWebResponse]$_.Exception.Response
            } else {
                $process.Refresh()
                if ($process.HasExited) {
                    throw "Game closed ($($process.ExitCode)) without acknowledging request $requestId. Log: $log"
                }
                throw "RPC transport error for '$target' on 127.0.0.1:${rpcPort}: $($_.Exception.Message). Log: $log"
            }
        }

        $contentType = $httpResponse.ContentType
        if ($contentType -like 'image/png*') {
            $status = $httpResponse.Headers['X-SilkConnect-Status']
            $capturePath = Get-EvidencePath $requestId 'png'
            $respStream = $httpResponse.GetResponseStream()
            $fileStream = [IO.File]::Create($capturePath)
            try { $respStream.CopyTo($fileStream) } finally { $fileStream.Dispose(); $respStream.Dispose() }
            Write-Output $capturePath
            return
        }

        $reader = [IO.StreamReader]::new($httpResponse.GetResponseStream(), [Text.Encoding]::UTF8)
        try { $respText = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $envelope = $respText | ConvertFrom-Json
        $status = [string]$envelope.status
        $hasData = ($null -ne $envelope.PSObject.Properties['data']) -and ($null -ne $envelope.data)
        $replyLine = if ($envelope.PSObject.Properties['reply'] -and $envelope.reply) { [string]$envelope.reply } else { $status }

        if ($status -eq 'captured') {
            $capture = Join-Path $loader "screenshots\$requestId.png"
            $captureDest = Get-EvidencePath $requestId 'png'
            Move-Item -LiteralPath $capture -Destination $captureDest -Force
            Write-Output $captureDest
            return
        }

        if ($hasData) {
            $detailJson = $envelope.data | ConvertTo-Json -Depth 12
            if ($status -in $errorStatuses) {
                $savedPath = Get-EvidencePath $requestId 'json'
                [IO.File]::WriteAllText($savedPath, $detailJson, [Text.UTF8Encoding]::new($false))
                throw "Debug command '$target' returned '$status'. Evidence: $savedPath. $detailJson"
            }
            if ($NoArchive) {
                Write-Output ($envelope.data | ConvertTo-Json -Depth 12 -Compress)
            } else {
                $savedPath = Get-EvidencePath $requestId 'json'
                [IO.File]::WriteAllText($savedPath, $detailJson, [Text.UTF8Encoding]::new($false))
                Write-Output $savedPath
            }
        } else {
            if ($status -notin $okStatuses) {
                throw "Debug command returned '$status'. Log: $log"
            }
            Write-Output $replyLine
        }

        if ($status -notin $okStatuses) {
            throw "Debug command returned '$status'. Log: $log"
        }
        if ($Quit) { Complete-Quit $status $requestId }
        return
    } finally {
        if ($httpResponse) { $httpResponse.Dispose() }
    }
}

# Fallback path: local file transport (kept for compatibility with non-RPC runs).
$commandLease = [IO.File]::Open((Join-Path $profileRoot 'command.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $destination = Join-Path $loader 'SilkConnect.warp.request'
    $temp = Join-Path $loader "SilkConnect.warp.$requestId.tmp"
    $fields = @($runToken, $requestId, $target, [string]$commandArgument, [string]$FromScene, [string]$Slot)
    try {
        if ($null -ne $payload) { $fields += $payload }
        [IO.File]::WriteAllLines($temp, [string[]]$fields)
        [IO.File]::Move($temp, $destination)
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }

    $replyPath = Join-Path $loader "debug-replies\$requestId.reply"
    $deadline = [DateTime]::UtcNow.AddSeconds($Timeout)
    do {
        if ([IO.File]::Exists($replyPath)) {
            $reply = Get-Content -LiteralPath $replyPath -Raw -Encoding UTF8
            Remove-Item -LiteralPath $replyPath
            if ($reply -notmatch "^\[probe\] event=warp\.result run=$runToken .+ request=$requestId status=(\w+)(?: |$)") {
                throw "Invalid reply for $requestId. Log: $log"
            }
            $status = $Matches[1]
            if ($status -eq 'captured') {
                $capture = Join-Path $loader "screenshots\$requestId.png"
                $captureDest = Get-EvidencePath $requestId 'png'
                Move-Item -LiteralPath $capture -Destination $captureDest -Force
                Write-Output $captureDest
            } else {
                $details = Join-Path $loader "debug-replies\$requestId.json"
                if (Test-Path -LiteralPath $details -PathType Leaf) {
                    $detail = Get-Content -LiteralPath $details -Raw -Encoding UTF8
                    if ($status -in $errorStatuses) {
                        $savedPath = Get-EvidencePath $requestId 'json'
                        Move-Item -LiteralPath $details -Destination $savedPath -Force
                        throw "Debug command '$target' returned '$status'. Evidence: $savedPath. $detail"
                    }
                    if ($NoArchive) {
                        Remove-Item -LiteralPath $details -Force
                        Write-Output $detail
                    } else {
                        $savedPath = Get-EvidencePath $requestId 'json'
                        Move-Item -LiteralPath $details -Destination $savedPath -Force
                        Write-Output $savedPath
                    }
                } else { Write-Output $reply }
            }
            if ($status -notin $okStatuses) { throw "Debug command returned '$status'. Log: $log" }
            if ($Quit) { Complete-Quit $status $requestId }
            return
        }
        $process.Refresh()
        if ($process.HasExited -and ![IO.File]::Exists($replyPath)) {
            throw "Game closed ($($process.ExitCode)) without acknowledging request $requestId. Log: $log"
        }
        Start-Sleep -Milliseconds $ReplyPollMilliseconds
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "No reply for $requestId within ${Timeout}s. Log: $log"
} finally {
    $commandLease.Dispose()
}
