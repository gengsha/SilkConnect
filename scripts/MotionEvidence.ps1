# Optional render-frame evidence shared by combat scenarios. Does not drive gameplay.
function Save-MotionEvidence($Case,[string]$Label) {
 if(!$Case){return}
 for($side=0;$side -lt 2;$side++){
  $reply=Invoke-RoomRpc $Case.Runs[$side].Data 'debug.motion' @{stop=$true}
  if($reply.data.path){Copy-Item -LiteralPath $reply.data.path -Destination (Join-Path $Case.CaseDirs[$side] "$Label-motion.json")}
 }
}
function Start-MotionEvidence($Case,[string]$Label) {
 Save-MotionEvidence $Case $Label
 for($side=0;$side -lt 2;$side++){$null=Invoke-RoomRpc $Case.Runs[$side].Data 'debug.motion' @{seconds=10}}
}
