# Dot-sourced only for Test-Skins.ps1 -Lifecycle. Capture both real gameplay
# traces before Assert-SkinView deliberately visits the animation cache.
function Wait-LifecycleReady([string]$profile, [string]$scene) {
    $arrived = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; connected = $true; roomReady = $true; heroCanInput = $true
    } 25
    if (!$arrived.data.matched) { throw "$profile did not regain control in $scene" }
}

function Invoke-LifecycleAction([string]$name, [array]$plan, [string]$scene, [string]$baseline) {
    $steps = @(@{ ms = 250; keys = @() }) + $plan + @(@{ ms = 950; keys = @() })
    $results = Invoke-RoomRpcParallel @(foreach ($client in @($hostRun.Data,$guestRun.Data)) {
        @{ RunData = $client; Method = 'input.route'; Params = @{ scene = $scene; traceSkin = $true; steps = $steps }; TimeoutSeconds = 30 }
    })
    $report.actions[$name] = @{}
    foreach ($result in $results) {
        $profile = if ($result.data.slot -eq 1) { $HostProfile } else { $GuestProfile }
        $report.actions[$name][$profile] = $result.data
        Assert-LiveAction $profile $name $result.data $report.cases["$baseline-$profile"]
    }
    if ($report.actions[$name].Count -ne 2) { throw "Missing a participant's $name route" }
    if ($name -eq 'nativeAttack') { Capture-ReusedFrames "t4-$name" }
    else { Capture-LifecycleFrames "t4-$name" }
}

function Assert-LiveAction([string]$profile, [string]$name, $route, $before) {
    $localFp, $remoteFp = if ($profile -eq $HostProfile) { $wpFp, $guestFp } else { $guestFp, $wpFp }
    $crest = if ($name -in 'crestAttack','nativeAttack','restoredAttack') { 'Wanderer' } else { 'Hunter' }
    $shots = @($route.skinTrace | Where-Object shot)
    foreach ($frame in $shots) { Copy-Item -LiteralPath $frame.shot -Destination (Join-Path $artifact "live-$name-$profile.png") }
    $trace = $route.gameplayTrace
    $reached = switch ($name) {
        run { $trace | Where-Object { 'Left' -in $_.keys -and $_.grounded -and $_.vx -lt -1 } }
        airborne { $trace | Where-Object { 'Jump' -in $_.keys -and !$_.grounded -and $_.vy -gt 0 } }
        dash { $trace | Where-Object { 'Dash' -in $_.keys -and $_.dashing } }
        default { $trace | Where-Object { 'Attack' -in $_.keys -and $_.attacking } }
    }
    Assert-True "$name $profile reached native state, recorded live screenshot and completed input" (
        $route.phase -eq 'finished' -and $route.applyCalls -gt 0 -and $reached -and $shots.Count -eq 1 -and $route.grounded -and
        $shots[0].crest -ceq $crest -and $shots[0].peerCrest -ceq $crest -and
        $shots[0].myView -ceq $before.status.myView -and $shots[0].receipt -ceq $before.status.receipt)
    $weapon = if ($crest -eq 'Wanderer') { 'Hornet CrestWeapon Dagger Cln' } else { 'Knight' }
    foreach ($side in 'local','remote') {
        $fp = if ($side -eq 'local') { $localFp } else { $remoteFp }
        $native = $side -eq 'remote' -and $before.status.myView -eq 'Disabled'
        $origin = if ($side -eq 'local') { $before.'skin-frames'.live } else { $before.'remote-skin-frames'.live }
        $samples = @($route.skinTrace | ForEach-Object { $_.$side })
        $bad = @($samples | Where-Object {
            $_.body -ne $origin.body -or $_.slot -notin 0..3 -or !$_.textureId -or !$_.sourceId -or
            $_.key -cnotin @('Knight',$weapon) -or
            ($native -and ($_.texture -cne "atlas$($_.slot)" -or ($_.key -ne 'Knight' -and $_.textureId -ne $_.nativeId))) -or
            (!$native -and $_.texture -cne "scskin:${fp}:$($_.key):atlas$($_.slot)") -or
            (($_.key -eq 'Knight' -or $side -eq 'local') -and $_.textureId -ne $_.sourceId) -or
            ($side -eq 'remote' -and $_.container -ne $origin.container) -or
            (($_.player -eq $before.variant.peer) -ne ($side -eq 'remote'))
        })
        $clips = @($samples.clip | Sort-Object -Unique) -join ', '
        $active = switch ($name) {
            run { $samples | Where-Object { $_.clip -match 'Run|Walk' -and $_.x -lt ($samples[0].x - 0.2) } }
            airborne { $samples | Where-Object { $_.clip -match 'Jump|Airborne|Fall' -and $_.y -gt ($samples[0].y + 0.2) } }
            dash { $samples | Where-Object { $_.clip -match 'Dash|Sprint' -and $_.x -lt ($samples[0].x - 0.2) } }
            default { $samples | Where-Object { $_.clip -match 'Attack|Slash|Strike' } }
        }
        Assert-True "$name $profile $side action and live renderer ($clips)" (
            @($active | Where-Object visible).Count -gt 0 -and $bad.Count -eq 0)
        if ($name -notmatch 'attack') { continue }
        $effects = @($samples.effects | Where-Object { $_.clip -match 'SlashEffect' -or $_.key -match 'Knight Slash|Hornet CrestWeapon' })
        $mismatch = @($effects | Where-Object {
            !$_.textureId -or !$_.sourceId -or
            ($native -and ($_.texture -cne "atlas$($_.slot)" -or $_.textureId -ne $_.nativeId)) -or
            (!$native -and $_.texture -cne "scskin:${fp}:$($_.key):atlas$($_.slot)")
        })
        $keys = @($effects.key | Sort-Object -Unique) -join ', '
        Assert-True "$name $profile $side live weapon and effects ($keys)" (
            $weapon -cin @($active | Where-Object visible).key -and
            $weapon -cin @($effects | Where-Object { $_.visible -and $_.clip -ceq 'SlashEffect' }).key -and !$mismatch.Count)
    }
}

function Capture-ReusedFrames([string]$stage) {
    # Guest is withholding receipts. Host has disabled viewing, but still shares WP.
    $null = Assert-SkinView $stage $HostProfile $wpFp none Disabled Unknown
    $null = Assert-SkinView $stage $GuestProfile $guestFp $wpFp Matched Disabled
    foreach ($profile in $HostProfile,$GuestProfile) {
        $report.cases["$stage-$profile"].variant = Invoke-SkinMenu $profile 'skin-variant'
    }
}

function Test-SkinReconnect([array]$attack) {
    $before = $report.cases["t4-respawn-$HostProfile"]
    $avatar = $before.'remote-skin-frames'.live
    Send-Chat $GuestProfile '/scskinprobe receipts pause'
    Send-Chat $HostProfile '/scskinprobe teammates off'
    $null = Wait-SkinTexture $HostProfile myView '^Disabled$'
    Send-Chat $HostProfile '/scskinprobe teammates on'
    $report.reconnect = @{}
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $report.reconnect.interrupted = Query-SkinStatus $HostProfile
    } while ($report.reconnect.interrupted.myView -eq 'Loading' -and $report.reconnect.interrupted.atlasLoading -ne 'True' -and [DateTime]::UtcNow -lt $deadline)
    Mark-LogOffset $HostProfile
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-leave' } 20
    $offline = Invoke-RoomRpc $guestRun.Data 'wait.until' @{ timeoutMs = 15000; connected = $false; roomReady = $false } 20
    Assert-True 'Guest disconnected during a new remote application' ($offline.data.matched -and $report.reconnect.interrupted.myView -eq 'Loading' -and
        $report.reconnect.interrupted.atlasLoading -eq 'True' -and [int]$report.reconnect.interrupted.decodes -gt [int]$before.status.decodes)
    $report.reconnect.released = Wait-LogLine $HostProfile '\[skins\] remote\.restoredDefault player=' 20
    $report.reconnect.offline = Wait-SkinTexture $HostProfile peer '^none$'
    $pool = Invoke-SkinMenu $HostProfile "skin-reuse:$($avatar.container)"
    $report.reconnect.pool = $pool
    Assert-True 'Returned slot has four native textures and no peer status' ($pool.body -eq $avatar.body -and
        ($pool.textures -join ',') -ceq 'atlas0,atlas1,atlas2,atlas3' -and !$report.reconnect.offline.remoteTex)
    Send-Chat $HostProfile '/scskinprobe teammates off'
    $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@room-join'; argument = "${Port}:SilkReturn" } 20
    Wait-LifecycleReady $GuestProfile Bellshrine_Enclave
    Capture-ReusedFrames 't4-reused'
    $again = $report.cases["t4-reused-$HostProfile"].'remote-skin-frames'.live
    Assert-True 'SSMP reused the same container and body with native appearance' ($again.container -eq $avatar.container -and $again.body -eq $avatar.body)
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe replay'
    $report.reconnect.replay = Wait-LogLine $HostProfile '\[skins\] probe\.replay accepted=False' 8
    Invoke-LifecycleAction nativeAttack $attack Bellshrine_Enclave t4-reused
    $stillNative = $report.cases["t4-nativeAttack-$HostProfile"]
    Assert-True 'No interrupted load or stale receipt returned on the recycled avatar' (
        $stillNative.'remote-skin-frames'.live.body -eq $avatar.body -and
        $stillNative.status.remoteLoads -eq $report.reconnect.interrupted.remoteLoads -and
        $stillNative.variant.ticket -ceq $report.cases["t4-reused-$HostProfile"].variant.ticket)
    Send-Chat $GuestProfile '/scskinprobe receipts resume'
    Send-Chat $HostProfile '/scskinprobe teammates on'
    Capture-LifecycleFrames 't4-reconnect'
    $after = $report.cases["t4-reconnect-$HostProfile"]
    Assert-True 'New connection and receipt for same recycled body' ($after.variant.connection -ne $before.variant.connection -and
        $after.variant.ticket -cne $before.variant.ticket -and $after.'remote-skin-frames'.live.body -eq $avatar.body)
}
