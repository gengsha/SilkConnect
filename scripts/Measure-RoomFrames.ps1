[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostSave,
    [Parameter(Mandatory)][string]$GuestSave,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Scene = 'Bone_03',
    [string]$Gate = 'right1',
    [ValidateRange(2,120)][int]$Seconds = 60,
    [ValidateRange(0,3)][int]$SharedRepeats = 1,
    [string[]]$Profiles = @('frame-study-a','frame-study-b')
)
$ErrorActionPreference='Stop'
$repo = Split-Path -Parent $PSScriptRoot
$scripts = Join-Path $repo 'scripts'
. (Join-Path $scripts 'RoomTestSession.ps1')
if ($Profiles.Count -ne 2 -or $Profiles[0] -eq $Profiles[1]) { throw 'Supply two distinct test profiles' }
$fixtures = @(Resolve-Path -LiteralPath @($HostSave,$GuestSave) | ForEach-Object Path)
$port=Get-FreeUdpPort
$plugin=Get-RoomTestPluginHash
$harness=Get-RoomTestHarnessHash
$out=(New-Item -ItemType Directory -Path $OutputDirectory).FullName
$started=[Collections.Generic.List[string]]::new()
$runs=[Collections.Generic.List[object]]::new()
function SidePair([string]$method,[hashtable]$a,[hashtable]$b) {
 Invoke-RoomRpcParallel @(@{RunData=$runs[0].Data;Method=$method;Params=$a},@{RunData=$runs[1].Data;Method=$method;Params=$b})
}
function Capture([string]$label) {
 $q=SidePair 'scene.query' @{} @{}
 $q | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out "$label-scene.json") -Encoding UTF8
 $null=SidePair 'debug.motion' @{seconds=$Seconds;frameCounters=$true} @{seconds=$Seconds;frameCounters=$true}
 Start-Sleep -Milliseconds ($Seconds * 1000 + 300)
 $trace=SidePair 'debug.motion' @{stop=$true} @{stop=$true}
 for($side=0;$side -lt 2;$side++) {
  $dst = Join-Path $out "$label-$side.json"
  Copy-Item -LiteralPath $trace[$side].data.path -Destination $dst
  $data = Get-Content -Raw -LiteralPath $dst | ConvertFrom-Json
  if ($data.windowTiming.window.endedBy -ne 'time-limit' -or
      [Math]::Abs($data.windowTiming.window.seconds - $Seconds) -gt 0.35 -or
      $data.frameCounters.rows.Count -ne $data.frameTimes.Count) {
   throw "Unexpected capture duration or missing counter rows for $label-$side"
  }
  $points=@($data.frameTimes)
  if($points.Count -lt 20){throw "Frame recorder captured only $($points.Count) frames for $label-$side"}
  $ms=@(for($i=1;$i -lt $points.Count;$i++){1000*($points[$i]-$points[$i-1])}) | Sort-Object
  Write-Host ('{0}/{1} frames={2} FPS={3:F1} p95={4:F2} max={5:F2} GC={6}' -f $label,$side,$points.Count,(1000*$ms.Count/($points[-1]-$points[0])/1000),$ms[[int][Math]::Floor($ms.Count*.95)],$ms[-1],$data.collections)
 }
}
try {
 foreach($profile in $profiles) {
  & (Join-Path $scripts 'Start-Debug.ps1') -Profile $profile -RoomTest -DebugMod -Configuration Release -PrebuiltPluginSha256 $plugin -PrebuiltHarnessSha256 $harness | Out-Host
  $started.Add($profile)
  $runs.Add((Get-RoomTestRun $profile $plugin $harness))
 }
 @($runs | ForEach-Object File) | Set-Content -LiteralPath (Join-Path $out 'manifests.txt') -Encoding UTF8
 $fixtures | ForEach-Object { Get-FileHash -LiteralPath $_ } |
  ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'save-hashes.json') -Encoding UTF8
 $ready=@{timeoutMs=18000;menuReady=$true;scene='Menu_Title';connected=$false;roomReady=$false}
 $null=SidePair 'wait.until' $ready $ready
 for($side=0;$side -lt 2;$side++) {
  $saveDir=Join-Path $runs[$side].Data.storage 'default'
  foreach ($path in @((Split-Path -Parent $runs[$side].Data.storage),$runs[$side].Data.storage,$saveDir)) {
   if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked save directory $path" }
  }
  [void](New-Item -ItemType Directory -Path $saveDir -Force)
  $fixture=$fixtures[$side]
  $save=Join-Path $saveDir ('user' + ($side+1) + '.dat')
  if ((Test-Path -LiteralPath $save) -and ((Get-Item -LiteralPath $save -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked save $save" }
  Copy-Item -LiteralPath $fixture -Destination $save -Force
 }
 $null=SidePair 'legacy' @{target='@load';slot=1} @{target='@load';slot=2}
 $st=Get-Content -Raw -LiteralPath (Join-Path $repo 'examples/debug-room-state.json') | ConvertFrom-Json
 $st.cheats.invincible=$true
 $payload=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($st | ConvertTo-Json -Depth 12)))
 $null=SidePair 'legacy' @{target='@state';slot=1;payload=$payload} @{target='@state';slot=2;payload=$payload}
 for($side=0;$side -lt 2;$side++) {
  $current=(Invoke-RoomRpc $runs[$side].Data 'scene.query' @{}).data.scene
  if ($Scene -ne $current) {
   & (Join-Path $scripts 'Invoke-DebugWarp.ps1') -Profile $profiles[$side] -Slot ($side+1) -Scene $Scene -Gate $Gate | Out-Host
  }
 }
 Start-Sleep -Milliseconds 2000
 Capture 'offline'
 $null=Invoke-RoomRpc $runs[0].Data 'legacy' @{target='@room-host';argument=[string]$port}
 $null=Invoke-RoomRpc $runs[0].Data 'legacy' @{target='@room-join';argument=[string]$port}
 $online=@{timeoutMs=18000;connected=$true;roomReady=$true;scene=$Scene}
 $null=Invoke-RoomRpc $runs[0].Data 'wait.until' $online
 Start-Sleep -Milliseconds 2000
 Capture 'host-alone'
 $null=Invoke-RoomRpc $runs[1].Data 'legacy' @{target='@room-join';argument=[string]$port}
 $null=SidePair 'wait.until' $online $online
 Start-Sleep -Milliseconds 1500
 Capture 'shared'
 $inv=SidePair 'legacy' @{target='@combat';slot=1} @{target='@combat';slot=2}
 $inv | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath (Join-Path $out 'shared-inventory.json') -Encoding UTF8
 for ($repeat = 1; $repeat -le $SharedRepeats; $repeat++) {
  Start-Sleep -Milliseconds 1500
  Capture "shared-repeat-$repeat"
 }
 Write-Host "Evidence: $out"
} finally { Stop-RoomTestClients $started }