[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$bench = 'Under_17'
$hazard = 'Under_19b'

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout
}
function Warp-Side([int]$Side, [string]$Scene, [string]$Gate) {
    $from = (Call-Side $Side 'scene.query' @{}).data.scene
    $null = Call-Side $Side 'legacy' @{ target = $Scene; argument = $Gate; fromScene = $from; slot = $Side + 1 } 35
    $ready = (Call-Side $Side 'wait.until' @{ scene = $Scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20).data
    if (!$ready.matched) { throw "Side $Side is not ready at $Scene/$Gate." }
}
function Set-Fixture([int]$Side, [string]$Action) {
    $result = (Call-Side $Side 'legacy' @{ target = '@rescue-wipe-fixture'; argument = $Action; slot = $Side + 1 }).data
    if (!$result.prepared) { throw "Unable to prepare $Action for side ${Side}: $($result | ConvertTo-Json -Compress)" }
}
function Assert-NativeCurrencyRecycle([int]$Side) {
    Set-Fixture $Side 'observe-currency'
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $result = (Call-Side $Side 'legacy' @{ target = '@rescue-wipe-fixture'; argument = 'recycle-currency'; slot = $Side + 1 }).data
        if ($result.prepared) {
            Write-Host "Side $Side recycled native rosary and shell shard drops and cleared both registries."
            return
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Side $Side did not finish currency type discovery and native drop registration."
}
function Send-Chat([int]$Side, [string]$Command) {
    $null = Call-Side $Side 'legacy' @{ target = '@room-chat'; argument = $Command; slot = $Side + 1 }
}
function Set-State([int]$Side, [string]$Json) {
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Json))
    $null = Call-Side $Side 'legacy' @{ target = '@state'; slot = $Side + 1; payload = $payload }
}
function Invoke-LethalSpikes([int]$Side) {
    # Native TakeDamage clamps SPIKES to one mask. Let native entry protection settle first.
    Start-Sleep -Seconds 2
    Set-State $Side '{"stats":{"health":1}}'
    Send-Chat $Side '/screscue probe damage 1 2'
}
function Wait-Log([int]$Side, [string]$Pattern, [int]$After = 0) {
    $file = $roomCase.Runs[$Side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $match = Select-RoomTestLog $file $Pattern | Where-Object LineNumber -GT $After | Select-Object -First 1
        if ($match) { return $match.Line }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing '$Pattern' for side $Side after line $After. See $file."
}
function Assert-NoArrow([string]$GuestState) {
    $log = $roomCase.Runs[0].Data.liveBepInExLog
    $after = @(Get-Content -LiteralPath $log).Count
    Send-Chat 0 '/scux locator'
    $sample = Wait-Log 0 '\[ux\] probe\.locator ' $after
    if ($sample -notmatch "suppressed='' offscreen=0 ") { throw "Unexpected arrow with guest $GuestState. $sample" }
    Write-Host "Guest $GuestState in $hazard is not shown by the locator in $bench."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'rescue-wipe' @{
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started -SkipBuild:$UsePrebuilt -SequentialJoin $true
    foreach ($side in 0, 1) {
        Warp-Side $side $bench 'left1'
        Set-Fixture $side 'checkpoint'
    }

    Warp-Side 1 $hazard 'right1'
    Assert-NativeCurrencyRecycle 1
    $null = Wait-Log 0 "\[room\] member .*scene=$hazard present=True"
    Set-State 1 '{"playerFlags":{"atBench":true}}'
    $null = Wait-Log 1 '\[rescue\] client\.benchRestSent .*scene=Under_19b'
    Assert-NoArrow 'at bench'
    Set-State 1 '{"playerFlags":{"atBench":false}}'
    Set-Fixture 1 'broken-drop'
    Invoke-LethalSpikes 1
    Write-Host (Wait-Log 1 '\[rescue\] client\.down serial=1 scene=Under_19b .*terrainHazard=True')
    $null = Wait-Log 0 '\[rescue\] server\.down .*serial=1 scene=Under_19b'
    Assert-NoArrow 'downed'

    Warp-Side 0 $hazard 'right1'
    Assert-NativeCurrencyRecycle 0
    Invoke-LethalSpikes 0
    Write-Host (Wait-Log 0 '\[rescue\] server\.wipe round=1')
    Write-Host (Wait-Log 1 '\[rescue\] skipped currency death callback with missing physics components')
    foreach ($side in 0, 1) {
        Write-Host (Wait-Log $side '\[rescue\] client\.readySent round=1 scene=Under_17')
        Write-Host (Wait-Log $side '\[rescue\] client\.released round=1')
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        $benchState = $null
        $route = $null
        do {
            $arrived = (Call-Side $side 'scene.query' @{ playerDataFields = @('atBench') }).data
            if ($arrived.scene -ne $bench) { throw "Side $side did not return to $bench." }
            if ($arrived.hero.canInput -and !$arrived.playerData.atBench) { break }
            $benchState = (Call-Side $side 'fsm.act' @{ name = 'RestBench'; fsmName = 'Bench Control'; action = 'getVars' }).data
            # A death wake-up may stand up on its own. Jump only once the bench listens for it.
            if ($null -eq $route -and $benchState.state -eq 'Resting') {
                $route = (Call-Side $side 'input.route' @{ scene = $bench; steps = @(
                    @{ keys = @('Jump'); ms = 180 },
                    @{ keys = @(); ms = 500 }
                ) }).data
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$arrived.hero.canInput -or $arrived.playerData.atBench) {
            throw "Side $side did not recover input after the wipe. Bench=$($benchState.state) atBench=$($arrived.playerData.atBench) Route=$($route | ConvertTo-Json -Depth 6 -Compress)"
        }
        Write-Host "Side $side stood up and recovered input in $bench."
    }
    Start-Sleep -Seconds 2
    foreach ($side in 0, 1) {
        $hpBefore = (Call-Side $side 'scene.query' @{ playerDataFields = @('health') }).data.playerData.health
        Send-Chat $side '/screscue probe damage 1 1'
        $hpAfter = (Call-Side $side 'scene.query' @{ playerDataFields = @('health') }).data.playerData.health
        if ($hpAfter -ne ($hpBefore - 1)) { throw "Side $side could not take damage after the wipe ($hpBefore -> $hpAfter)." }
        Write-Host "Side $side took damage again and remained in $bench ($hpBefore -> $hpAfter)."
    }
    Write-Host 'PASS: native currency recycle, remote bench/cocoon locator, and party wipe with an invalid currency object.'
} finally {
    Stop-RoomTestClients $started
}
