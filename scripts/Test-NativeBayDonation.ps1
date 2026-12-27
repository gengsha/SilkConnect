[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
function Board([int]$side, [string]$action = 'state') {
    $reply = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{
        target = '@progress-local-quest'; argument = "donate-$action"; slot = $side + 1
    }
    if ($null -eq $reply.data.fsm) { throw "Board probe failed: $($reply | ConvertTo-Json -Compress -Depth 4)" }
    $reply.data
}
function Wait-Board([int]$side, [string]$label, [scriptblock]$check) {
    $until = [DateTime]::UtcNow.AddSeconds(22)
    $trace = [Collections.Generic.List[object]]::new()
    $pressed = $false
    do {
        $v = Board $side
        $trace.Add($v)
        if ($label -eq 'payment' -and $v.completed -and $v.pending -and $v.prompt -contains 'Wait for Input' -and !$pressed) {
            $pressed = $true
            $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'input.route' @{
                scene = 'Bay_01'; uiRoute = $true; steps = @(@{ms=100;keys=@('MenuSubmit')},@{ms=100;keys=@()})
            }
        }
        $done = & $check $v
        if ($done) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    $trace | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json") -Encoding UTF8
    if (!$done) { throw "Side $side $label failed: $($v | ConvertTo-Json -Compress)" }
    $v
}
try {
    $state = @{ playerFlags = @{ bindCutscenePlayed = $true; defeatedBayTownAssault = $true }
        stats = @{rosaries = 2000}; quests = @{'Bay Donation 1' = 'unseen'} }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'bay-donation' $state $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256) evidence=$($roomCase.CaseDirs[$side])"
        $null = Invoke-RoomRpc $run 'legacy' @{target = 'Bay_01'; argument = 'left1'; slot = $side + 1} 35
        $ready = Invoke-RoomRpc $run 'wait.until' @{scene = 'Bay_01'; heroCanInput = $true; connected = $true; roomReady = $true; timeoutMs = 12000} 16
        if (!$ready.data.matched) { throw "Side $side was not ready in Bay_01." }
    }
    foreach ($side in 0,1) {
        $null = Board $side 'open'
        $before = Wait-Board $side 'open' {param($v) $v.ui -eq 'DisplayQuests' -and !$v.fading}
        if (!$before.canComplete -or $before.completed -or $before.cost -le 0 -or $before.rosaries -ne 2000) {
            throw "Unexpected donation fixture: $($before | ConvertTo-Json -Compress)"
        }
        $null = Board $side 'select'
        $null = Wait-Board $side 'choice' {param($v) $v.ui -eq 'YesNo' -and !$v.fading}
        $null = Board $side 'confirm'
        $after = Wait-Board $side 'payment' {param($v) $v.completed -and !$v.pending -and $v.fsm -eq 'Idle' -and !$v.fading}
        if ($after.ui -eq 'DisplayQuests') { $null = Board $side 'close' }
        $end = Wait-Board $side 'control' {param($v) $v.canInput -and !$v.locked -and !$v.rolling -and !$v.pending -and $v.fsm -eq 'Idle' -and !$v.prompt.Count}
        if (!$end.completed -or $end.rosaries -ne ($before.rosaries - $before.cost)) { throw "Side $side donation debit mismatch." }
        Write-Host "PASS side $side native Bay Donation 1: $($before.rosaries) -> $($end.rosaries), hand-in idle, input restored."
    }
} finally { Stop-RoomTestClients $started }
