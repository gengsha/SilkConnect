[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostSave,
    [Parameter(Mandatory)][string]$GuestSave,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string[]]$Profiles = @('wire-budget-a','wire-budget-b'),
    [ValidateRange(5,13)][int]$WindowSeconds = 10,
    [ValidateRange(0,1000)][double]$DelayMs = 40,
    [ValidateRange(0,1000)][double]$JitterMs = 10,
    [ValidateRange(0,0.99)][double]$Loss = 0.01,
    [int]$Seed = 410581
)
$ErrorActionPreference='Stop'
$scripts=Split-Path -Parent $PSScriptRoot
$repo=Split-Path -Parent $scripts
. (Join-Path $PSScriptRoot 'UdpBudgetHelpers.ps1')
. (Join-Path $scripts 'RoomTestSession.ps1')
if ($Profiles.Count -ne 2 -or $Profiles[0] -eq $Profiles[1]) { throw 'Supply two distinct test profiles' }
if ($JitterMs -gt $DelayMs) { throw 'Jitter cannot exceed delay' }
$fixtures = @(Resolve-Path -LiteralPath @($HostSave,$GuestSave) | ForEach-Object Path)
$Scene='Bone_03'
$Gate='right1'
$port=Get-FreeUdpPort
$plugin=Get-RoomTestPluginHash
$harness=Get-RoomTestHarnessHash
$out=(New-Item -ItemType Directory -Path $OutputDirectory).FullName
$started=[Collections.Generic.List[string]]::new()
$runs=[Collections.Generic.List[object]]::new()
$timing=[ordered]@{}
$relay=$null
function SidePair([string]$method,[hashtable]$a,[hashtable]$b) {
 Invoke-RoomRpcParallel @(@{RunData=$runs[0].Data;Method=$method;Params=$a},@{RunData=$runs[1].Data;Method=$method;Params=$b})
}
function Save-Window([string]$name,[string]$before,[string]$end = [DateTime]::UtcNow.ToString('O')) {
 $timing[$name]=@($before,$end)
 $timing | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'windows.json') -Encoding UTF8
 Write-Host "SC sample $name completed"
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

 $relay = Start-UdpBudgetRelay $PSScriptRoot $port $out $DelayMs $JitterMs $Loss $Seed
 $relayReady=Join-Path $out 'relay.ready'
 for($i=0;$i -lt 60 -and !(Test-Path -LiteralPath $relayReady);$i++){if($relay.HasExited){throw 'UDP relay exited'};Start-Sleep -Milliseconds 100}
 $front=(Get-Content -LiteralPath $relayReady -Raw).Trim()
 $reply=Invoke-RoomRpc $runs[0].Data 'legacy' @{target='@room-host';argument=[string]$port}
 $reply=Invoke-RoomRpc $runs[0].Data 'legacy' @{target='@room-join';argument=$front}
 $online=@{timeoutMs=18000;connected=$true;roomReady=$true;scene=$Scene}
 $null=Invoke-RoomRpc $runs[0].Data 'wait.until' $online
 Start-Sleep -Milliseconds 1000
 $before=[DateTime]::UtcNow.ToString('O')
 Start-Sleep -Seconds $WindowSeconds
 Save-Window 'host-idle' $before
 $before=[DateTime]::UtcNow.ToString('O')
 $null=Invoke-RoomRpc $runs[1].Data 'legacy' @{target='@room-join';argument=$front}
 $null=SidePair 'wait.until' $online $online
 Start-Sleep -Milliseconds 1500
 Save-Window 'guest-entry' $before
 $before=[DateTime]::UtcNow.ToString('O')
 Start-Sleep -Seconds $WindowSeconds
 Save-Window 'shared-idle' $before
 $q=SidePair 'scene.query' @{} @{}
 $q | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'shared-scene.json')
 $steps=foreach($rep in 1..([int][Math]::Round($WindowSeconds / 3.32))){
  @{ms=850;keys=@('Left');stopWhen=@{xLte=51}}
  @{ms=220;keys=@('Left','Jump')}
  @{ms=450;keys=@('Left')}
  @{ms=300;keys=@()}
  @{ms=1250;keys=@('Right');stopWhen=@{xGte=55}}
  @{ms=250;keys=@()}
 }
 $before=[DateTime]::UtcNow.ToString('O')
 $move=Invoke-RoomRpc $runs[0].Data 'input.route' @{scene=$Scene;steps=@($steps)} ($WindowSeconds + 15)
 $move | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'shared-route.json')
 if ($move.status -ne 'inputRoute' -or $move.data.phase -ne 'finished') {throw "Route ended with $($move.status)/$($move.data.phase)"}
 $positions=@($move.data.trace | ForEach-Object x | Sort-Object)
 if($positions.Count -lt 2 -or $positions[-1]-$positions[0] -lt 2) {throw 'SC route did not move'}
 $elapsed=([DateTime]::UtcNow-[DateTime]::Parse($before).ToUniversalTime()).TotalMilliseconds
 if($elapsed -lt 1000*$WindowSeconds){ Start-Sleep -Milliseconds ([int](1000*$WindowSeconds-$elapsed)) }
 $endOfMovementWindow = [DateTimeOffset]::Parse($before).AddSeconds($WindowSeconds).UtcDateTime.ToString('O')
 Save-Window 'shared-move' $before $endOfMovementWindow
 $end=SidePair 'scene.query' @{} @{}
 $end | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'final-scene.json')
} finally {
 try {
  if ($relay -and !$relay.HasExited) { New-Item -ItemType File -Path (Join-Path $out 'relay.stop') | Out-Null; if(!$relay.WaitForExit(4000)){Stop-Process -InputObject $relay} }
 } finally {Stop-RoomTestClients $started}
}
