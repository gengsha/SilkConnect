[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'comp3-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Guest1Profile = 'comp3-b',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Guest2Profile = 'comp3-c',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$Guest1Fixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$Guest2Fixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if (@($HostProfile, $Guest1Profile, $Guest2Profile | Select-Object -Unique).Count -ne 3) {
    throw 'Three-client integration test requires three distinct isolated profiles.'
}

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
$defaultHost = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path
$defaultGuest = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path
if (!$HostFixture) { $HostFixture = $defaultHost }
if (!$Guest1Fixture) { $Guest1Fixture = $defaultGuest }
if (!$Guest2Fixture) { $Guest2Fixture = $defaultGuest }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/comprehensive/three-client-{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash

function Start-Isolated([string]$profile) {
    & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash `
        -TrustGuestProgress:($profile -eq $HostProfile) | Out-Host
    $run = Get-RoomTestRun $profile $pluginHash $harnessHash
    $runs[$profile] = $run
    $logOffsets[$profile] = 0
    return $run
}

function Stop-Isolated([string]$profile) {
    if (!$runs.ContainsKey($profile)) { return }
    $procId = $runs[$profile].Data.pid
    try { $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@quit' } 15 }
    catch {
        try { Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue } catch {}
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (!(Get-Process -Id $procId -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 150
    }
    if (Get-Process -Id $procId -ErrorAction SilentlyContinue) {
        try { Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue } catch {}
        try { Wait-Process -Id $procId -Timeout 8 -ErrorAction SilentlyContinue } catch {}
    }
    $runs.Remove($profile)
}

function Mark-Log([string]$profile) {
    $logOffsets[$profile] = @(Get-Content -LiteralPath $runs[$profile].Data.liveBepInExLog -Encoding UTF8).Count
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

function Count-LogMatches([string]$profile, [string]$pattern, [int]$fromOffset = 0) {
    $lines = @(Get-Content -LiteralPath $runs[$profile].Data.liveBepInExLog -Encoding UTF8)
    $count = 0
    for ($i = $fromOffset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $count++ }
    }
    return $count
}

function Send-Chat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
}

function Get-Inventory([string]$profile, [int]$slot) {
    (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@inventory'; slot = $slot } 25).data
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{ timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true } 25
}

function Query-Scaling([string]$profile) {
    Mark-Log $profile
    Send-Chat $profile '/scscalingprobe status'
    return Parse-LogKeyValues (Wait-LogLine $profile '\[scaling\] probe\.status ')
}

function Wait-Scaling([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 20) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-Scaling $profile
        if (& $predicate $last) { return $last }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile scaling [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Query-Watch([string]$profile) {
    Mark-Log $profile
    Send-Chat $profile '/scwatchprobe status'
    return Parse-LogKeyValues (Wait-LogLine $profile '\[spectate\] probe\.status ')
}

function Wait-Watch([string]$profile, [scriptblock]$predicate, [string]$desc, [int]$timeoutSec = 30) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        try {
            $last = Query-Watch $profile
            if (& $predicate $last) { return $last }
        } catch {
            if ($_.Exception.Message -notmatch 'roomUnavailable|Timed out waiting') { throw }
        }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile watch [$desc]; last=$($last | ConvertTo-Json -Compress)"
}

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) { throw "Assertion failed [$label]: expected '$expected', actual '$actual'." }
    Write-Host "  [PASS] $label = $actual"
}

function Assert-True([string]$label, [bool]$cond, [string]$detail = '') {
    if (!$cond) { throw "Assertion failed [$label]: $detail" }
    Write-Host "  [PASS] $label$(if ($detail) { " ($detail)" })"
}

$report = [ordered]@{
    suite         = 'ThreeClientIntegration'
    status        = 'failed'
    startedUtc    = [DateTime]::UtcNow.ToString('o')
    port          = $Port
    pluginSha256  = $pluginHash
    harnessSha256 = $harnessHash
    cases         = [ordered]@{}
}

try {
    Write-Host "=== 3-Client Integration (trusted-room progress enabled on host: $HostProfile / $Guest1Profile / $Guest2Profile on UDP $Port) ==="
    Seed-ComprehensiveSaveBeforeStart $repo $HostProfile 1 $HostFixture
    Seed-ComprehensiveSaveBeforeStart $repo $Guest1Profile 2 $Guest1Fixture
    Seed-ComprehensiveSaveBeforeStart $repo $Guest2Profile 3 $Guest2Fixture

    $hostRun = Start-Isolated $HostProfile
    $g1Run = Start-Isolated $Guest1Profile
    $g2Run = Start-Isolated $Guest2Profile

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 30000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 35 },
        @{ RunData = $g1Run.Data;   Method = 'wait.until'; Params = @{ timeoutMs = 30000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 35 },
        @{ RunData = $g2Run.Data;   Method = 'wait.until'; Params = @{ timeoutMs = 30000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 35 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $g1Run.Data;   Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 },
        @{ RunData = $g2Run.Data;   Method = 'legacy'; Params = @{ target = '@load'; slot = 3 }; TimeoutSeconds = 40 }
    )
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 30000; ready = $true }; TimeoutSeconds = 35 },
        @{ RunData = $g1Run.Data;   Method = 'wait.until'; Params = @{ timeoutMs = 30000; ready = $true }; TimeoutSeconds = 35 },
        @{ RunData = $g2Run.Data;   Method = 'wait.until'; Params = @{ timeoutMs = 30000; ready = $true }; TimeoutSeconds = 35 }
    )

    foreach ($entry in @(
        @{ p = $HostProfile;   s = 1 },
        @{ p = $Guest1Profile; s = 2 },
        @{ p = $Guest2Profile; s = 3 }
    )) {
        Apply-State $entry.p $entry.s @{ cheats = @{ invincible = $true } }
        $sc = (Query-Scene $entry.p @{}).scene
        if ($sc -cne 'Tut_02') { Warp-To $entry.p $entry.s $sc 'Tut_02' 'right1' }
    }

    # =========================================================================
    # CASE 1: 3-Way Progress Union & Late Join Convergence
    # =========================================================================
    Write-Host "`n=== Case 1: Host + Guest1 unlock distinct items, Guest2 joins late -> 3-way union ==="
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkHost" } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')

    $null = Invoke-RoomRpc $g1Run.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkGuest1" } 20
    $null = Invoke-RoomRpc $g1Run.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $Guest1Profile '\[progress\] sharing enabled=True')

    Apply-State $HostProfile 1 @{ tools = @('Compass'); abilities = @{ "Drifter's Cloak" = $true } }
    Apply-State $Guest1Profile 2 @{
        abilities    = @{ 'Clawline' = $true }
        sceneBools   = @{ Shadow_Weavehome = @{ 'Collectable Item Pickup' = $true } }
        collectables = @{ 'Broken SilkShot' = 1 }
    }
    foreach ($id in @('ToolCompass', 'DriftersCloak')) {
        [void](Wait-LogLine $Guest1Profile "\[progress\] committed slot=2 ids=(?:[^, ]+,)*$id(?:,|$)")
    }
    foreach ($id in @('Clawline', 'BrokenSilkShot')) {
        [void](Wait-LogLine $HostProfile "\[progress\] committed slot=1 ids=(?:[^, ]+,)*$id(?:,|$)")
    }

    # Guest2 joins late and catches up all 4 items
    $null = Invoke-RoomRpc $g2Run.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkGuest2" } 20
    $null = Invoke-RoomRpc $g2Run.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $Guest2Profile '\[progress\] sharing enabled=True')
    foreach ($id in @('ToolCompass', 'DriftersCloak', 'Clawline', 'BrokenSilkShot')) {
        [void](Wait-LogLine $Guest2Profile "\[progress\] committed slot=3 ids=(?:[^, ]+,)*$id(?:,|$)")
    }
    # Drain the UI popups that are guaranteed for these item kinds. Drifter's Cloak
    # is now an immediate native ability grant; the final hasBrolly assertion also
    # verifies that all three clients received the ability.
    foreach ($id in @('BrokenSilkShot', 'ToolCompass', 'Clawline')) {
        [void](Wait-LogLine $Guest2Profile "\[progress\] popup slot=3 id=$id\b")
    }

    foreach ($entry in @(
        @{ name = 'Host';   p = $HostProfile;   s = 1; nativeBrolly = $true; eligibility = $false },
        @{ name = 'Guest1'; p = $Guest1Profile; s = 2; nativeBrolly = $true; eligibility = $true },
        @{ name = 'Guest2'; p = $Guest2Profile; s = 3; nativeBrolly = $true; eligibility = $true }
    )) {
        $state = Query-Scene $entry.p @{
            playerDataFields = @('hasBrolly', 'hasHarpoonDash')
            sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
        }
        $pd = $state.playerData
        $inv = Get-Inventory $entry.p $entry.s
        # Drifter's Cloak is an immediate shared ability; the native flag is
        # independent of each player's local Brolly Get quest state.
        Assert-Eq "Case1.$($entry.name).hasBrolly" ([bool]$pd.hasBrolly) $entry.nativeBrolly
        Assert-Eq "Case1.$($entry.name).cloakEligibility" ([bool]$state.sceneBools[0].value) $entry.eligibility
        Assert-Eq "Case1.$($entry.name).hasHarpoonDash" ([bool]$pd.hasHarpoonDash) $true
        Assert-True "Case1.$($entry.name).hasCompass" (@($inv.tools) -contains 'Compass') 'Compass unlocked'
        Assert-Eq "Case1.$($entry.name).brokenSilkShot" ([int]$inv.collectables.'Broken SilkShot') 1
    }
    $report.cases.case1_threeWayProgressUnion = 'passed'

    # =========================================================================
    # CASE 2: 3-Player Dynamic Health (geometric 1.75x at 50%) -> Spectate drops 3->2 (1.50x) -> Leave/Rejoin
    # =========================================================================
    Write-Host "`n=== Case 2: 3-player scaling (1.75x geometric) -> Guest2 /watch drops to 2-player (1.50x) -> leave/rejoin ==="
    Send-Chat $HostProfile '/scscalingprobe set on on 50'
    $s3 = Wait-Scaling $HostProfile { param($s) $s['ordinary'] -eq 'True' -and $s['playersOrd'] -eq '3' -and $s['multOrd'] -eq '1.75' } '3-player ordinary scaling 1.75x'
    Assert-Eq 'Case2.threePlayerCount' $s3['playersOrd'] '3'
    Assert-Eq 'Case2.threePlayerGeometricMultiplier' $s3['multOrd'] '1.75'

    # Guest2 enters /watch SilkHost -> active players drops 3 -> 2 (multiplier 1.5)
    Send-Chat $Guest2Profile '/watch SilkHost'
    $g2Watch = Wait-Watch $Guest2Profile { param($s) $s['phase'] -eq 'Observing' -and $s['targetName'] -eq 'SilkHost' } 'Guest2 observing SilkHost'
    $h2Watch = Wait-Watch $HostProfile { param($s) ([int]$s['hiddenRemoteCount'] -ge 1) -and $s['ordPlayers'] -eq '2' -and $s['ordMult'] -eq '1.50' } 'Host rescales 3->2 (1.50x) while Guest2 watches'
    Assert-Eq 'Case2.hostPlayersDuringGuest2Watch' $h2Watch['ordPlayers'] '2'
    Assert-Eq 'Case2.hostMultDuringGuest2Watch' $h2Watch['ordMult'] '1.50'

    # Flexible targeting on Host evaluates cleanly with 2 active combatants (excludes spectating Guest2)
    Mark-Log $HostProfile
    Send-Chat $HostProfile '/sctargetingprobe eval true MossBone Crawler'
    $tEval = Parse-LogKeyValues (Wait-LogLine $HostProfile '\[targeting\] probe\.eval ')
    Assert-True 'Case2.targetingFoundActiveCombatant' ($tEval['found'] -eq 'True' -and ([int]$tEval['target'] -in @(0, 1))) ($tEval | ConvertTo-Json -Compress)

    # Guest2 /unwatch -> returns to Tut_01, then leaves room and rejoins with 0 duplicate popups
    Send-Chat $Guest2Profile '/unwatch'
    $null = Wait-Watch $Guest2Profile { param($s) $s['phase'] -eq 'Inactive' -and $s['canInput'] -eq 'True' } 'Guest2 unwatched cleanly'
    Mark-Log $Guest2Profile
    $rejoinPopupOffset = $logOffsets[$Guest2Profile]
    $null = Invoke-RoomRpc $g2Run.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $g2Run.Data 'wait.until' @{ timeoutMs = 15000; connected = $false } 20
    Start-Sleep -Milliseconds 400
    $null = Invoke-RoomRpc $g2Run.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkGuest2" } 20
    $null = Invoke-RoomRpc $g2Run.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $Guest2Profile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $Guest2Profile '\[progress\] received id=BrokenSilkShot')
    Start-Sleep -Milliseconds 800
    Assert-Eq 'Case2.guest2ZeroDuplicatePopupsOnRejoin' (Count-LogMatches $Guest2Profile '\[progress\] popup ' $rejoinPopupOffset) 0
    $report.cases.case2_threePlayerScalingTargetingAndRejoin = 'passed'

    # =========================================================================
    # CASE 3: Classified 3-Client Log Hygiene Audit
    # =========================================================================
    Write-Host "`n=== Case 3: Classified 3-client log hygiene audit ==="
    $audits = [ordered]@{}
    foreach ($entry in @(
        @{ label = 'host';   p = $HostProfile },
        @{ label = 'guest1'; p = $Guest1Profile },
        @{ label = 'guest2'; p = $Guest2Profile }
    )) {
        $dst = Join-Path $artifact "$($entry.label)-bepinex.log"
        Copy-Item -LiteralPath $runs[$entry.p].Data.liveBepInExLog -Destination $dst -Force
        $a = Audit-BepInExLog $dst
        $audits[$entry.label] = $a
        Assert-Eq "Case3.$($entry.label)ZeroSilkConnectErrors" $a.silkConnectErrors.Count 0
    }
    $report.logAudit = $audits
    $report.cases.case3_threeClientLogAudit = 'passed'
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    foreach ($p in @($runs.Keys)) {
        try { Copy-Item -LiteralPath $runs[$p].Data.liveBepInExLog -Destination (Join-Path $artifact "$p-failed.log") -Force } catch {}
    }
    throw
} finally {
    Stop-Isolated $Guest2Profile
    Stop-Isolated $Guest1Profile
    Stop-Isolated $HostProfile
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "ThreeClientIntegration [$($report.status)] -> $reportPath"
}
