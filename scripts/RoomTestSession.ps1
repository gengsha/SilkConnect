# Dot-sourced by room scenarios. The caller owns the lifecycle of reused clients.
Add-Type -AssemblyName System.Net.Http

function Get-RoomTestPluginHash {
    $plugin = Join-Path $PSScriptRoot '../src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll'
    return (Get-FileHash -LiteralPath $plugin).Hash
}

function Get-RoomTestHarnessHash {
    $harness = Join-Path $PSScriptRoot '../src/SilkConnect.TestHarness/bin/Release/netstandard2.1/SilkConnect.TestHarness.dll'
    return (Get-FileHash -LiteralPath $harness).Hash
}

function Get-FreeUdpPort {
    $socket = [System.Net.Sockets.Socket]::new(
        [System.Net.Sockets.AddressFamily]::InterNetwork,
        [System.Net.Sockets.SocketType]::Dgram,
        [System.Net.Sockets.ProtocolType]::Udp
    )
    try {
        $socket.Bind([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, 0))
        return ([System.Net.IPEndPoint]$socket.LocalEndPoint).Port
    } finally {
        $socket.Dispose()
    }
}

function Get-RoomTestRun([string]$Profile, [string]$PluginSha256, [string]$HarnessSha256 = $null, [bool]$AllowAudio = $false) {
    if ($Profile -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$') { throw "Invalid test profile '$Profile'." }
    $root = Join-Path $PSScriptRoot "../artifacts/profiles/$Profile"
    $run = Get-ChildItem -LiteralPath (Join-Path $root 'runs') -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } |
        Sort-Object Name | Select-Object -Last 1
    if (!$run) { throw "No launch recorded for '$Profile'." }
    $file = Join-Path $run.FullName 'run.json'
    $data = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
    $target = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') | ConvertFrom-Json
    if ($data.gameVersion -cne $target.gameVersion -or [string]$data.steamBuild -cne $target.steamBuild -or
        $data.gameAssemblySha256 -cne $target.expectedHashes.'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') {
        throw "Expected a room-test profile on $($target.gameVersion) / Steam build $($target.steamBuild). See $file"
    }
    $identity = Get-Content -Raw -LiteralPath (Join-Path $root 'profile.json') | ConvertFrom-Json
    if ($identity.company -cnotmatch '^SC[0-9a-f]{9}$') { throw "Invalid test identity for '$Profile'." }
    $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow/$($identity.company)/Hollow Knight Silksong"
    $runtimeRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\test-runtime'))
    if ($data.runtimeSlot -notin @('Host', 'Guest', 'ThirdClient')) { throw "Profile '$Profile' has no recognized fixed runtime slot." }
    $game = [IO.Path]::GetFullPath((Join-Path $runtimeRoot ([string]$data.runtimeSlot)))
    $gameLink = Get-Item -LiteralPath (Join-Path $root 'game') -Force
    if (!($gameLink.Attributes -band [IO.FileAttributes]::ReparsePoint) -or @($gameLink.Target).Count -ne 1 -or
        [IO.Path]::GetFullPath([string]$gameLink.Target) -ine $game -or
        !(Test-Path -LiteralPath (Join-Path $game '.silkconnect-test-slot') -PathType Leaf)) {
        throw "Profile '$Profile' game link does not match its fixed runtime slot."
    }
    $exe = Join-Path $game 'Hollow Knight Silksong.exe'
    $process = Get-Process -Id $data.pid -ErrorAction SilentlyContinue
    $harnessMismatch = $HarnessSha256 -and ($data.PSObject.Properties['testHarnessSha256']) -and ($data.testHarnessSha256 -ne $HarnessSha256)
    $windowVisibleRecorded = ($data.PSObject.Properties['windowVisibleAtStartup'] -and [bool]$data.windowVisibleAtStartup)
    if ($data.profile -ne $Profile -or $data.storage -ne $storage -or !$data.storageVerified -or
        !$data.roomTest -or !$data.warpEnabled -or !$windowVisibleRecorded -or
        (!$data.audioMutedAtStartup -and !($AllowAudio -and $data.roomTestAudio)) -or $data.exitedUtc -or !$process -or $process.Path -ne $exe -or
        $process.MainWindowHandle -eq [IntPtr]::Zero -or $data.pluginSha256 -ne $PluginSha256 -or $harnessMismatch) {
        throw "Expected a running visible room-test profile with the selected Release build and audio policy. See $file"
    }
    return [pscustomobject]@{ File = $file; Data = $data }
}

function Invoke-RoomRpc($RunData, [string]$Method, [hashtable]$Params = @{}, [int]$TimeoutSeconds = 30) {
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    try {
        $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds + 5)
        $body = ([ordered]@{
            id = [guid]::NewGuid().ToString('N')
            method = $Method
            params = $Params
            timeoutMs = ($TimeoutSeconds * 1000)
        } | ConvertTo-Json -Depth 12 -Compress)
        $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "http://127.0.0.1:$($RunData.rpcPort)/rpc")
        [void]$req.Headers.TryAddWithoutValidation('X-SilkConnect-Run', [string]$RunData.run)
        $req.Content = [System.Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
        $resp = $client.SendAsync($req).GetAwaiter().GetResult()
        $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $envelope = $text | ConvertFrom-Json
        if (!$envelope.ok) {
            throw "RPC '$Method' on '$($RunData.profile)' returned '$($envelope.status)': $text"
        }
        return $envelope
    } finally {
        $client.Dispose()
    }
}

function Invoke-RoomRpcParallel([object[]]$Specs) {
    # Each spec: @{ RunData = $run.Data; Method = '...'; Params = @{...}; TimeoutSeconds = 30 }
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    try {
        $maxTimeout = 30
        foreach ($s in $Specs) {
            if ($s.TimeoutSeconds -and $s.TimeoutSeconds -gt $maxTimeout) { $maxTimeout = $s.TimeoutSeconds }
        }
        $client.Timeout = [TimeSpan]::FromSeconds($maxTimeout + 10)
        $tasks = @()
        foreach ($s in $Specs) {
            $tSec = if ($s.TimeoutSeconds) { [int]$s.TimeoutSeconds } else { 30 }
            $body = ([ordered]@{
                id = [guid]::NewGuid().ToString('N')
                method = $s.Method
                params = if ($s.Params) { $s.Params } else { @{} }
                timeoutMs = ($tSec * 1000)
            } | ConvertTo-Json -Depth 12 -Compress)
            $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "http://127.0.0.1:$($s.RunData.rpcPort)/rpc")
            [void]$req.Headers.TryAddWithoutValidation('X-SilkConnect-Run', [string]$s.RunData.run)
            $req.Content = [System.Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
            $tasks += [pscustomobject]@{ Profile = $s.RunData.profile; Method = $s.Method; Task = $client.SendAsync($req) }
        }
        [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]($tasks | ForEach-Object { $_.Task }))
        $results = @()
        $errors = @()
        foreach ($item in $tasks) {
            $resp = $item.Task.GetAwaiter().GetResult()
            $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $env = $text | ConvertFrom-Json
            if (!$env.ok) {
                $errors += "$($item.Profile) ($($item.Method)): $($env.status) $text"
            }
            $results += $env
        }
        if ($errors.Count -gt 0) { throw ($errors -join ' | ') }
        return $results
    } finally {
        $client.Dispose()
    }
}

function Get-RoomTestStatus([string]$Profile) {
    $json = & (Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1') -Profile $Profile -TestStatus -NoArchive
    return ($json | ConvertFrom-Json)
}

function Wait-RoomTestStatus([string]$Profile, [scriptblock]$Accept, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $status = Get-RoomTestStatus $Profile
        if (& $Accept $status) { return $status }
        Start-Sleep -Milliseconds 75
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "$Description failed for '$Profile'. Last state $($status | ConvertTo-Json -Compress)"
}

function Initialize-RoomTestCase([string[]]$Profiles, [string[]]$Fixtures, [int]$Port, [string]$Case,
    $FixtureState, [bool]$Reuse, [Collections.Generic.List[string]]$Started, [bool]$AllowAudio = $false,
    [int[]]$JoinPorts = @($Port, $Port), [bool]$BossRanking = $false, [bool]$SkipBuild = $false, [bool]$SequentialJoin = $false,
    [Nullable[bool]]$HostTrustGuestProgress = $null) {
    if ($Profiles.Count -ne 2 -or $Fixtures.Count -ne 2) { throw 'Room tests require exactly two profiles and two fixture saves.' }
    if ($JoinPorts.Count -ne 2 -or @($JoinPorts | Where-Object { $_ -lt 1 -or $_ -gt 65535 }).Count) {
        throw 'Expected one valid loopback UDP join port for each participant.'
    }
    $debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
    if (!$Reuse -and !$SkipBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | ForEach-Object { Write-Host $_ } }
    $hash = Get-RoomTestPluginHash
    $harnessHash = Get-RoomTestHarnessHash
    $runs = @(for ($profileIndex = 0; $profileIndex -lt $Profiles.Count; $profileIndex++) {
        $profile = $Profiles[$profileIndex]
        $runtimeSlot = @('Host', 'Guest')[$profileIndex]
        if (!$Reuse) {
            $trustArgs = @{}
            if ($profileIndex -eq 0 -and $null -ne $HostTrustGuestProgress) {
                $trustArgs.TrustGuestProgress = [bool]$HostTrustGuestProgress
            }
            & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $profile -RuntimeSlot $runtimeSlot -RoomTest -DebugMod -Configuration Release `
                -RoomTestAudio:$AllowAudio -BossRanking:$BossRanking -PrebuiltPluginSha256 $hash -PrebuiltHarnessSha256 $harnessHash @trustArgs | ForEach-Object { Write-Host $_ }
            $Started.Add($profile)
        }
        $run = Get-RoomTestRun $profile $hash $harnessHash $AllowAudio
        if ($profileIndex -eq 0 -and $null -ne $HostTrustGuestProgress -and $run.Data.trustGuestProgress -ne $HostTrustGuestProgress) {
            throw "Expected host TrustGuestProgress = $HostTrustGuestProgress. See $($run.File)."
        }
        if ($run.Data.runtimeSlot -cne $runtimeSlot) {
            throw "Profile '$profile' is bound to runtime slot '$($run.Data.runtimeSlot)', expected '$runtimeSlot'."
        }
        $run
    })
    if ($runs[0].Data.storage -eq $runs[1].Data.storage -or $runs[0].Data.pid -eq $runs[1].Data.pid) {
        throw 'The room test requires separate processes and save directories.'
    }

    $useParallelRpc = ($runs[0].Data.PSObject.Properties['rpcPort'] -and $runs[0].Data.rpcPort -and
                       $runs[1].Data.PSObject.Properties['rpcPort'] -and $runs[1].Data.rpcPort)

    $stateFiles = @()
    $caseDirs = @()
    $logOffsets = @{}
    $startedUtc = [DateTime]::UtcNow.ToString('o')

    if ($useParallelRpc) {
        # Disconnect guest cleanly before stopping host server so SSMP does not log a mid-disconnect stop error.
        $null = Invoke-RoomRpc $runs[1].Data 'session.reset' @{} 20
        $null = Invoke-RoomRpc $runs[1].Data 'wait.until' @{ timeoutMs = 10000; connected = $false; roomReady = $false } 15
        $null = Invoke-RoomRpc $runs[0].Data 'session.reset' @{} 20
        $atTitles = Invoke-RoomRpcParallel @(
            @{ RunData = $runs[0].Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; menuReady = $true; scene = 'Menu_Title'; connected = $false; roomReady = $false; hosting = $false }; TimeoutSeconds = 25 },
            @{ RunData = $runs[1].Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; menuReady = $true; scene = 'Menu_Title'; connected = $false; roomReady = $false; hosting = $false }; TimeoutSeconds = 25 }
        )
        $statePayloadBase64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($FixtureState | ConvertTo-Json -Depth 12)))
        for ($side = 0; $side -lt 2; $side++) {
            $slot = $side + 1
            $runDir = Split-Path -Parent $runs[$side].File
            $caseId = '{0}-{1}-{2}' -f $Case, $Port, [guid]::NewGuid().ToString('N').Substring(0, 8)
            $caseDir = Join-Path $runDir $caseId
            [void](New-Item -ItemType Directory -Path $caseDir)
            $caseDirs += $caseDir
            $storage = $runs[$side].Data.storage
            $saveDir = Join-Path $storage 'default'
            foreach ($path in @((Split-Path -Parent $storage), $storage, $saveDir)) {
                if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "Refusing to seed a linked save directory '$path'."
                }
            }
            [void](New-Item -ItemType Directory -Path $saveDir -Force)
            $save = Join-Path $saveDir "user$slot.dat"
            $staged = Join-Path $saveDir "$caseId.dat.tmp"
            try {
                Copy-Item -LiteralPath $Fixtures[$side] -Destination $staged
                if (Test-Path -LiteralPath $save) {
                    if ((Get-Item -LiteralPath $save -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to replace linked save '$save'." }
                    Copy-Item -LiteralPath $save -Destination (Join-Path $caseDir 'before-test.dat')
                    [IO.File]::Replace($staged, $save, [NullString]::Value)
                } else { [IO.File]::Move($staged, $save) }
            } finally {
                if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
            }
            $stateFile = Join-Path $caseDir 'state.json'
            $FixtureState | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $stateFile -Encoding UTF8
            $stateFiles += $stateFile
            $log = $runs[$side].Data.liveBepInExLog
            $logOffsets[$log] = @(Get-Content -LiteralPath $log).Count
            $visitVal = $atTitles[$side].data.snapshot.visit
            Write-Host "Case $Case PID $($runs[$side].Data.pid) started at title visit $visitVal. Log after line $($logOffsets[$log]). Evidence $caseDir"
        }

        # Load both saves in parallel, then apply state in parallel.
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $runs[0].Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 35 },
            @{ RunData = $runs[1].Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 35 }
        )
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $runs[0].Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 1; payload = $statePayloadBase64 }; TimeoutSeconds = 30 },
            @{ RunData = $runs[1].Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 2; payload = $statePayloadBase64 }; TimeoutSeconds = 30 }
        )
        $null = Invoke-RoomRpc $runs[0].Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
        if ($SequentialJoin) {
            for ($side = 0; $side -lt 2; $side++) {
                $null = Invoke-RoomRpc $runs[$side].Data 'legacy' @{ target = '@room-join'; argument = [string]$JoinPorts[$side] } 20
                $null = Invoke-RoomRpc $runs[$side].Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
            }
        } else {
            $null = Invoke-RoomRpcParallel @(
                @{ RunData = $runs[0].Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$JoinPorts[0] }; TimeoutSeconds = 20 },
                @{ RunData = $runs[1].Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$JoinPorts[1] }; TimeoutSeconds = 20 }
            )
            $null = Invoke-RoomRpcParallel @(
                @{ RunData = $runs[0].Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
                @{ RunData = $runs[1].Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
            )
        }
    } else {
        # Fallback sequential path if RPC is unavailable.
        $statuses = @($Profiles | ForEach-Object { Get-RoomTestStatus $_ })
        foreach ($side in 1,0) {
            if ($statuses[$side].connected) { & $debug -Profile $Profiles[$side] -RoomAction Leave | ForEach-Object { Write-Host $_ } }
        }
        foreach ($side in 1,0) {
            if ($statuses[$side].hosting) { & $debug -Profile $Profiles[$side] -RoomAction Stop | ForEach-Object { Write-Host $_ } }
        }
        for ($side = 0; $side -lt 2; $side++) {
            $profile = $Profiles[$side]
            $status = Wait-RoomTestStatus $profile { param($s) !$s.connected -and !$s.roomReady -and !$s.hosting } 'Room shutdown'
            if (!$status.menuReady) {
                if (!$status.ready -or !$status.slot) { throw "Cannot leave the current state of '$profile' safely. $($status | ConvertTo-Json -Compress)" }
                & $debug -Profile $profile -Slot $status.slot -ProgressProbe Return-Title | ForEach-Object { Write-Host $_ }
            }
            $atTitle = Wait-RoomTestStatus $profile { param($s) $s.menuReady -and $s.scene -eq 'Menu_Title' } 'Native title transition'
            $slot = $side + 1
            $runDir = Split-Path -Parent $runs[$side].File
            $caseId = '{0}-{1}-{2}' -f $Case, $Port, [guid]::NewGuid().ToString('N').Substring(0, 8)
            $caseDir = Join-Path $runDir $caseId
            [void](New-Item -ItemType Directory -Path $caseDir)
            $caseDirs += $caseDir
            $storage = $runs[$side].Data.storage
            $saveDir = Join-Path $storage 'default'
            [void](New-Item -ItemType Directory -Path $saveDir -Force)
            $save = Join-Path $saveDir "user$slot.dat"
            Copy-Item -LiteralPath $Fixtures[$side] -Destination $save -Force
            $stateFile = Join-Path $caseDir 'state.json'
            $FixtureState | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $stateFile -Encoding UTF8
            $stateFiles += $stateFile
            $log = $runs[$side].Data.liveBepInExLog
            $logOffsets[$log] = @(Get-Content -LiteralPath $log).Count
            Write-Host "Case $Case PID $($runs[$side].Data.pid) started at title visit $($atTitle.visit). Log after line $($logOffsets[$log]). Evidence $caseDir"
            & $debug -Profile $profile -Slot $slot -Load | ForEach-Object { Write-Host $_ }
            & $debug -Profile $profile -Slot $slot -StateFile $stateFile | ForEach-Object { Write-Host $_ }
        }
        & $debug -Profile $Profiles[0] -RoomAction Host -RoomArgument $Port | ForEach-Object { Write-Host $_ }
        for ($side = 0; $side -lt 2; $side++) {
            $profile = $Profiles[$side]
            & $debug -Profile $profile -RoomAction Join -RoomArgument $JoinPorts[$side] | ForEach-Object { Write-Host $_ }
            $null = Wait-RoomTestStatus $profile { param($s) $s.connected -and $s.roomReady } 'Room connection'
        }
    }

    return [pscustomobject]@{
        Runs = $runs
        StateFiles = $stateFiles
        CaseDirs = $caseDirs
        LogOffsets = $logOffsets
        StartedUtc = $startedUtc
    }
}

function Select-RoomTestLog([string]$LiteralPath, [string]$Pattern) {
    Select-String -LiteralPath $LiteralPath -Pattern $Pattern |
        Where-Object LineNumber -GT $roomCase.LogOffsets[$LiteralPath]
}

function Wait-RoomEncounterAuthority([string]$Log, [int]$Count) {
    $pattern = '\[encounter\] authority player=(\d+) connection=(\d+) visit=(\d+) epoch=(\d+) attempt=(\d+)(?: encounter=(\d+))?$'
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $entries = @(Select-RoomTestLog -LiteralPath $Log -Pattern $pattern)
        if ($entries.Count -ge $Count) { break }
        Start-Sleep -Milliseconds 60
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($entries.Count -ne $Count) { throw "Expected $Count encounter authority admission(s), saw $($entries.Count). See $Log" }
    $entry = $entries[-1]
    $values = $entry.Matches[0].Groups
    return [pscustomobject]@{
        Player = [uint16]$values[1].Value; Connection = [uint64]$values[2].Value; Visit = [int64]$values[3].Value
        Epoch = [uint64]$values[4].Value; Attempt = [uint64]$values[5].Value
        Encounter = [uint16]$values[6].Value
        Line = $entry.Line; LineNumber = $entry.LineNumber
    }
}

function Get-RoomSceneVisit([string]$Log, [string]$Scene, [int]$Slot, [int]$BeforeLine = [int]::MaxValue) {
    $pattern = "\[room\] server\.visit player=(\d+) generation=(\d+) rev=\d+ visit=(\d+) slot=$Slot scene=$([regex]::Escape($Scene))$"
    $entry = Select-RoomTestLog -LiteralPath $Log -Pattern $pattern |
        Where-Object LineNumber -LT $BeforeLine | Select-Object -Last 1
    if (!$entry) { throw "Missing the accepted $Scene visit for slot $Slot before log line $BeforeLine. See $Log" }
    $values = $entry.Matches[0].Groups
    return "player=$($values[1].Value) connection=$($values[2].Value) visit=$($values[3].Value)"
}

function Assert-RoomEncounterOwner($Admission, [string]$Log, [string]$Scene, [int]$Slot) {
    $expected = Get-RoomSceneVisit $Log $Scene $Slot $Admission.LineNumber
    $actual = "player=$($Admission.Player) connection=$($Admission.Connection) visit=$($Admission.Visit)"
    if ($actual -ne $expected -or !$Admission.Epoch -or !$Admission.Attempt) {
        throw "Expected encounter authority for slot $Slot ($expected). Observed $($Admission.Line). See $Log"
    }
}

function Export-RoomFailureBundle([object[]]$Runs, [string]$OutDir, [string]$CaseName, [string]$FailureMessage,
    [DateTime]$SinceUtc, [hashtable]$LogOffsets = @{}) {
    [void](New-Item -ItemType Directory -Path $OutDir -Force)
    $timeline = [Collections.Generic.List[object]]::new()
    $exceptions = @()
    $upstreamNoise = @()
    $liveSnapshots = [ordered]@{}
    $screenshots = [ordered]@{}
    $anyProcessDead = $false

    $sideNames = @('host', 'guest')
    for ($side = 0; $side -lt $Runs.Count; $side++) {
        $data = $Runs[$side].Data
        $sideName = if ($side -lt $sideNames.Count) { $sideNames[$side] } else { "client$side" }
        $proc = Get-Process -Id $data.pid -ErrorAction SilentlyContinue
        if (!$proc -or $proc.HasExited) { $anyProcessDead = $true }

        # Collect structured JSONL events emitted during the case window.
        if ($data.PSObject.Properties['eventLog'] -and $data.eventLog -and (Test-Path -LiteralPath $data.eventLog -PathType Leaf)) {
            $sinceUtcNorm = $SinceUtc.ToUniversalTime()
            try {
                $reader = [IO.File]::Open($data.eventLog, 'Open', 'Read', 'ReadWrite')
                $sr = [IO.StreamReader]::new($reader, [Text.Encoding]::UTF8)
                try {
                    while ($null -ne ($line = $sr.ReadLine())) {
                        if ([string]::IsNullOrWhiteSpace($line)) { continue }
                        try {
                            $obj = $line | ConvertFrom-Json
                            $evUtc = if ($obj.ts -is [DateTime]) { $obj.ts.ToUniversalTime() }
                                else { [DateTime]::Parse([string]$obj.ts, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AdjustToUniversal) }
                            if ($evUtc -ge $sinceUtcNorm) {
                                $timeline.Add([ordered]@{
                                    ts = $evUtc.ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
                                    t = $obj.t; side = $sideName; profile = $data.profile
                                    source = $obj.source; event = $obj.event; visit = $obj.visit
                                    scene = $obj.scene; slot = $obj.slot; message = $obj.message
                                })
                            }
                        } catch { }
                    }
                } finally { $sr.Dispose(); $reader.Dispose() }
            } catch { }
        }

        # Scan BepInEx.log & Player.log for exceptions/errors, separating known benign upstream SSMP 0.3.1 shutdown noise.
        $upstreamPattern = 'DtlsClient\.SocketReceiveLoop|There is no client update packet handler registered for ID: PlayerConnect|NetServer is not started, cannot send data|invoking PlayerDisconnect event'
        $bepPath = if (Test-Path -LiteralPath $data.liveBepInExLog) { $data.liveBepInExLog } else { $data.archivedBepInExLog }
        $minLine = if ($LogOffsets.ContainsKey($data.liveBepInExLog)) { [int]$LogOffsets[$data.liveBepInExLog] } else { 0 }
        if ($bepPath -and (Test-Path -LiteralPath $bepPath)) {
            $hits = @(Select-String -LiteralPath $bepPath -Pattern '(Exception:|\[Error\s*:|NullReferenceException|MissingMethodException|HarmonyException)' -ErrorAction SilentlyContinue |
                Where-Object { $_.LineNumber -gt $minLine -and $_.Line -notmatch 'Unable to start Unity log writer|Client is not connected to a server' } |
                Select-Object -Last 20)
            foreach ($h in $hits) {
                $entry = [ordered]@{ side = $sideName; log = 'BepInEx'; line = $h.LineNumber; text = $h.Line }
                if ($h.Line -match $upstreamPattern) { $upstreamNoise += $entry }
                else { $exceptions += $entry }
            }
        }
        if ($data.unityLog -and (Test-Path -LiteralPath $data.unityLog)) {
            $minUnityLine = if ($LogOffsets.ContainsKey($data.unityLog)) { [int]$LogOffsets[$data.unityLog] } else { 0 }
            $unityLines = @(Get-Content -LiteralPath $data.unityLog -ErrorAction SilentlyContinue)
            for ($li = $minUnityLine; $li -lt $unityLines.Count; $li++) {
                $uLine = $unityLines[$li]
                if ($uLine -match '(NullReferenceException|MissingMethodException|InvalidOperationException|ArgumentException|Unhandled Exception|Crash!!!)') {
                    $nextLine = if ($li + 1 -lt $unityLines.Count) { $unityLines[$li + 1] } else { '' }
                    $entry = [ordered]@{ side = $sideName; log = 'Player.log'; line = ($li + 1); text = $uLine; nextLine = $nextLine.Trim() }
                    if (($uLine + ' ' + $nextLine) -match $upstreamPattern) { $upstreamNoise += $entry }
                    else { $exceptions += $entry }
                }
            }
        }

        # Best-effort live snapshot + screenshot if client is still alive with RPC.
        if ($proc -and !$proc.HasExited -and $data.PSObject.Properties['rpcPort'] -and $data.rpcPort) {
            try {
                $q = Invoke-RoomRpc $data 'scene.query' @{ components = @('BattleScene', 'HealthManager') ; limit = 25 } 8
                $liveSnapshots[$sideName] = $q.data
            } catch {
                $liveSnapshots[$sideName] = [ordered]@{ error = $_.Exception.Message }
            }
            try {
                $shotPath = Join-Path $OutDir "failure-$sideName.png"
                $null = & (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $data.profile -Method 'screenshot' `
                    -Params @{ returnBinary = $true } -SaveBinaryPath $shotPath -Timeout 8
                if (Test-Path -LiteralPath $shotPath) { $screenshots[$sideName] = $shotPath }
            } catch { }
        }
    }

    $sortedTimeline = @($timeline | Sort-Object { $_.ts })
    $mergedPath = Join-Path $OutDir 'merged-timeline.jsonl'
    if ($sortedTimeline.Count -gt 0) {
        $lines = $sortedTimeline | ForEach-Object { $_ | ConvertTo-Json -Compress -Depth 6 }
        [IO.File]::WriteAllLines($mergedPath, [string[]]$lines, [Text.UTF8Encoding]::new($false))
    }

    $failureKind = if ($anyProcessDead -or $FailureMessage -match 'exited early|Game closed|is not running') { 'process_crash' }
        elseif ($exceptions.Count -gt 0) { 'game_exception' }
        elseif ($FailureMessage -match 'timeout|timed out|did not settle|waitTimeout|No reply') { 'timeout' }
        elseif ($FailureMessage -match 'Unknown enemy path|combatError|inputRouteError|stateError|invalidState|RPC ') { 'harness_error' }
        else { 'assertion_failed' }

    $tail = if ($sortedTimeline.Count -gt 30) { @($sortedTimeline | Select-Object -Last 30) } else { $sortedTimeline }
    $bundle = [ordered]@{
        case = $CaseName
        capturedUtc = [DateTime]::UtcNow.ToString('o')
        failureKind = $failureKind
        message = $FailureMessage
        exceptionCount = $exceptions.Count
        exceptions = $exceptions
        upstreamNoiseCount = $upstreamNoise.Count
        upstreamNoise = $upstreamNoise
        mergedTimeline = if (Test-Path -LiteralPath $mergedPath) { $mergedPath } else { $null }
        timelineEventCount = $sortedTimeline.Count
        recentTimeline = $tail
        liveSnapshots = $liveSnapshots
        screenshots = $screenshots
    }
    $bundlePath = Join-Path $OutDir 'failure-bundle.json'
    [IO.File]::WriteAllText($bundlePath, ($bundle | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    return [pscustomobject]@{
        BundlePath = $bundlePath
        MergedTimelinePath = if (Test-Path -LiteralPath $mergedPath) { $mergedPath } else { $null }
        FailureKind = $failureKind
        ExceptionCount = $exceptions.Count
    }
}

function Stop-RoomTestClients([Collections.Generic.List[string]]$Profiles) {
    $debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
    $failures = @()
    for ($side = $Profiles.Count - 1; $side -ge 0; $side--) {
        $profile = $Profiles[$side]
        try { & $debug -Profile $profile -Quit | ForEach-Object { Write-Host $_ } }
        catch { $failures += "${profile}: $($_.Exception.Message)" }
    }
    if ($failures.Count) { throw "Room-test shutdown failed. $($failures -join ' | ')" }
}
