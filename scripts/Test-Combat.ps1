[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'smoke-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'smoke-b',
    [ValidateRange(1024, 65535)][int]$Port = 27163,
    [ValidateSet('Scene', 'Disconnect')][string]$Handoff = 'Scene',
    [switch]$GuestFirst,
    [switch]$Gloomfly,
    [switch]$DynamicDeath,
    [switch]$Retirement,
    [switch]$ReconnectAfterOfflineDeath
)

$ErrorActionPreference = 'Stop'
if ($Retirement -and (!$Gloomfly -or $Handoff -ne 'Scene' -or $DynamicDeath -or $ReconnectAfterOfflineDeath)) {
    throw '-Retirement requires -Gloomfly -Handoff Scene and is a separate terminal-state scenario.'
}
if ($DynamicDeath -and !$Gloomfly) { throw '-DynamicDeath requires -Gloomfly.' }
if ($ReconnectAfterOfflineDeath -and (!$Gloomfly -or $Handoff -ne 'Disconnect')) {
    throw '-ReconnectAfterOfflineDeath requires -Gloomfly -Handoff Disconnect.'
}
if ($HostProfile -eq $GuestProfile) { throw 'Combat smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$slots = @{ $HostProfile = 1; $GuestProfile = 2 }
$manifests = @{}
$started = [Collections.Generic.List[string]]::new()
$target = if ($Gloomfly) { 'Gloomfly(Clone)[0]' } else { 'MossBone Crawler (1)[0]' }
$authority, $replica = if ($GuestFirst) { $GuestProfile, $HostProfile } else { $HostProfile, $GuestProfile }

function Wait-Log([string]$profile, [string]$pattern, [int]$after = 0) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) { throw "Profile $profile exited early." }
        $found = Select-String -LiteralPath $manifest.liveBepInExLog -Pattern $pattern |
            Where-Object LineNumber -GT $after | Select-Object -First 1
        if ($found) {
            $found.Line | Out-Host
            return $found.LineNumber
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile for $pattern. Log: $($manifest.liveBepInExLog)"
}

function Read-Enemy([string]$profile) {
    $inventory = & $debug -Profile $profile -Slot $slots[$profile] -CombatInventory
    $state = Get-Content -LiteralPath $inventory -Raw | ConvertFrom-Json
    if ($Gloomfly) {
        $source = $state.spawnSources | Where-Object path -CEQ 'Gloomfly Cocoon S (3)[0]'
        if ($source.fly) { $state.enemies | Where-Object gameObjectId -EQ $source.fly.id }
    }
    else { $state.enemies | Where-Object path -CEQ $target }
}

function Move-To([string]$profile, [string]$from, [string]$scene) {
    $entry = if ($scene -eq 'Abyss_02') { 'left1' } else { 'right1' }
    & $debug -Profile $profile -Slot $slots[$profile] -FromScene $from -Scene $scene -Gate $entry | Out-Host
}

function Strike([string]$profile, [string]$path = $target) {
    & $debug -Profile $profile -Slot $slots[$profile] -CombatAttack $path | Out-Host
}

$testError = $null
try {
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $launch = & $start -Profile $profile -RoomTest -Configuration Release
        $launch | Out-Host
        $started.Add($profile)
        $manifestLine = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        $manifests[$profile] = Get-Content -Raw -LiteralPath $manifestLine.Substring('Run manifest: '.Length) | ConvertFrom-Json
        & $debug -Profile $profile -Load -Slot $slots[$profile] | Out-Host
        [void](Wait-Log $profile 'event=hero\.ready .*scene="Tut_01" .*ready=true')
    }
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) { throw 'Combat test isolation or build identity mismatch.' }

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        & $debug -Profile $profile -RoomAction Join -RoomArgument $Port | Out-Host
        [void](Wait-Log $profile '\[room\] client\.connected localConnection=1')
    }
    if ($Gloomfly) {
        Move-To $authority Tut_01 Abyss_02
        $dormant = Read-Enemy $authority
        if ($dormant.hp -ne 50 -or $dormant.active) { throw 'Authority is missing its dormant native Gloomfly.' }
        [void](Wait-Log $authority '\[combat\] authority .*epoch=1 hp=50$')
        Move-To $replica Tut_01 Abyss_02
        if ((Read-Enemy $replica).active) { throw 'Replica activated before native hatch.' }
        & $debug -Profile $authority -Slot $slots[$authority] -ApproachCocoon | Out-Host
        [void](Wait-Log $authority '\[combat\] publish .*rev=1 hp=50 .*life=Alive$')
        $live = Wait-Log $replica '\[combat\] snapshot .*rev=1 hp=50 life=Alive$'
        $fly = Read-Enemy $replica
        if (!$fly.active -or $fly.hp -ne 50 -or $fly.bodyType -ne 'Kinematic' -or !$fly.colliders) {
            throw 'Replica did not activate its native Gloomfly with its colliders.'
        }
        if ($fly.objectId -eq 0) { throw 'Replica native object identity unavailable.' }
        [void](Wait-Log $authority '\[room\] avatar .*scene=Abyss_02 visible=True')
        Strike $replica
        [void](Wait-Log $authority 'event=combat\.damage .*enemy="Gloomfly.*owner=remote:\d+ attack=Nail hpBefore=50 hpAfter=45 dead=False$')
        $damaged = Wait-Log $replica '\[combat\] snapshot .*rev=2 hp=45 life=Alive$' $live
        Move-To $replica Abyss_02 Tut_01
        Move-To $replica Tut_01 Abyss_02
        [void](Wait-Log $replica '\[combat\] snapshot .*rev=2 hp=45 life=Alive$' $damaged)
        $lateFly = Read-Enemy $replica
        if (!$lateFly.active -or $lateFly.hp -ne 45) { throw 'Late join did not recreate the activated Gloomfly state.' }
        if ($Retirement) {
            $flyBefore = Read-Enemy $authority
            & $debug -Profile $authority -RoomAction Combat-Retire | Out-Host
            $retired = Wait-Log $replica '\[combat\] snapshot .*epoch=1 rev=3 hp=0 life=Retired$'
            & $debug -Profile $authority -RoomAction Combat-Retired-Traffic | Out-Host
            & $debug -Profile $replica -RoomAction Combat-Retired-Traffic | Out-Host
            foreach ($kind in 'Publish', 'Pose', 'HitRequest') {
                [void](Wait-Log $HostProfile "\[combat\] retired\.traffic kind=$kind epoch=1 entity=9223372036854775808$")
            }
            $terminal = Read-Enemy $replica
            if (!$terminal -or $terminal.active -or !$terminal.dead -or $terminal.hp -ne 0 -or $terminal.colliders) {
                throw 'A retired replica still has active hitboxes or accepted an old update.'
            }
            $replicaLog = Get-Content -LiteralPath $manifests[$replica].liveBepInExLog
            if ($replicaLog | Select-Object -Skip $retired | Select-String '\[combat\] snapshot .*epoch=1 .*life=Alive$') {
                throw 'Replica accepted a resurrection after retirement.'
            }
            Move-To $authority Abyss_02 Tut_01
            [void](Wait-Log $replica '\[combat\] authority .*epoch=2 hp=0$')
            Move-To $authority Tut_01 Abyss_02
            [void](Wait-Log $authority '\[combat\] snapshot .*epoch=2 rev=3 hp=0 life=Retired$')
            & $debug -Profile $authority -Slot $slots[$authority] -ApproachCocoon | Out-Host
            $late = Read-Enemy $authority
            if (!$late -or $late.active -or !$late.dead -or $late.hp -ne 0 -or $late.colliders) {
                throw 'Handoff or late re-entry activated the retired entity.'
            }
            Move-To $authority Abyss_02 Tut_01
            Move-To $replica Abyss_02 Tut_01
            Move-To $authority Tut_01 Abyss_02
            [void](Wait-Log $authority '\[combat\] authority .*epoch=3 hp=50$')
            & $debug -Profile $authority -Slot $slots[$authority] -ApproachCocoon | Out-Host
            [void](Wait-Log $authority '\[combat\] publish .*epoch=3 rev=1 hp=50 .*life=Alive$')
            $fresh = Read-Enemy $authority
            if (!$fresh.active -or $fresh.dead -or $fresh.hp -ne 50 -or $fresh.gameObjectId -eq $flyBefore.gameObjectId) {
                throw 'Fresh encounter failed to create a new native fly under the new epoch.'
            }
            Write-Output "Retirement passed (epoch 1 -> 2 tombstone, epoch 3 new native instance $($fresh.gameObjectId))."
            return
        }
        if ($ReconnectAfterOfflineDeath) { $beforeDisconnect = Read-Enemy $authority }
        if ($Handoff -eq 'Scene') { Move-To $authority Abyss_02 Tut_01 }
        else { & $debug -Profile $authority -RoomAction Leave | Out-Host }
        [void](Wait-Log $replica '\[combat\] authority .*epoch=2 hp=45$')
        if ($ReconnectAfterOfflineDeath) {
            [void](Wait-Log $authority '\[room\] client\.disconnected localConnection=1')
            $offlineFly = Read-Enemy $authority
            if ($offlineFly -and !$offlineFly.dead) {
                & $debug -Profile $authority -Slot $slots[$authority] -SpikeOfflineFly | Out-Host
            }
            [void](Wait-Log $authority 'event=combat\.damage .*enemy="Gloomfly.* attack=Spikes .*dead=True$')
            $offlineFly = Read-Enemy $authority
            if ($offlineFly -and !$offlineFly.dead) { throw 'Offline fly still alive before reconnect.' }
        }
        Strike $replica
        $hitLine = Wait-Log $replica 'event=combat\.damage .*enemy="Gloomfly.*owner=local attack=Nail hpBefore=45 hpAfter=(?:[1-3]?\d|4[0-4]) dead=False$'
        $log = Get-Content -LiteralPath $manifests[$replica].liveBepInExLog
        if ($log[$hitLine - 1] -notmatch 'hpAfter=(\d+)') { throw 'Cannot read settled Gloomfly HP.' }
        $settledHp = [int]$Matches[1]
        if ($Handoff -eq 'Scene') { Move-To $authority Tut_01 Abyss_02 }
        elseif ($ReconnectAfterOfflineDeath) {
            & $debug -Profile $authority -RoomAction Join -RoomArgument $Port | Out-Host
            [void](Wait-Log $authority '\[room\] client\.connected localConnection=2')
            [void](Wait-Log $authority '\[combat\] gloomfly\.restored .*epoch=2 rev=3 ')
        }
        else {
            # Offline AI can hit native spikes before reconnect. Reload its authored room
            # through a fresh visit so a destroyed offline instance is never reused.
            Move-To $authority Abyss_02 Tut_01
            & $debug -Profile $authority -RoomAction Join -RoomArgument $Port | Out-Host
            [void](Wait-Log $authority '\[room\] client\.connected localConnection=2')
            Move-To $authority Tut_01 Abyss_02
        }
        [void](Wait-Log $authority "\[combat\] snapshot .*epoch=2 rev=3 hp=$settledHp life=Alive$")
        $recovered = Read-Enemy $authority
        if ($recovered.hp -ne $settledHp -or !$recovered.active -or $recovered.dead) {
            throw 'Successor HP did not reach a living replica.'
        }
        if ($ReconnectAfterOfflineDeath -and ($recovered.gameObjectId -eq $beforeDisconnect.gameObjectId -or
            $recovered.bodyType -ne 'Kinematic' -or !$recovered.colliders)) {
            throw 'Same-scene recovery did not bind a fresh, usable native object.'
        }
        if ($ReconnectAfterOfflineDeath) {
            $afterRecovery = @(Get-Content -LiteralPath $manifests[$replica].liveBepInExLog).Count
            Strike $authority $recovered.path
            [void](Wait-Log $replica "event=combat\.damage .*enemy=`"Gloomfly.*owner=remote:\d+ attack=Nail hpBefore=$settledHp hpAfter=\d+ dead=False$" $afterRecovery)
        }
        if ($DynamicDeath) {
            Move-To $authority Abyss_02 Tut_01
            $after = @(Get-Content -LiteralPath $manifests[$replica].liveBepInExLog).Count
            for ($attempt = 0; $attempt -lt 16; $attempt++) {
                $fly = Read-Enemy $replica
                if (!$fly -or $fly.dead -or !$fly.active) { break }
                Strike $replica
                Start-Sleep -Milliseconds 750
            }
            [void](Wait-Log $replica '\[combat\] publish .*epoch=2 .*hp=0 .*life=(?:Dead|Retired)$' $after)
            $beforeReentry = @(Get-Content -LiteralPath $manifests[$authority].liveBepInExLog).Count
            Move-To $authority Tut_01 Abyss_02
            [void](Wait-Log $authority '\[combat\] snapshot .*epoch=2 .*hp=0 life=(?:Dead|Retired)$' $beforeReentry)
            $lateFly = Read-Enemy $authority
            if (!$lateFly -or $lateFly.active -or !$lateFly.dead -or $lateFly.hp -ne 0) {
                throw 'Late join did not apply the dynamic terminal state.'
            }
            & $debug -Profile $authority -Slot $slots[$authority] -ApproachCocoon | Out-Host
            Start-Sleep -Milliseconds 750
            $lateFly = Read-Enemy $authority
            if (!$lateFly -or $lateFly.active -or !$lateFly.dead) { throw 'The late-joining cocoon revived its retired fly.' }
        }
    } else {
        Move-To $authority Tut_01 Tut_02
        if ((Read-Enemy $authority).hp -ne 10) { throw 'Wrong initial authority HP.' }
        [void](Wait-Log $authority '\[combat\] authority .*epoch=1 hp=10$')

        Move-To $replica Tut_01 Tut_02
        [void](Read-Enemy $replica)
        $initial = Wait-Log $replica '\[combat\] snapshot .*rev=1 hp=10 life=Alive$'
        [void](Wait-Log $authority '\[room\] avatar .*scene=Tut_02 visible=True')
        Strike $replica
        [void](Wait-Log $authority 'event=combat\.damage .*enemy="MossBone Crawler \(1\)\[0\]" .*owner=remote:\d+ attack=Nail hpBefore=10 hpAfter=5 dead=False$')
        $damaged = Wait-Log $replica '\[combat\] snapshot .*rev=2 hp=5 life=Alive$' $initial
        $replicaCrawler = Read-Enemy $replica
        if ($replicaCrawler.hp -ne 5) { throw 'Replica native HP does not match the applied snapshot.' }
        if ($replicaCrawler.bodyType -ne 'Kinematic' -or !$replicaCrawler.colliders -or
            $replicaCrawler.behaviours -cnotcontains 'Crawler:False') { throw 'Replica is running local AI or missing its collision setup.' }

        Move-To $replica Tut_02 Tut_01
        Move-To $replica Tut_01 Tut_02
        [void](Wait-Log $replica '\[combat\] snapshot .*rev=2 hp=5 life=Alive$' $damaged)
        if ((Read-Enemy $replica).hp -ne 5) { throw 'Late join after damage did not restore native HP.' }

        if ($Handoff -eq 'Scene') { Move-To $authority Tut_02 Tut_01 }
        else { & $debug -Profile $authority -RoomAction Leave | Out-Host }
        [void](Wait-Log $replica '\[combat\] authority .*epoch=2 hp=5$')
        Strike $replica
        [void](Wait-Log $replica 'event=combat\.damage .*enemy="MossBone Crawler \(1\)\[0\]" .*owner=local attack=Nail hpBefore=5 hpAfter=-?\d+ dead=True$')
        [void](Wait-Log $replica '\[combat\] publish .*epoch=2 rev=3 hp=0 dead=True .*life=Dead$')

        if ($Handoff -eq 'Scene') { Move-To $authority Tut_01 Tut_02 }
        else { & $debug -Profile $authority -RoomAction Join -RoomArgument $Port | Out-Host }
        [void](Wait-Log $authority '\[combat\] snapshot .*epoch=2 rev=3 hp=0 life=Dead$')
        $crawler = Read-Enemy $authority
        if (!$crawler.dead -or $crawler.active -or $crawler.hp -ne 0) { throw 'Late-joining replica did not apply the tombstone.' }
    }
} catch {
    $testError = $_
    throw
} finally {
    $started.Reverse()
    $quitErrors = @()
    foreach ($profile in $started) {
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { $quitErrors += "${profile}: $($_.Exception.Message)" }
    }
    if ($quitErrors.Count) {
        if (!$testError) { throw ($quitErrors -join "`n") }
        Write-Warning ($quitErrors -join "`n")
    }
}
if ($Gloomfly) { Write-Output "Gloomfly smoke passed ($Handoff handoff, first arrival $authority, dynamic death $DynamicDeath)." }
else { Write-Output "Combat smoke passed ($Handoff handoff, first arrival $authority)." }
