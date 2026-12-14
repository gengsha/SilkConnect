[CmdletBinding(DefaultParameterSetName = 'Static')]
param(
    [Parameter(ParameterSetName = 'Static')][switch]$StaticOnly,
    [string]$GamePath = 'E:/SteamLibrary/steamapps/common/Hollow Knight Silksong',
    [Parameter(Mandatory, ParameterSetName = 'Runtime')][switch]$Run,
    [Parameter(Mandatory, ParameterSetName = 'Runtime')][string]$HostProfile,
    [Parameter(Mandatory, ParameterSetName = 'Runtime')][string]$GuestProfile,
    [Parameter(Mandatory, ParameterSetName = 'Runtime')][string]$HostFixture,
    [Parameter(Mandatory, ParameterSetName = 'Runtime')][string]$GuestFixture,
    [Parameter(ParameterSetName = 'Runtime')][ValidateRange(1024, 65535)][int]$Port = 28385,
    [Parameter(ParameterSetName = 'Runtime')][switch]$Finish,
    [Parameter(ParameterSetName = 'Runtime')][switch]$Handoff,
    [Parameter(ParameterSetName = 'Runtime')][switch]$TracePresentation,
    [Parameter(ParameterSetName = 'Runtime')][switch]$CheckVerticalWarning,
    [Parameter(ParameterSetName = 'Runtime')][switch]$MeasureCombatFrames,
    [Parameter(ParameterSetName = 'Runtime')][ValidateRange(24, 115)][int]$CombatFrameSeconds = 24,
    [Parameter(ParameterSetName = 'Runtime')][switch]$WithAudio
)
$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ParameterSetName -eq 'Static') {
    # One exact bundle, selected installation's Unity version; no client or build access.
    $probe = @'
import hashlib, json, sys
from pathlib import Path
sys.path.insert(0, sys.argv[1])
from silksong_assets import open_scene_bundle, SCENE_BUNDLE_DIRECTORY
from silksong_pickups import transform_path
install = Path(sys.argv[2])
prefix = 'Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]'
def world_position(go):
    tr=next(c.component.read() for c in go.m_Component if c.component.deref().type.name=='Transform')
    point=[0.,0.,0.]
    while True:
        sc=tr.m_LocalScale; q=tr.m_LocalRotation; p=tr.m_LocalPosition
        v=[point[0]*sc.x,point[1]*sc.y,point[2]*sc.z]
        t=[2*(q.y*v[2]-q.z*v[1]),2*(q.z*v[0]-q.x*v[2]),2*(q.x*v[1]-q.y*v[0])]
        point=[p.x+v[0]+q.w*t[0]+q.y*t[2]-q.z*t[1],p.y+v[1]+q.w*t[1]+q.z*t[0]-q.x*t[2],p.z+v[2]+q.w*t[2]+q.x*t[1]-q.y*t[0]]
        if not tr.m_Father.path_id: return [round(v,4) for v in point]
        tr=tr.m_Father.read()
fields = {15:'fsmFloatParams',16:'fsmIntParams',17:'fsmBoolParams',18:'fsmStringParams',19:'fsmGameObjectParams',20:'fsmOwnerDefaultParams',23:'stringParams',24:'fsmObjectParams',28:'fsmVector3Params',37:'fsmVector2Params',41:'fsmArrayParams',31:'fsmEventTargetParams',39:'fsmVarParams'}
def action_summary(state):
    data=state.get('actionData',{}); names=data.get('actionNames',[]); starts=data.get('actionStartIndex',[])
    rows=[]
    for i,name in enumerate(names):
        params={}; end=starts[i+1] if i+1<len(starts) else len(data.get('paramDataType',[]))
        for n in range(starts[i],end):
            field=fields.get(data['paramDataType'][n]); pos=data.get('paramDataPos',[])[n]
            if field and pos<len(data.get(field,[])):
                val=data[field][pos]; params[data['paramName'][n] or ('param_'+str(n))]=val
        rows.append({'action':name.rsplit('.',1)[-1],'params':params})
    return rows
with open_scene_bundle('Belltown_Shrine', install) as (env, version):
    rows=[]; paths={}; fsms={}; transforms={}; chosen={480,823,1106,68,363,730,802,1264,1265,969,970}
    for obj in env.objects:
        if obj.type.name!='GameObject': continue
        go=obj.read(); path=transform_path(go)
        if not (path==prefix or path.startswith(prefix+'/') or obj.path_id in chosen): continue
        paths[obj.path_id]=path
        components=[]
        for item in go.m_Component:
            owner=item.component.deref(); d=owner.read_typetree()
            if owner.type.name=='Transform':
                transforms[obj.path_id]=d
            elif owner.type.name.endswith('Collider2D'):
                components.append({'id':str(owner.path_id),'type':owner.type.name,'enabled':d.get('m_Enabled'),'trigger':d.get('m_IsTrigger'),'size':d.get('m_Size')})
            elif owner.type.name=='MonoBehaviour':
                f=d.get('fsm')
                if isinstance(f,dict) and 'states' in f:
                    fsms[owner.path_id]=f
                    components.append({'id':str(owner.path_id),'fsm':f.get('name'),'states':[s['name'] for s in f['states']],
                        'globalTransitions':f.get('globalTransitions',[]),
                        'variables':{k:[v for v in values if v.get('name') in ('Start Closed','P2 HP','P3 HP','Did Fake Death')] for k,values in f.get('variables',{}).items() if k.endswith('Variables')},
                        'selectedStates':[{'name':s['name'],'transitions':s.get('transitions',[]),'actions':action_summary(s)} for s in f['states'] if any(signal in json.dumps(s) for signal in ('BG CLOSE','SPINNER SEQUENCE END','BATTLE START')) or s.get('name') in ('Init','Unencountered','Encountered','Battle Start','Defeat','Sequence End','Set Sequence Completed','Has Needolin?','Start Needolin Quest','Already Has Needolin','Phase Check','Rage Start 1','Death Stagger','Death Stagger F','Fake Death End','Final Bind Burst','Fade','Fade To Black','Get Needolin','To Memory Scene','State 1','Close','Opened','Close 1','Close 2','Open','Check','Send Event')]})
                elif 'targetScene' in d:
                    components.append({'id':str(owner.path_id),'transition':{'targetScene':d['targetScene'],'entryPoint':d.get('entryPoint'),'isADoor':d.get('isADoor')}})
                elif 'startupPool' in d:
                    components.append({'id':str(owner.path_id),'startupPool':d['startupPool']})
                elif 'hp' in d:
                    components.append({'id':str(owner.path_id),'health':{k:d.get(k) for k in ('hp','isDead','hasSpecialDeath','deathReset','zeroHPEventOverride')}})
        if obj.path_id in chosen or path==prefix or any('fsm' in c for c in components):
            rows.append({'id':str(obj.path_id),'name':go.m_Name,'path':path,'position':world_position(go),'localPosition':transforms.get(obj.path_id,{}).get('m_LocalPosition'),'components':components})
    assert paths[1106]==prefix+'/Spinner Boss[0]'
    assert paths[68]==prefix+'/Gates[0]'
    control=fsms[5669]; boss=fsms[5976]
    assert control['name']=='Control' and boss['name']=='Control'
    states={s['name']:s for s in control['states']}
    assert 'Battle Start' in states and 'Sequence End' in states
    assert 'BG OPEN' in json.dumps(states['Sequence End']) and 'BATTLE START' in json.dumps(states['Battle Start'])
    assert all(fsms[n]['name']=='BG Control' for n in (5661,5690,5706))
    assert all('BG OPEN' in json.dumps(fsms[n]) for n in (5661,5690,5706))
    assert 'Memory_Needolin' in json.dumps(boss) and 'door_wakeOnGround' in json.dumps(boss)
    boss_states={s['name']:s for s in boss['states']}
    assert any(a['action']=='SetHP' and a['params'].get('hp',{}).get('name')=='P3 HP' for a in action_summary(boss_states['Rage Start 1']))
    final_actions=action_summary(boss_states['Final Bind Burst'])
    for flag in ('hasNeedolin','spinnerDefeated'):
        assert any(a['action']=='SetPlayerDataBool' and a['params'].get('boolName',{}).get('value')==flag and a['params'].get('value',{}).get('value')==1 for a in final_actions)
    gate_states={s['name']:s for s in fsms[5617]['states']}
    assert any(a['action']=='PlayerDataBoolTrueAndFalse' and a['params']['trueBool']['value']=='spinnerDefeated' and a['params']['falseBool']['value']=='bellShrineBellhart' for a in action_summary(gate_states['Check']))
    assert any(a['action']=='SendEventByName' and a['params']['sendEvent']['value']=='BG QUICK CLOSE' for a in action_summary(gate_states['Close']))
    catalog=(Path(sys.argv[1]).parent/'src/SilkConnect/Combat/NativeBossCatalog.cs').read_text(encoding='utf-8')
    assert ('simulationRoot: "'+prefix+'"') in catalog
    assert ('barrierRoot: "'+prefix+'/Gates[0]"') in catalog
    bundle=install/'Hollow Knight Silksong_Data'/SCENE_BUNDLE_DIRECTORY/'belltown_shrine.bundle'
    print(json.dumps({'staticChecks':'passed','runtimeAcceptance':'not_run','scene':'Belltown_Shrine','unityVersion':version,
        'bundleSha256':hashlib.sha256(bundle.read_bytes()).hexdigest().upper(),'simulationRoot':prefix,
        'nestedSimulationRoot':True,'objects':rows},ensure_ascii=False))
'@
    $probe | python - $PSScriptRoot $GamePath
    if ($LASTEXITCODE -ne 0) { throw 'Shrine static scene probe failed.' }
    return
}

# Runtime is explicit and reuses an existing matching pair. Never build, launch,
# quit, or replace plugins here; RoomTestSession still verifies both build hashes.
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$bossPath = 'Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]'
$spinnerPath = $bossPath + '/Spinner Boss[0]'
$case = $null
$fixture = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixture.cheats.invincible = $true
$fixture.cheats.infiniteSilk = $false
$fixture.crest = [pscustomobject]@{ id = 'Hunter' }
$fixture.abilities.Needolin = $false
$fixture.abilities.'Beastling Call' = $false # Native upgrade requires Needolin; keep this acquisition fixture coherent.
$fixture.abilities.'Elegy of the Deep' = $false
# Retry entrance fixture: the first conversation is not replaced by synthetic events.
$fixture | Add-Member -Force NoteProperty playerFlags ([pscustomobject]@{
    spinnerDefeated = $false; encounteredSpinner = $true; blackThreadWorld = $false; bellShrineBellhart = $false
})
function Save-Evidence([int]$Side, [string]$Label, $Data) {
    [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$Side] ($Label + '.json')),
        ($Data | ConvertTo-Json -Depth 30), [Text.UTF8Encoding]::new($false))
}
function Combat([int]$Side, [string]$Label = '') {
    $data = (Invoke-RoomRpc $case.Runs[$Side].Data 'legacy' @{ target = '@combat'; slot = $Side + 1 }).data
    if ($Label) { Save-Evidence $Side $Label $data }
    return $data
}
function Native([int]$Side, [string]$Label = '') {
    $data = (Invoke-RoomRpc $case.Runs[$Side].Data 'scene.query' @{
        pathContains = $bossPath; nameRegex = '^(Spinner Boss|Boss Scene|Battle Gate \(2\))$'
        components = @('HealthManager', 'PlayMakerFSM', 'Gate'); includeInactive = $true; includeFsmGraph = $false; limit = 16
        playerDataFields = @('spinnerDefeated', 'encounteredSpinner', 'hasNeedolin', 'hasNeedolinMemoryPowerup')
    }).data
    if ($Label) { Save-Evidence $Side $Label $data }
    if (@($data.objects).Count -ge 16) { throw 'Shrine native query reached its object limit; narrow the query before asserting gameplay.' }
    return $data
}
function Spinner($Data) {
    $actors = @($Data.objects | Where-Object path -eq $spinnerPath)
    if ($actors.Count -ne 1) { throw 'Shrine query did not return exactly one native Spinner actor.' }
    return $actors[0]
}
function Boss($Data) { return @($Data.nativeBosses | Where-Object id -eq 501)[0] }
function Wait-Boss([int]$Side, [scriptblock]$Accept, [string]$Label, [int]$Seconds = 35) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $data = Combat $Side
        if (& $Accept $data) { Save-Evidence $Side $Label $data; return $data }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    Save-Evidence $Side ('failed-' + $Label) $data
    throw "Shrine check '$Label' failed; evidence $($case.CaseDirs[$Side])."
}
function Measure-CombatFrames {
    $seconds = $CombatFrameSeconds
    $start = @(foreach ($side in 0,1) {
        @{ RunData = $case.Runs[$side].Data; Method = 'debug.motion'; Params = @{ seconds = $seconds; frameCounters = $true } }
    })
    $null = Invoke-RoomRpcParallel $start
    Start-Sleep -Seconds $seconds
    $stop = @(foreach ($side in 0,1) {
        @{ RunData = $case.Runs[$side].Data; Method = 'debug.motion'; Params = @{ stop = $true } }
    })
    $reports = @(Invoke-RoomRpcParallel $stop)
    for ($side = 0; $side -lt 2; $side++) {
        $path = $reports[$side].data.path
        if (!$path -or !(Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Shrine combat frame trace missing on side $side."
        }
        $destination = Join-Path $case.CaseDirs[$side] 'combat-frames.json'
        Copy-Item -LiteralPath $path -Destination $destination
        $points = (Get-Content -LiteralPath $destination -Raw | ConvertFrom-Json).frameTimes
        if ($points.Count -lt 2 -or $points[-1] - $points[0] -lt ($seconds - 1)) {
            throw "Shrine combat frame trace on side $side did not cover the measurement window."
        }
        $intervalsMs = @(for ($i = 1; $i -lt $points.Count; $i++) { 1000 * ($points[$i] - $points[$i - 1]) }) | Sort-Object
        $fps = ($points.Count - 1) / ($points[-1] - $points[0])
        $p95 = $intervalsMs[[int][Math]::Ceiling($intervalsMs.Count * .95) - 1]
        Write-Host ('Shrine combat side={0} fps={1:F1} p95={2:F2}ms max={3:F2}ms' -f $side, $fps, $p95, $intervalsMs[-1])
    }
}
function Test-VerticalWarning {
    $start = @(foreach ($side in 0,1) {
        @{ RunData = $case.Runs[$side].Data; Method = 'debug.shrinePresentation'; Params = @{ verticalWarnings = $true } }
    })
    $null = Invoke-RoomRpcParallel $start
    Start-Sleep -Seconds 36
    $stop = @(foreach ($side in 0,1) {
        @{ RunData = $case.Runs[$side].Data; Method = 'debug.shrinePresentation'; Params = @{ stop = $true } }
    })
    $reports = @(Invoke-RoomRpcParallel $stop)
    $warnings = @(@(), @())
    foreach ($side in 0,1) {
        $trace = $reports[$side].data
        Save-Evidence $side 'vertical-warning' $trace
        foreach ($image in @($trace.events | Where-Object kind -eq 'image')) {
            Copy-Item -LiteralPath $image.path -Destination $case.CaseDirs[$side]
        }
        $warnings[$side] = @($trace.events | Where-Object { $_.kind -eq 'verticalWarning' -and $_.shown -and $_.cameraVisible } |
            Group-Object -Property entity, lifecycle | Where-Object Count -ge 3 | ForEach-Object { $_.Group[0] })
    }
    $matched = @($warnings[1] | Where-Object {
        $warning = $_
        @($warnings[0] | Where-Object { $_.entity -eq $warning.entity -and $_.lifecycle -eq $warning.lifecycle }).Count -gt 0
    })
    Write-Host "Shrine visible vertical warnings: authority=$($warnings[1].Count), late entrant=$($warnings[0].Count), matched=$($matched.Count)."
    if ($matched.Count -lt 2 -or !@($matched | Where-Object lifecycle -gt 1).Count) {
        throw 'Expected matching native vertical warnings on both clients, including a reused attack slot.'
    }
}
function Enter-Natively([int]$Side) {
    # top1 is authored at (7,38.5); the open upper gate is at (52.0797,24.8596).
    # Walk/jump to the upper opening and let gravity cross native y<9.8 detection.
    # No transform warp, SetState, BATTLE START, flag write or synthetic death.
    $route = Invoke-RoomRpc $case.Runs[$Side].Data 'legacy' @{
        target = '@encounter-jump-walk'; slot = $Side + 1; argument = '52.08'
    }
    Save-Evidence $Side 'native-approach' $route
    $null = Wait-Boss $Side { param($d) (Boss $d).entered } 'native-entry' 45
}
function Require-SharedHp([int]$Hp, [string]$Label) {
    for ($side = 0; $side -lt 2; $side++) {
        $until = [DateTime]::UtcNow.AddSeconds(10)
        do {
            $sample = Native $side
            $actor = (Spinner $sample)
            if ($actor.health.hp -eq $Hp) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $until)
        Save-Evidence $side $Label $sample
        if ($actor.health.hp -ne $Hp) { throw 'Native Spinner HP did not converge on both clients.' }
    }
}
function Strike-ForDamage([int]$Attacker, [int]$Authority, [string]$Label) {
    $initial = (Spinner (Native $Authority)).health.hp
    $until = [DateTime]::UtcNow.AddSeconds(20)
    $tries = 0
    do {
        $sample = Native $Authority ($Label + '-observe-' + $tries)
        $actor = Spinner $sample
        if ($actor.health.hp -lt $initial) { return [int]$actor.health.hp }
        if ($actor.active -and !$actor.health.invincible -and !$actor.health.dead -and $tries -lt 10) {
            $null = & $debug -Profile $profiles[$Attacker] -Slot ($Attacker + 1) -EncounterStrike $spinnerPath -AttackCount 1 -Label ($Label + '-attempt-' + $tries) -ArchiveDir $case.CaseDirs[$Attacker]
            $tries++
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $until)
    throw "Native Spinner damage did not occur within the bounded attack window ($Label, $tries actual swings)."
}
# The native Can Bind state listens for Cast.WasPressed; passive waiting never
# completes this player-driven ending. Use the real input route, never BIND events.
$bindInputs = @(0, 0)
function Drive-Ending([int]$Side, $Vars, [string]$Label) {
    if ($Vars.state -in @('Can Bind', 'Rebind Ready')) {
        $input = Invoke-RoomRpc $case.Runs[$Side].Data 'input.route' @{ scene = 'Belltown_Shrine'; steps = @(
            @{ ms = 180; keys = @('Cast') }, @{ ms = 250; keys = @() }
        ) } 5
        $bindInputs[$Side]++
        Save-Evidence $Side ($Label + '-native-cast') $input
    } elseif ($Vars.state -eq 'Get Needolin') {
        $input = Invoke-RoomRpc $case.Runs[$Side].Data 'input.route' @{ scene = 'Belltown_Shrine'; steps = @(
            # UIMsgBase waits on InputHandler.WasSkipButtonPressed; QuickCast
            # is one of its native accepted actions (Attack is not on this platform).
            @{ ms = 150; keys = @('QuickCast') }, @{ ms = 350; keys = @() }
        ) } 5
        Save-Evidence $Side ($Label + '-native-message-confirm') $input
    }
}
try {
    $case = Initialize-RoomTestCase $profiles @($HostFixture, $GuestFixture) $Port 'native-shrine' $fixture $true $started $WithAudio.IsPresent -SequentialJoin $true
    Save-Evidence 0 'case' $case
    $gameTarget = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw | ConvertFrom-Json
    for ($side = 0; $side -lt 2; $side++) {
        $caps = (Invoke-RoomRpc $case.Runs[$side].Data 'debug.capabilities').data
        Save-Evidence $side 'build-and-game-identity' ([ordered]@{ capabilities = $caps; launch = $case.Runs[$side].Data })
        if ($caps.gameVersion -ne $gameTarget.gameVersion -or $caps.gameAssemblyMvid -ne $gameTarget.gameAssemblyMvid) {
            throw 'Shrine adapter target changed; review the static evidence before running.'
        }
        # This legacy RPC calls GameManager.BeginSceneTransition into the native top1 entrance.
        $arrival = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = 'Belltown_Shrine'; argument = 'top1'; slot = $side + 1 } 45
        Save-Evidence $side 'native-scene-arrival' $arrival
        $null = Native $side 'before-entry'
    }
    Enter-Natively 1
    $guest = Wait-Boss 1 { param($d) (Boss $d).authority -and (Boss $d).phase -eq 'Fighting' -and @($d.worldObjects | Where-Object { $_.encounter -eq 501 -and $_.prefab -eq 'Boss Scene' -and $_.ready }).Count -eq 1 } 'guest-first-authority'
    $null = Wait-Boss 1 { param($d)
        $boss = Boss $d
        $boss.authority -and $boss.phase -eq 'Fighting' -and $boss.aftermathState -and
            $boss.aftermathState -cnotin @('Init', 'Dormant')
    } 'native-spinner-started'
    $outside = Combat 0 'host-outside'
    if ((Boss $outside).entered) { throw 'Host was admitted before its own native entrance.' }
    $outsideNative = Native 0 'host-outside-native'
    $upperGate = @($outsideNative.objects | Where-Object path -eq ($bossPath + '/Gates[0]/Battle Gate (2)[0]'))[0]
    if (!$upperGate -or @($upperGate.colliders | Where-Object { $_.active -and !$_.trigger }).Count) {
        throw 'The outside visitor cannot cross its authored upper entrance.'
    }
    # A root-only resolver cannot bind this nested driver. Fail before reporting gameplay support.
    if (!@($guest.worldObjects | Where-Object { $_.encounter -eq 501 -and $_.prefab -eq 'Boss Scene' }).Count) {
        throw 'Nested Shrine simulation driver is missing; integrate descendant resolution in EncounterRuntime.SimulationRoots.'
    }
    Enter-Natively 0
    $null = Wait-Boss 0 { param($d) (Boss $d).entered -and !(Boss $d).authority } 'late-native-entry'
    if ($CheckVerticalWarning) { Test-VerticalWarning }
    if ($MeasureCombatFrames) { Measure-CombatFrames }
    if ($TracePresentation) {
        foreach ($side in 0,1) {
            $null = Invoke-RoomRpc $case.Runs[$side].Data 'debug.shrinePresentation'
        }
    }
    $before = Native 1 'before-native-hit'
    $initialHp = (Spinner $before).health.hp
    $hp = Strike-ForDamage 0 1 'native-needle'
    $null = Native 1 'after-native-hit'
    if ($hp -ge $initialHp -or $hp -le 0) { throw 'The actual replica needle did not damage native Spinner.' }
    Require-SharedHp $hp 'shared-native-hp'
    if ($TracePresentation) {
        foreach ($swing in 1..3) {
            $hp = Strike-ForDamage 1 1 "authority-needle-$swing"
            Require-SharedHp $hp "authority-shared-hp-$swing"
        }
    }
    $attempt = (Boss (Combat 1)).attempt
    if ($Handoff) {
        $oldEpoch = (Boss (Combat 1)).epoch
        $null = Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{ target = '@room-leave' }
        $promoted = Wait-Boss 0 { param($d) (Boss $d).authority -and (Boss $d).epoch -gt $oldEpoch -and (Boss $d).attempt -eq $attempt -and (Boss $d).phase -eq 'Fighting' } 'handoff-authority'
        $bad = @($promoted.worldObjects | Where-Object { $_.encounter -eq 501 -and $_.active -and (!$_.ready -or $_.frozen -or !$_.nativeRestored -or $_.restoreError) })
        if ($bad.Count) { throw 'Authority changed but active native actors were not restored and released.' }
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | ForEach-Object { Write-Host $_ }
        $null = Wait-Boss 1 { param($d) (Boss $d).entered -and !(Boss $d).authority -and (Boss $d).attempt -eq $attempt } 'rejoin-existing-attempt'
        $hp = (Spinner (Native 0)).health.hp
        $postHp = Strike-ForDamage 1 0 'post-handoff-native-needle'
        $null = Native 0 'post-handoff-native'
        if ($postHp -ge $hp) { throw 'Promoted Spinner no longer accepts actual native damage.' }
        Require-SharedHp $postHp 'post-handoff-shared-hp'
    }
    if ($Finish) {
        $authoritySide = if ($Handoff) { 0 } else { 1 }
        $attackerSide = 1 - $authoritySide
        $sawFakeDeath = $false
        $finished = $false
        for ($round = 0; $round -lt 180; $round++) {
            $n = Native $authoritySide ('native-phase-' + $round)
            if ($n.scene -ne 'Belltown_Shrine') {
                if ($n.scene -ne 'Memory_Needolin' -or !$n.playerData.spinnerDefeated -or !$n.playerData.hasNeedolin) {
                    throw 'Native final sequence left Shrine without the expected reward/Memory result.'
                }
                $finished = $true; break
            }
            $vars = (Invoke-RoomRpc $case.Runs[$authoritySide].Data 'fsm.act' @{ path = $spinnerPath; fsmName = 'Control'; action = 'getVars' }).data
            Save-Evidence $authoritySide ('phase-vars-' + $round) $vars
            Drive-Ending $authoritySide $vars ('phase-' + $round)
            # The native message confirmation can unload the arena this frame.
            # Observe the next native scene before reading the old encounter again.
            if ($vars.state -eq 'Get Needolin') { Start-Sleep -Milliseconds 250; continue }
            $ledger = Combat $authoritySide ('phase-ledger-' + $round)
            if ((Boss $ledger).attempt -ne $attempt) { throw 'Boss phase incorrectly opened a new encounter attempt.' }
            if ($vars.variables.bools.'Did Fake Death' -and !$n.playerData.spinnerDefeated) {
                $sawFakeDeath = $true
                if ((Boss $ledger).phase -eq 'Completed') { throw 'Native fake death incorrectly completed the Boss ledger.' }
            }
            $actor = (Spinner $n)
            if ($actor.active -and $actor.health.hp -gt 0 -and !$actor.health.dead -and !$actor.health.invincible) {
                $null = & $debug -Profile $profiles[$attackerSide] -Slot ($attackerSide + 1) -EncounterStrike $spinnerPath -AttackCount 1 -Label ('finish-hit-' + $round) -ArchiveDir $case.CaseDirs[$attackerSide]
            } else { Start-Sleep -Milliseconds 300 }
        }
        if (!$finished -or !$sawFakeDeath) { throw 'The native fake-death/refill and final reward/Memory sequence was not fully observed.' }
        for ($side = 0; $side -lt 2; $side++) {
            $until = [DateTime]::UtcNow.AddSeconds(70)
            $memory = $false
            $endingStep = 0
            do {
                $end = Native $side ('local-ending-' + $endingStep)
                if ($end.scene -eq 'Memory_Needolin') {
                    $memory = $end.ready -and $end.playerData.spinnerDefeated -and $end.playerData.hasNeedolin
                    if ($memory) { break }
                } elseif ($end.scene -eq 'Belltown_Shrine') {
                    $vars = (Invoke-RoomRpc $case.Runs[$side].Data 'fsm.act' @{ path = $spinnerPath; fsmName = 'Control'; action = 'getVars' }).data
                    Save-Evidence $side ('local-ending-vars-' + $endingStep) $vars
                    Drive-Ending $side $vars ('local-ending-' + $endingStep)
                } else { throw "Unexpected local ending scene '$($end.scene)'." }
                $endingStep++
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $until)
            Save-Evidence $side 'native-memory-and-reward' $end
            if (!$memory -or $bindInputs[$side] -ne 3) { throw "Visitor $side did not complete three native Bind inputs, grant and Memory transition; inputs=$($bindInputs[$side])." }
        }
    }
    if ($TracePresentation) {
        foreach ($side in 0,1) {
            $trace = (Invoke-RoomRpc $case.Runs[$side].Data 'debug.shrinePresentation' @{stop=$true}).data
            foreach ($image in @($trace.events | Where-Object kind -eq 'image')) {
                Copy-Item -LiteralPath $image.path -Destination $case.CaseDirs[$side]
            }
            Save-Evidence $side 'native-presentation' $trace
            $replicaImpacts = @($trace.events | Where-Object { $_.kind -eq 'impact' -and !$_.latched -and $_.source -eq 'SilkConnect impact source' })
            $flashFrames = @($trace.events | Where-Object kind -eq 'flash' | ForEach-Object frame)
            if ($side -eq 0 -and @($replicaImpacts | Where-Object { $_.frame -in $flashFrames }).Count -lt 3) {
                throw 'Expected three distinct authority Needle impacts to flash the native Spinner on the passive replica.'
            }
        }
    }
    Save-Evidence 0 'result' ([ordered]@{ status = 'passed'; completedUtc = [DateTime]::UtcNow.ToString('o'); entry = 'top1'; handoff = $Handoff.IsPresent; finalMemory = $Finish.IsPresent; attempt = $attempt; nativeBindInputs = $bindInputs; caseDirs = $case.CaseDirs; limitations = @('First-conversation dialogue is not covered.', 'Post-Memory return, completion-before-entry and reopened physical exit still need a dedicated continuation case.') })
    Write-Host "Shrine selected checks passed. Evidence $($case.CaseDirs -join ', ')"
} catch {
    if ($null -ne $case) {
        $message = $_.Exception.Message
        Save-Evidence 0 'result' ([ordered]@{ status = 'failed'; message = $message; caseDirs = $case.CaseDirs })
        for ($side = 0; $side -lt 2; $side++) {
            try { $null = Combat $side 'failure-combat'; $null = Native $side 'failure-native' } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
}
# Reused processes are caller-owned and deliberately remain available for diagnosis.
