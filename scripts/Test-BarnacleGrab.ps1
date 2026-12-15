[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$scene = 'Aqueduct_07'
$barnacleQuery = @{ nameRegex = '^Swamp Barnacle(?: \(\d+\))?$'; playerDataFields = @('health', 'isInvincible') }

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}
function Wait-Log([int]$Side, [string]$Pattern) {
    $logFile = $roomCase.Runs[$Side].Data.liveBepInExLog
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $entry = Select-RoomTestLog -LiteralPath $logFile -Pattern $Pattern | Select-Object -First 1
        if ($entry) { return $entry.Line }
        Start-Sleep -Milliseconds 125
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing '$Pattern' in $logFile."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'barnacle-grab' `
        @{ playerFlags = @{ bindCutscenePlayed = $true }; cheats = @{ invincible = $false } } $false $started `
        -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true
    $before = @(foreach ($side in 0, 1) {
        $from = (Rpc $side 'scene.query' @{}).scene
        $null = Rpc $side 'legacy' @{ target = $scene; argument = 'right1'; fromScene = $from; slot = $side + 1 } 35
        $ready = Rpc $side 'wait.until' @{ scene = $scene; connected = $true; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20
        if (!$ready.matched) { throw "Side $side did not finish entering $scene." }
        $snapshot = Rpc $side 'scene.query' $barnacleQuery
        $null = Wait-Log $side "\[world-combat\] baseline visit=$($snapshot.visit) .*authority=(True|False)"
        $world = Rpc $side 'legacy' @{ target = '@combat'; slot = $side + 1 }
        if (!@($snapshot.objects | Where-Object { $_.active -and $_.health.enabled }).Count -or
            @($world.worldObjects | Where-Object { $_.prefab -cmatch $barnacleQuery.nameRegex }).Count) {
            throw "Side $side did not retain a native-only Swamp Barnacle."
        }
        $snapshot
    })

    $oneMask = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"stats":{"health":1}}'))
    $null = Rpc 1 'legacy' @{ target = '@state'; slot = 2; payload = $oneMask }
    $guestReady = Rpc 1 'scene.query' $barnacleQuery
    if ($guestReady.playerData.health -ne 1 -or $guestReady.playerData.isInvincible) { throw 'Guest is not at one mask with normal damage enabled.' }
    $barnacle = $guestReady.objects | Where-Object {
        $_.active -and @($_.fsms | Where-Object { $_.name -ceq 'Control' -and $_.state -in 'Idle', 'Idle - Maw Open' }).Count
    } | Sort-Object { [Math]::Abs($_.x - $guestReady.hero.x) } | Select-Object -First 1
    if (!$barnacle) { throw 'No idle local Swamp Barnacle was available for the capture.' }
    # Trigger only the capture entry on Guest. All chewing, damage, release and death actions run natively.
    $trigger = Rpc 1 'fsm.act' @{ path = $barnacle.path; fsmName = 'Control'; action = 'sendEvent'; event = 'GRAB HERO' }
    $grabDeadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $grabbed = Rpc 1 'scene.query' $barnacleQuery
        if (!$grabbed.hero.canInput -and $grabbed.playerData.isInvincible) { break }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $grabDeadline)
    $evidencePath = Join-Path $roomCase.CaseDirs[1] 'barnacle.json'
    [ordered]@{ before = $before; trigger = $trigger; grabbed = $grabbed } | ConvertTo-Json -Depth 16 |
        Set-Content -LiteralPath $evidencePath -Encoding utf8
    if ($grabbed.hero.canInput -or !$grabbed.playerData.isInvincible) { throw "Guest did not enter the native grab. See $evidencePath." }
    $release = Wait-Log 1 '\[world-combat\] barnacle\.release .*landed=True invincible=False'
    $down = Wait-Log 1 '\[rescue\] client\.down .*scene=Aqueduct_07 .*landing=True'
    $relayed = Wait-Log 0 '\[rescue\] server\.down .*scene=Aqueduct_07 life=Down'
    $reset = Rpc 1 'wait.until' @{ scene = $scene; fsm = @{ path = $barnacle.path; fsmName = 'Control'; state = 'Idle' }; timeoutMs = 8000 } 12
    $guestAfter = Rpc 1 'scene.query' $barnacleQuery
    $hostAfter = Rpc 0 'scene.query' $barnacleQuery
    [ordered]@{ before = $before; trigger = $trigger; grabbed = $grabbed; release = $release; down = $down; relayed = $relayed;
        reset = $reset; guest = $guestAfter; host = $hostAfter } | ConvertTo-Json -Depth 16 |
        Set-Content -LiteralPath $evidencePath -Encoding utf8
    if (!$reset.matched -or $guestAfter.playerData.isInvincible -or !$hostAfter.hero.canInput -or
        $hostAfter.playerData.isInvincible -or $hostAfter.playerData.health -ne $before[0].playerData.health) {
        throw 'The native grab did not reset cleanly or affected the idle teammate.'
    }
    Write-Host $release
    Write-Host $down
    Write-Host "PASS: Guest was grabbed and landed safely on lethal chomp. Host retained local control. Evidence: $($roomCase.CaseDirs[1])"
} finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
