[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'native-bell-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Guest1Profile = 'native-bell-b',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Guest2Profile = 'p22-song04-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$Guest1Fixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$Guest2Fixture,
    [ValidateRange(0, 65534)][int]$Port = 0,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if (@($HostProfile, $Guest1Profile, $Guest2Profile | Select-Object -Unique).Count -ne 3) {
    throw 'F3 random-sequence teleport test requires three distinct isolated profiles.'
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
$saveBackups = [Collections.Generic.List[object]]::new()
$artifact = Join-Path $repo ("artifacts/comprehensive/random-tp-f3-{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)

if (!$UsePrebuilt) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release -WithSSMP | Out-Host
}
$pluginHash = Get-RoomTestPluginHash
$harnessHash = Get-RoomTestHarnessHash

function Backup-AndSeedSave([string]$profile, [int]$slot, [string]$fixturePath) {
    $profileFile = Join-Path $repo "artifacts/profiles/$profile/profile.json"
    if (!(Test-Path -LiteralPath $profileFile -PathType Leaf)) {
        throw "Expected existing isolated profile '$profile' ($profileFile)."
    }
    $identity = Get-Content -Raw -LiteralPath $profileFile | ConvertFrom-Json
    $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow/$($identity.company)/Hollow Knight Silksong"
    $saveDir = Join-Path $storage 'default'
    $dest = Join-Path $saveDir "user$slot.dat"
    $backupPath = Join-Path $artifact "$profile-slot$slot-before-test.dat"
    $existed = Test-Path -LiteralPath $dest -PathType Leaf
    $origHash = $null
    if ($existed) {
        Copy-Item -LiteralPath $dest -Destination $backupPath -Force
        $origHash = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
    }
    $saveBackups.Add([pscustomobject]@{
        Profile    = $profile
        Slot       = $slot
        Dest       = $dest
        BackupPath = $backupPath
        Existed    = $existed
        OrigHash   = $origHash
    })
    Seed-ComprehensiveSaveBeforeStart $repo $profile $slot $fixturePath
}

function Restore-BackedUpSaves {
    foreach ($entry in $saveBackups) {
        if ($entry.Existed) {
            Copy-Item -LiteralPath $entry.BackupPath -Destination $entry.Dest -Force
            $restoredHash = (Get-FileHash -LiteralPath $entry.Dest -Algorithm SHA256).Hash
            if ($restoredHash -cne $entry.OrigHash) {
                throw "Save restore hash mismatch for $($entry.Profile) slot $($entry.Slot): expected $($entry.OrigHash), actual $restoredHash"
            }
            Write-Host "  [RESTORED] $($entry.Profile) slot $($entry.Slot) verified SHA-256=$($restoredHash.Substring(0, 12))..."
        } elseif (Test-Path -LiteralPath $entry.Dest -PathType Leaf) {
            Remove-Item -LiteralPath $entry.Dest -Force
            Write-Host "  [CLEANED] $($entry.Profile) slot $($entry.Slot) temporary seeded save removed."
        }
    }
}

function Start-Isolated([string]$profile, [string]$runtimeSlot) {
    & $launch -Profile $profile -RuntimeSlot $runtimeSlot -RoomTest -DebugMod -Configuration Release `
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
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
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
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Apply-State([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Query-Scene([string]$profile, [hashtable]$params = @{}) {
    (Invoke-RoomRpc $runs[$profile].Data 'scene.query' $params 20).data
}

function Read-Hud([string]$profile, [string]$target = '@room-hud') {
    (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $target } 20).data
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot } 35
    $null = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{ timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true } 25
}

function Assert-True([string]$label, [bool]$cond, [string]$detail = '') {
    if (!$cond) { throw "Assertion failed [$label]: $detail" }
    Write-Host "  [PASS] $label$(if ($detail) { " ($detail)" })"
}

function Measure-Dist($a, $b) {
    [Math]::Sqrt([Math]::Pow([double]$a.hero.x - [double]$b.hero.x, 2) + [Math]::Pow([double]$a.hero.y - [double]$b.hero.y, 2))
}

function Wait-PeerCount([string]$profile, [int]$expectedPeers, [int]$timeoutSec = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        $last = Read-Hud $profile
        $peers = @($last.teammates | Where-Object { !$_.own -and !$_.offline -and $_.state -ne 'Loading' -and $_.state -ne 'Disconnected' })
        if ($peers.Count -eq $expectedPeers) { return $last }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for $expectedPeers online peer(s) on '$profile'. Last HUD: $($last | ConvertTo-Json -Depth 6 -Compress)"
}

try {
    Write-Host "=== F3 Random-Sequence Teleport Live Test ($HostProfile / $Guest1Profile / $Guest2Profile on UDP $Port) ==="
    Backup-AndSeedSave $HostProfile 1 $HostFixture
    Backup-AndSeedSave $Guest1Profile 2 $Guest1Fixture
    Backup-AndSeedSave $Guest2Profile 3 $Guest2Fixture

    $hostRun = Start-Isolated $HostProfile 'Host'
    $g1Run = Start-Isolated $Guest1Profile 'Guest'
    $g2Run = Start-Isolated $Guest2Profile 'ThirdClient'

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
        @{ p = $HostProfile;   s = 1; scene = 'Tut_01'; gate = 'right1' },
        @{ p = $Guest1Profile; s = 2; scene = 'Tut_02'; gate = 'right1' },
        @{ p = $Guest2Profile; s = 3; scene = 'Tut_03'; gate = 'right1' }
    )) {
        Apply-State $entry.p $entry.s @{ cheats = @{ invincible = $true }; playerFlags = @{ bindCutscenePlayed = $true } }
        $sc = (Query-Scene $entry.p).scene
        if ($sc -cne $entry.scene) { Warp-To $entry.p $entry.s $sc $entry.scene $entry.gate }
    }

    # Connect Host + Guest1 first (2-player room)
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkHost" } 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 20000; hosting = $true; connected = $true; roomReady = $true } 25
    $null = Invoke-RoomRpc $g1Run.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkGuest1" } 20
    $null = Invoke-RoomRpc $g1Run.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    $null = Wait-PeerCount $HostProfile 1 15
    Start-Sleep -Milliseconds 400

    $hostBefore = Query-Scene $HostProfile @{ playerDataFields = @('respawnScene', 'respawnMarkerName', 'respawnType') }

    # =========================================================================
    # CASE 1: Suppression (Chat & Pause) + 2-player room F3 (cross-scene & same-scene)
    # =========================================================================
    Write-Host "`n=== Case 1: Hotkey suppression + 2-player F3 teleport (cross-scene & same-scene) ==="
    $null = Read-Hud $HostProfile '@room-hud-open-chat'
    $chatSup = Read-Hud $HostProfile '@room-hud-random-tp-key'
    Assert-True 'Case1.suppressedWhileChatOpen' (!$chatSup.teleportTriggered -and $chatSup.chatOpen) "triggered=$($chatSup.teleportTriggered)"
    $null = Read-Hud $HostProfile '@room-hud-close-chat'

    $null = Read-Hud $HostProfile '@room-hud-toggle-pause'
    $pauseSup = Read-Hud $HostProfile '@room-hud-random-tp-key'
    Assert-True 'Case1.suppressedWhilePaused' (!$pauseSup.teleportTriggered -and $pauseSup.paused) "triggered=$($pauseSup.teleportTriggered)"
    $null = Read-Hud $HostProfile '@room-hud-toggle-pause'
    Start-Sleep -Milliseconds 250

    Mark-Log $HostProfile
    $tp2Cross = Read-Hud $HostProfile '@room-hud-random-tp-key'
    Assert-True 'Case1.twoPlayerF3Triggered' ($tp2Cross.teleportTriggered -and $tp2Cross.teleportTargetName -eq 'SilkGuest1') "target=$($tp2Cross.teleportTargetName)"
    $null = Wait-LogLine $HostProfile '\[tp\] arrived mode=cross-scene scene=Tut_02 .*name=SilkGuest1 source=random' 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 15
    $hostAfter2Cross = Query-Scene $HostProfile @{ playerDataFields = @('respawnScene', 'respawnMarkerName', 'respawnType') }
    $g1Pos = Query-Scene $Guest1Profile
    $dist2Cross = Measure-Dist $hostAfter2Cross $g1Pos
    Assert-True 'Case1.twoPlayerCrossSceneArrival' ($hostAfter2Cross.scene -eq 'Tut_02' -and $hostAfter2Cross.hero.canInput -and $dist2Cross -le 3.5) "dist=$([Math]::Round($dist2Cross, 2))"
    Assert-True 'Case1.respawnPreserved' ($hostAfter2Cross.playerData.respawnScene -ceq $hostBefore.playerData.respawnScene) "respawn=$($hostAfter2Cross.playerData.respawnScene)"

    # Same-scene F3 after Guest1 walks left
    $null = Invoke-RoomRpc $g1Run.Data 'input.route' @{ scene = 'Tut_02'; steps = @(@{ keys = @('Left'); ms = 500 }) } 10
    Start-Sleep -Milliseconds 400
    $g1Moved = Query-Scene $Guest1Profile
    $g1Delta = Measure-Dist $g1Pos $g1Moved
    Assert-True 'Case1.guest1WalkedBeforeSameSceneF3' ($g1Delta -ge 1.2) "moved=$([Math]::Round($g1Delta, 2))"
    Mark-Log $HostProfile
    $tp2Same = Read-Hud $HostProfile '@room-hud-random-tp-key'
    Assert-True 'Case1.twoPlayerSameSceneF3Triggered' ($tp2Same.teleportTriggered -and $tp2Same.teleportTargetName -eq 'SilkGuest1') "target=$($tp2Same.teleportTargetName)"
    $null = Wait-LogLine $HostProfile '\[tp\] arrived mode=same-scene scene=Tut_02 .*name=SilkGuest1 source=random' 12
    $hostAfter2Same = Query-Scene $HostProfile
    $dist2Same = Measure-Dist $hostAfter2Same $g1Moved
    Assert-True 'Case1.twoPlayerSameSceneArrival' ($hostAfter2Same.scene -eq 'Tut_02' -and $hostAfter2Same.hero.canInput -and $dist2Same -le 2.5) "dist=$([Math]::Round($dist2Same, 2))"

    # =========================================================================
    # CASE 2: 3-player room F3 random sequence (visits both teammates, wraps cleanly)
    # =========================================================================
    Write-Host "`n=== Case 2: 3-player room F3 random sequence (Host in Tut_01, Guest1 in Tut_02, Guest2 in Tut_03) ==="
    Warp-To $HostProfile 1 'Tut_02' 'Tut_01' 'left1'
    $null = Invoke-RoomRpc $g2Run.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkGuest2" } 20
    $null = Invoke-RoomRpc $g2Run.Data 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
    $null = Wait-PeerCount $HostProfile 2 15
    Start-Sleep -Milliseconds 500

    $expectedSceneByName = @{ SilkGuest1 = 'Tut_02'; SilkGuest2 = 'Tut_03' }
    $profileByName = @{ SilkGuest1 = $Guest1Profile; SilkGuest2 = $Guest2Profile }

    # Press 1 of Round 1
    Mark-Log $HostProfile
    $p1 = Read-Hud $HostProfile '@room-hud-random-tp-key'
    $firstName = [string]$p1.teleportTargetName
    Assert-True 'Case2.press1ValidTarget' ($p1.teleportTriggered -and $expectedSceneByName.ContainsKey($firstName)) "first=$firstName"
    $firstScene = $expectedSceneByName[$firstName]
    $null = Wait-LogLine $HostProfile "\[tp\] arrived mode=cross-scene scene=$firstScene .*name=$firstName source=random" 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 10000; scene = $firstScene; ready = $true; heroCanInput = $true } 15
    $hostP1 = Query-Scene $HostProfile
    $targetP1 = Query-Scene $profileByName[$firstName]
    $distP1 = Measure-Dist $hostP1 $targetP1
    Assert-True 'Case2.press1ArrivedNearFirst' ($hostP1.scene -eq $firstScene -and $hostP1.hero.canInput -and $distP1 -le 3.5) "target=$firstName scene=$firstScene dist=$([Math]::Round($distP1, 2))"

    # Press 2 of Round 1 -> MUST visit the OTHER teammate!
    Mark-Log $HostProfile
    $p2 = Read-Hud $HostProfile '@room-hud-random-tp-key'
    $secondName = [string]$p2.teleportTargetName
    Assert-True 'Case2.press2VisitsOtherTeammate' ($p2.teleportTriggered -and $expectedSceneByName.ContainsKey($secondName) -and $secondName -ne $firstName) "first=$firstName second=$secondName"
    $secondScene = $expectedSceneByName[$secondName]
    $null = Wait-LogLine $HostProfile "\[tp\] arrived mode=cross-scene scene=$secondScene .*name=$secondName source=random" 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 10000; scene = $secondScene; ready = $true; heroCanInput = $true } 15
    $hostP2 = Query-Scene $HostProfile
    $targetP2 = Query-Scene $profileByName[$secondName]
    $distP2 = Measure-Dist $hostP2 $targetP2
    Assert-True 'Case2.press2ArrivedNearSecond' ($hostP2.scene -eq $secondScene -and $hostP2.hero.canInput -and $distP2 -le 3.5) "target=$secondName scene=$secondScene dist=$([Math]::Round($distP2, 2))"

    # Press 3 (Round 2 wrap) -> MUST NOT repeat secondName back-to-back!
    Mark-Log $HostProfile
    $p3 = Read-Hud $HostProfile '@room-hud-random-tp-key'
    $thirdName = [string]$p3.teleportTargetName
    Assert-True 'Case2.press3WrapsWithoutBackToBackRepeat' ($p3.teleportTriggered -and $thirdName -eq $firstName) "third=$thirdName (expected $firstName)"
    $null = Wait-LogLine $HostProfile "\[tp\] arrived mode=cross-scene scene=$firstScene .*name=$firstName source=random" 20
    $null = Invoke-RoomRpc $hostRun.Data 'wait.until' @{ timeoutMs = 10000; scene = $firstScene; ready = $true; heroCanInput = $true } 15
    $hostP3 = Query-Scene $HostProfile
    Assert-True 'Case2.press3ArrivedCleanly' ($hostP3.scene -eq $firstScene -and $hostP3.hero.canInput) "scene=$($hostP3.scene)"

    # =========================================================================
    # CASE 3: Queued teammate departs -> F3 shrinks cleanly back to remaining teammate + `/tp` still works
    # =========================================================================
    Write-Host "`n=== Case 3: Queued teammate departs -> F3 targets remaining teammate cleanly + /tp check ==="
    $departingProfile = $profileByName[$secondName]
    $null = Invoke-RoomRpc $runs[$departingProfile].Data 'legacy' @{ target = '@room-leave' } 15
    $null = Wait-PeerCount $HostProfile 1 15
    Start-Sleep -Milliseconds 350

    Mark-Log $HostProfile
    $pAfterLeave = Read-Hud $HostProfile '@room-hud-random-tp-key'
    Assert-True 'Case3.targetsRemainingTeammate' ($pAfterLeave.teleportTriggered -and $pAfterLeave.teleportTargetName -eq $firstName) "target=$($pAfterLeave.teleportTargetName)"
    $null = Wait-LogLine $HostProfile "\[tp\] arrived mode=same-scene scene=$firstScene .*name=$firstName source=random" 12

    # Manual `/tp` command still works
    Mark-Log $HostProfile
    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-chat'; argument = "/tp $firstName" } 15
    $null = Wait-LogLine $HostProfile "\[tp\] arrived mode=same-scene scene=$firstScene .*name=$firstName source=command" 12
    Assert-True 'Case3.manualTpStillWorks' $true "manual /tp $firstName succeeded"

    # Audit BepInEx logs for SilkConnect errors/warnings
    foreach ($p in @($HostProfile, $Guest1Profile, $Guest2Profile)) {
        $audit = Audit-BepInExLog $runs[$p].Data.liveBepInExLog
        Copy-Item -LiteralPath $runs[$p].Data.liveBepInExLog -Destination (Join-Path $artifact "$p-bepinex.log") -Force
        Assert-True "Logs.$p.zeroSilkConnectErrors" ($audit.silkConnectErrors.Count -eq 0) "errors=$($audit.silkConnectErrors.Count)"
    }

    Write-Host "`nPASS: F3 random-sequence teleport verified across 2-player, 3-player, wrap-around, departure, suppression, and /tp regression. Evidence: $artifact"
} finally {
    Stop-Isolated $Guest2Profile
    Stop-Isolated $Guest1Profile
    Stop-Isolated $HostProfile
    Restore-BackedUpSaves
}
