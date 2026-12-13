[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28569,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Bay_Fort_08'
$gate = 'left1'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    crest = @{ id = 'Hunter' }
}
$shrinePath = 'Crest Get Shrine[0]'
$actorPaths = @(
    'Battle Scene[0]/Wave 1[0]/Bay Pirate Hookshot (1)[0]'
    'Battle Scene[0]/Wave 1[0]/Bay Pirate Hookshot[0]'
    'Battle Scene[0]/Wave 2[0]/Bay Pirate Cannon[0]'
    'Battle Scene[0]/Wave 2[0]/Bay Pirate Hookshot (1)[0]'
    'Battle Scene[0]/Wave 3[0]/Bay Pirate Hulk[0]'
)

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 20) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}

function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}

function Wait-Fort([int]$Side, [string]$Label, [hashtable]$Conditions) {
    $spec = @{ scene = $scene; roomReady = $true; encounterId = 155; timeoutMs = 12000 }
    foreach ($key in $Conditions.Keys) { $spec[$key] = $Conditions[$key] }
    $result = Call-Side $Side 'wait.until' $spec 17
    Save-Side $Side $Label $result
    if (!$result.matched) { throw "Side $Side did not reach $Label. See $($roomCase.CaseDirs[$Side])/$Label.json." }
}

function Get-Fort([int]$Side) {
    Call-Side $Side 'scene.query' @{
        rootNames = @('Battle Scene', 'Crest Get Shrine')
        nameRegex = '^(?:Battle Scene|Bay Pirate (?:Cannon|Hookshot(?: \(1\))?|Hulk)|Wall Collider|Crest Get Shrine|Crest Get Hornet|End Scene|Active Before Battle)$'
        includeInactive = $true; playerDataFields = @('bayFort08_battleCompleted', 'CurrentCrestID'); limit = 24
    }
}

function Assert-Wall([int]$Side, [string]$Label, [bool]$Blocked) {
    $snapshot = Get-Fort $Side
    Save-Side $Side $Label $snapshot
    $wall = @($snapshot.objects | Where-Object path -CEQ 'Battle Scene[0]/Gates[0]/Battle Gate Bay[0]/Wall Collider[0]')
    if ($wall.Count -ne 1 -or (@($wall[0].colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0) -ne $Blocked) {
        throw "Side $Side has unexpected arena wall collision at $Label. See $($roomCase.CaseDirs[$Side])/$Label.json."
    }
}

function Find-Log([int]$Side, [string]$Pattern, [int]$AfterLine) {
    Select-String -LiteralPath $roomCase.Runs[$Side].Data.liveBepInExLog -Pattern $Pattern |
        Where-Object { $_.LineNumber -gt $AfterLine }
}

function Open-SeafarerShrine {
    $placement = Call-Side 0 'legacy' @{ target = '@combat-approach-fort-hulk'; slot = 1 }
    Save-Side 0 'shrine-placement' $placement
    if ($null -eq $placement.floorY) { throw "Could not reach the Seafarer shrine. $($placement.error)" }
    Wait-Fort 0 'shrine-ready' @{ heroOnGround = $true; heroCanInput = $true; heroXMin = 55; heroXMax = 59; heroYMin = 37; heroYMax = 40 }
    $interact = Call-Side 0 'input.route' @{ scene = $scene; steps = @(@{ ms = 250; keys = @('Up') }) } 6
    Save-Side 0 'shrine-interact' $interact
    Wait-Fort 0 'shrine-can-bind' @{ fsm = @{ path = $shrinePath; fsmName = 'Control'; state = 'Can Bind' } }
    # Press Bind after each completed native animation. Seafarer's last Bind breaks through the shrine floor.
    for ($press = 1; $press -le 3; $press++) {
        $bind = Call-Side 0 'input.route' @{ scene = $scene; steps = @(@{ ms = 1200; keys = @('Cast') }, @{ ms = 120; keys = @() }) } 7
        Save-Side 0 "shrine-bind-$press" $bind
        if ($press -lt 3) {
            Wait-Fort 0 "shrine-rebind-$press" @{ fsm = @{ path = $shrinePath; fsmName = 'Control'; state = 'Rebind Ready' } }
        }
    }
    Wait-Fort 0 'shrine-crest-message' @{ fsm = @{ path = $shrinePath; fsmName = 'Control'; state = 'Crest Msg' } }
    # The native UI discards input during its reveal animation, then accepts QuickCast as a confirm key.
    # Confirming lets the game reload at door_memoryEnd and finish the shrine sequence.
    $confirmSteps = @(for ($pulse = 0; $pulse -lt 10; $pulse++) {
        @{ ms = 150; keys = @('QuickCast') }
        @{ ms = 350; keys = @() }
    })
    $confirm = Call-Side 0 'input.route' @{ scene = $scene; steps = $confirmSteps } 10
    Save-Side 0 'shrine-crest-confirm' $confirm
    Wait-Fort 0 'native-start' @{ encounterStarted = $true; heroCanInput = $true; heroOnGround = $true; heroYMax = 9 }
    $afterShrine = Get-Fort 0
    Save-Side 0 'native-crest-equipped' $afterShrine
    if ($afterShrine.playerData.CurrentCrestID -cne 'Seafarer') {
        throw 'The native shrine did not leave Seafarer equipped on the host.'
    }
}

function Clear-Wave([int]$Wave, [int[]]$Members) {
    foreach ($side in 0, 1) {
        Wait-Fort $side "wave-$Wave" @{ encounterStarted = $true; encounterWave = ($Wave - 1) }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(95)
    $remaining = [Collections.Generic.HashSet[int]]::new()
    foreach ($member in $Members) { $null = $remaining.Add($member) }
    $pattern = '\[encounter\] publish .* phase=Fighting active={0} queued=\d+ hp=(?<hp>[-0-9,]+) encounter=155\b' -f $Wave
    while ($remaining.Count -gt 0 -and [DateTime]::UtcNow -lt $deadline) {
        $published = Find-Log 0 $pattern $hostLogOffset | Select-Object -Last 1
        if (!$published) { Start-Sleep -Milliseconds 150; continue }
        $hp = $published.Matches[0].Groups['hp'].Value -split ','
        if ($hp.Count -ne $actorPaths.Count) { throw "Fort encounter roster size changed in wave $Wave." }
        $snapshot = Get-Fort 1
        # Native HP on an unstarted wave does not make its actors valid targets.
        $attackable = @($snapshot.objects | Where-Object {
            $_.active -and $_.health.hp -gt 0 -and !$_.health.invincible -and
                @($_.colliders | Where-Object { $_.active -and !$_.trigger -and $_.size[0] -gt 0 -and $_.size[1] -gt 0 }).Count
        })
        $target = $null
        foreach ($member in $Members) {
            if (!$remaining.Contains($member)) { continue }
            if ([int]$hp[$member] -eq 0) { $null = $remaining.Remove($member); continue }
            if ([int]$hp[$member] -gt 0 -and $actorPaths[$member] -cin $attackable.path) { $target = $member; break }
        }
        if ($null -eq $target) { Start-Sleep -Milliseconds 150; continue }
        $path = $actorPaths[$target]
        Save-Side 1 "target-$target" @{ path = $path; authority = $published.Line; guest = $snapshot }
        $strike = Call-Side 1 'legacy' @{ target = '@encounter-strike'; argument = $path; fromScene = '0'; slot = 2 } 50
        Save-Side 1 "strike-$target" $strike
        if (!$strike.defeated) { throw "Guest did not defeat $path. See $($roomCase.CaseDirs[1])/strike-$target.json." }
        $null = $remaining.Remove($target)
    }
    if ($remaining.Count -ne 0) { throw "Wave $Wave did not clear. Remaining slots: $($remaining -join ', ')." }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-fort-hulk' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        if ($run.gameVersion -cne '1.1.33339' -or [string]$run.steamBuild -cne '27278562') { throw 'DLC runtime identity mismatch.' }
        # This is the native entry used by Bay_Fort_12/right1.
        $arrival = Invoke-RoomRpc $run 'legacy' @{ target = $scene; argument = $gate; slot = $side + 1 } 40
        Save-Side $side 'native-entry' $arrival
        if ($arrival.status -cne 'arrived' -or $arrival.reply -cnotmatch ('actualScene="{0}" actualGate="{1}"' -f $scene, $gate)) {
            throw "Side $side did not arrive through $scene/$gate."
        }
        Wait-Fort $side 'fresh-entry' @{ encounterStarted = $false; encounterCompleted = $false; heroCanInput = $true; playerDataBool = @{ bayFort08_battleCompleted = $false } }
        # The native fort can block the lower exit before the shrine sequence begins.
        Save-Side $side 'before-battle' (Get-Fort $side)
    }
    $hostLogOffset = $roomCase.LogOffsets[$roomCase.Runs[0].Data.liveBepInExLog]
    $guestLogOffset = @(Get-Content -LiteralPath $roomCase.Runs[1].Data.liveBepInExLog).Count
    Open-SeafarerShrine

    # The playmaker sequence drops the host into the lower arena. Join via the real same-scene room command.
    $request = Invoke-RoomRpc $roomCase.Runs[1].Data 'legacy' @{ target = '@room-chat'; argument = '/tp "SilkHost"' } 12
    Save-Side 1 'tp-request' $request
    Wait-Fort 1 'guest-in-arena' @{ encounterStarted = $true; heroOnGround = $true; heroCanInput = $true; heroXMin = 43; heroXMax = 80; heroYMax = 9 }
    $tp = @(Find-Log 1 '\[tp\] arrived mode=same-scene scene=Bay_Fort_08\b' $guestLogOffset)
    Save-Side 1 'tp-arrival' @($tp.Line)
    if ($tp.Count -ne 1) { throw 'Missing the same-scene /tp arrival.' }
    foreach ($side in 0, 1) { Assert-Wall $side 'battle-wall-closed' $true }

    Clear-Wave 1 @(0, 1)
    Clear-Wave 2 @(2, 3)
    Clear-Wave 3 @(4)
    foreach ($side in 0, 1) {
        Wait-Fort $side 'battle-completed' @{ encounterCompleted = $true; encounterGateCollidersActive = 0; playerDataBool = @{ bayFort08_battleCompleted = $true } }
        Assert-Wall $side 'battle-wall-released' $false
    }
    $hulkKill = @(Find-Log 0 'enemy="Battle Scene\[0\]/Wave 3\[0\]/Bay Pirate Hulk\[0\]".*(?:source="SilkConnect Encounter Hit\[0\]"|owner=remote:\d+) .*attack=Nail.*(?:hpAfter=0\b|hpAfter=-\d+\b|dead=True\b)' $hostLogOffset)
    Save-Side 0 'guest-hulk-lethal-hit' @($hulkKill.Line)
    if ($hulkKill.Count -ne 1) { throw "Expected one forwarded lethal needle hit on the Fort Hulk, found $($hulkKill.Count)." }
    Write-Host 'PASS: Fort native entry and Seafarer Bind, guest same-scene teleport, three waves, guest Hulk kill and completion with both walls released.'
} catch {
    if ($roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' (Get-Fort $side) } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    Stop-RoomTestClients $started
}
