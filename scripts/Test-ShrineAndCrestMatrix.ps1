[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'comp-sc-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'comp-sc-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [string[]]$Crests = @('Reaper', 'Wanderer', 'Warrior'),
    [switch]$SkipCrestMatrix,
    [switch]$SkipShrineEdges,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Shrine and crest matrix test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$hitSilkScript = Join-Path $PSScriptRoot 'Test-HitSilk.ps1'
$artifact = Join-Path $repo ("artifacts/comprehensive/shrine-crest-{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash

$runs = @{}
$logOffsets = @{}

function Start-Isolated([string]$profile) {
    & $launch -Profile $profile -RoomTest -DebugMod -Configuration Release `
        -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash | Out-Host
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

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{ timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true } 25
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
    suite         = 'ShrineAndCrestMatrix'
    status        = 'failed'
    startedUtc    = [DateTime]::UtcNow.ToString('o')
    pluginSha256  = $pluginHash
    harnessSha256 = $harnessHash
    crestMatrix   = [ordered]@{}
    shrineEdges   = [ordered]@{}
}

try {
    # =========================================================================
    # PART A: Special Crests Hit-Silk Matrix (Reaper / Wanderer / Warrior)
    # =========================================================================
    if (!$SkipCrestMatrix) {
        Write-Host "`n=== Part A: Special Crests Paired Native Hit & Attacker-Only Silk Matrix ==="
        foreach ($crest in $Crests) {
            Write-Host "`n--- Crest: $crest ---"
            $port = Get-FreeUdpPort
            $logFile = Join-Path $artifact "crest-$crest.log"
            $sw = [Diagnostics.Stopwatch]::StartNew()
            & $hitSilkScript -HostProfile $HostProfile -GuestProfile $GuestProfile `
                -HostFixture $HostFixture -GuestFixture $GuestFixture `
                -Port $port -CrestId $crest *> $logFile
            $sw.Stop()
            $report.crestMatrix[$crest] = [ordered]@{
                status  = 'passed'
                port    = $port
                seconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
                log     = $logFile
            }
            Write-Host "  [PASS] Crest $crest paired native damage & attacker-exclusive silk passed ($($report.crestMatrix[$crest].seconds)s)"
        }
    }

    # =========================================================================
    # PART B: Belltown_Shrine Edge Cases (Route B early Needolin + right1 outside anti-misentry)
    # =========================================================================
    if (!$SkipShrineEdges) {
        Write-Host "`n=== Part B: Belltown_Shrine Edge Cases (Early Needolin unencountered + right1 anti-misentry) ==="
        $port = Get-FreeUdpPort
        Seed-ComprehensiveSaveBeforeStart $repo $HostProfile 1 $HostFixture
        Seed-ComprehensiveSaveBeforeStart $repo $GuestProfile 2 $GuestFixture

        $hostRun = Start-Isolated $HostProfile
        $guestRun = Start-Isolated $GuestProfile

        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $hostRun.Data;  Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 },
            @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; menuReady = $true; scene = 'Menu_Title' }; TimeoutSeconds = 30 }
        )
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $hostRun.Data;  Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
            @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
        )
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $hostRun.Data;  Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 },
            @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 }
        )

        $hostScene = (Query-Scene $HostProfile @{}).scene
        $guestScene = (Query-Scene $GuestProfile @{}).scene
        if ($hostScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene 'Tut_02' 'right1' }
        if ($guestScene -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestScene 'Tut_02' 'right1' }

        $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$port } 20
        $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$port } 20
        $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$port } 20
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
        [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

        # Host grants Needolin via Route B -> Guest gets hasNeedolin=True + StoryGateGuard SkippedByEarlyNeedolin redirect=True
        Mark-Log $GuestProfile
        Apply-State $HostProfile 1 @{ abilities = @{ 'Needolin' = $true } }
        [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*Needolin(?:,|$)')
        [void](Wait-LogLine $GuestProfile '\[progress\] storyGate\.needolin slot=2 .* status=SkippedByEarlyNeedolin redirect=True')

        # Guest enters Belltown_Shrine via right1 (from Belltown_06) with early Needolin & spinnerDefeated=False
        Apply-State $GuestProfile 2 @{ cheats = @{ invincible = $true } }
        Warp-To $GuestProfile 2 'Tut_02' 'Belltown_Shrine' 'right1'
        Start-Sleep -Milliseconds 600

        $shrineRight = Query-Scene $GuestProfile @{
            nameRegex        = '^Boss Scene$'
            components       = @('PlayMakerFSM')
            includeInactive  = $true
            playerDataFields = @('hasNeedolin', 'spinnerDefeated', 'encounteredSpinner')
        }
        $bossObj = $shrineRight.objects | Where-Object { $_.name -ceq 'Boss Scene' } | Select-Object -First 1
        $bossFsm = if ($bossObj) { $bossObj.fsms | Where-Object { $_.name -ceq 'Control' } | Select-Object -First 1 } else { $null }
        $preFightStates = @('Unencountered', 'Speak Pause', 'Speak Ready')
        Assert-Eq 'ShrineEdge.right1.hasNeedolinPreserved' ([bool]$shrineRight.playerData.hasNeedolin) $true
        Assert-Eq 'ShrineEdge.right1.spinnerStillUndefeated' ([bool]$shrineRight.playerData.spinnerDefeated) $false
        Assert-True 'ShrineEdge.right1.bossControlPreFightNotTriggered' ($null -ne $bossFsm -and ($bossFsm.state -in $preFightStates)) "state=$($bossFsm.state)"

        $combatRight = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@combat'; slot = 2 } 20).data
        $shrineEntry = @($combatRight.nativeBosses | Where-Object id -eq 501) | Select-Object -First 1
        Assert-True 'ShrineEdge.right1.outsideDidNotEnterBossFight' ($null -ne $shrineEntry -and !$shrineEntry.entered) ($shrineEntry | ConvertTo-Json -Compress)

        # Native Belltown_Shrine has 2 Start-Closed side gates (Battle Gate & Battle Gate (1)) and 1 open top entry gate
        # (Battle Gate (2)). Even with Route B early Needolin, both side gates must remain sealed (preventing right1 misentry).
        $gatesRight = Query-Scene $GuestProfile @{
            pathContains    = 'Boss Scene[0]/Gates[0]'
            components      = @('Collider2D')
            includeInactive = $true
            limit           = 40
        }
        $closedColliders = @($gatesRight.objects | ForEach-Object { $_.colliders } | Where-Object { $_ -and $_.active -and !$_.trigger })
        Assert-Eq 'ShrineEdge.right1.nativeTwoSideGatesRemainSealed' $closedColliders.Count 2

        # Bounce through Tut_02 and re-enter via top1 to verify unencountered arrival keeps Boss Scene Control pre-fight
        Warp-To $GuestProfile 2 'Belltown_Shrine' 'Tut_02' 'right1'
        Warp-To $GuestProfile 2 'Tut_02' 'Belltown_Shrine' 'top1'
        Start-Sleep -Milliseconds 500
        $shrineTop = Query-Scene $GuestProfile @{
            nameRegex        = '^Boss Scene$'
            components       = @('PlayMakerFSM')
            includeInactive  = $true
            playerDataFields = @('hasNeedolin', 'spinnerDefeated')
        }
        $topBossObj = $shrineTop.objects | Where-Object { $_.name -ceq 'Boss Scene' } | Select-Object -First 1
        $topBossFsm = if ($topBossObj) { $topBossObj.fsms | Where-Object { $_.name -ceq 'Control' } | Select-Object -First 1 } else { $null }
        Assert-True 'ShrineEdge.top1.earlyNeedolinKeepsBossPreFight' ($null -ne $topBossFsm -and ($topBossFsm.state -in $preFightStates) -and ![bool]$shrineTop.playerData.spinnerDefeated) "state=$($topBossFsm.state)"

        $hostLog = Join-Path $artifact 'shrine-host-bepinex.log'
        $guestLog = Join-Path $artifact 'shrine-guest-bepinex.log'
        Copy-Item -LiteralPath $hostRun.Data.liveBepInExLog -Destination $hostLog -Force
        Copy-Item -LiteralPath $guestRun.Data.liveBepInExLog -Destination $guestLog -Force
        $auditHost = Audit-BepInExLog $hostLog
        $auditGuest = Audit-BepInExLog $guestLog
        Assert-Eq 'ShrineEdge.hostZeroSilkConnectErrors' $auditHost.silkConnectErrors.Count 0
        Assert-Eq 'ShrineEdge.guestZeroSilkConnectErrors' $auditGuest.silkConnectErrors.Count 0

        $report.shrineEdges = [ordered]@{
            status        = 'passed'
            right1State   = $bossFsm.state
            top1State     = $topBossFsm.state
            logAudit      = [ordered]@{ host = $auditHost; guest = $auditGuest }
        }
    }

    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    foreach ($p in @($runs.Keys)) {
        try { Copy-Item -LiteralPath $runs[$p].Data.liveBepInExLog -Destination (Join-Path $artifact "$p-failed.log") -Force } catch {}
    }
    throw
} finally {
    Stop-Isolated $GuestProfile
    Stop-Isolated $HostProfile
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $reportPath = Join-Path $artifact 'report.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "ShrineAndCrestMatrix [$($report.status)] -> $reportPath"
}
