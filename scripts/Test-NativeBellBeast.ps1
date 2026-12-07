[CmdletBinding()]
param([string]$HostProfile='native-bell-a',[string]$GuestProfile='native-bell-b',[int]$Port=28559,[switch]$VerifyCombat,[switch]$VerifyHandoff,[switch]$VerifyOutcome,[switch]$UsePrebuilt)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles=@($HostProfile,$GuestProfile)
$fixtures=@((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),(Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started=[Collections.Generic.List[string]]::new()
$fixture=@{cheats=@{invincible=$true}; abilities=@{'Swift Step'=$true}; playerFlags=@{encounteredBellBeast=$true; defeatedBellBeast=$false}}
function Rpc([int]$side,[string]$method,[hashtable]$arguments=@{},[int]$timeout=30) {
 Invoke-RoomRpc $case.Runs[$side].Data $method $arguments $timeout
}
function Save([int]$side,[string]$label,$data){
 [IO.File]::WriteAllText((Join-Path $case.CaseDirs[$side] "$label.json"),($data | ConvertTo-Json -Depth 22))
}
function Read-Battle([int]$side,[string]$label) {
 $result=(Rpc $side 'scene.query' @{nameRegex='^Bone Beast$|^BoneBeast .+Bell |^Return Battle$|^Boss Scene$|^Silk Heart$';includeInactive=$true;includeAdditive=$true;limit=28;playerDataFields=@('encounteredBellBeast','defeatedBellBeast')}).data
 if($label){Save $side $label $result}
 return $result
}
function Start-Trace([bool]$framesOnly){
 for($side=0;$side -lt 2;$side++){$null=Rpc $side 'debug.motion' @{seconds=8;framesOnly=$framesOnly}}
}
function Save-Trace([string]$name){
 for($side=0;$side -lt 2;$side++){
  $reply=Rpc $side 'debug.motion' @{stop=$true}
  if($reply.data.path){Copy-Item -LiteralPath $reply.data.path -Destination (Join-Path $case.CaseDirs[$side] "$name.json")}
 }
}
function Walk-In([int]$side){
 # Cross the native floor exit to Bone_04 with a normal jump.
 $route=Rpc $side 'input.route' @{scene='Bone_05';steps=@(
  @{ms=3500;keys=@('Right');stopWhen=@{xGte=25.7}},
  @{ms=350;keys=@('Right','Jump')},
  @{ms=220;keys=@('Right','Dash')},
  @{ms=3500;keys=@('Right');stopWhen=@{xGte=56.6}},
  @{ms=570;keys=@('Right','Jump')},
  @{ms=3500;keys=@('Right');stopWhen=@{xGte=84}},
  @{ms=1200;keys=@()}
 )} 16
 Save $side 'native-route' $route
}
try {
 $case=Initialize-RoomTestCase $profiles $fixtures $Port 'native-bell' $fixture $false $started $false @($Port,$Port) $false ([bool]$UsePrebuilt)
 Save 0 'case' $case
 foreach($side in 0,1){
  $null=Rpc $side 'legacy' @{target='Bone_05';argument='left1';slot=$side+1} 40
  $null=Read-Battle $side 'arrival'
 }
 Start-Trace $true
 Walk-In 0
 Save-Trace 'bone-frames'
 $before=Read-Battle 0 'host-entered'
 $boss=$before.objects | Where-Object name -eq 'Bone Beast' | Select-Object -First 1
 if(!$boss -or $boss.fsms.state -contains 'Dormant'){throw "Return Battle did not start. Evidence $($case.CaseDirs[0])"}
 Walk-In 1
 $null=Read-Battle 1 'guest-entered'
 Start-Trace $false
 $observations=[Collections.Generic.List[object]]::new()
 $deadline=[DateTime]::UtcNow.AddSeconds(7)
 do {
  $batch=Invoke-RoomRpcParallel @(foreach($side in 0,1){@{RunData=$case.Runs[$side].Data;Method='scene.query';Params=@{nameRegex='^Bone Beast$|^BoneBeast .+Bell ';includeInactive=$true;includeAdditive=$true;limit=18}}})
  $observations.Add(@($batch | ForEach-Object {$_.data}))
  Start-Sleep -Milliseconds 80
 }while([DateTime]::UtcNow -lt $deadline)
 Save 0 'battle-samples' $observations
 Save-Trace 'bone-motion'
 foreach($side in 0,1){Save $side 'combat' (Rpc $side 'legacy' @{target='@combat';slot=$side+1}).data}
 if($VerifyCombat){
  $debug=Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
  $strike=& $debug -Profile $GuestProfile -Slot 2 -EncounterStrike 'Boss Scene[0]/Bone Beast[0]' -AttackCount 8 -Label 'native-needle' -ArchiveDir $case.CaseDirs[1]
  $result=Get-Content -Raw -LiteralPath $strike | ConvertFrom-Json
  if($result.hp -ge $result.initialHp){throw 'Native guest needle did not lower Bell Beast HP.'}
  foreach($side in 0,1){$null=Read-Battle $side 'after-needle'}
  $projectiles=[Collections.Generic.List[object]]::new()
  $deadline=[DateTime]::UtcNow.AddSeconds(20)
  do {
   $batch=Invoke-RoomRpcParallel @(foreach($side in 0,1){@{RunData=$case.Runs[$side].Data;Method='scene.query';Params=@{nameRegex='^Bone Beast$|^BoneBeast .+Bell ';includeInactive=$true;includeAdditive=$true;limit=18}}})
   $projectiles.Add(@($batch | ForEach-Object {$_.data}))
   Start-Sleep -Milliseconds 80
  }while([DateTime]::UtcNow -lt $deadline)
  Save 0 'after-needle-samples' $projectiles
   $visibleBySide=@($false,$false)
   foreach($sample in $projectiles){
    $observations=if($sample -is [array]){$sample}elseif($sample.PSObject.Properties['value']){@($sample.value)}else{@($sample)}
    for($side=0;$side -lt [Math]::Min(2,$observations.Count);$side++){
     $observation=$observations[$side]
     if(!$observation){continue}
     $visible=@($observation.objects|Where-Object {$_.name -like 'BoneBeast AtkBell *' -and $_.active -and $_.spriteRenderer.enabled -and $_.spriteRenderer.sprite})
     if($visible.Count -gt 0){$visibleBySide[$side]=$true}
    }
   }
   if(!$visibleBySide[0] -or !$visibleBySide[1]){throw "Bell projectile visual did not reach both clients. host=$($visibleBySide[0]) guest=$($visibleBySide[1])"}
 }
 if($VerifyOutcome){
  $debug=Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
  $defeated=$false
  for($round=0;$round -lt 12;$round++){
   $before=Read-Battle 0 ''
   $boss=$before.objects | Where-Object name -eq 'Bone Beast' | Select-Object -First 1
   if(!$boss -or $boss.health.hp -le 0 -or $boss.health.dead){$defeated=$true;break}
   $strike=& $debug -Profile $HostProfile -Slot 1 -EncounterStrike 'Boss Scene[0]/Bone Beast[0]' -AttackCount 14 -Label "terminal-$round" -ArchiveDir $case.CaseDirs[0]
   $result=Get-Content -Raw -LiteralPath $strike | ConvertFrom-Json
   Save 0 "terminal-strike-$round" $result
   if($result.defeated -or $result.hp -le 0){$defeated=$true;break}
  }
  foreach($side in 0,1){Save $side 'terminal-observed' (Read-Battle $side '')}
  if(!$defeated){throw 'Bell Beast did not reach its terminal native death in the bounded strike window.'}
  foreach($side in 0,1){
   $deadline=[DateTime]::UtcNow.AddSeconds(12)
   $complete=$false
   do{
    $current=Read-Battle $side ''
    $sceneRoot=$current.objects | Where-Object name -eq 'Boss Scene' | Select-Object -First 1
    $battleEnd=$sceneRoot.fsms | Where-Object name -eq 'Battle End' | Select-Object -First 1
    $heart=@($current.objects | Where-Object name -eq 'Silk Heart' | Where-Object active | Select-Object -First 1)
    if($battleEnd.state -eq 'Activate Silk Heart' -and $heart.active){$complete=$true;break}
    Start-Sleep -Milliseconds 100
   }while([DateTime]::UtcNow -lt $deadline)
   Save $side 'terminal-continuation' $current
   if(!$complete){throw "Client $side did not activate its native Silk Heart continuation. Evidence $($case.CaseDirs[$side])"}
  }
  foreach($side in 0,1){
   $shot=& $debug -Profile $profiles[$side] -Screenshot -NoArchive
   $shotPath=[string]($shot|Select-Object -Last 1)
   if(!(Test-Path -LiteralPath $shotPath -PathType Leaf)){throw "Client $side terminal screenshot was not captured."}
   $destination=Join-Path $case.CaseDirs[$side] 'terminal-screen.png'
   Copy-Item -LiteralPath $shotPath -Destination $destination -Force
   if((Get-Item -LiteralPath $destination).Length -lt 65536){throw "Client $side terminal screenshot is unexpectedly small."}
  }
 }
 if($VerifyHandoff){
  $null=Rpc 1 'legacy' @{target='@room-leave'}
  $deadline=[DateTime]::UtcNow.AddSeconds(32)
  do {
   $before=Read-Battle 0 ''
   $airborne=@($before.objects | Where-Object {$_.name -like 'BoneBeast *' -and $_.colliders.active -contains $true})
   if($airborne.Count){break}
   Start-Sleep -Milliseconds 60
  }while([DateTime]::UtcNow -lt $deadline)
  Save 0 'before-in-flight-join' $before
  if(!$airborne.Count){throw 'Bell Beast did not launch a bell during the rejoin observation window.'}
  $null=Rpc 1 'legacy' @{target='@room-join';argument=[string]$Port}
  $names=@($airborne | ForEach-Object {$_.name})
  $deadline=[DateTime]::UtcNow.AddSeconds(2)
  $seen=$false
  do {
   $current=Read-Battle 1 ''
   $seen=@($current.objects | Where-Object {$_.name -in $names -and $_.colliders.active -contains $true -and $_.spriteRenderer.enabled -and $_.spriteRenderer.sprite}).Count -gt 0
   if($seen){break}
   Start-Sleep -Milliseconds 40
  }while([DateTime]::UtcNow -lt $deadline)
  Save 1 'after-in-flight-join' $current
  $null=Rpc 0 'legacy' @{target='@room-leave'}
  $deadline=[DateTime]::UtcNow.AddSeconds(15)
  do {
   $inventory=(Rpc 1 'legacy' @{target='@combat';slot=2}).data
   $promoted=@($inventory.worldObjects | Where-Object {$_.prefab -eq 'Bone Beast' -and $_.authority -and $_.ready -and !$_.frozen}).Count -eq 1
   if($promoted){break}
   Start-Sleep -Milliseconds 150
  }while([DateTime]::UtcNow -lt $deadline)
  Save 1 'after-handoff' $inventory
  if(!$promoted){throw 'Bell Beast scene authority did not finish the readiness barrier.'}
  if(!$seen){throw 'The guest did not observe the selected bell in flight after joining.'}
 }
 Write-Host "Native Bell evidence $($case.CaseDirs -join ', ')"
} finally { Stop-RoomTestClients $started }