[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28568,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null
$scene = 'Bay_Armada'
$gate = 'bot2'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    crest = @{ id = 'Hunter' }
    abilities = @{ 'Swift Step' = $true; 'Faydown Cloak' = $true; "Drifter's Cloak" = $true }
}

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 20) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}

function Save-Side([int]$Side, [string]$Label, $Data) {
    $Data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Label.json")
}

function Get-Armada([int]$Side) {
    Call-Side $Side 'scene.query' @{
        rootNames = @('Battle Scene A', 'Battle Scene B', 'Post Battle Scene Group A', 'Post Battle Scene Group B')
        nameRegex = '^(?:Battle Scene [AB]|Post Battle Scene Group [AB]|Bay Pirate .+)$'
        includeInactive = $true
        limit = 100
    }
}

function Assert-PostBattle([int]$Side, [string]$Controller, [bool]$Expected) {
    $snapshot = Get-Armada $Side
    $group = @($snapshot.objects | Where-Object path -CEQ "Post Battle Scene Group ${Controller}[0]")
    Save-Side $Side "post-$Controller-$Expected" $snapshot
    if ($group.Count -ne 1 -or $group[0].active -ne $Expected) {
        throw "Side $Side, post-battle group $Controller did not reach active=$Expected."
    }
}

function Enter-Armada([int]$Side) {
    # Load through the native Armada entry used by Bay_Ship_01/top1.
    $arrival = Invoke-RoomRpc $roomCase.Runs[$Side].Data 'legacy' @{ target = $scene; argument = $gate; slot = $Side + 1 } 40
    Save-Side $Side 'native-entry' $arrival
    if ($arrival.status -cne 'arrived' -or $arrival.reply -cnotmatch ('actualScene="{0}" actualGate="{1}"' -f $scene, $gate)) {
        throw "Side $Side did not arrive through $scene/$gate. See $($roomCase.CaseDirs[$Side])/native-entry.json."
    }
    Assert-PostBattle $Side 'A' $false
    Assert-PostBattle $Side 'B' $false
}

function Wait-Encounter([int]$Side, [int]$Id, [hashtable]$Conditions, [string]$Label) {
    $parameters = @{ scene = $scene; roomReady = $true; encounterId = $Id; timeoutMs = 12000 }
    foreach ($key in $Conditions.Keys) { $parameters[$key] = $Conditions[$key] }
    $result = Call-Side $Side 'wait.until' $parameters 16
    Save-Side $Side $Label $result
    if (!$result.matched) { throw "Side $Side, encounter $Id failed $Label. See $($roomCase.CaseDirs[$Side])/$Label.json." }
}

function Get-CaseLog([int]$Side, [string]$Pattern, [int]$AfterLine) {
    $log = $roomCase.Runs[$Side].Data.liveBepInExLog
    Select-String -LiteralPath $log -Pattern $Pattern | Where-Object { $_.LineNumber -gt $AfterLine }
}

function Open-Submarines([string]$Controller) {
    # The watercraft are local scenery. Both heroes must enter the native appear trigger.
    $emergeRequests = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'legacy'; TimeoutSeconds = 12
            Params = @{ target = '@combat-approach-armada'; argument = "$Controller-emerge"; slot = $side + 1 } }
    }
    $entries = @(Invoke-RoomRpcParallel $emergeRequests)
    foreach ($side in 0, 1) { Save-Side $side "appear-trigger-$Controller" $entries[$side].data }
    $statusRequests = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'legacy'; TimeoutSeconds = 8
            Params = @{ target = '@combat-approach-armada'; argument = "$Controller-status"; slot = $side + 1 } }
    }
    $previous = @($null, $null)
    $stableSamples = 0
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $states = @(Invoke-RoomRpcParallel $statusRequests | ForEach-Object data)
        $stable = $true
        foreach ($side in 0, 1) {
            if (!$states[$side].deckReady -or !$previous[$side].deckReady -or
                [Math]::Abs($states[$side].deckTop - $previous[$side].deckTop) -gt 0.1) { $stable = $false }
        }
        $stableSamples = if ($stable) { $stableSamples + 1 } else { 0 }
        if ($stableSamples -ge 2) { break }
        $previous = $states
        Start-Sleep -Milliseconds 220
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0, 1) { Save-Side $side "submarine-$Controller" $states[$side] }
    if ($stableSamples -lt 2) { throw "Armada submarine $Controller did not surface and settle on both clients." }
    foreach ($side in 0, 1) {
        $ready = Call-Side $side 'wait.until' @{ scene = $scene; roomReady = $true; heroCanInput = $true; timeoutMs = 8000 } 12
        Save-Side $side "after-surfacing-$Controller" $ready
        if (!$ready.matched) { throw "Side $side could not move after Armada submarine $Controller surfaced." }
    }
}

function Clear-Controller([string]$Controller, [int]$Id) {
    Open-Submarines $Controller
    $position = Call-Side 0 'legacy' @{ target = '@combat-approach-armada'; argument = $Controller; slot = 1 }
    Save-Side 0 "deck-$Controller" $position
    if ($null -eq $position.triggerWestX) { throw "The host could not reach the Armada $Controller approach. $($position.error)" }
    $deck = @{
        scene = $scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 10000
        heroXMin = $position.x - 1; heroXMax = $position.triggerWestX - 0.5
        heroYMin = $position.floorY; heroYMax = $position.floorY + 3
    }
    $hostReady = Call-Side 0 'wait.until' $deck 15
    Save-Side 0 "ready-$Controller" $hostReady
    if (!$hostReady.matched) { throw "The host did not settle on the Armada $Controller deck." }

    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $guestOffset = @(Get-Content -LiteralPath $guestLog).Count
    $request = Invoke-RoomRpc $roomCase.Runs[1].Data 'legacy' @{ target = '@room-chat'; argument = '/tp "SilkHost"' } 12
    Save-Side 1 "tp-request-$Controller" $request
    $guestReady = Call-Side 1 'wait.until' $deck 15
    Save-Side 1 "ready-$Controller" $guestReady
    $tp = @(Get-CaseLog 1 '\[tp\] arrived mode=same-scene scene=Bay_Armada\b' $guestOffset)
    Save-Side 1 "tp-arrival-$Controller" @($tp.Line)
    if (!$guestReady.matched -or $tp.Count -ne 1) { throw "Guest did not join the host on Armada deck $Controller via /tp." }

    foreach ($side in 0, 1) {
        $walk = Call-Side $side 'input.route' @{ scene = $scene; steps = @(
            @{ ms = 1400; keys = @('Right'); stopWhen = @{ xGte = $position.triggerWestX + 1.5 } }
        ) } 8
        Save-Side $side "walk-$Controller" $walk
        Wait-Encounter $side $Id @{ encounterStarted = $true } "start-$Controller"
    }
    # Keep this roster in the encounter packet order. Inactive waves may have active GameObjects and positive native HP.
    $memberPaths = if ($Controller -ceq 'B') {
        'Wave 1[0]/Bay Pirate Hookshot (3)[0]'
        'Wave 1[0]/Bay Pirate Hookshot (4)[0]'
        'Wave 1a[0]/Bay Pirate Bomber[0]'
        'Wave 2[0]/Bay Pirate Cannon[0]'
        'Wave 2[0]/Bay Pirate Hulk[0]'
        'Wave 2a[0]/Bay Pirate Bomber[0]'
    } else {
        'Wave 1[0]/Bay Pirate Hook Fly Variant[0]'
        'Wave 1[0]/Bay Pirate Hookshot[0]'
    }
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $publishedFight = '\[encounter\] publish .* phase=Fighting .* hp=(?<hp>[-0-9,]+) encounter={0}\b' -f $Id
    $guest = 1
    $deadline = [DateTime]::UtcNow.AddSeconds(100)
    $index = 0
    do {
        $snapshot = Get-Armada $guest
        if (@($snapshot.objects | Where-Object { $_.active -and $_.path -ceq "Post Battle Scene Group ${Controller}[0]" }).Count -eq 1) { break }
        $published = Get-CaseLog 0 $publishedFight $roomCase.LogOffsets[$hostLog] | Select-Object -Last 1
        if (!$published) { Start-Sleep -Milliseconds 200; continue }
        $hp = $published.Matches[0].Groups['hp'].Value -split ','
        if ($hp.Count -ne $memberPaths.Count) { throw "Armada $Controller encounter roster size changed." }
        $activePaths = for ($member = 0; $member -lt $hp.Count; $member++) {
            if ([int]$hp[$member] -gt 0) { "Battle Scene ${Controller}[0]/$($memberPaths[$member])" }
        }
        $enemy = $snapshot.objects | Where-Object {
            $_.path -cin $activePaths -and $_.active -and $_.health.hp -gt 0 -and !$_.health.invincible -and
                @($_.colliders | Where-Object { $_.active -and !$_.trigger -and $_.size[0] -gt 0 -and $_.size[1] -gt 0 }).Count
        } | Select-Object -First 1
        if (!$enemy) { Start-Sleep -Milliseconds 200; continue }
        Save-Side $guest "strike-target-$Controller-$index" @{ path = $enemy.path; authority = $published.Line }
        $strike = Call-Side $guest 'legacy' @{ target = '@encounter-strike'; argument = $enemy.path; fromScene = '0'; slot = 2 } 50
        Save-Side $guest "strike-$Controller-$index" $strike
        $index++
        if (!$strike.defeated) { throw "Guest did not defeat $($enemy.path)." }
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$index) { throw "No guest hits recorded for controller $Controller." }
    foreach ($side in 0, 1) {
        Wait-Encounter $side $Id @{ encounterCompleted = $true } "complete-$Controller"
        Assert-PostBattle $side $Controller $true
    }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-bay-armada' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        if ($run.gameVersion -cne '1.1.33339' -or [string]$run.steamBuild -cne '27278562') { throw 'DLC runtime identity mismatch.' }
        Enter-Armada $side
    }
    Save-Side 0 'combat-before' (Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 })
    Clear-Controller 'B' 162
    foreach ($side in 0, 1) { Assert-PostBattle $side 'A' $false }
    Clear-Controller 'A' 161
    foreach ($side in 0, 1) { Assert-PostBattle $side 'B' $true }
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $hulkKill = @(Get-CaseLog 0 'enemy="Battle Scene B\[0\]/Wave 2\[0\]/Bay Pirate Hulk\[0\]".*(?:source="SilkConnect Encounter Hit\[0\]"|owner=remote:\d+) .*attack=Nail.*(?:hpAfter=0\b|hpAfter=-\d+\b|dead=True\b)' $roomCase.LogOffsets[$hostLog])
    Save-Side 0 'guest-hulk-lethal-hit' @($hulkKill.Line)
    if ($hulkKill.Count -ne 1) { throw "Expected one forwarded lethal needle hit on the Armada Hulk, found $($hulkKill.Count)." }
    Write-Host 'PASS: Armada native entry, both same-scene teleports, guest Hulk kill, independent B and A completion on both clients.'
} catch {
    if ($roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' (Get-Armada $side) } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    Stop-RoomTestClients $started
}
