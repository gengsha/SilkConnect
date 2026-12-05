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
 [switch]$MotionEvidence, [switch]$Finish, [switch]$MidPhaseHandoff, [switch]$KeepClients, [switch]$ReuseClients
)
$ErrorActionPreference='Stop'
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
function Wait-Boss([int]$side,[scriptblock]$predicate,[string]$label) {
 $until=[DateTime]::UtcNow.AddSeconds(20)
 do {
  $data=Inventory $side ''
  if(&$predicate $data){return (Inventory $side $label)}
  Start-Sleep -Milliseconds 150
 }while([DateTime]::UtcNow -lt $until)
 $null=Inventory $side "failed-$label"
 throw "Native Cog check '$label' failed. Evidence $($case.CaseDirs[$side])"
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
 $case=Initialize-RoomTestCase $profiles @($HostFixture,$GuestFixture) $Port 'native-cog' $fixture $ReuseClients.IsPresent $started -JoinPorts $joinPorts
 $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'case.json')
 $entryStarted=[DateTime]::UtcNow.ToString('O')
 for($i=0;$i -lt 2;$i++){
  $null=Invoke-RoomRpc $case.Runs[$i].Data 'legacy' @{target='Cog_Dancers';argument='left1';slot=$i+1} 40
  # Direct native entry can retain outward movement for a few frames. Move clear
  # of left1 immediately, while staying outside the native battle trigger.
  $approach=Invoke-RoomRpc $case.Runs[$i].Data 'input.route' @{scene='Cog_Dancers';steps=@(
   @{ms=1800;keys=@('Right');stopWhen=@{xGte=14}},@{ms=100;keys=@()}
  )} 8
  [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$i] 'native-entrance-clearance.json'),($approach | ConvertTo-Json -Depth 14))
  if($approach.data.scene -ne 'Cog_Dancers'){throw 'Native entrance clearance left Cog_Dancers.'}
 }
 Walk-In 1
 $guest=Wait-Boss 1 {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting' -and @($d.worldObjects | Where-Object prefab -like 'Dancer *').Count -ge 3} 'guest-first'
 $hostSample=Inventory 0 'outside'
 if($hostSample.nativeBosses[0].entered -or @($hostSample.worldObjects | Where-Object samples -gt 0).Count){throw 'Outside visitor applied encounter poses before its own native entry.'}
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
 if($Finish) {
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
  $completionStarted=[DateTime]::UtcNow.ToString('O')
  $finished=$false
  for($round=0;$round -lt 160;$round++) {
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
  if(!$finished){throw 'Native phase sequence did not reach its own terminal flag.'}
  $null=Invoke-RoomRpc $case.Runs[0].Data 'wait.until' @{timeoutMs=5000;playerDataBool=@{defeatedCogworkDancers=$true}} 8
  $null=Invoke-RoomRpc $case.Runs[1].Data 'legacy' @{target='Cog_Dancers';argument='left1';slot=2} 40
  $outside=Wait-Boss 1 {param($d) $d.nativeBosses[0].phase -eq 'Completed' -and !$d.nativeBosses[0].entered} 'completed-before-entry'
  Walk-In 1
  $null=Wait-Boss 1 {param($d) $d.nativeBosses[0].continued} 'native-terminal-continuation'
  $null=Invoke-RoomRpc $case.Runs[1].Data 'wait.until' @{timeoutMs=10000;playerDataBool=@{defeatedCogworkDancers=$true}} 15
  for($side=0;$side -lt 2;$side++){
   $null=Wait-Boss $side {param($d) $d.nativeBosses[0].barriersReleased} 'native-aftermath-gates'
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
  Write-Host 'Native Cog final flag, completion-before-entry continuation and both native exits passed.'
 }
 $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'case.json')
 if($wire){ $case | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $wire.Directory 'case.json') }
 Write-Host "Native Cog entry, late entry, native needle and handoff passed. $($case.CaseDirs -join ', ')"
}finally{
 if($MotionEvidence -and $case){Save-MotionEvidence $case 'cog-finished'}
 try { Stop-UdpScenarioCapture $wire }
 finally { if(!$KeepClients){Stop-RoomTestClients $started} }
}
