[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'pgaps-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'pgaps-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Progress catalog gaps test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/progress-gaps/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash

function Start-Isolated([string]$profile) {
    & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
    $run = Get-RoomTestRun $profile $pluginHash $harnessHash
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

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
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
        Start-Sleep -Milliseconds 200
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

$report = [ordered]@{
    status = 'failed'
    startedUtc = [DateTime]::UtcNow.ToString('o')
    port = $Port
    pluginSha256 = $pluginHash
    testHarnessSha256 = $harnessHash
    checks = [ordered]@{}
}

try {
    $hostRun = Start-Isolated $HostProfile
    $guestRun = Start-Isolated $GuestProfile
    if ($hostRun.Data.storage -ceq $guestRun.Data.storage -or $hostRun.Data.pid -eq $guestRun.Data.pid) {
        throw 'Isolation failed: host and guest must use separate storage and PIDs.'
    }
    $report.hostRun = $hostRun.File
    $report.guestRun = $guestRun.File

    # Wait for title menu, seed clean disposable saves, load slots 1 and 2
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 }
    )
    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 35 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 35 }
    )

    $baseClean = @{
        abilities = @{ "Drifter's Cloak" = $false }
        playerFlags = @{
            UnlockedSongTube = $false
            HasHallsMap = $false
            HasAbyssMap = $false
            CaravanLechSaved = $false
        }
    }
    Apply-State $HostProfile 1 $baseClean
    Apply-State $GuestProfile 2 $baseClean

    # Host stays in Tut_01/Tut_02; Guest moves to Song_01b to test same-scene Tube + Map Machine refresh
    $hostScene = (Query-Scene $HostProfile @{}).scene
    if ($hostScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene 'Tut_02' 'right1' }
    $guestScene = (Query-Scene $GuestProfile @{}).scene
    Warp-To $GuestProfile 2 $guestScene 'Song_01b' 'right1'

    $guestSongBefore = Query-Scene $GuestProfile @{
        nameRegex = '^(tube_toll_machine|City Travel Tube|Map Machine)'
        components = @('PlayMakerFSM')
        includeInactive = $true
        playerDataFields = @('UnlockedSongTube', 'HasHallsMap', 'HasAbyssMap', 'CaravanLechSaved', 'hasBrolly')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
    }
    $report.checks.guestSongBefore = $guestSongBefore
    if ($guestSongBefore.playerData.UnlockedSongTube -ne $false -or $guestSongBefore.playerData.HasHallsMap -ne $false) {
        throw "Guest Song_01b baseline flags were not false: $($guestSongBefore.playerData | ConvertTo-Json -Compress)"
    }

    # Wait for Song_01b FSMs to finish Init -> Inert / Wait For Unlock
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{
        timeoutMs = 15000
        fsm = @{ name = 'tube_toll_machine'; fsmName = 'Unlock Behaviour'; state = 'Inert' }
    } 20
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{
        timeoutMs = 15000
        fsm = @{ name = 'City Travel Tube'; fsmName = 'Tube Travel'; state = 'Wait For Unlock' }
    } 20
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{
        timeoutMs = 15000
        fsm = @{ name = 'Map Machine (2)'; fsmName = 'Unlock Behaviour'; state = 'Inert' }
    } 20

    # Host & join room
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-join'; argument = [string]$Port }; TimeoutSeconds = 20 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 20000; connected = $true; roomReady = $true }; TimeoutSeconds = 25 }
    )
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    # --- 1. Tube station: TubeChoralChambers (Song_01b) ---
    Write-Host '=== Step 1: TubeChoralChambers (same-scene unlock in Song_01b) ==='
    Apply-State $HostProfile 1 @{ playerFlags = @{ UnlockedSongTube = $true } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=TubeChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] applied Tube .*id=TubeChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] refreshed Tube .*id=TubeChoralChambers tollDisabled=True tubeUnlocked=True$')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*TubeChoralChambers(?:,|$)')
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{
        timeoutMs = 15000
        fsm = @{ name = 'City Travel Tube'; fsmName = 'Tube Travel'; state = 'Idle' }
    } 20
    $guestAfterTube = Query-Scene $GuestProfile @{
        nameRegex = '^(tube_toll_machine|City Travel Tube)$'
        components = @('PlayMakerFSM')
        includeInactive = $true
        playerDataFields = @('UnlockedSongTube')
    }
    $report.checks.afterTube = $guestAfterTube
    if ($guestAfterTube.playerData.UnlockedSongTube -ne $true) { throw 'Guest UnlockedSongTube was not set.' }
    $tollObj = $guestAfterTube.objects | Where-Object { $_.name -ceq 'tube_toll_machine' } | Select-Object -First 1
    if ($tollObj.active) { throw 'Guest tube_toll_machine should be deactivated after unlock.' }

    # --- 2. World Map (Map Machine): MapChoralChambers (HasHallsMap in Song_01b) ---
    Write-Host '=== Step 2: MapChoralChambers (Map Machine popup + same-scene refresh in Song_01b) ==='
    Apply-State $HostProfile 1 @{ playerFlags = @{ HasHallsMap = $true } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=MapChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] refreshed map machine .*id=MapChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*MapChoralChambers(?:,|$)')
    $hallsPopup = Wait-LogLine $GuestProfile '\[progress\] popup .*id=MapChoralChambers name="[^"]+" sprite=(?!<missing>)\S+'
    $guestAfterHalls = Query-Scene $GuestProfile @{
        nameRegex = '^Map Machine \(2\)$'
        components = @('PlayMakerFSM')
        includeInactive = $true
        playerDataFields = @('HasHallsMap')
    }
    $report.checks.afterHallsMap = @{ popup = $hallsPopup; scene = $guestAfterHalls }
    if ($guestAfterHalls.playerData.HasHallsMap -ne $true) { throw 'Guest HasHallsMap was not set.' }
    $mapMachFsm = $guestAfterHalls.objects[0].fsms | Where-Object { $_.name -ceq 'Unlock Behaviour' } | Select-Object -First 1
    if ($mapMachFsm.state -cne 'Disabled') { throw "Expected Map Machine (2) Disabled, got '$($mapMachFsm.state)'." }

    # --- 3. World Map (Fixed Pickup): MapAbyss (HasAbyssMap in Abyss_12) ---
    Write-Host '=== Step 3: MapAbyss (Fixed pickup popup + same-scene deactivation in Abyss_12) ==='
    Warp-To $GuestProfile 2 'Song_01b' 'Abyss_12' 'left1'
    $guestAbyssBefore = Query-Scene $GuestProfile @{
        nameRegex = '^Get Map Inspect$'
        includeInactive = $true
        playerDataFields = @('HasAbyssMap')
    }
    if ($guestAbyssBefore.playerData.HasAbyssMap -ne $false -or !$guestAbyssBefore.objects[0].active) {
        throw "Expected active Get Map Inspect in Abyss_12 before grant: $($guestAbyssBefore | ConvertTo-Json -Compress)"
    }
    Apply-State $HostProfile 1 @{ playerFlags = @{ HasAbyssMap = $true } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=MapAbyss$')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*MapAbyss(?:,|$)')
    $abyssPopup = Wait-LogLine $GuestProfile '\[progress\] popup .*id=MapAbyss name="[^"]+" sprite=(?!<missing>)\S+'
    $guestAbyssAfter = Query-Scene $GuestProfile @{
        nameRegex = '^Get Map Inspect$'
        includeInactive = $true
        playerDataFields = @('HasAbyssMap')
    }
    $report.checks.afterAbyssMap = @{ popup = $abyssPopup; scene = $guestAbyssAfter }
    if ($guestAbyssAfter.playerData.HasAbyssMap -ne $true) { throw 'Guest HasAbyssMap was not set.' }
    if ($guestAbyssAfter.objects[0].active) { throw 'Guest Get Map Inspect should be deactivated after remote grant.' }

    # --- 4. Special Flea: FleaCaravanLech (CaravanLechSaved) ---
    Write-Host '=== Step 4: FleaCaravanLech (special pdBools flea) ==='
    Apply-State $HostProfile 1 @{ playerFlags = @{ CaravanLechSaved = $true } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=FleaCaravanLech$')
    [void](Wait-LogLine $GuestProfile '\[progress\] granted flea slot=2 id=FleaCaravanLech scene=Abyss_12$')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*FleaCaravanLech(?:,|$)')
    $guestAfterFlea = Query-Scene $GuestProfile @{
        playerDataFields = @('CaravanLechSaved', 'FleasCollectedTargetOrder')
    }
    $report.checks.afterSpecialFlea = $guestAfterFlea.playerData
    if ($guestAfterFlea.playerData.CaravanLechSaved -ne $true) { throw 'Guest CaravanLechSaved was not set.' }

    # --- 5. Gated Permanent Ability: DriftersCloak (hasBrolly -> eligibility receipt only) ---
    Write-Host '=== Step 5: DriftersCloak (gated eligibility receipt, native flag untouched) ==='
    Apply-State $HostProfile 1 @{ abilities = @{ "Drifter's Cloak" = $true } }
    [void](Wait-LogLine $HostProfile '\[progress\] ledger .*id=DriftersCloak$')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=DriftersCloak$')
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*DriftersCloak(?:,|$)')
    $guestAfterBrolly = Query-Scene $GuestProfile @{
        playerDataFields = @('hasBrolly')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
    }
    $report.checks.afterGatedAbility = $guestAfterBrolly
    if ($guestAfterBrolly.playerData.hasBrolly -ne $false) { throw 'Guest hasBrolly must stay false until native grant.' }
    if ($guestAfterBrolly.sceneBools[0].value -ne $true) { throw 'Guest DriftersCloakEligibility receipt was not recorded.' }

    # The guest earns Needle Strike locally. The host's default policy must keep that out of the room ledger.
    Apply-State $GuestProfile 2 @{ abilities = @{ 'Needle Strike' = $true } }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed .*ids=(?:[^, ]+,)*NeedleStrike(?:,|$)')
    Start-Sleep -Milliseconds 1500
    $hostAfterGuest = Query-Scene $HostProfile @{
        playerDataFields = @('hasChargeSlash')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Room_Pinstress/NeedleStrikeEligibility' })
    }
    $report.checks.hostAfterGuestAbility = $hostAfterGuest
    if ($hostAfterGuest.playerData.hasChargeSlash -ne $false -or $hostAfterGuest.sceneBools[0].value -eq $true) {
        throw 'Guest progress must not update the host save under the default policy.'
    }
    if (Select-String -LiteralPath $hostRun.Data.liveBepInExLog -Pattern '\[progress\] ledger .*id=NeedleStrike$' -Quiet) {
        throw 'Guest Needle Strike must not enter the host ledger under the default policy.'
    }

    # --- 6. Restart Guest + Reconnect Replay Idempotency ---
    Write-Host '=== Step 6: Restart Guest & Reconnect Replay Check ==='
    Stop-Isolated $GuestProfile
    $guestRestart = Start-Isolated $GuestProfile
    $report.guestRestartRun = $guestRestart.File
    $null = Invoke-RoomRpc $guestRestart.Data 'wait.until' @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' } 30
    $null = Invoke-RoomRpc $guestRestart.Data 'legacy' @{ target = '@load'; slot = 2 } 35
    $null = Invoke-RoomRpc $guestRestart.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $guestRestart.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=TubeChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=MapChoralChambers$')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=MapAbyss$')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=FleaCaravanLech$')
    [void](Wait-LogLine $GuestProfile '\[progress\] received id=DriftersCloak$')
    Start-Sleep -Seconds 2

    $restartLog = Get-Content -LiteralPath $guestRestart.Data.liveBepInExLog -Encoding UTF8
    $dupHits = @($restartLog | Where-Object {
        $_ -match '\[progress\] (popup|applied Tube|granted flea) .*(TubeChoralChambers|MapChoralChambers|MapAbyss|FleaCaravanLech|DriftersCloak)'
    })
    $guestRestartState = Query-Scene $GuestProfile @{
        playerDataFields = @('UnlockedSongTube', 'HasHallsMap', 'HasAbyssMap', 'CaravanLechSaved', 'hasBrolly')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
    }
    $report.checks.afterRestart = @{ state = $guestRestartState; duplicateGrants = $dupHits }
    if ($dupHits.Count -gt 0) { throw "Unexpected duplicate grant/popup after restart: $($dupHits -join ' | ')" }
    if ($guestRestartState.playerData.UnlockedSongTube -ne $true -or
        $guestRestartState.playerData.HasHallsMap -ne $true -or
        $guestRestartState.playerData.HasAbyssMap -ne $true -or
        $guestRestartState.playerData.CaravanLechSaved -ne $true -or
        $guestRestartState.playerData.hasBrolly -ne $false -or
        $guestRestartState.sceneBools[0].value -ne $true) {
        throw "Restart persistence check failed: $($guestRestartState | ConvertTo-Json -Compress)"
    }

    $report.status = 'passed'
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Progress catalog gaps smoke PASSED. Report: $reportPath"
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    if ($report.status -ne 'passed') {
        $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
        $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $artifact 'report.json') -Encoding UTF8
    }
}
