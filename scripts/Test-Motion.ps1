[CmdletBinding()]
param([string]$HostProfile='p36-library-a',[string]$GuestProfile='p36-library-b',[int]$Port=28401,[switch]$Projectiles,[switch]$Dense,[switch]$Jitter,[switch]$FrameEvidence,[switch]$ReuseClients)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug=Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$profiles=@($HostProfile,$GuestProfile)
$started=[Collections.Generic.List[string]]::new()
$state=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$state.cheats.invincible=$true
$state.cheats.infiniteSilk=$false
$fixtures=@((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),(Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
function Rpc([int]$side,[string]$method,[hashtable]$params=@{}) { Invoke-RoomRpc $case.Runs[$side].Data $method $params }
function Inventory([int]$side) { (Rpc $side 'legacy' @{target='@combat';slot=$side+1}).data }
function Save([string]$name,$data) { [IO.File]::WriteAllText((Join-Path $case.CaseDirs[0] "$name.json"),($data | ConvertTo-Json -Depth 24)) }
try {
 $case=Initialize-RoomTestCase $profiles $fixtures $Port 'motion' $state $ReuseClients.IsPresent $started
 $area=if($Projectiles){'Mosstown_02'}else{'Tut_02'}
 $gate=if($Projectiles){'bot2'}else{'right1'}
 for($side=0;$side -lt 2;$side++){ & $debug -Profile $profiles[$side] -Slot ($side+1) -Scene $area -Gate $gate | Out-Host }
 Start-Sleep -Milliseconds 1000
 for($side=0;$side -lt 2;$side++){ $null=Rpc $side 'debug.motion' @{seconds=10} }
 if($Jitter){$null=Rpc 0 'fault.inject' @{target='network';mode='delayMs';channel='send:CombatPose';kind='WorldPose';count=40;ms=90}}
 if($Projectiles){
  for($round=0;$round -lt $(if($Dense){16}else{3});$round++){
   & $debug -Profile $HostProfile -Slot 1 -RoomAction Projectile-Spit -RoomArgument open-air | Out-Host
   Start-Sleep -Milliseconds $(if($Dense){65}else{600})
  }
 }else{
  $null=Rpc 0 'input.route' @{scene=$area;steps=@(@{ms=600;keys=@('Left')},@{ms=220;keys=@('Jump','Left')},@{ms=400;keys=@('Left')},@{ms=300;keys=@('Attack')},@{ms=300;keys=@()},@{ms=500;keys=@('Right')},@{ms=200;keys=@('Dash')},@{ms=300;keys=@()})}
 }
 Start-Sleep -Milliseconds 1600
 for($side=0;$side -lt 2;$side++){
  $trace=Rpc $side 'debug.motion' @{stop=$true}
  Copy-Item -LiteralPath $trace.data.path -Destination (Join-Path $case.CaseDirs[$side] 'render-motion.json')
  Save "side-$side" (Inventory $side)
  & $debug -Profile $profiles[$side] -Screenshot | Out-Host
 }
 if($FrameEvidence){
  for($side=0;$side -lt 2;$side++){ $null=Rpc $side 'debug.motion' @{seconds=5;framesOnly=$true} }
  if(!$Projectiles){
   $null=Rpc 0 'input.route' @{scene=$area;steps=@(@{ms=600;keys=@('Left')},@{ms=250;keys=@('Jump','Left')},@{ms=400;keys=@('Right')},@{ms=300;keys=@('Attack')})}
  }
  Start-Sleep -Milliseconds 4200
  for($side=0;$side -lt 2;$side++){
   $trace=Rpc $side 'debug.motion' @{stop=$true}
   Copy-Item -LiteralPath $trace.data.path -Destination (Join-Path $case.CaseDirs[$side] 'render-frames.json')
  }
 }
 if(!$Projectiles){
  # Native scene change forces a real successor baseline and checkpoint restore.
  & $debug -Profile $HostProfile -Slot 1 -Scene Tut_01 -Gate right1 | Out-Host
  Start-Sleep -Milliseconds 1600
  $promoted=Inventory 1
  Save 'promoted' $promoted
  if(@($promoted.worldObjects | Where-Object { $_.frozen -or $_.restoreError }).Count -gt 0){throw 'Core ordinary actor promotion did not settle.'}
  & $debug -Profile $HostProfile -Slot 1 -Scene Tut_02 -Gate right1 | Out-Host
  Start-Sleep -Milliseconds 1000
  Save 'late-return' (Inventory 0)
 }
 Write-Host "Motion evidence: $($case.CaseDirs -join ', ')"
}finally{
 if($case){for($side=0;$side -lt 2;$side++){$null=Rpc $side 'fault.clear' @{target='network'}}}
 Stop-RoomTestClients $started
}
