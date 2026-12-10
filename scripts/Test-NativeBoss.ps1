[CmdletBinding()]
param(
 [string]$HostProfile='native-cog-a', [string]$GuestProfile='native-cog-b',
 [string]$HostFixture=(Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
 [string]$GuestFixture=(Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'),
 [int]$Port=28369, [string]$UdpCaptureDirectory,
 [ValidateRange(0,1000)][double]$DelayMs=0,
 [ValidateRange(0,1000)][double]$JitterMs=0,
 [ValidateRange(0,0.99)][double]$Loss=0,
 [int]$Seed=410581,
 [switch]$VerifyRenderDepth, [switch]$UsePrebuilt,
 [switch]$MotionEvidence, [switch]$Finish, [switch]$MidPhaseHandoff, [switch]$KeepClients, [switch]$ReuseClients,
 [switch]$VerifyNativeStage, [switch]$TrapdoorOnly
)
$ErrorActionPreference='Stop'
if ($VerifyNativeStage -and (!$VerifyRenderDepth -or !$Finish)) { throw 'Use -VerifyNativeStage with -VerifyRenderDepth and -Finish.' }
if ($TrapdoorOnly -and ($VerifyRenderDepth -or $Finish -or $VerifyNativeStage -or $MidPhaseHandoff)) {
 throw 'Use -TrapdoorOnly without Cog fight options.'
}
if ($JitterMs -gt $DelayMs) { throw 'Jitter cannot exceed delay.' }
if (!$UdpCaptureDirectory -and ($DelayMs -ne 0 -or $JitterMs -ne 0 -or $Loss -ne 0)) {
 throw 'Network conditioning requires -UdpCaptureDirectory.'
}
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'MotionEvidence.ps1')
. (Join-Path $PSScriptRoot 'udp-budget/UdpBudgetHelpers.ps1')
$debug=Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$profiles=@($HostProfile,$GuestProfile)
$started=[Collections.Generic.List[string]]::new()
$fixture=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixture.cheats.invincible=$true
$fixture.crest=[pscustomobject]@{id='Hunter'}
function Inventory([int]$side,[string]$label) {
 $data=(Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target='@combat';slot=$side+1}).data
 if($label){[IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] "$label.json"),($data | ConvertTo-Json -Depth 22))}
 return $data
}
function Wait-Boss([int]$side,[scriptblock]$predicate,[string]$label,[int]$seconds=20) {
 $until=[DateTime]::UtcNow.AddSeconds($seconds)
 do {
  $data=Inventory $side ''
  if(&$predicate $data){return (Inventory $side $label)}
  Start-Sleep -Milliseconds 150
 }while([DateTime]::UtcNow -lt $until)
 $null=Inventory $side "failed-$label"
 throw "Native Cog check '$label' failed. Evidence $($case.CaseDirs[$side])"
}
function Wait-NativeTrapdoor([int]$side, [string]$expected, [string]$label) {
 $until = [DateTime]::UtcNow.AddSeconds(10)
 do {
  $door = (Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
   rootName='song_trap_door'; pathContains='song_trap_door[0]'; components=@('PlayMakerFSM','Collider2D'); includeInactive=$true; limit=24
  }).data
  $fsm = ($door.objects | Where-Object path -CEQ 'song_trap_door[0]').fsms | Where-Object name -CEQ 'Control'
  $terrain = $door.objects | Where-Object path -CEQ 'song_trap_door[0]/Door[0]/Tilt Plat[0]/terrain collider[0]'
  $colliders = @($terrain.colliders | Where-Object { $_ -and !$_.trigger })
  $blocked = @($colliders | Where-Object active).Count -gt 0
  if ($fsm.state -eq $expected -and $colliders.Count -gt 0 -and $blocked -eq ($expected -eq 'Idle')) {
   $door | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "$label.json")
   return
  }
  Start-Sleep -Milliseconds 100
 } while ([DateTime]::UtcNow -lt $until)
 $door | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "failed-$label.json")
 throw "Bone_03 trapdoor expected $expected on side $side, found $($fsm.state), blocked=$blocked."
}
function Enter-NativeTrapdoorScene([int]$side) {
 $null = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target='Bone_03';argument='right1';slot=$side+1} 40
 $ready = Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{timeoutMs=12000;scene='Bone_03';ready=$true;roomReady=$true} 15
 if (!$ready.data.matched) { throw "Bone_03 did not load on side $side." }
}
function Test-NativeTrapdoor {
 Enter-NativeTrapdoorScene 0
 Enter-NativeTrapdoorScene 1
 if($TrapdoorOnly -and $MotionEvidence){
  for($side=0;$side -lt 2;$side++){
   $null=Invoke-RoomRpc $case.Runs[$side].Data 'debug.motion' @{seconds=10;framesOnly=$true}
  }
 }
 Wait-NativeTrapdoor 0 'Idle' 'trapdoor-before'
 Wait-NativeTrapdoor 1 'Idle' 'trapdoor-before'
 # Inject the same receiver event the authored lever emits. The native FSM
 # still runs the animation and disables its own collider on each machine.
 $trigger = Invoke-RoomRpc $case.Runs[0].Data 'fsm.act' @{
  rootName='song_trap_door'; path='song_trap_door[0]'; fsmName='Control'; action='sendEvent'; event='OPEN'
 }
 $trigger | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'trapdoor-event.json')
 Wait-NativeTrapdoor 0 'Deactivate Collider' 'trapdoor-live-open'
 Wait-NativeTrapdoor 1 'Deactivate Collider' 'trapdoor-live-open'
 $null = Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='Bone_14';argument='left1';slot=2} 40
 Enter-NativeTrapdoorScene 1
 Wait-NativeTrapdoor 1 'Activate' 'trapdoor-reentry'
 $guestLog = $case.Runs[1].Data.liveBepInExLog
 $guestLines = @(Get-Content -LiteralPath $guestLog | Select-Object -Skip $case.LogOffsets[$guestLog])
 foreach ($edge in @('OPEN recovery=False','ACTIVATE recovery=True')) {
  if (@($guestLines -match "\[native-stage\] replay target=song_trap_door signal=$edge").Count -ne 1) {
   throw "Expected one guest trapdoor replay of $edge."
  }
 }
 Write-Host 'Bone_03 trapdoor played OPEN on both clients and restored ACTIVATE on guest re-entry.'
}
function Assert-CogPresentation {
 $guestLog = $case.Runs[1].Data.liveBepInExLog
 $guestLines = @(Get-Content -LiteralPath $guestLog | Select-Object -Skip $case.LogOffsets[$guestLog])
 $title = @($guestLines -match '\[boss-cue\] cog title replay key=COGWORK_DANCERS active=True')
 if ($title.Count -ne 1) { throw "Expected one active Cogwork Dancers title on the guest, found $($title.Count)." }
 $titleIndex = [Array]::IndexOf($guestLines,$title[0])
 $swings = @($guestLines | Select-Object -Skip ($titleIndex+1) | Where-Object {
  $_ -match 'cog stage replay target=pendulum_pivot signal=Swing [RL] (In|Out)$'
 })
 $angles = @($guestLines | Select-Object -Skip ($titleIndex+1) | ForEach-Object {
  if ($_ -match 'cog pendulum-motion .*rotation=([\d.,]+)$') { $Matches[1] }
 } | Sort-Object -Unique)
 if ($swings.Count -lt 4 -or $angles.Count -lt 4) { throw 'Guest pendulum did not keep swinging after the title.' }
 foreach ($sideName in 'L','R') {
  $samples = @($guestLines | ForEach-Object {
   if ($_ -match "cog gear-motion target=Wind Up Cogs $sideName signal=(\w+) rotation=([\d.,]+)$") {
    [pscustomobject]@{signal=$Matches[1];angle=$Matches[2]}
   }
  })
  $moving = @($samples | Where-Object signal -eq 'StartAnimation' | Select-Object -ExpandProperty angle -Unique)
  $stopped = @($samples | Where-Object signal -eq 'StopAtCurrentPoint')
  if ($moving.Count -lt 3 -or $stopped.Count -lt 3) { throw "Guest gear $sideName did not rotate and stop." }
 }
 Write-Host "Guest title appeared once and the pendulum completed $($swings.Count) swing transitions after it. Both winding gears moved and stopped."
}
function Walk-In([int]$side) {
 $null=Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target='@encounter-walk';slot=$side+1;argument='40'}
}
$wire=$null
$joinPorts=@($Port,$Port)
try {
 if($UdpCaptureDirectory){
  $wire=Start-UdpScenarioCapture $UdpCaptureDirectory $Port $DelayMs $JitterMs $Loss $Seed
  $joinPorts=$wire.Ports
 }
 $caseName = if($TrapdoorOnly){'native-trapdoor'}else{'native-cog'}
 $case=Initialize-RoomTestCase $profiles @($HostFixture,$GuestFixture) $Port $caseName $fixture $ReuseClients.IsPresent $started -JoinPorts $joinPorts -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin ($VerifyRenderDepth -or $TrapdoorOnly)
 $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'case.json')
 if($TrapdoorOnly){
  Test-NativeTrapdoor
  Write-Host "Evidence $($case.CaseDirs -join ', ')"
  return
 }
 $entryStarted=[DateTime]::UtcNow.ToString('O')
 # Prepare the spectator first for this case so the host can advance from
 # the native entrance immediately, without waiting on another scene load.
 $entryOrder = if($VerifyNativeStage){1,0}else{0,1}
 foreach($i in $entryOrder){
  $null=Invoke-RoomRpc $case.Runs[$i].Data 'legacy' @{target='Cog_Dancers';argument='left1';slot=$i+1} 40
  # Direct native entry can retain outward movement for a few frames. Move clear
  # of left1 immediately, while staying outside the native battle trigger.
  $approach=Invoke-RoomRpc $case.Runs[$i].Data 'input.route' @{scene='Cog_Dancers';steps=@(
   @{ms=1800;keys=@('Right');stopWhen=@{xGte=14}},@{ms=100;keys=@()}
  )} 8
  [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$i] 'native-entrance-clearance.json'),($approach | ConvertTo-Json -Depth 14))
  if($approach.data.scene -ne 'Cog_Dancers'){throw 'Native entrance clearance left Cog_Dancers.'}
 }
 if($VerifyRenderDepth) {
  Walk-In 0
  $null=Wait-Boss 0 {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting'} 'host-native-fight'
  Walk-In 1
  $null=Wait-Boss 1 {param($d) $d.nativeBosses[0].entered -and !$d.nativeBosses[0].authority -and
    @($d.worldObjects | Where-Object samples -gt 1).Count -ge 2} 'guest-native-fight'
  if($MotionEvidence){Start-MotionEvidence $case 'cog-fight'}
  $visibleBeam=$null
  $guestWarnings=[Collections.Generic.List[object]]::new()
  $hostWarnings=[Collections.Generic.List[object]]::new()
  $query=@{nameRegex='^Dancer [AB]$|^Eye Beam(?: Halo(?: Duo)?| CL| CR)?$'; pathContains='Dancer Control[0]/Dancer ';
    includeAdditive=$true; includeInactive=$false; limit=32}
  $deadline=[DateTime]::UtcNow.AddSeconds(35)
  do {
   $replica=(Invoke-RoomRpc $case.Runs[1].Data 'scene.query' $query).data.objects
   $authority=(Invoke-RoomRpc $case.Runs[0].Data 'scene.query' $query).data.objects
   $guestWarnings.Add(@($replica))
   $hostWarnings.Add(@($authority))
   $replicaDancers=@($replica | Where-Object name -cmatch '^Dancer [AB]$')
   $matchingDepth=@($replicaDancers | Where-Object {
    $dancer=$_
    $native=@($authority | Where-Object path -ceq $dancer.path)
    $native.Count -eq 1 -and [Math]::Abs($native[0].z) -lt 1 -and [Math]::Abs($native[0].z - $dancer.z) -lt 0.025
   })
   $visibleBeam=$replica | Where-Object {
    $beam=$_
    $beam.name -clike 'Eye Beam Halo*' -and @($matchingDepth | Where-Object {
      $beam.path.StartsWith($_.path + '/', [StringComparison]::Ordinal) -and [Math]::Abs($beam.z - $_.z) -lt 0.075
    }).Count -eq 1
   } | Select-Object -First 1
   if($matchingDepth.Count -eq 2 -and $visibleBeam) {
    $shotPath=Join-Path $case.CaseDirs[1] 'guest-warning.png'
    $shot=& (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $GuestProfile -Method screenshot -Params @{ returnBinary = $true } -SaveBinaryPath $shotPath -AsObject
    if($shot.status -ne 'captured' -or !(Test-Path -LiteralPath $shotPath -PathType Leaf)) { throw 'Guest warning screenshot failed.' }
    break
   }
   Start-Sleep -Milliseconds 100
  }while([DateTime]::UtcNow -lt $deadline)
  ConvertTo-Json -InputObject $hostWarnings -Depth 18 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'native-warning-samples.json')
  ConvertTo-Json -InputObject $guestWarnings -Depth 18 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[1] 'native-warning-samples.json')
  ConvertTo-Json -InputObject $authority -Depth 18 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'native-render-depth.json')
  ConvertTo-Json -InputObject $replica -Depth 18 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[1] 'native-render-depth.json')
  if($matchingDepth.Count -ne 2 -or !$visibleBeam) {
   throw "Did not observe both guest dancers at authority gameplay depth with an active eye-beam warning. $($case.CaseDirs -join ', ')"
  }
  Write-Host "Both guest dancers match authority depth, and $($visibleBeam.path) inherits the gameplay depth. Screenshot $shotPath"
  if(!$Finish){return}
  Write-Host 'Continuing the native fight with both players in the arena.'
  for($side=0;$side -lt 2;$side++){
   $gates=(Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
    nameRegex='^Battle Gate Cog \([23]\)$';components=@('Collider2D');includeInactive=$true;limit=12
   }).data
   $gates | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-battle-gates.json')
   $closed=@($gates.objects | Where-Object { @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0 })
   if($closed.Count -ne 2){throw "Both side gate colliders must close for $($profiles[$side])."}
  }
 } else {
  Walk-In 1
  $guest=Wait-Boss 1 {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting' -and @($d.worldObjects | Where-Object prefab -like 'Dancer *').Count -ge 3} 'guest-first'
  $outsideReady=$false
  $outsideDeadline=[DateTime]::UtcNow.AddSeconds(20)
  do {
   $hostSample=Inventory 0 ''
   $outsideActors=@($hostSample.worldObjects|Where-Object {$_.prefab -like 'Dancer *'})
   $outsideReady=!$hostSample.nativeBosses[0].entered -and !$hostSample.nativeBosses[0].authority -and
    $outsideActors.Count -eq 3 -and @($outsideActors|Where-Object {$_.authority -or !$_.frozen}).Count -eq 0
   if(!$outsideReady){Start-Sleep -Milliseconds 150}
  }while(!$outsideReady -and [DateTime]::UtcNow -lt $outsideDeadline)
  $null=Inventory 0 $(if($outsideReady){'outside'}else{'failed-outside'})
  if(!$outsideReady){throw 'Outside visitor did not receive a frozen non-authority view of all three encounter actors.'}
  $gate=(Invoke-RoomRpc $case.Runs[0].Data 'scene.query' @{components=@('Collider2D');pathContains='Battle Gate Cog';includeInactive=$true;limit=40}).data
  [IO.File]::WriteAllText((Join-Path $case.CaseDirs[0] 'outside-gates.json'),($gate | ConvertTo-Json -Depth 12))
  if(@($gate.objects.colliders | Where-Object {$_.active -and !$_.trigger}).Count){throw 'Outside native entrance was closed.'}
  Walk-In 0
  $null=Wait-Boss 0 {param($d) $d.nativeBosses[0].entered -and !$d.nativeBosses[0].authority -and @($d.worldObjects | Where-Object samples -gt 1).Count -ge 2} 'late-native-entry'
  Add-UdpScenarioWindow $wire 'native-entry' $entryStarted
  if($MotionEvidence){Start-MotionEvidence $case 'cog-first-phase'}
  $path='Dancer Control[0]/Dancer A[0]'
  $before=Inventory 0 'before-hit'
  $priorHp=@($before.worldObjects | Where-Object prefab -eq 'Dancer A')[0].hp
  for($side=0;$side -lt 2;$side++){
   $native=(Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
    pathContains='Dancer Control[0]/Dancer A[0]';components=@('HealthManager','Collider2D','Rigidbody2D','PlayMakerFSM');includeAdditive=$true;includeInactive=$true;limit=36
   }).data
   [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] 'native-hurtbox.json'),($native | ConvertTo-Json -Depth 18))
  }
  $fightStarted=[DateTime]::UtcNow.ToString('O')
  $file=& $debug -Profile $HostProfile -Slot 1 -EncounterStrike $path -AttackCount 8 -Label 'native-needle' -ArchiveDir $case.CaseDirs[0]
  Write-Host "Native needle evidence $file"
  $null=Wait-Boss 1 {param($d) @($d.worldObjects | Where-Object prefab -eq 'Dancer A')[0].hp -lt $priorHp} 'authority-hit'
  $null=Wait-Boss 0 {param($d) @($d.worldObjects | Where-Object prefab -eq 'Dancer A')[0].hp -lt $priorHp} 'attacker-hit'
  Add-UdpScenarioWindow $wire 'native-first-hit' $fightStarted
  if($MidPhaseHandoff) {
   $secondPhase=$false
   for($round=0;$round -lt 75;$round++) {
    $native=(Invoke-RoomRpc $case.Runs[1].Data 'scene.query' @{nameRegex='^Dancer (A|B|Control)$';components=@('HealthManager','PlayMakerFSM');includeAdditive=$true;includeInactive=$true;limit=10}).data
    [IO.File]::WriteAllText((Join-Path $case.CaseDirs[1] "before-handoff-native-$round.json"),($native | ConvertTo-Json -Depth 16))
    if(@($native.objects | Where-Object {$_.health.hp -ge 200 -and $_.health.hp -lt 90000 -and $_.active}).Count) {$secondPhase=$true;break}
    $target=$native.objects | Where-Object {$_.health.hp -gt 0 -and $_.health.hp -lt 90000 -and !$_.health.dead -and $_.active} | Select-Object -First 1
    if(!$target){Start-Sleep -Milliseconds 300;continue}
    $file=& $debug -Profile $HostProfile -Slot 1 -EncounterStrike $target.path -AttackCount 1 -Label "pre-handoff-$round" -ArchiveDir $case.CaseDirs[0]
   }
   if(!$secondPhase){throw 'Native phase two was not reached before handoff.'}
   $null=Inventory 0 'replica-before-mid-phase-handoff'
   $null=Inventory 1 'authority-before-mid-phase-handoff'
  }
  if($MotionEvidence){Start-MotionEvidence $case 'cog-before-handoff'}
  $handoffStarted=[DateTime]::UtcNow.ToString('O')
  $null=Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='@room-leave'}
  $null=Wait-Boss 0 {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting' -and @($d.worldObjects | Where-Object {$_.authority -and $_.ready -and !$_.frozen}).Count -ge 3} 'handoff'
  Add-UdpScenarioWindow $wire 'native-handoff' $handoffStarted
 }
 if($Finish) {
  if(!$VerifyRenderDepth) {
   $null=Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='Tut_01';argument='left1';slot=2} 40
   $reconnectStarted=[DateTime]::UtcNow.ToString('O')
   try {
    $null=Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='@room-join';argument=[string]$joinPorts[1]}
    $reconnect=Invoke-RoomRpc $case.Runs[1].Data 'wait.until' @{timeoutMs=20000;connected=$true;roomReady=$true} 25
    [IO.File]::WriteAllText((Join-Path $case.CaseDirs[1] 'reconnect.json'),($reconnect | ConvertTo-Json -Depth 14))
    if(!$reconnect.data.matched){throw "Cog guest reconnect did not establish the room. Evidence $($case.CaseDirs[1])"}
   } finally {
    Add-UdpScenarioWindow $wire 'native-reconnect' $reconnectStarted
   }
  }
  $completionStarted=[DateTime]::UtcNow.ToString('O')
  $finished=$false
  # A scripted 13-damage strike can miss a moving dancer. Leave room for
  # the last phase, which was still at 37 HP at the old iteration cutoff.
  $maxRounds = if($VerifyNativeStage){200}else{160}
  for($round=0;$round -lt $maxRounds;$round++) {
   $state=Inventory 0 "phase-$round"
   if($state.nativeBosses[0].phase -eq 'Completed'){$finished=$true;break}
   $query=(Invoke-RoomRpc $case.Runs[0].Data 'scene.query' @{
    nameRegex='^Dancer (A|B|Control)$';components=@('HealthManager','PlayMakerFSM');includeAdditive=$true;
    includeInactive=$true;limit=10;playerDataFields=@('defeatedCogworkDancers')
   }).data
   [IO.File]::WriteAllText((Join-Path $case.CaseDirs[0] "native-phase-$round.json"),($query | ConvertTo-Json -Depth 16))
   $target=$query.objects | Where-Object {$_.health.hp -gt 0 -and $_.health.hp -lt 90000 -and !$_.health.dead -and $_.active} | Select-Object -First 1
   if(!$target){Start-Sleep -Milliseconds 400;continue}
   $file=& $debug -Profile $HostProfile -Slot 1 -EncounterStrike $target.path -AttackCount 1 -Label "phase-$round-hit" -ArchiveDir $case.CaseDirs[0]
   Write-Host "Native phase hit $round evidence $file"
  }
  if($VerifyNativeStage){Assert-CogPresentation}
  if(!$finished){throw 'Native phase sequence did not reach its own terminal flag.'}
  $null=Invoke-RoomRpc $case.Runs[0].Data 'wait.until' @{timeoutMs=5000;playerDataBool=@{defeatedCogworkDancers=$true}} 8
  if(!$VerifyRenderDepth) {
   $null=Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='Cog_Dancers';argument='left1';slot=2} 40
   $outside=Wait-Boss 1 {param($d) $d.nativeBosses[0].phase -eq 'Completed' -and !$d.nativeBosses[0].entered} 'completed-before-entry'
   Walk-In 1
   $null=Wait-Boss 1 {param($d) $d.nativeBosses[0].continued} 'native-terminal-continuation'
  }
  Write-Host 'The authority finished the native combat sequence. Checking both local endings.'
  for($side=0;$side -lt 2;$side++){
   $flag=Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{timeoutMs=10000;playerDataBool=@{defeatedCogworkDancers=$true}} 15
   if(!$flag.data.matched){throw "$($profiles[$side]) did not record the native Cog defeat flag."}
   $flag | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-defeat-flag.json')
  }
  for($side=0;$side -lt 2;$side++){
   $null=Wait-Boss $side {param($d) $d.nativeBosses[0].barriersReleased} 'native-aftermath-gates' 40
   if($VerifyRenderDepth){
    $remains=(Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
     nameRegex='^Dancer [AB]$|^Boss Death (FinalHit|Explosion)(\(Clone\))?$|^Death Glow$';includeAdditive=$true;limit=25
    }).data
    $remains | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-aftermath-visuals.json')
    if(@($remains.objects | Where-Object { $_.active -and ($_.name -ne 'Death Glow' -or $_.path -like 'Boss Death Explosion*') }).Count -ne 0){
     throw "Combat actors or bright death effects remained after the native sequence on $($profiles[$side])."
    }
    $debris=(Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{
     pathContains='/Death Chunks';nameRegex='^Chunk';includeAdditive=$true;limit=20
    }).data
    $debris | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-aftermath-debris.json')
   }
   $null=Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{timeoutMs=20000;heroCanInput=$true} 25
   # The aftermath opens the floor trapdoors into Cog_04/top1.
   $floor=(Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{pathContains='Boss Scene[0]/Battle Gates[0]/gate ground[0]';components=@('PlayMakerFSM','Collider2D');includeInactive=$true;limit=50}).data
   [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] 'native-floor-before-exit.json'),($floor | ConvertTo-Json -Depth 16))
   $floorMachine=@($floor.objects | Where-Object path -eq 'Boss Scene[0]/Battle Gates[0]/gate ground[0]')[0]
   if(!$floorMachine -or @($floorMachine.fsms | Where-Object {$_.name -eq 'OpenClose' -and $_.state -in @('Open','Opened')}).Count -ne 1){throw 'Native floor gate did not open.'}
   # Stop over the left trapdoor aperture. A fixed long left/jump duration
   # overshoots it and lands on the west support, even with an open floor.
   $toward = if($floor.hero.x -gt 32){'Left'}else{'Right'}
   $stop = if($toward -eq 'Left'){@{xLte=32}}else{@{xGte=32}}
   $route=Invoke-RoomRpc $case.Runs[$side].Data 'input.route' @{scene='Cog_Dancers';steps=@(
    @{ms=4000;keys=@($toward);stopWhen=$stop},@{ms=2500;keys=@()}
   )} 20
   [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] 'native-exit-route.json'),($route | ConvertTo-Json -Depth 14))
   $exit=Invoke-RoomRpc $case.Runs[$side].Data 'wait.until' @{timeoutMs=20000;scene='Cog_04';ready=$true} 25
   if(!$exit.data.matched){throw "Native Boss exit did not complete for $($profiles[$side])."}
   [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] 'native-exit.json'),($exit | ConvertTo-Json -Depth 12))
  }
  Add-UdpScenarioWindow $wire 'native-completion-and-exit' $completionStarted
  if($VerifyRenderDepth){
   $hostLog = $case.Runs[0].Data.liveBepInExLog
   $guestLog = $case.Runs[1].Data.liveBepInExLog
   $sent = @(Select-String -LiteralPath $hostLog -Pattern '\[world-audio\] send scene-cue clip=boss_death_pt_3 .* scope=500\b' | Where-Object LineNumber -gt $case.LogOffsets[$hostLog])
   $received = @(Select-String -LiteralPath $guestLog -Pattern '\[world-audio\] (?:replay clip=boss_death_pt_3\b|drop muted key=boss_death_pt_3\x1f)' | Where-Object LineNumber -gt $case.LogOffsets[$guestLog])
   $explosions = @(Select-String -LiteralPath $guestLog -Pattern '\[boss-cue\] cog death replay actor=Dancer [AB] effect=Boss Death Explosion$' | Where-Object LineNumber -gt $case.LogOffsets[$guestLog])
   $sent | ForEach-Object Line | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'native-death-audio.log')
   ($explosions + $received) | Sort-Object LineNumber | ForEach-Object Line | Set-Content -LiteralPath (Join-Path $case.CaseDirs[1] 'native-death-audio.log')
   if($sent.Count -ne 2 -or $received.Count -ne 2 -or $explosions.Count -ne 2){
    throw "Expected two Cog death explosion audio cues to reach the guest (sent=$($sent.Count), received=$($received.Count), visuals=$($explosions.Count))."
   }
   Write-Host 'Both Cog explosion audio cues reached the guest playback path.'
   Write-Host 'Native Cog entry, combat, both defeat flags, and both exits into Cog_04 passed.'
  } else {Write-Host 'Native Cog final flag, completion-before-entry continuation and both native exits passed.'}
 }
 if($VerifyNativeStage) {
  $guestLog = $case.Runs[1].Data.liveBepInExLog
  $guestLines = @(Get-Content -LiteralPath $guestLog | Select-Object -Skip $case.LogOffsets[$guestLog])
  foreach ($sideName in 'L','R') {
   $starts = @($guestLines -match "\[native-stage\] replay target=Wind Up Cogs $sideName signal=StartAnimation").Count
   $stops = @($guestLines -match "\[native-stage\] replay target=Wind Up Cogs $sideName signal=StopAtCurrentPoint").Count
   if ($starts -lt 1 -or $starts -ne $stops) { throw "Cog gear $sideName did not complete matched winding intervals ($starts/$stops)." }
   Write-Host "Cog gear $sideName replayed $starts paired winding intervals."
  }
  Test-NativeTrapdoor
 }
 $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'case.json')
 if($wire){ $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $wire.Directory 'case.json') }
 if(!$VerifyRenderDepth){Write-Host 'Native Cog entry, late entry, native needle and handoff passed.'}
 Write-Host "Evidence $($case.CaseDirs -join ', ')"
}finally{
 try {
  if($MotionEvidence -and $case){
   $motionLabel = if($TrapdoorOnly){'trapdoor'}else{'cog-finished'}
   Save-MotionEvidence $case $motionLabel
  }
 }finally{
  try { Stop-UdpScenarioCapture $wire }
  finally { if(!$KeepClients){Stop-RoomTestClients $started} }
 }
}
