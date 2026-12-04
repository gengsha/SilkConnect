[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'comp-life-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'comp-life-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Connection lifecycle test requires two isolated profiles.' }

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'ComprehensiveHelpers.ps1')

$repo = Get-RepoRoot
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

$launch = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$runs = @{}
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/comprehensive/lifecycle-{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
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

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{ timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true } 25
}

function Assert-Eq([string]$label, $actual, $expected) {
    if ($actual -ne $expected) { throw "Assertion failed [$label]: expected '$expected', actual '$actual'." }
    Write-Host "  [PASS] $label = $actual"
}

$report = [ordered]@{
    suite         = 'ConnectionLifecycle'
    status        = 'failed'
    startedUtc    = [DateTime]::UtcNow.ToString('o')
    port          = $Port
    pluginSha256  = $pluginHash
    harnessSha256 = $harnessHash
    cases         = [ordered]@{}
}

try {
    Write-Host "=== Connection Lifecycle & Log Hygiene Regression ($HostProfile / $GuestProfile on UDP $Port) ==="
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

    $hostScene = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{} 20).data.scene
    $guestScene = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{} 20).data.scene
    if ($hostScene -cne 'Tut_02') { Warp-To $HostProfile 1 $hostScene 'Tut_02' 'right1' }
    if ($guestScene -cne 'Tut_02') { Warp-To $GuestProfile 2 $guestScene 'Tut_02' 'right1' }

    # Case 1: Cold host + join, verify all plugins loaded cleanly
    Write-Host "`n=== Case 1: Cold Host & Guest connect + plugin startup check ==="
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $HostProfile '\[progress\] sharing enabled=True')
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    Apply-State $HostProfile 1 @{ tools = @('Compass') }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*ToolCompass(?:,|$)')
    [void](Wait-LogLine $GuestProfile '\[progress\] popup slot=2 id=ToolCompass')
    $report.cases.case1_coldConnectAndInitialSync = 'passed'

    # Case 2: Rapid Guest disconnect/reconnect cycles (3x) with zero duplicate popups & presence recovery
    Write-Host "`n=== Case 2: 3x rapid Guest disconnect/reconnect cycles ==="
    for ($cycle = 1; $cycle -le 3; $cycle++) {
        Mark-Log $GuestProfile
        $popupOffset = $logOffsets[$GuestProfile]
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 15000; connected = $false } 20
        Start-Sleep -Milliseconds 350
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
        $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
        [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')
        [void](Wait-LogLine $GuestProfile '\[progress\] received id=ToolCompass')
        Start-Sleep -Milliseconds 600
        Assert-Eq "Case2.cycle$cycle.zeroDuplicatePopups" (Count-LogMatches $GuestProfile '\[progress\] popup ' $popupOffset) 0
    }
    $report.cases.case2_rapidReconnectCycles = 'passed'

    # Case 3: Host stops server & restarts on fresh port while Guest is online -> clean Guest recovery
    Write-Host "`n=== Case 3: Host stop & rehost on new port + Guest recovery & sync ==="
    $rehostPort = Get-FreeUdpPort
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-stop' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 15000; hosting = $false; connected = $false } 20
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 15000; connected = $false } 20

    Mark-Log $HostProfile
    Mark-Log $GuestProfile
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$rehostPort } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$rehostPort } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = [string]$rehostPort } 20
    $null = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    [void](Wait-LogLine $GuestProfile '\[progress\] sharing enabled=True')

    # Verify the host's default policy and progress sharing across a rehost.
    Apply-State $GuestProfile 2 @{ abilities = @{ 'Needle Strike' = $true } }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*NeedleStrike(?:,|$)')
    Apply-State $HostProfile 1 @{ abilities = @{ "Drifter's Cloak" = $true } }
    [void](Wait-LogLine $GuestProfile '\[progress\] committed slot=2 ids=(?:[^, ]+,)*DriftersCloak(?:,|$)')
    Assert-Eq 'Case3.guestClaimExcludedAfterRehost' (Count-LogMatches $HostProfile '\[progress\] ledger .*id=NeedleStrike$' $logOffsets[$HostProfile]) 0
    $guestState = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{
        playerDataFields = @('hasBrolly')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
    } 20).data
    Assert-Eq 'Case3.hostCloakEligibilityReceivedAfterRehost' ([bool]$guestState.sceneBools[0].value) $true
    Assert-Eq 'Case3.guestCloakStillNativeAfterRehost' ([bool]$guestState.playerData.hasBrolly) $false
    $report.cases.case3_hostStopAndRehostRecovery = 'passed'

    # Case 4: Graceful teardown & full classified log hygiene audit
    Write-Host "`n=== Case 4: Graceful leave/stop & classified log hygiene audit ==="
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-leave' } 15
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-stop' } 15
    Start-Sleep -Milliseconds 500

    $hostLog = Join-Path $artifact 'host-bepinex.log'
    $guestLog = Join-Path $artifact 'guest-bepinex.log'
    Copy-Item -LiteralPath $hostRun.Data.liveBepInExLog -Destination $hostLog -Force
    Copy-Item -LiteralPath $guestRun.Data.liveBepInExLog -Destination $guestLog -Force

    $hostAudit = Audit-BepInExLog $hostLog
    $guestAudit = Audit-BepInExLog $guestLog
    $report.logAudit = [ordered]@{ host = $hostAudit; guest = $guestAudit }

    Write-Host ("  Host audit:  silkConnectErrors={0} knownLifecycle={1} isolationNoise={2} other={3}" -f `
        $hostAudit.silkConnectErrors.Count, $hostAudit.knownLifecycleOrUpstream.Count, $hostAudit.expectedIsolationNoise.Count, $hostAudit.otherWarningsOrErrors.Count)
    Write-Host ("  Guest audit: silkConnectErrors={0} knownLifecycle={1} isolationNoise={2} other={3}" -f `
        $guestAudit.silkConnectErrors.Count, $guestAudit.knownLifecycleOrUpstream.Count, $guestAudit.expectedIsolationNoise.Count, $guestAudit.otherWarningsOrErrors.Count)

    Assert-Eq 'Case4.hostZeroSilkConnectErrors' $hostAudit.silkConnectErrors.Count 0
    Assert-Eq 'Case4.guestZeroSilkConnectErrors' $guestAudit.silkConnectErrors.Count 0
    $report.cases.case4_classifiedLogAudit = 'passed'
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
    Write-Host "ConnectionLifecycle [$($report.status)] -> $reportPath"
}
