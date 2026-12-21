[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a', [string]$GuestProfile = 'native-bell-b',
    [switch]$ClashOnly, [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host','guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$fixture = @{
    playerFlags = @{ bindCutscenePlayed = $true; blackThreadWorld = $false }
    stats = @{ needleUpgrades = 4; silk = 9; silkHearts = 1 }
    crest = @{ id = 'Hunter' }; cheats = @{ invincible = $true }
}
$arena = 'Organ_01'
$bossPath = 'Boss Scene[0]/Phantom[0]'
$query = @{
    rootName = 'Boss Scene'; nameRegex = '^(Boss Scene|Phantom|Battle Gate(?: \(1\))?)$'
    includeInactive = $true; includeRenderers = $true; includeRemoteVisibility = $true; limit = 12
    playerDataFields = @('defeatedPhantom','hasParry','disablePause')
}
$roomCase = $null
$phase = 'setup'
function Save-Frame([int]$side, [string]$name, $value) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "$name.json"), (ConvertTo-Json -InputObject $value -Depth 20))
}
function Call-Side([int]$side,[string]$method,[hashtable]$argsMap,[int]$seconds=12) {
    Invoke-RoomRpc $roomCase.Runs[$side].Data $method $argsMap $seconds
}
function Pair([string]$method,[hashtable]$argsMap) {
    Invoke-RoomRpcParallel @(foreach ($i in 0,1) {
        @{ RunData=$roomCase.Runs[$i].Data; Method=$method; Params=$argsMap; TimeoutSeconds=12 }
    }) | ForEach-Object { $_.data }
}
function Control($node) { ($node.fsms | Where-Object name -CEQ 'Control').state }
function Snapshot($view) {
    $actor = $view.objects | Where-Object path -CEQ $bossPath
    $stage = $view.objects | Where-Object name -CEQ 'Boss Scene'
    $gates = @($view.objects | Where-Object name -CLike 'Battle Gate*')
    $blocked = @($gates | Where-Object { @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count }).Count
    [pscustomobject]@{
        ts=$view.ts; phase=$phase; scene=$view.scene; visit=$view.visit; stage=(Control $stage); boss=(Control $actor)
        peer=($view.remoteVisibility | Select-Object -First 1)
        hp=$actor.health.hp; invincible=$actor.health.invincible; clip=$actor.spriteAnimation.clip
        shown=($actor.active -and @($actor.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff -and $_.type -eq 'MeshRenderer' }).Count -gt 0)
        eastOpen=(@($gates | Where-Object { $_.name -ceq 'Battle Gate' -and $_.colliders.active -notcontains $true }).Count -eq 1); gates=$gates.Count; blocked=$blocked; defeated=$view.playerData.defeatedPhantom; parry=$view.playerData.hasParry
        pauseLocked=$view.playerData.disablePause; input=$view.hero.canInput; canAttack=$view.hero.canAttack
        x=$view.hero.x; y=$view.hero.y; dead=$view.hero.dead; scale=$view.timeScale
    }
}
function Record([int]$side,$row) {
    $file = Join-Path $roomCase.CaseDirs[$side] 'timeline.jsonl'
    [IO.File]::AppendAllText($file, (ConvertTo-Json -InputObject $row -Depth 8 -Compress) + [Environment]::NewLine)
}
function Enter-Organ([int]$side) {
    if ($phase -eq 'reentry') {
        $exit = Call-Side $side 'legacy' @{target='Dust_09'; argument='door1'; slot=$side+1} 40
        Save-Frame $side 'exit' $exit
        if ($exit.reply -cnotmatch 'status=arrived actualScene="Dust_09" actualGate="door1"') { throw "Side $side failed to leave Organ_01" }
    }
    # DebugWarp invokes GameManager.BeginSceneTransition with the destination of Dust_09/door1.
    $entry = Call-Side $side 'legacy' @{target=$arena; argument='left1'; slot=$side+1} 40
    Save-Frame $side "$phase-entry" $entry
    if ($entry.reply -cnotmatch 'status=arrived actualScene="Organ_01" actualGate="left1"') { throw "Side $side missed Organ_01/left1" }
    $ready = Call-Side $side 'wait.until' @{scene=$arena;ready=$true;connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=10000}
    if (!$ready.data.matched) { throw "Side $side not ready in $arena" }
}
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'native-phantom' $fixture $false $started -SequentialJoin $true -SkipBuild ([bool]$UsePrebuilt)
    $phase = 'initial'
    foreach ($side in 0,1) {
        Enter-Organ $side
        $view = (Call-Side $side 'scene.query' $query).data
        Save-Frame $side 'before' $view
        $s = Snapshot $view
        Record $side $s
        if ($s.defeated -ne $false -or $s.parry -ne $false -or $s.stage -cne 'Init' -or $s.gates -ne 2 -or $s.blocked -ne 1 -or !$s.eastOpen) {
            throw "Side $side not fresh: $($s | ConvertTo-Json -Compress)"
        }
        $place = Call-Side $side 'legacy' @{target='@combat-approach-phantom'; slot=$side+1}
        Save-Frame $side 'placement' $place
        if ($place.status -cne 'combatApproach') { throw "Side $side placement: $($place.data.error)" }
        $east = $place.data.east
        $land = Call-Side $side 'wait.until' @{scene=$arena;roomReady=$true;heroCanInput=$true;heroOnGround=$true;heroXMin=$east+0.5;heroXMax=$east+3;heroYMin=$place.data.floorY;heroYMax=$place.data.floorY+3;timeoutMs=6000}
        if (!$land.data.matched) { throw "Side $side did not land outside trigger" }
        Save-Frame $side 'combat-before' (Call-Side $side 'legacy' @{target='@combat';slot=$side+1}).data
    }
    if ($ClashOnly) {
        $phase = 'clash'
        $logs = @(foreach ($side in 0,1) { $roomCase.Runs[$side].Data.unityLog })
        $offsets = @(foreach ($log in $logs) { @(Get-Content -LiteralPath $log).Count })
        foreach ($side in 0,1) {
            $other = 1 - $side
            $before = Snapshot (Call-Side $other 'scene.query' $query).data
            $count = 0
            foreach ($variant in 'normal','small') {
                $probe = Call-Side $side 'legacy' @{target='@combat-clash';argument=$variant;slot=$side+1}
                Save-Frame $side "clash-$variant" $probe
                if ($probe.status -cne 'combatClash') { throw "Side $side $variant failed: $($probe.reply)" }
                $count++
                $deadline = [DateTime]::UtcNow.AddSeconds(5)
                do {
                    $played = @(Select-String -LiteralPath $logs[$other] -Pattern '\[clash\] replay ' | Where-Object LineNumber -GT $offsets[$other])
                    if ($played.Count -ge $count) { break }
                    Start-Sleep -Milliseconds 100
                } while ([DateTime]::UtcNow -lt $deadline)
                if ($played.Count -ne $count) { throw "Observer $other expected $count replays, got $($played.Count)" }
                # Separate audible contacts by the native per-clip cooldown and NailClash recovery.
                $ms = [Math]::Max(100,[int]$probe.data.audioLimitMs) + 35
                $trace = Call-Side $other 'input.route' @{scene=$arena;steps=@(@{ms=$ms;keys=@()})}
                Save-Frame $other "observer-$variant" $trace
            }
            $after = Snapshot (Call-Side $other 'scene.query' $query).data
            Save-Frame $other 'clash-observer' @{before=$before;after=$after;events=$played.Line}
            if (!$after.input -or $after.dead -or $after.stage -cne 'Init' -or $after.scale -ne 1 -or
                [Math]::Abs($after.x-$before.x) -gt 0.1 -or [Math]::Abs($after.y-$before.y) -gt 0.1) { throw "Observer $other changed state" }
            if ($played.Count -ne 2) { throw "Observer $other got $($played.Count) replays" }
        }
        foreach ($side in 0,1) {
            $other = 1 - $side
            $sent = @(Select-String -LiteralPath $logs[$side] -Pattern '\[clash\] sent ' | Where-Object LineNumber -GT $offsets[$side])
            $played = @(Select-String -LiteralPath $logs[$other] -Pattern '\[clash\] replay ' | Where-Object LineNumber -GT $offsets[$other])
            if ($sent.Count -ne 2 -or $played.Count -ne 2) { throw "Unexpected clash count from $side" }
            foreach ($small in 'False','True') {
                $match = @($sent.Line | Where-Object { $_ -match "small=$small " })
                if ($match.Count -ne 1) { throw "Missing small=$small from $side" }
                $expected = ($match[0] -split '\[clash\] sent ')[1]
                if (@($played.Line | Where-Object { $_.Contains("replay $expected spark=True audio=True") }).Count -ne 1) { throw "Bad replay of $expected" }
                Write-Host "Clash $side -> $other $expected spark=True audio=True"
            }
        }
        return
    }
    $phase = 'intro'
    $entry = @(Pair 'input.route' @{scene=$arena;steps=@(@{ms=900;keys=@('Left');stopWhen=@{xLte=$east-1}})})
    foreach ($side in 0,1) { Save-Frame $side 'walk' $entry[$side] }
    $peerBefore = @($false,$false); $peerHidden = @($false,$false); $peerRestored = @($false,$false)
    $locked = @($false,$false); $seen = @($false,$false); $done = @($false,$false)
    $last = @('',''); $casts = @(0,0); $strikes = @(0,0); $initialHp = 0; $guestDamage = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $views = @(Pair 'scene.query' $query)
        $states = @(foreach ($side in 0,1) {
            $s = Snapshot $views[$side]; Record $side $s
            if ($s.scene -cne $arena -or $s.dead) { throw "Side $side lost hero or changed scene" }
            if ($s.peer.active -and $s.peer.total -gt 0) {
                if ($phase -eq 'fight' -and $s.input -and $s.peer.visible -gt 0) { $peerBefore[$side] = $true }
                if ($s.boss -in @('Clash Cutscene','Time Freeze','Parry Ready','Get Control') -and $s.pauseLocked) {
                    if ($s.peer.hidden -ne $s.peer.total) { throw "Side $side leaked a remote renderer during $($s.boss)" }
                    $peerHidden[$side] = $true
                }
                if ($s.stage -ceq 'End' -and $s.input -and !$s.pauseLocked -and $s.peer.visible -gt 0) { $peerRestored[$side] = $true }
            }
            if ($s.blocked -eq 2) { $locked[$side] = $true }
            if ($s.shown -and $s.hp -gt 0 -and $s.clip) { $seen[$side] = $true }
            $key = "$($s.stage)/$($s.blocked)/$($s.defeated)/$($s.parry)"
            if ($key -cne $last[$side]) {
                $last[$side] = $key
                Save-Frame $side ("{0}-{1}-{2}" -f $phase,$s.stage,$s.blocked) $views[$side]
                Write-Host "Side $side stage/gates/defeat/parry=$key hp=$($s.hp)"
            }
            $done[$side] = $s.defeated -and $s.parry -and $s.input -and $s.pauseLocked -eq $false -and $s.gates -eq 2 -and !$s.blocked -and $s.scale -ge 0.99
            $s
        })
        $authority = $states[0]
        if ($phase -eq 'intro' -and $authority.stage -ceq 'Start Battle' -and $authority.hp -gt 0) {
            $phase = 'fight'; $initialHp = $authority.hp; $deadline = [DateTime]::UtcNow.AddSeconds(155)
        }
        if ($phase -eq 'fight' -and ($authority.boss -in @('Final Parry','Clash Cutscene','Time Freeze','Parry Ready','Hornet Parry','DC Dash','DC Prepare','Kickback','DC Land') -or $authority.defeated)) {
            $phase = 'finale'; $deadline = [DateTime]::UtcNow.AddSeconds(45)
        }
        if ($phase -eq 'fight') {
            if ($strikes[1] -and !$strikes[0] -and $authority.hp -lt $initialHp) { $guestDamage = $true }
            $attacker = if (!$guestDamage -and $strikes[1] -lt 8) { 1 } else { 0 }
            # At zero HP Phantom must BLOCK a nail while invincible to start FINAL BLOCK.
            if ((!$authority.invincible -or $authority.hp -le 0) -and $states[$attacker].shown -and $states[$attacker].canAttack) {
                $strike = Call-Side $attacker 'legacy' @{target='@combat-attack';argument=$bossPath;slot=$attacker+1}
                Record $attacker @{ts=$authority.ts;attack=$strike.status;hp=$authority.hp;error=$strike.data.error}
                if ($strike.status -eq 'combatAttack') { $strikes[$attacker]++ }
            }
        }
        foreach ($side in 0,1) {
            $state = $states[$side]
            if ($state.defeated -and !$state.parry) { throw "Side $side received defeat without Cross Stitch" }
            if ($state.boss -ceq 'Fail Hit') { throw "Side $side failed final parry" }
            if ($state.boss -ceq 'Parry Ready' -or $state.boss -in @('UI Msg','Get Control')) {
                $key = if ($state.boss -ceq 'Parry Ready') { 'QuickCast' } else { 'Dash' }
                $press = Call-Side $side 'input.route' @{scene=$arena;steps=@(@{ms=60;keys=@($key)},@{ms=80;keys=@()})} 25
                Record $side @{ts=$state.ts;key=$key;status=$press.status;trace=$press.data.trace}
                if ($key -eq 'QuickCast' -and $press.data.phase -eq 'finished') { $casts[$side]++ }
            }
        }
        if ($done -notcontains $false -and $peerRestored -notcontains $false) { break }
        Start-Sleep -Milliseconds 90
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Host "Remote visibility: before=$peerBefore hidden=$peerHidden restored=$peerRestored"
    if ($peerBefore -contains $false -or $peerHidden -contains $false -or $peerRestored -contains $false) {
        throw "Missing remote visibility evidence: before=$peerBefore hidden=$peerHidden restored=$peerRestored"
    }
    Write-Host "Phantom: locked=$locked shown=$seen attacks=$strikes guestDamage=$guestDamage parries=$casts done=$done"
    foreach ($side in 0,1) { Save-Frame $side 'aftermath' $views[$side] }
    if ($done -contains $false -or $locked -contains $false -or $seen -contains $false -or !$guestDamage -or $casts -contains 0) {
        throw "Incomplete $phase. Last states: $($states | ConvertTo-Json -Compress)"
    }
    $phase = 'reentry'
    foreach ($side in 0,1) {
        Enter-Organ $side
        $view = (Call-Side $side 'scene.query' $query).data
        Save-Frame $side 'revisited' $view
        $s = Snapshot $view; Record $side $s
        if (!$s.parry -or !$s.defeated -or !$s.input -or $s.blocked -or $s.stage -cne 'Defeated') { throw "Side $side lost completion on reentry" }
    }
    Write-Host 'Phantom passed: guest damage, final parry, both rewards, control, gates and reentry.'
} catch {
    $failure = $_.Exception.Message
    if ($roomCase) {
        foreach ($side in 0,1) {
            try {
                Save-Frame $side 'failure' @{phase=$phase;message=$failure;line=$_.InvocationInfo.ScriptLineNumber}
                Save-Frame $side 'failed-scene' (Call-Side $side 'scene.query' $query 5).data
                Save-Frame $side 'failed-combat' (Call-Side $side 'legacy' @{target='@combat';slot=$side+1} 5).data
            } catch { Write-Warning "Side $side diagnostic: $_" }
        }
    }
    throw
} finally {
    if ($started.Count) { Stop-RoomTestClients $started }
}
