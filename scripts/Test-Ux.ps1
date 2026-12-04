[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'UX test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/ux/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if ($PluginPath) {
    $PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
    $pluginHash = (Get-FileHash -LiteralPath $PluginPath).Hash
} else {
    if (!$UsePrebuilt) {
        & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
    }
    $pluginHash = Get-RoomTestPluginHash
}
$harnessHash = Get-RoomTestHarnessHash

function Start-IsolatedWithCustomPlugin([string]$profile, [string]$customPlugin, [string]$expectedHash) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1 before using -PluginPath." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

    $installedPlugin = Join-Path $game 'BepInEx\plugins\SilkConnect.dll'
    Copy-Item -LiteralPath $customPlugin -Destination $installedPlugin -Force
    if ((Get-FileHash -LiteralPath $installedPlugin).Hash -ne $expectedHash) {
        throw "Custom plugin hash mismatch on '$profile'."
    }

    $bepinexLog = Join-Path $game 'BepInEx\LogOutput.log'
    if (Test-Path -LiteralPath $bepinexLog) {
        Move-Item -LiteralPath $bepinexLog -Destination (Join-Path $previousRun.FullName 'BepInEx.log') -Force
    }

    $run = Join-Path $runsRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    [void](New-Item -ItemType Directory -Path $run)
    $unityLog = Join-Path $run 'Player.log'
    $eventLog = Join-Path $run 'events.jsonl'
    $launchExe = Join-Path $game 'Hollow Knight Silksong.exe'
    $launchArgs = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`" --silkconnect-debug-warp --silkconnect-room-test -noaudio --silkconnect-silent"
    $proc = Start-Process -FilePath $launchExe -WorkingDirectory $game -WindowStyle Hidden -PassThru -ArgumentList $launchArgs

    $manifest = [ordered]@{
        profile = $profile
        warpEnabled = $true
        roomTest = $true
        silent = $true
        gameVersion = $prevManifest.gameVersion
        steamBuild = $prevManifest.steamBuild
        gameAssemblySha256 = $prevManifest.gameAssemblySha256
        pluginSha256 = $expectedHash
        testHarnessSha256 = $prevManifest.testHarnessSha256
        storage = $prevManifest.storage
        unityLog = $unityLog
        eventLog = $eventLog
        liveBepInExLog = $bepinexLog
        archivedBepInExLog = Join-Path $run 'BepInEx.log'
        pid = $proc.Id
        startedUtc = [DateTime]::UtcNow.ToString('o')
    }
    $runFile = Join-Path $run 'run.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        Start-Sleep -Milliseconds 150
        if ($proc.HasExited) { throw "Custom launch exited early ($($proc.ExitCode)). Logs: $run" }
        if (!(Test-Path -LiteralPath $bepinexLog)) { continue }
        $storageLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=probe\.storage .+ persistentPath="([^"]+)"' | Select-Object -First 1
        if (!$storageLine) { continue }
        if ($storageLine.Matches[0].Groups[1].Value.Replace('/', '\') -ne $manifest.storage) {
            throw "Storage isolation mismatch on $profile."
        }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.menuReady ' -Quiet)) { continue }
        $warpLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=warp\.enabled run=([0-9a-f]{32}) ' | Select-Object -Last 1
        $rpcLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=rpc\.ready .+ port=(\d+)' | Select-Object -Last 1
        if (!$warpLine -or !$rpcLine) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[room\] client\.ready' -Quiet)) { continue }
        $silentLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.silent .*muted=true' | Select-Object -First 1
        if (!$silentLine) { continue }
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { throw "Silent profile $profile has a visible window." }
        $manifest.run = $warpLine.Matches[0].Groups[1].Value
        $manifest.rpcPort = [int]$rpcLine.Matches[0].Groups[1].Value
        $manifest.windowHiddenAtStartup = $true
        $manifest.audioMutedAtStartup = $true
        $manifest.storageVerified = $true
        $manifest.readyUtc = [DateTime]::UtcNow.ToString('o')
        $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
        Write-Host "Profile $profile (PID $($proc.Id)) is running [custom plugin $expectedHash]."
        return [pscustomobject]@{ File = $runFile; Data = ($manifest | ConvertTo-Json | ConvertFrom-Json) }
    } while ([DateTime]::UtcNow -lt $deadline)
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "Timed out waiting for custom launch of $profile."
}

function Start-Isolated([string]$profile) {
    if ($PluginPath) {
        $run = Start-IsolatedWithCustomPlugin $profile $PluginPath $pluginHash
    } else {
        & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
            -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
        $run = Get-RoomTestRun $profile $pluginHash $harnessHash
    }
    $runs[$profile] = $run
    $logOffsets[$profile] = 0
    return $run
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    foreach ($p in @((Split-Path -Parent $storage), $storage, $saveDir)) {
        if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to seed a linked save directory '$p'."
        }
    }
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $dest = Join-Path $saveDir "user$slot.dat"
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $fixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) {
            [IO.File]::Replace($staged, $dest, [NullString]::Value)
        } else {
            [IO.File]::Move($staged, $dest)
        }
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }
}

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
}

function Send-Chat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
}

function Mark-LogOffset([string]$profile) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $logOffsets[$profile] = @(Get-Content -LiteralPath $logPath -Encoding UTF8).Count
}

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 30) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $offset = [int]$logOffsets[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    do {
        if (!(Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue)) {
            throw "$profile exited early while waiting for '$pattern'."
        }
        $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $pattern) {
                Write-Host "[$profile L$($i + 1)] $($lines[$i])"
                return $lines[$i]
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Stop-Isolated([string]$profile) {
    if (!$runs.ContainsKey($profile)) { return }
    try { $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@quit' } 15 }
    catch {
        $proc = Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue
        if ($proc) { Stop-Process -Id $proc.Id -Force }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (!(Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 200
    }
    [void]$runs.Remove($profile)
}

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) {
        throw "Assertion failed [$label]: expected '$expected', actual '$actual'."
    }
    Write-Host "  [PASS] $label = $actual"
}

function Assert-True([string]$label, [bool]$condition) {
    if (!$condition) { throw "Assertion failed [$label]." }
    Write-Host "  [PASS] $label"
}

$report = [ordered]@{
    status = 'failed'
    startedUtc = (Get-Date).ToUniversalTime().ToString('o')
    port = $Port
    pluginSha256 = $pluginHash
    harnessSha256 = $harnessHash
    hostProfile = $HostProfile
    guestProfile = $GuestProfile
    cases = [ordered]@{}
}

try {
    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile
    if ($hostRun.Data.storage -eq $guestRun.Data.storage) { throw 'Profiles must use isolated storage.' }

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 }
    )

    [void](Wait-LogLine $HostProfile '\[ux\] ready ')
    [void](Wait-LogLine $HostProfile '\[ux\] addon\.initialized')
    [void](Wait-LogLine $GuestProfile '\[ux\] ready ')
    [void](Wait-LogLine $GuestProfile '\[ux\] addon\.initialized')

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 }
    )

    Apply-State $HostProfile 1 @{ playerFlags = @{ bindCutscenePlayed = $true } }
    Apply-State $GuestProfile 2 @{ playerFlags = @{ bindCutscenePlayed = $true }; stats = @{ rosaries = 123 } }

    # Position Host in Tut_02 and cycle Guest through Tut_02 -> Tut_01/left1 so bindCutscenePlayed=true takes effect
    $hostStart = (Query-Scene $HostProfile @{ playerDataFields = @('health') }).scene
    $guestStart = (Query-Scene $GuestProfile @{ playerDataFields = @('health') }).scene
    if ($hostStart -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStart 'Tut_02' 'right1' }
    if ($guestStart -ceq 'Tut_01') {
        Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
        Warp-To $GuestProfile 2 'Tut_02' 'Tut_01' 'left1'
    } else {
        Warp-To $GuestProfile 2 $guestStart 'Tut_01' 'left1'
    }

    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )

    # =========================================================================
    # CASE 1: Localization (ZH/EN/JA) & Settings Panel + Online Host-Rule Lock
    # =========================================================================
    Write-Host "`n=== Case 1: Localization & Settings Panel (12 bound + Host-rule lock + Local live toggle) ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings open'
    $openLine = Wait-LogLine $GuestProfile '\[ux\] settings\.panel open=True locked=True bound=19'
    Assert-True 'Case1.all19SettingsBoundOnline' ($openLine -match 'bound=19')

    # While connected: host rules are locked, local settings remain live-editable
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set rescue.limit 5'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=rescue\.limit value=5 ok=False err=locked-while-connected')

    # Live language switch EN -> JA -> ZH via /scsettings lang
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scsettings lang en'
    [void](Wait-LogLine $GuestProfile '\[ux\] settings\.lang pref=En active=EN')
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set ux.offscreen true'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=ux\.offscreen value=true ok=True .*label=On lang=EN')

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scsettings lang ja'
    [void](Wait-LogLine $GuestProfile '\[ux\] settings\.lang pref=Ja active=JA')
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set ux.offscreen true'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=ux\.offscreen value=true ok=True .*label=オン lang=JA')

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scsettings lang zh'
    [void](Wait-LogLine $GuestProfile '\[ux\] settings\.lang pref=Zh active=ZH')

    # Local cross-plugin setting (org.silkconnect.room TeammateStatus) editable live while connected
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set room.teammateStatus true'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=room\.teammateStatus value=true ok=True')
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux settings set room.teammateStatus false'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.settingsSet id=room\.teammateStatus value=false ok=True')

    Send-Chat $GuestProfile '/scux settings close'
    [void](Wait-LogLine $GuestProfile '\[ux\] settings\.panel open=False')
    $report.cases.case1_localizationAndSettings = 'passed'

    # =========================================================================
    # CASE 2: Chat History (Up/Down + Draft) & Tab Completion + Ghost Preview
    # =========================================================================
    Write-Host "`n=== Case 2: Chat History & Command / Teammate Tab Completion ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat record hello world'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.chat action=record .*hist=1')
    Send-Chat $GuestProfile '/scux chat record /schud on'
    [void](Wait-LogLine $GuestProfile '\[ux\] probe\.chat action=record .*hist=2')

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat set my draft'
    [void](Wait-LogLine $GuestProfile "action=set input='my draft'")
    Send-Chat $GuestProfile '/scux chat up'
    [void](Wait-LogLine $GuestProfile "action=up input='/schud on'")
    Send-Chat $GuestProfile '/scux chat up'
    [void](Wait-LogLine $GuestProfile "action=up input='hello world'")
    Send-Chat $GuestProfile '/scux chat down'
    [void](Wait-LogLine $GuestProfile "action=down input='/schud on'")
    Send-Chat $GuestProfile '/scux chat down'
    [void](Wait-LogLine $GuestProfile "action=down input='my draft'")

    # Command ghost preview + Tab completion
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat set /scde'
    [void](Wait-LogLine $GuestProfile "action=set input='/scde' ghost='bug '")
    Send-Chat $GuestProfile '/scux chat tab'
    [void](Wait-LogLine $GuestProfile "action=tab input='/scdebug '")

    # /tp live online teammate completion + ghost preview
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat set /tp SilkH'
    [void](Wait-LogLine $GuestProfile "action=set input='/tp SilkH' ghost='ost'")
    Send-Chat $GuestProfile '/scux chat tab'
    [void](Wait-LogLine $GuestProfile "action=tab input='/tp SilkHost'")

    # Subcommand Tab cycling
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux chat set /schud o'
    [void](Wait-LogLine $GuestProfile "action=set input='/schud o' ghost='ff'")
    Send-Chat $GuestProfile '/scux chat tab'
    [void](Wait-LogLine $GuestProfile "action=tab input='/schud off'")
    Send-Chat $GuestProfile '/scux chat tab'
    [void](Wait-LogLine $GuestProfile "action=tab input='/schud on'")
    Send-Chat $GuestProfile '/scux chat set '
    $report.cases.case2_chatHistoryAndTabCompletion = 'passed'

    # =========================================================================
    # CASE 3: Cross-Room Teammate Locator & Same-Room Off-Screen Arrow
    # =========================================================================
    Write-Host "`n=== Case 3: Cross-Room & Off-Screen Teammate Locators ==="
    Start-Sleep -Milliseconds 700
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scux locator'
    Send-Chat $GuestProfile '/scux locator'
    [void](Wait-LogLine $HostProfile "probe\.locator suppressed='' offscreen=0 .*crossRoom=1 crossRoomDetail='SilkGuest:Tut_01'")
    [void](Wait-LogLine $GuestProfile "probe\.locator suppressed='' offscreen=0 .*crossRoom=1 crossRoomDetail='SilkHost:Tut_02'")

    # Warp Host into Tut_01/right1 (opposite end of Tut_01 from Guest at Tut_01/left1)
    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'right1'
    Start-Sleep -Milliseconds 1200

    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Send-Chat $HostProfile '/scux locator'
    Send-Chat $GuestProfile '/scux locator'
    [void](Wait-LogLine $HostProfile "probe\.locator suppressed='' offscreen=1 .*crossRoom=0")
    [void](Wait-LogLine $GuestProfile "probe\.locator suppressed='' offscreen=1 .*crossRoom=0")
    $report.cases.case3_offscreenAndCrossRoomLocators = 'passed'

    # =========================================================================
    # CASE 4: F9 Diagnostics Panel, Redacted Export, Transient Recovery &
    #         Emergency Bench Recovery (Bonetown / RestBench + Native Save)
    # =========================================================================
    Write-Host "`n=== Case 4: Diagnostics Export, Transient Lock Recovery & Emergency Bench ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scdebug show'
    [void](Wait-LogLine $GuestProfile '\[ux\] diag\.panel open=True')
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scdebug show'
    [void](Wait-LogLine $GuestProfile '\[ux\] diag\.panel open=False')

    # Export redacted diagnostic JSON and validate on disk
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux diag export'
    $exportLine = Wait-LogLine $GuestProfile '\[ux\] probe\.diagExport ok=True path=(.+)$'
    Assert-True 'Case4.diagPathMatched' ($exportLine -match 'path=(.+)$')
    $exportPath = $Matches[1].Trim()
    Assert-True 'Case4.diagFileExists' (Test-Path -LiteralPath $exportPath -PathType Leaf)
    $diagJson = Get-Content -LiteralPath $exportPath -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Eq 'Case4.diagScene' ([string]$diagJson.scene) 'Tut_01'
    Assert-Eq 'Case4.diagConnected' ([bool]$diagJson.connected) $true
    Assert-Eq 'Case4.diagNoLockRisk' ([bool]$diagJson.hasTransientLockRisk) $false
    Assert-True 'Case4.diagHasEvents' (@($diagJson.events).Count -ge 1)
    Copy-Item -LiteralPath $exportPath -Destination (Join-Path $artifact 'guest-diagnostic.json')

    # Two-step transient lock detection & recovery (without changing save progress)
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux diag lock-and-recover'
    $recLine = Wait-LogLine $GuestProfile '\[ux\] probe\.diagRecover ok=True beforeRisks=.*hero-control-lock.*hero-box-left-inactive.* afterRisks= canInput=True'
    Assert-True 'Case4.transientLockRecovered' ($recLine -match 'canInput=True')

    # Emergency bench recovery from Tut_01 (preserving 123 rosaries)
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scux emergency'
    [void](Wait-LogLine $GuestProfile '\[ux\] emergency\.requested slot=2 target=Bonetown/RestBench')
    [void](Wait-LogLine $GuestProfile '\[ux\] emergency\.complete target=Bonetown saved=True atBench=True heroInPos=True' 60)

    $guestAfter = Query-Scene $GuestProfile @{ playerDataFields = @('respawnScene', 'respawnMarkerName', 'tempRespawnScene', 'atBench', 'geo') }
    $hostAfter = Query-Scene $HostProfile @{ playerDataFields = @('health') }
    Assert-Eq 'Case4.guestAtBonetown' ([string]$guestAfter.scene) 'Bonetown'
    Assert-Eq 'Case4.guestRespawnScene' ([string]$guestAfter.playerData.respawnScene) 'Bonetown'
    Assert-Eq 'Case4.guestRespawnMarker' ([string]$guestAfter.playerData.respawnMarkerName) 'RestBench'
    Assert-Eq 'Case4.guestTempRespawnCleared' ([string]$guestAfter.playerData.tempRespawnScene) ''
    Assert-Eq 'Case4.guestAtBench' ([bool]$guestAfter.playerData.atBench) $true
    Assert-Eq 'Case4.guestRosariesPreserved' ([int]$guestAfter.playerData.geo) 123
    Assert-Eq 'Case4.hostUndisturbedInTut01' ([string]$hostAfter.scene) 'Tut_01'
    $report.cases.case4_diagnosticsAndEmergencyBench = 'passed'

    # Check zero UX warnings/errors in both logs
    $hostLogPath = $runs[$HostProfile].Data.liveBepInExLog
    $guestLogPath = $runs[$GuestProfile].Data.liveBepInExLog
    $hostErrs = @(Get-Content -LiteralPath $hostLogPath -Encoding UTF8 | Where-Object { $_ -match '\[(Warning|Error)\s*:\s*SilkConnect UX\]' })
    $guestErrs = @(Get-Content -LiteralPath $guestLogPath -Encoding UTF8 | Where-Object { $_ -match '\[(Warning|Error)\s*:\s*SilkConnect UX\]' })
    Assert-Eq 'Final.hostUxErrors' $hostErrs.Count 0
    Assert-Eq 'Final.guestUxErrors' $guestErrs.Count 0

    $report.status = 'passed'
    Write-Host "`nALL 4 UX LIVE CASES PASSED!"
} finally {
    foreach ($p in @($HostProfile, $GuestProfile)) {
        if ($runs.ContainsKey($p)) {
            $srcLog = $runs[$p].Data.liveBepInExLog
            $dstName = if ($p -eq $HostProfile) { 'host-bepinex.log' } else { 'guest-bepinex.log' }
            if (Test-Path -LiteralPath $srcLog) { Copy-Item -LiteralPath $srcLog -Destination (Join-Path $artifact $dstName) -Force }
        }
    }
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    ($report | ConvertTo-Json -Depth 12) | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Report saved: $reportPath"
}
