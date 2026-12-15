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
$scene = 'Slab_16'
$battlePath = 'Event Control[0]/Battle Cloaked Scene[0]'
$waveQuery = @{ rootName = 'Event Control'; pathContains = "$battlePath/Wave 1[0]/"; nameRegex = '^(?:Slab Fly (?:Mid \(1\)|Large)|.+ Collider)$'; includeRenderers = $true }

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}
function Save-Evidence([int]$Side, [string]$Name, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Name.json") -Encoding utf8
}
function Enter-Arena([int]$Side) {
    $from = (Rpc $Side 'scene.query' @{}).scene
    $arrival = Rpc $Side 'legacy' @{ target = $scene; argument = 'top1'; fromScene = $from; slot = $Side + 1 } 35
    Save-Evidence $Side 'arrival' $arrival
    $ready = Rpc $Side 'wait.until' @{ scene = $scene; connected = $true; roomReady = $true; heroCanInput = $true; timeoutMs = 15000 } 20
    if (!$ready.matched) { throw "Side $Side did not enter $scene." }
    $position = Rpc $Side 'legacy' @{ target = '@combat-approach-slab-battle'; slot = $Side + 1 }
    Save-Evidence $Side 'approach' $position
    $grounded = Rpc $Side 'wait.until' @{ scene = $scene; heroOnGround = $true; heroCanInput = $true; timeoutMs = 7000 } 10
    if (!$grounded.matched) { throw "Side $Side did not land at the arena approach." }
    $approach = Rpc $Side 'input.route' @{ scene = $scene; steps = @(
        @{ keys = @('Right'); ms = 1100; stopWhen = @{ xGte = $position.inspectX - 0.6 } },
        @{ keys = @(); ms = 500 }
    ) } 8
    Save-Evidence $Side 'inspect-approach' $approach
    $prompt = Rpc $Side 'scene.query' @{ rootName = 'Event Control'; pathContains = "$battlePath/Start Inspect[0]"; nameRegex = '^Start Inspect$' }
    Save-Evidence $Side 'inspect-prompt' $prompt
    $inspect = $prompt.objects | Where-Object path -CEQ "$battlePath/Start Inspect[0]"
    if (!$inspect.interaction.available -or !$inspect.interaction.showing) {
        throw "Side $Side did not register the native inspect prompt. See inspect-prompt.json."
    }
    Save-Evidence $Side 'before' (Rpc $Side 'scene.query' $waveQuery)
    $route = Rpc $Side 'input.route' @{ scene = $scene; steps = @(@{ keys = @('Up'); ms = 450 }) } 8
    Save-Evidence $Side 'inspect-input' $route
    $intro = Rpc $Side 'wait.until' @{ scene = $scene; heroYMax = 23; heroOnGround = $true; heroCanInput = $true; playerDataBool = @{ slab_cloak_battle_encountered = $true }; timeoutMs = 12000 } 15
    Save-Evidence $Side 'intro' $intro
    if (!$intro.matched) { throw "Side $Side did not complete the native inspect cutscene." }
}
function Wait-ForFirstWave([int]$Side) {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $snapshot = Rpc $Side 'scene.query' $waveQuery
        $hurtboxes = @($snapshot.objects | Where-Object {
            $_.active -and $_.layer -eq 11 -and @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count
        })
        $spawned = @($snapshot.objects | Where-Object {
            $fly = $_
            $fly.health.hp -gt 0 -and !$fly.health.dead -and $fly.active -and
            @($fly.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff }).Count -and
            @($hurtboxes | Where-Object { $_.path -ceq $fly.path -or $_.path.StartsWith("$($fly.path)/", [StringComparison]::Ordinal) }).Count
        })
        if ($spawned.Count -eq 2) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence $Side 'first-wave' $snapshot
    if ($snapshot.scene -cne $scene -or $spawned.Count -ne 2) {
        throw "Side $Side has $($spawned.Count) of 2 active, rendered first-wave enemies with collision. See $($roomCase.CaseDirs[$Side])."
    }
    $spawned
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $port = Get-FreeUdpPort
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures $port 'slab-cloaked-battle' `
        @{ crest = @{ id = 'Hunter' }; cheats = @{ invincible = $true }; playerFlags = @{ bindCutscenePlayed = $true; slab_cloak_battle_completed = $false; slab_cloak_battle_encountered = $false } } `
        $false $started -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true
    $null = Rpc 1 'legacy' @{ target = '@room-leave'; slot = 2 }
    $offline = Rpc 1 'wait.until' @{ connected = $false; roomReady = $false; timeoutMs = 7000 } 10
    if (!$offline.matched) { throw 'Guest is still connected at solo entry.' }
    Enter-Arena 0
    $first = @(Wait-ForFirstWave 0)
    $hostBattle = Rpc 0 'wait.until' @{ scene = $scene; encounterId = 143; encounterStarted = $true; encounterEnemies = 2; timeoutMs = 5000 } 8
    Save-Evidence 0 'battle' $hostBattle
    if (!$hostBattle.matched) { throw 'The host native battle controller did not start the first wave.' }
    Write-Host 'Solo host started Slab_16 with both native enemies active.'

    $null = Rpc 1 'legacy' @{ target = '@room-join'; argument = [string]$port; slot = 2 }
    $guestConnected = Rpc 1 'wait.until' @{ connected = $true; roomReady = $true; timeoutMs = 20000 } 25
    if (!$guestConnected.matched) { throw 'Guest could not rejoin the host.' }
    Enter-Arena 1
    $replicas = @(Wait-ForFirstWave 1)
    $hostLive = Rpc 0 'scene.query' $waveQuery
    Save-Evidence 0 'after-join' $hostLive
    foreach ($actor in $replicas) {
        $original = $hostLive.objects | Where-Object { $_.path -ceq $actor.path }
        if (!$original -or $original.health.dead -or $original.health.hp -ne $actor.health.hp) {
            throw "First-wave HP differs for $($actor.path)."
        }
    }
    Write-Host "PASS: Solo-host first wave and guest replication in $scene. Evidence $($roomCase.CaseDirs -join ', ')"
} finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
