param(
    [string]$HostProfile = 'final-combat7-a',
    [string]$GuestProfile = 'final-combat7-b',
    [ValidateRange(1024, 65535)][int]$Port = 28211,
    [switch]$NewGame,
    [switch]$NativeTrajectory
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Projectile smoke needs two isolated profiles.' }
$start = Join-Path $PSScriptRoot 'Start-Debug.ps1'
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$slots = @{ $HostProfile = 1; $GuestProfile = 2 }
$manifests = @{}
$started = [Collections.Generic.List[string]]::new()
$area = 'Mosstown_02'
$neighbor = 'Mosstown_01'

function Wait-Log([string]$profile, [string]$pattern, [int]$after = 0) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) { throw "Profile $profile exited early." }
        $found = Select-String -LiteralPath $manifest.liveBepInExLog -Pattern $pattern |
            Where-Object LineNumber -GT $after | Select-Object -First 1
        if ($found) { $found.Line | Out-Host; return $found }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile for $pattern. Log: $($manifest.liveBepInExLog)"
}

function Action([string]$profile, [string]$name, [string]$argument = '') {
    $params = @{ Profile = $profile; Slot = $slots[$profile]; RoomAction = $name }
    if ($argument.Length -gt 0) { $params.RoomArgument = $argument }
    & $debug @params | Out-Host
}

function Read-Shots([string]$profile) {
    $path = & $debug -Profile $profile -Slot $slots[$profile] -RoomAction Projectiles
    $state = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    Write-Host "$profile $($state | ConvertTo-Json -Depth 5 -Compress)"
    return $state
}

function Warp([string]$profile, [string]$from, [string]$to, [string]$gate) {
    & $debug -Profile $profile -Slot $slots[$profile] -FromScene $from -Scene $to -Gate $gate | Out-Host
}

function Last-Line([string]$profile) {
    return @(Get-Content -LiteralPath $manifests[$profile].liveBepInExLog).Count
}

function Wait-Shot([string]$profile, [string]$role, [int]$epoch, [int]$after = 0) {
    $match = Wait-Log $profile "\[projectile\] launch role=$role visit=\d+ epoch=$epoch shot=(\d+) instance=(-?\d+)$" $after
    return [pscustomobject]@{
        line = $match.LineNumber
        id = [uint32]$match.Matches[0].Groups[1].Value
        instance = [int]$match.Matches[0].Groups[2].Value
    }
}

$testError = $null
try {
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $launch = & $start -Profile $profile -RoomTest -Configuration Release
        $launch | Out-Host
        $started.Add($profile)
        $manifestLine = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        $manifests[$profile] = Get-Content -Raw -LiteralPath $manifestLine.Substring('Run manifest: '.Length) | ConvertFrom-Json
        if (!$manifests[$profile].windowVisibleAtStartup -or !$manifests[$profile].audioMutedAtStartup) { throw 'Startup was not visible and muted.' }
        if ($NewGame) {
            & $debug -Profile $profile -Slot $slots[$profile] -NewGame | Out-Host
            & $debug -Profile $profile -Save | Out-Host
        } else { & $debug -Profile $profile -Slot $slots[$profile] -Load | Out-Host }
        [void](Wait-Log $profile 'event=hero\.ready .*scene="Tut_01" .*ready=true')
    }
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) { throw 'Projectile test isolation or build identity mismatch.' }

    Action $HostProfile Host $Port
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        Action $profile Join $Port
        [void](Wait-Log $profile '\[room\] client\.connected localConnection=1')
    }
    Warp $HostProfile Tut_01 $area bot2
    [void](Wait-Log $HostProfile '\[projectile\] bound visit=\d+$')
    [void](Wait-Log $HostProfile '\[combat\] authority .*epoch=1 hp=15$')
    Warp $GuestProfile Tut_01 $area bot2
    [void](Wait-Log $GuestProfile '\[projectile\] bound visit=\d+$')
    [void](Wait-Log $GuestProfile '\[combat\] snapshot .*epoch=1 .*hp=15 life=Alive$')

    if ($NativeTrajectory) { Action $GuestProfile Projectile-Contact trajectory }
    else { Action $GuestProfile Projectile-Contact }
    $cursor = Last-Line $GuestProfile
    if ($NativeTrajectory) { Action $HostProfile Projectile-Spit open-air }
    else { Action $HostProfile Projectile-Spit }
    $firstHost = Wait-Shot $HostProfile authority 1
    $firstGuest = Wait-Shot $GuestProfile replica 1 $cursor
    if ($firstHost.id -ne $firstGuest.id) { throw 'Launch identity disagreed between clients.' }
    if ($NativeTrajectory) {
        [void](Wait-Log $GuestProfile "\[projectile\] probe\.trajectory shot=$($firstGuest.id) overlap=False " $firstGuest.line)
        [void](Wait-Log $GuestProfile "\[projectile\] probe\.physics shot=$($firstGuest.id)$" $firstGuest.line)
    }
    $damage = Wait-Log $GuestProfile "\[projectile\] hero\.damage .*epoch=1 shot=$($firstGuest.id) hpBefore=(\d+) hpAfter=(\d+)$" $firstGuest.line
    if ([int]$damage.Matches[0].Groups[1].Value - [int]$damage.Matches[0].Groups[2].Value -ne 1) {
        throw 'The native Glob Bullet did not settle one mask of damage on the replica.'
    }
    Action $HostProfile Projectile-Traffic repeat
    [void](Wait-Log $HostProfile '\[projectile\] server rejected kind=ProjectileLaunch .*epoch=1')
    $hostCursor = Last-Line $HostProfile
    Action $HostProfile Projectile-Traffic retire-first
    $rejected = Wait-Log $HostProfile '\[projectile\] server rejected kind=ProjectileLaunch .*epoch=1 shot=(\d+)$' $hostCursor
    $blockedId = $rejected.Matches[0].Groups[1].Value
    [void](Wait-Log $HostProfile "\[projectile\] server accepted kind=ProjectileRetire .*epoch=1 shot=$blockedId$" $hostCursor)
    [void](Wait-Log $HostProfile "\[projectile\] retire .*epoch=1 shot=$($firstHost.id) .*reason=pool" $firstHost.line)
    [void](Wait-Log $GuestProfile "\[projectile\] retire .*epoch=1 shot=$($firstGuest.id) .*active=False hitbox=False$" $firstGuest.line)
    $afterRetirement = Read-Shots $GuestProfile
    if ($afterRetirement.shots.Count -ne 0) { throw 'The first volley left active projectiles on the guest.' }

    $reused = $false
    Action $HostProfile Projectile-Hold
    Action $GuestProfile Projectile-Hold
    $hostCursor = Last-Line $HostProfile
    for ($index = 0; $index -lt 5; $index++) {
        Action $HostProfile Projectile-Spit
        $next = Wait-Shot $HostProfile authority 1 $hostCursor
        $hostCursor = Last-Line $HostProfile
        if ($next.id -ne $firstHost.id -and $next.instance -eq $firstHost.instance) { $reused = $true; break }
        [void](Wait-Log $HostProfile "\[projectile\] retire .*epoch=1 shot=$($next.id) .*reason=pool" $next.line)
    }
    if (!$reused) { throw 'The native pool did not lend the same instance a second time.' }

    # Leave from the original authority and confirm that the same old launch is rejected
    # independently by its old visit and by its old authority epoch.
    $handoffShot = Wait-Shot $GuestProfile replica 1 $firstGuest.line
    if ((Read-Shots $GuestProfile).shots.Where({ $_.id -eq $handoffShot.id -and $_.hitbox }).Count -ne 1) {
        throw 'The handoff shot was not an active native hitbox before departure.'
    }
    Warp $HostProfile $area $neighbor top1
    [void](Wait-Log $GuestProfile '\[combat\] authority .*epoch=2 hp=15$')
    [void](Wait-Log $GuestProfile "\[projectile\] retire .*epoch=1 shot=$($handoffShot.id) .*reason=epoch hadHitbox=True active=False hitbox=False$" $handoffShot.line)
    if ((Read-Shots $GuestProfile).shots.Count -ne 0) { throw 'The successor kept old hitboxes.' }
    $cursor = Last-Line $HostProfile
    Warp $HostProfile $neighbor $area bot1
    [void](Wait-Log $HostProfile '\[combat\] snapshot .*epoch=2 .*hp=15 life=Alive$' $cursor)
    Action $HostProfile Projectile-Traffic stale-epoch
    Action $HostProfile Projectile-Traffic stale-visit
    [void](Wait-Log $HostProfile '\[projectile\] server scope-rejected kind=ProjectileLaunch .*epoch=1' $cursor)
    [void](Wait-Log $HostProfile '\[projectile\] server scope-rejected kind=ProjectileLaunch .*epoch=2' $cursor)
    if ((Read-Shots $HostProfile).shots.Count -ne 0) { throw 'Old projectiles reappeared on late re-entry.' }
    $cursor = Last-Line $HostProfile
    Action $GuestProfile Projectile-Spit
    [void](Wait-Shot $GuestProfile authority 2)
    [void](Wait-Shot $HostProfile replica 2 $cursor)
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
Write-Output 'Projectile smoke passed.'
