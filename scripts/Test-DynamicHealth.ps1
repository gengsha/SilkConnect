[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [switch]$OrdinaryOnly,
    [switch]$ScalingOnly,
    [ValidateRange(0, 65534)][int]$Port = 0
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Dynamic health test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

if ($OrdinaryOnly -and $ScalingOnly) { throw 'Select only one scaling scope.' }
$fixedSession = $OrdinaryOnly -or $ScalingOnly
if ($fixedSession -and $PluginPath) { throw 'Focused scaling uses the fixed-slot Release build, not a custom plugin.' }
if (!$PluginPath) {
    $PluginPath = (Resolve-Path -LiteralPath (Join-Path $repo 'src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll')).Path
} else {
    $PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
}
$pluginHash = (Get-FileHash -LiteralPath $PluginPath).Hash
$harnessHash = Get-RoomTestHarnessHash

$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/scaling/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

function Start-IsolatedClient([string]$profile, [string]$customPlugin, [string]$expectedHash) {
    $profileRoot = Join-Path $repo "artifacts\profiles\$profile"
    $game = Join-Path $profileRoot 'game'
    $runsRoot = Join-Path $profileRoot 'runs'
    $previousRun = Get-ChildItem -LiteralPath $runsRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } | Sort-Object Name | Select-Object -Last 1
    if (!$previousRun) { throw "Profile '$profile' must be provisioned once via Start-Debug.ps1." }
    $prevManifest = Get-Content -LiteralPath (Join-Path $previousRun.FullName 'run.json') -Raw -Encoding UTF8 | ConvertFrom-Json

    $installedPlugin = Join-Path $game 'BepInEx\plugins\SilkConnect.dll'
    Copy-Item -LiteralPath $customPlugin -Destination $installedPlugin -Force
    if ((Get-FileHash -LiteralPath $installedPlugin).Hash -ne $expectedHash) {
        throw "Custom plugin hash mismatch on '$profile'."
    }

    # Remove prior scaling/ux/room configs so we verify fresh default config creation on startup.
    $scalingCfg = Join-Path $game 'BepInEx\config\org.silkconnect.scaling.cfg'
    $uxCfg = Join-Path $game 'BepInEx\config\org.silkconnect.ux.cfg'
    $roomCfg = Join-Path $game 'BepInEx\config\org.silkconnect.room.cfg'
    foreach ($cfgFile in @($scalingCfg, $uxCfg, $roomCfg)) {
        if (Test-Path -LiteralPath $cfgFile) {
            Remove-Item -LiteralPath $cfgFile -Force
        }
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
    $launchArgs = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile `"$unityLog`" --silkconnect-event-log `"$eventLog`" --silkconnect-debug-warp --silkconnect-room-test --silkconnect-silent"
    $proc = Start-Process -FilePath $launchExe -WorkingDirectory $game -WindowStyle Normal -PassThru -ArgumentList $launchArgs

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
    $deadline = [DateTime]::UtcNow.AddSeconds(55)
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
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[scaling\] client\.ready' -Quiet)) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[ux\] host-prompt\.installed' -Quiet)) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[ux\] lan-menu\.installed' -Quiet)) { continue }
        if (!(Select-String -LiteralPath $bepinexLog -Pattern '\[room\] client\.ready' -Quiet)) { continue }
        $silentLine = Select-String -LiteralPath $bepinexLog -Pattern '\[probe\] event=debug\.silent .*muted=true' | Select-Object -First 1
        if (!$silentLine) { continue }
        $proc.Refresh()
        if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { continue }
        $manifest.run = $warpLine.Matches[0].Groups[1].Value
        $manifest.rpcPort = [int]$rpcLine.Matches[0].Groups[1].Value
        $manifest.windowVisibleAtStartup = $true
        $manifest.windowHiddenAtStartup = $false
        $manifest.audioMutedAtStartup = $true
        $manifest.audioToggleKey = 'F7'
        $manifest.storageVerified = $true
        $manifest.readyUtc = [DateTime]::UtcNow.ToString('o')
        $manifest | ConvertTo-Json | Set-Content -LiteralPath $runFile -Encoding UTF8
        Write-Host "Profile $profile (PID $($proc.Id)) is running [custom plugin $expectedHash]."
        $obj = [pscustomobject]@{
            File = $runFile
            Game = $game
            ScalingCfg = $scalingCfg
            UxCfg = $uxCfg
            RoomCfg = $roomCfg
            Data = ($manifest | ConvertTo-Json | ConvertFrom-Json)
        }
        $runs[$profile] = $obj
        $logOffsets[$profile] = 0
        return $obj
    } while ([DateTime]::UtcNow -lt $deadline)
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "Timed out waiting for custom launch of $profile."
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $dest = Join-Path $saveDir "user$slot.dat"
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $fixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) { [IO.File]::Replace($staged, $dest, [NullString]::Value) }
        else { [IO.File]::Move($staged, $dest) }
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }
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

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 25) {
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
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Parse-KV([string]$line) {
    $map = @{}
    foreach ($m in [regex]::Matches($line, '([a-zA-Z0-9_]+)=(?:"([^"]*)"|([^\s]+))')) {
        $map[$m.Groups[1].Value] = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $m.Groups[3].Value }
    }
    return $map
}

function Query-Scaling([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/scscalingprobe status'
    return Parse-KV (Wait-LogLine $profile '\[scaling\] probe\.status ')
}

function Wait-Scaling([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-Scaling $profile
        if (& $predicate $last) { return $last }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile scaling [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Read-Inventory([string]$profile, [int]$slot) {
    return ((& $debug -Profile $profile -Slot $slot -CombatInventory -NoArchive) | ConvertFrom-Json)
}

function Query-Silk([string]$profile) {
    $res = Invoke-RoomRpc $runs[$profile].Data 'scene.query' @{ playerDataFields = @('silk', 'silkMax') } 20
    return [int]$res.data.playerData.silk
}

function Invoke-ReadyAttack([string]$profile, [int]$slot, [string]$targetPath) {
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while ($true) {
        try {
            & $debug -Profile $profile -Slot $slot -CombatAttack $targetPath | Out-Null
            return
        } catch {
            if ($_.Exception.Message -notmatch 'The hero cannot attack yet' -or [DateTime]::UtcNow -ge $deadline) {
                throw
            }
            Start-Sleep -Milliseconds 150
        }
    }
}

function Read-ScalingConfig([string]$profile) {
    $cfgPath = $runs[$profile].ScalingCfg
    if (!(Test-Path -LiteralPath $cfgPath)) { return @{} }
    $map = @{}
    foreach ($line in (Get-Content -LiteralPath $cfgPath -Encoding UTF8)) {
        if ($line -match '^\s*([A-Za-z0-9_]+)\s*=\s*(.+?)\s*$') {
            $map[$Matches[1]] = $Matches[2]
        }
    }
    return $map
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

function Assert-True([string]$label, [bool]$condition) {
    if (!$condition) { throw "Assertion failed [$label]." }
    Write-Host "  [PASS] $label"
}

function New-HealthFixtureState {
    $state = Get-Content -Raw -LiteralPath (Join-Path $repo 'examples/debug-room-state.json') | ConvertFrom-Json
    $state.crest = [pscustomobject]@{ id = 'Hunter' }
    $state.stats.needleUpgrades = 0
    $state.stats.silk = 0
    $state.stats.silkHearts = 0
    $state.cheats.invincible = $true
    $state.cheats.infiniteSilk = $false
    $state | Add-Member -NotePropertyName playerFlags -NotePropertyValue ([pscustomobject]@{ bindCutscenePlayed = $true }) -Force
    return $state
}

function Set-ScalingOption([string]$key, [string]$value, [switch]$Invalid) {
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile "/scux settings set scaling.$key $value"
    $line = Wait-LogLine $HostProfile ('\[ux\] probe\.settingsSet id=scaling\.' + $key + ' ')
    if ($Invalid) { Assert-True "Reject invalid $key" ($line -match 'ok=False' -and $line -match 'err=invalid-percent') }
    else { Assert-True "Set $key=$value" ($line -match 'ok=True') }
}

function Invoke-ScalingMenuCase {
    # --- Case 3: Independent host switches and percentages ---
    Write-Host "`n=== Case 3: Host Pre-Game Mod Config Prompt & Independent HP Rules ==="
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt open'
    $hpOpen = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=True'
    Assert-True 'Host launch config prompt opens cleanly' ($hpOpen -match 'open=True' -and $hpOpen -match 'result=pending')

    Set-ScalingOption 'dynamicBossHealth' 'false'
    Set-ScalingOption 'ordinaryEnemyHealth' 'true'
    Set-ScalingOption 'extraHealthPercent' '80'
    Set-ScalingOption 'ordinaryExtraHealthPercent' '20'
    Set-ScalingOption 'extraHealthPercent' '999' -Invalid
    Set-ScalingOption 'ordinaryExtraHealthPercent' '999' -Invalid
    $ordinaryOnlyCfg = Read-ScalingConfig $HostProfile
    Assert-True 'Ordinary can be enabled without Boss; invalid percentages preserve both values' (
        $ordinaryOnlyCfg['DynamicBossHealth'] -eq 'false' -and $ordinaryOnlyCfg['DynamicOrdinaryEnemyHealth'] -eq 'true' -and
        $ordinaryOnlyCfg['ExtraHealthPerPlayer'] -eq '0.8' -and $ordinaryOnlyCfg['OrdinaryExtraHealthPerPlayer'] -eq '0.2'
    )
    Set-ScalingOption 'dynamicBossHealth' 'true'
    Set-ScalingOption 'dynamicBossHealth' 'false'
    Assert-True 'Switching Boss off preserves ordinary toggle' ((Read-ScalingConfig $HostProfile)['DynamicOrdinaryEnemyHealth'] -eq 'true')
    Set-ScalingOption 'ordinaryEnemyHealth' 'false'

    # Cancel callback
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt cancel'
    $hpCancel = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=False'
    Assert-True 'Host launch config prompt cancel triggers cancelled callback' ($hpCancel -match 'result=cancelled')

    # Re-open, configure, and Confirm CTA callback
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt open'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=True'
    Send-Chat $HostProfile '/scux settings set scaling.dynamicBossHealth true'
    Start-Sleep -Milliseconds 150
    Send-Chat $HostProfile '/scux settings set scaling.extraHealthPercent 60'
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt confirm'
    $hpConfirm = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=False'
    $cfgConfirmed = Read-ScalingConfig $HostProfile
    Assert-True 'Host launch config prompt confirm triggers confirmed callback & persists config' (
        $hpConfirm -match 'result=confirmed' -and
        $cfgConfirmed['DynamicBossHealth'] -eq 'true' -and
        $cfgConfirmed['DynamicOrdinaryEnemyHealth'] -eq 'false' -and
        $cfgConfirmed['ExtraHealthPerPlayer'] -eq '0.6' -and $cfgConfirmed['OrdinaryExtraHealthPerPlayer'] -eq '0.2'
    )
    $report.cases.hostLaunchPrompt = [ordered]@{
        passed = $true
        ordinaryOnlyCfg = $ordinaryOnlyCfg
        confirmedCfg = $cfgConfirmed
    }
}

function Invoke-BossHealthCase {
    # --- Case 6: Native Boss Encounter (Tut_03 Mossbone Mother) via Native Scene Transition ---
    Write-Host "`n=== Case 6: Native Boss Scaling (Tut_03 Mossbone Mother, Boss 60%, ordinary 20%) ==="
    Send-Chat $HostProfile '/scscalingprobe set on on 60 20'
    $null = Wait-Scaling $GuestProfile { param($s) $s['boss'] -eq 'True' -and $s['ordinary'] -eq 'True' -and $s['ordinaryParam'] -eq '20' } 'split settings before Tut_03'

    # Host also moves to Tut_01 first, then both enter Tut_03 through the native right1 gate
    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'right1'
    Warp-To $HostProfile 1 'Tut_01' 'Tut_03' 'right1'
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_03' 'right1'
    Start-Sleep -Milliseconds 1000

    $bossTarget = 'Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]'
    $bossInv0 = Read-Inventory $HostProfile 1
    $bossUntouched = ($bossInv0.mossMother -and !$bossInv0.mossMother.defeated)
    if ($bossUntouched) {
        & $debug -Profile $HostProfile -Slot 1 -ApproachMother | Out-Null
        & $debug -Profile $GuestProfile -Slot 2 -ApproachMother | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        do {
            $bState = Read-Inventory $HostProfile 1
            $closedCount = @($bState.mossMother.controllers | Where-Object state -EQ Closed).Count
            if ($bState.mossMother.encountered -and $closedCount -eq 2) { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $deadline)

        $bossBefore = ($bState.enemies | Where-Object path -CEQ $bossTarget)
        Assert-True 'Mossbone Mother entered native encounter at 120 HP' ($bossBefore -and [int]$bossBefore.hp -eq 120)

        # Perform 8 native 5-dmg needle hits alternating Guest & Host:
        # 5 / 1.6 = 3.125 -> hits 1..7 deal 3 dmg each, hit 8 carries 8*0.125=1.0 -> deals 4 dmg! Total debit = 25 (120 -> 95)!
        $hpTrace = [Collections.Generic.List[int]]::new()
        $hpTrace.Add([int]$bossBefore.hp)
        for ($hit = 1; $hit -le 8; $hit++) {
            $attackerProfile = if ($hit % 2 -eq 1) { $GuestProfile } else { $HostProfile }
            $attackerSlot = if ($hit % 2 -eq 1) { 2 } else { 1 }
            $prevHp = $hpTrace[$hpTrace.Count - 1]
            $hitLanded = $false
            for ($retry = 0; $retry -lt 6; $retry++) {
                Invoke-ReadyAttack $attackerProfile $attackerSlot $bossTarget
                Start-Sleep -Milliseconds 550
                $curInv = Read-Inventory $HostProfile 1
                $curBoss = $curInv.enemies | Where-Object path -CEQ $bossTarget
                if ($curBoss -and [int]$curBoss.hp -lt $prevHp) {
                    $hpTrace.Add([int]$curBoss.hp)
                    $hitLanded = $true
                    break
                }
            }
            Assert-True "Boss hit #$hit landed on Mossbone Mother (HP=$($hpTrace[$hpTrace.Count - 1]))" $hitLanded
        }
        $bossAfterHost = (Read-Inventory $HostProfile 1).enemies | Where-Object path -CEQ $bossTarget
        $bossAfterGuest = (Read-Inventory $GuestProfile 2).enemies | Where-Object path -CEQ $bossTarget
        $stBoss = Query-Scaling $HostProfile
        Write-Host ("  Boss HP trace (8x 5-dmg hits @ 1.6x): " + ($hpTrace -join ' -> '))
        Assert-True 'Mossbone Mother 1st hit dealt 3 dmg (120 -> 117), 8th hit carried fractional remainder (+1 -> 4 dmg), final HP=95 on both peers' (
            $hpTrace[1] -eq 117 -and
            $hpTrace[7] -eq 99 -and
            $hpTrace[8] -eq 95 -and
            [int]$bossAfterHost.hp -eq 95 -and
            [int]$bossAfterGuest.hp -eq 95 -and
            $stBoss['lastKind'] -eq 'Boss'
        )
        $report.cases.mossboneMotherBoss = [ordered]@{
            passed = $true
            hpTrace = @($hpTrace)
            hostHp = [int]$bossAfterHost.hp
            guestHp = [int]$bossAfterGuest.hp
            telemetry = $stBoss
        }
    } else {
        if ($ScalingOnly) { throw 'Expected an undefeated Mossbone Mother fixture in Tut_03.' }
        Write-Host '  [INFO] Mossbone Mother already defeated in fixture; skipped Boss combat sub-case.'
        $report.cases.mossboneMotherBoss = [ordered]@{ passed = $false; skipped = $true; reason = 'fixture-already-defeated' }
    }
}

function Invoke-OrdinaryHealthCases {
    # --- Case 4: Boss-Only Mode (Ordinary OFF) -> Tut_02 Ordinary Enemy Unscaled ---
    Write-Host "`n=== Case 4: Boss-Only Mode (boss=True, ordinary=False, 60%) Leaves Ordinary Enemies Unscaled ==="
    Send-Chat $HostProfile '/scscalingprobe set on off 60'
    $hsBossOnly = Wait-Scaling $HostProfile { param($s) $s['boss'] -eq 'True' -and $s['ordinary'] -eq 'False' -and $s['multBoss'] -eq '1.6' -and $s['multOrd'] -eq '1' } 'host boss-only 1.6x'
    $gsBossOnly = Wait-Scaling $GuestProfile { param($s) $s['boss'] -eq 'True' -and $s['ordinary'] -eq 'False' -and $s['multBoss'] -eq '1.6' -and $s['multOrd'] -eq '1' } 'guest boss-only 1.6x'
    Assert-True 'Host and Guest synced boss=True ordinary=False param=60 (Boss 1.6x, Ordinary 1.0x)' $true

    $invBefore = Read-Inventory $HostProfile 1
    $candidates = @($invBefore.enemies | Where-Object { $_.active -and !$_.dead -and $_.hp -ge 10 -and !$_.specialDeath -and $_.path -ne 'MossBone Crawler (1)[0]' -and $_.position.x -gt 30 -and $_.position.x -lt 130 } | Select-Object -First 2)
    Assert-True 'Found 2 live ordinary enemies in Tut_02' ($candidates.Count -ge 2)

    $enemyUnscaled = $candidates[0]
    $hpBefore0 = [int]$enemyUnscaled.hp
    Invoke-ReadyAttack $GuestProfile 2 $enemyUnscaled.path
    Start-Sleep -Milliseconds 500
    $invAfterHost0 = Read-Inventory $HostProfile 1
    $invAfterGuest0 = Read-Inventory $GuestProfile 2
    $eHost0 = $invAfterHost0.enemies | Where-Object path -CEQ $enemyUnscaled.path
    $eGuest0 = $invAfterGuest0.enemies | Where-Object path -CEQ $enemyUnscaled.path
    $stAfter0 = Query-Scaling $HostProfile
    Assert-True "Ordinary enemy took full unscaled 5 dmg when ordinary scaling OFF ($hpBefore0 -> $($eHost0.hp))" (
        $eHost0 -and $eGuest0 -and
        [int]$eHost0.hp -eq ($hpBefore0 - 5) -and
        [int]$eGuest0.hp -eq [int]$eHost0.hp -and
        $stAfter0['hits'] -eq '0'
    )
    $report.cases.ordinaryUnscaledWhenOff = [ordered]@{
        passed = $true
        target = $enemyUnscaled.path
        hpBefore = $hpBefore0
        hpAfterHost = [int]$eHost0.hp
        hpAfterGuest = [int]$eGuest0.hp
        scaledHits = [int]$stAfter0['hits']
    }

    # Boss OFF must not bypass ordinary damage scaling.
    Send-Chat $HostProfile '/scscalingprobe set off on 80 60'
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $null = Wait-Scaling $profile { param($s)
            $s['boss'] -eq 'False' -and $s['ordinary'] -eq 'True' -and $s['multBoss'] -eq '1' -and
            $s['multOrd'] -eq '1.6' -and $s['param'] -eq '80' -and $s['ordinaryParam'] -eq '60'
        } 'ordinary-only 1.6x'
    }

    $enemyScaled = $candidates[1]
    $hpBefore1 = [int]$enemyScaled.hp
    $silkHostBefore = Query-Silk $HostProfile
    $silkGuestBefore = Query-Silk $GuestProfile

    # Strike 1 from Guest (replica -> Host authority)
    Invoke-ReadyAttack $GuestProfile 2 $enemyScaled.path
    Start-Sleep -Milliseconds 500
    $invAfterHost1 = Read-Inventory $HostProfile 1
    $invAfterGuest1 = Read-Inventory $GuestProfile 2
    $eHost1 = $invAfterHost1.enemies | Where-Object path -CEQ $enemyScaled.path
    $eGuest1 = $invAfterGuest1.enemies | Where-Object path -CEQ $enemyScaled.path
    $silkHostAfter = Query-Silk $HostProfile
    $silkGuestAfter = Query-Silk $GuestProfile
    $stAfter1 = Query-Scaling $HostProfile
    Assert-True "Remote strike 1 scaled 5 / 1.6 = 3 HP debit ($hpBefore1 -> $($eHost1.hp)), Host==Guest, no replica double-scale" (
        $eHost1 -and $eGuest1 -and
        [int]$eHost1.hp -eq ($hpBefore1 - 3) -and
        [int]$eGuest1.hp -eq [int]$eHost1.hp -and
        $stAfter1['hits'] -eq '1' -and
        $stAfter1['lastRaw'] -eq '5' -and
        $stAfter1['lastScaled'] -eq '3' -and
        $stAfter1['lastRem'] -eq '0.125' -and
        $stAfter1['lastKind'] -eq 'Ordinary'
    )
    Assert-True 'Guest attacker gained +1 native Silk and Host non-attacker gained 0' (
        $silkGuestAfter -eq ($silkGuestBefore + 1) -and
        $silkHostAfter -eq $silkHostBefore
    )

    # Strike 2 on same enemy -> 3.125 + 0.125 = 3.25 -> 3 HP debit, remainder 0.25
    Invoke-ReadyAttack $HostProfile 1 $enemyScaled.path
    Start-Sleep -Milliseconds 500
    $invAfterHost2 = Read-Inventory $HostProfile 1
    $invAfterGuest2 = Read-Inventory $GuestProfile 2
    $eHost2 = $invAfterHost2.enemies | Where-Object path -CEQ $enemyScaled.path
    $eGuest2 = $invAfterGuest2.enemies | Where-Object path -CEQ $enemyScaled.path
    $stAfter2 = Query-Scaling $HostProfile
    Assert-True "Local authority strike 2 scaled to 3 HP debit ($($eHost1.hp) -> $($eHost2.hp)), remainder=0.25" (
        $eHost2 -and $eGuest2 -and
        [int]$eHost2.hp -eq ($hpBefore1 - 6) -and
        [int]$eGuest2.hp -eq [int]$eHost2.hp -and
        $stAfter2['hits'] -eq '2' -and
        $stAfter2['lastRem'] -eq '0.25'
    )

    # Both ON: hit the previously unscaled enemy at 20%, not the boss rate of 60%.
    Send-Chat $HostProfile '/scscalingprobe set on on 60 20'
    $settings = @{}
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $settings[$profile] = Wait-Scaling $profile { param($s)
            $s['boss'] -eq 'True' -and $s['ordinary'] -eq 'True' -and $s['multBoss'] -eq '1.6' -and
            $s['multOrd'] -eq '1.2' -and $s['param'] -eq '60' -and $s['ordinaryParam'] -eq '20'
        } 'Boss 1.6x and ordinary 1.2x'
    }
    Invoke-ReadyAttack $GuestProfile 2 $enemyUnscaled.path
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $h = (Read-Inventory $HostProfile 1).enemies | Where-Object path -CEQ $enemyUnscaled.path
        $g = (Read-Inventory $GuestProfile 2).enemies | Where-Object path -CEQ $enemyUnscaled.path
        if ($h -and $g -and $h.hp -lt $eHost0.hp -and $g.hp -eq $h.hp) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $splitHit = Query-Scaling $HostProfile
    Assert-True "Split coefficients: ordinary hit cost 4 HP ($($eHost0.hp) -> $($h.hp)), guest=$($g.hp)" (
        $h -and $g -and [int]$h.hp -eq ([int]$eHost0.hp - 4) -and $g.hp -eq $h.hp -and
        $splitHit['lastKind'] -eq 'Ordinary' -and $splitHit['lastRaw'] -eq '5' -and $splitHit['lastScaled'] -eq '4'
    )
    $report.cases.splitRates = [ordered]@{
        passed = $true; settings = $settings; before = $eHost0.hp; hostHp = $h.hp; guestHp = $g.hp; telemetry = $splitHit
    }

    # Scene leave reset: Guest leaves Tut_02 -> Tut_01 (right1 gate avoids Tut_01 intro cutscene), Host drops to 1 player (1.0x)
    Warp-To $GuestProfile 2 'Tut_02' 'Tut_01' 'right1'
    $hsAlone = Wait-Scaling $HostProfile { param($s) $s['playersBoss'] -eq '1' -and $s['multBoss'] -eq '1' -and $s['multOrd'] -eq '1' } 'host solo 1.0x after guest leaves'
    Assert-True 'Multiplier immediately resets to 1.0x when peer leaves scene' (
        $hsAlone['playersBoss'] -eq '1' -and $hsAlone['multBoss'] -eq '1' -and $hsAlone['multOrd'] -eq '1'
    )
    $report.cases.ordinaryOptInAndSceneLeave = [ordered]@{
        passed = $true
        target = $enemyScaled.path
        hpBefore = $hpBefore1
        hpAfterStrike1 = [int]$eHost1.hp
        hpAfterStrike2 = [int]$eHost2.hp
        guestHpAfterStrike1 = [int]$eGuest1.hp
        guestHpAfterStrike2 = [int]$eGuest2.hp
        remAfterStrike1 = $stAfter1['lastRem']
        remAfterStrike2 = $stAfter2['lastRem']
        guestSilkDelta = ($silkGuestAfter - $silkGuestBefore)
        hostSilkDelta = ($silkHostAfter - $silkHostBefore)
        soloAfterLeave = $hsAlone
    }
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

# The focused path uses the shared launcher, slot checks, save snapshots and clean shutdown.
$started = [Collections.Generic.List[string]]::new()
try {
    if ($fixedSession) {
        $report.scope = if ($ScalingOnly) { 'scaling' } else { 'ordinary-only' }
        $profiles = @($HostProfile, $GuestProfile)
        $roomCase = Initialize-RoomTestCase $profiles @($HostFixture, $GuestFixture) $Port 'ordinary' `
            (New-HealthFixtureState) $false $started -SkipBuild $true -SequentialJoin $true
        $report.runs = @($roomCase.Runs | ForEach-Object { $_.File })
        for ($side = 0; $side -lt 2; $side++) {
            $profile = $profiles[$side]
            $runs[$profile] = $roomCase.Runs[$side]
            $run = $runs[$profile].Data
            $scene = (Invoke-RoomRpc $run 'scene.query').data.scene
            if ($scene -cne 'Tut_02') { Warp-To $profile ($side + 1) $scene 'Tut_02' 'right1' }
            $ready = (Invoke-RoomRpc $run 'wait.until' @{
                scene = 'Tut_02'; ready = $true; connected = $true; roomReady = $true; timeoutMs = 15000
            } 20).data
            if (!$ready.matched) { throw "$profile did not join Tut_02: $($ready | ConvertTo-Json -Compress)" }
        }
        if ($ScalingOnly) {
            $configPath = Join-Path $repo "artifacts/profiles/$HostProfile/BepInEx/config/org.silkconnect.scaling.cfg"
            $runs[$HostProfile] | Add-Member -NotePropertyName ScalingCfg -NotePropertyValue $configPath
            $configBackup = Join-Path $artifact 'before-menu.cfg'
            Copy-Item -LiteralPath $configPath -Destination $configBackup
            Invoke-ScalingMenuCase
        }
        Invoke-OrdinaryHealthCases
        if ($ScalingOnly) { Invoke-BossHealthCase }
        $report.status = 'passed'
        $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
        $reportPath = Join-Path $artifact 'report.json'
        $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
        Write-Host "Scaling checks passed ($($report.scope)). Report: $reportPath"
        return
    }
    Write-Host "=== Launching isolated clients ($HostProfile, $GuestProfile) on port $Port ==="
    $hostRun = Start-IsolatedClient $HostProfile $PluginPath $pluginHash
    $guestRun = Start-IsolatedClient $GuestProfile $PluginPath $pluginHash
    $report.gameVersion = $hostRun.Data.gameVersion
    $report.steamBuild = $hostRun.Data.steamBuild

    # --- Case 1: Fresh Default Config & Startup Hooks ---
    Write-Host "`n=== Case 1: Fresh Default Config & HostLaunchPrompt Hook Installation ==="
    $hCfg0 = Read-ScalingConfig $HostProfile
    $gCfg0 = Read-ScalingConfig $GuestProfile
    Assert-True 'Host default DynamicBossHealth=false' ($hCfg0['DynamicBossHealth'] -eq 'false')
    Assert-True 'Host default DynamicOrdinaryEnemyHealth=false' ($hCfg0['DynamicOrdinaryEnemyHealth'] -eq 'false')
    Assert-True 'Host default OrdinaryExtraHealthPerPlayer=0.6' ($hCfg0['OrdinaryExtraHealthPerPlayer'] -eq '0.6')
    Assert-True 'Host default ExtraHealthPerPlayer=0.6' ($hCfg0['ExtraHealthPerPlayer'] -eq '0.6')
    Assert-True 'Guest default DynamicBossHealth=false & DynamicOrdinaryEnemyHealth=false' (
        $gCfg0['DynamicBossHealth'] -eq 'false' -and $gCfg0['DynamicOrdinaryEnemyHealth'] -eq 'false'
    )
    $report.cases.defaults = [ordered]@{
        passed = $true
        hostCfg = $hCfg0
        guestCfg = $gCfg0
    }

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $state = New-HealthFixtureState
    $statePayloadBase64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($state | ConvertTo-Json -Depth 12)))

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 1; payload = $statePayloadBase64 }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@state'; slot = 2; payload = $statePayloadBase64 }; TimeoutSeconds = 30 }
    )

    $hostScene = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    $guestScene = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    if ($hostScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene 'Tut_02' 'right1' }
    if ($guestScene -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestScene 'Tut_01' 'left1' }

    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1200

    # --- Case 2: Room Sync Default OFF & Online Lock ---
    Write-Host "`n=== Case 2: Connected Defaults (OFF) & Online Settings Lock ==="
    $hs0 = Wait-Scaling $HostProfile { param($s) $s['hasRoom'] -eq 'True' -and $s['boss'] -eq 'False' } 'host default OFF'
    $gs0 = Wait-Scaling $GuestProfile { param($s) $s['hasRoom'] -eq 'True' -and $s['boss'] -eq 'False' } 'guest default OFF'
    Assert-True 'Connected room defaults to Boss=False Ordinary=False 1.0x on both peers' (
        $hs0['boss'] -eq 'False' -and $hs0['ordinary'] -eq 'False' -and $hs0['multBoss'] -eq '1' -and $hs0['multOrd'] -eq '1' -and
        $gs0['boss'] -eq 'False' -and $gs0['ordinary'] -eq 'False' -and $gs0['multBoss'] -eq '1' -and $gs0['multOrd'] -eq '1'
    )

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set scaling.dynamicBossHealth true'
    $lockedLine = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=scaling\.dynamicBossHealth '
    Assert-True 'Host scaling option is locked while connected in normal F8 settings' (
        $lockedLine -match 'ok=False' -and $lockedLine -match 'err=locked-while-connected'
    )
    $report.cases.onlineDefaultsAndLock = [ordered]@{
        passed = $true
        host = $hs0
        guest = $gs0
    }

    Invoke-ScalingMenuCase
    Invoke-OrdinaryHealthCases
    Invoke-BossHealthCase

    # --- Case 7: HC-Style LAN Menu, Hidden Steam Entry + Opt-In Toggle, Server Lock & Hot-Read Boss Ranking ---
    Write-Host "`n=== Case 7: HC-Style LAN Menu, Hidden Steam Entry, Server Lock & Hot-Read Boss Ranking ==="
    $btnLog = Select-String -LiteralPath $hostRun.Data.liveBepInExLog -Pattern '\[ux\] lan-menu\.button text="([^"]+)"' | Select-Object -Last 1
    $btnText = if ($btnLog) { $btnLog.Matches[0].Groups[1].Value } else { '' }
    Assert-True "Main Menu button localized to HC LAN label (text='$btnText')" ($btnText -eq '局域网联机' -or $btnText -eq 'LAN Multiplayer')

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux lan status'
    $lan0 = Parse-KV (Wait-LogLine $HostProfile '\[ux\] probe\.lan ')
    Assert-True 'LAN menu installed, Steam entry hidden by default, serverRunning=True, locked=True, rankingActive=False' (
        $lan0['installed'] -eq 'True' -and
        $lan0['steamVisible'] -eq 'False' -and
        $lan0['serverRunning'] -eq 'True' -and
        $lan0['locked'] -eq 'True' -and
        $lan0['rankingActive'] -eq 'False'
    )

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux lan steam-open'
    $steamBlocked = Wait-LogLine $HostProfile '\[ux\] probe\.lanSteam '
    Assert-True 'Experimental Steam/Lobby entry blocked while bottom Mod Config toggle is OFF' (
        $steamBlocked -match 'ok=False' -and $steamBlocked -match 'steamVisible=False'
    )

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set ux.ssmpSteamEntry true'
    $steamLocked = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=ux\.ssmpSteamEntry '
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set room.bossRanking true'
    $rankLocked = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=room\.bossRanking '
    Assert-True 'Both ux.ssmpSteamEntry and room.bossRanking are locked while room is open' (
        $steamLocked -match 'ok=False' -and $steamLocked -match 'err=locked-while-connected' -and
        $rankLocked -match 'ok=False' -and $rankLocked -match 'err=locked-while-connected'
    )

    # Open pre-host prompt (unlocked) -> verify Steam toggle opt-in + BossDamageRanking hot-read across re-host
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt open'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=True'

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set ux.ssmpSteamEntry true'
    $steamOn = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=ux\.ssmpSteamEntry '
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux lan steam-open'
    $steamAllowed = Wait-LogLine $HostProfile '\[ux\] probe\.lanSteam '
    Assert-True 'Enabling bottom experimental toggle exposes and opens native SSMP Steam/Lobby menu' (
        $steamOn -match 'ok=True' -and $steamAllowed -match 'ok=True' -and $steamAllowed -match 'nativeMenu=True'
    )

    Send-Chat $HostProfile '/scux settings set ux.ssmpSteamEntry false'
    Start-Sleep -Milliseconds 150
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux settings set room.bossRanking true'
    $rankOn = Wait-LogLine $HostProfile '\[ux\] probe\.settingsSet id=room\.bossRanking '
    Assert-True 'room.bossRanking toggled ON before re-hosting' ($rankOn -match 'ok=True')

    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux host-prompt confirm'
    $null = Wait-LogLine $HostProfile '\[ux\] probe\.hostPrompt open=False'

    # Re-host on a fresh port WITHOUT restarting Silksong -> RoomServer must hot-read BossDamageRanking=True!
    $rehostPort = Get-FreeUdpPort
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-leave' } 15
    Start-Sleep -Milliseconds 300
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-stop' } 15
    Start-Sleep -Milliseconds 600
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$rehostPort } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$rehostPort } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 15000; connected = $true; roomReady = $true } 20
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scux lan status'
    $lanAfterRehost = Parse-KV (Wait-LogLine $HostProfile '\[ux\] probe\.lan ')
    Assert-True 'BossDamageRanking took effect immediately on re-host WITHOUT restarting Silksong (rankingActive=True)' (
        $lanAfterRehost['serverRunning'] -eq 'True' -and
        $lanAfterRehost['locked'] -eq 'True' -and
        $lanAfterRehost['rankingActive'] -eq 'True' -and
        $lanAfterRehost['steamVisible'] -eq 'False'
    )
    $report.cases.lanMenuSteamToggleAndHotRanking = [ordered]@{
        passed = $true
        mainMenuButtonText = $btnText
        initialLan = $lan0
        rehostLan = $lanAfterRehost
        rehostPort = $rehostPort
    }

    $report.status = 'passed'
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "`nALL DYNAMIC HEALTH + HOST LAUNCH PROMPT CASES PASSED! Report: $reportPath"
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Error "Test-DynamicHealth failed: $($_.Exception.Message). Report: $reportPath"
    throw
} finally {
    if ($fixedSession) {
        Stop-RoomTestClients $started
        if ($ScalingOnly -and $configBackup -and (Test-Path -LiteralPath $configBackup)) {
            Copy-Item -LiteralPath $configBackup -Destination $configPath -Force
            if ((Get-FileHash -LiteralPath $configBackup).Hash -ne (Get-FileHash -LiteralPath $configPath).Hash) { throw 'Host scaling configuration restore failed.' }
        }
    }
    else {
        Stop-Isolated $GuestProfile
        Stop-Isolated $HostProfile
    }
}
