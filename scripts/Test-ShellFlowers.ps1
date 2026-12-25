[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$HostFirst,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$scene = 'Room_Witch'
$roomCase = $null
$timeline = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
function Both([string]$method, [hashtable]$params0, [hashtable]$params1 = $params0) {
    $responses = Invoke-RoomRpcParallel @(
        @{RunData=$roomCase.Runs[0].Data; Method=$method; Params=$params0; TimeoutSeconds=35},
        @{RunData=$roomCase.Runs[1].Data; Method=$method; Params=$params1; TimeoutSeconds=35}
    )
    foreach ($side in 0,1) {
        $timeline[$side].Add(@{method=$method; data=$responses[$side].data})
        $responses[$side].data
    }
}
function Route([object[]]$steps) {
    $reports = Both 'input.route' @{scene=$scene; steps=$steps}
    foreach ($report in $reports) {
        if ($report.phase -ne 'finished' -or !$report.inputTicks -or !$report.applyCalls) { throw 'Missing native input ticks.' }
    }
}
function View {
    Both 'scene.query' @{nameRegex='^Wood Witch$'; wishName='Shell Flowers'; includeDialogue=$true; includeRemoteVisibility=$true;
        playerDataFields=@('MetWoodWitch','WoodWitchOfferedFlowerQuest')}
}
function State($v) { ($v.objects.fsms | Where-Object name -eq 'Dialogue').state }
function Shots([string]$label) {
    foreach ($side in 0,1) {
        $path = Join-Path $roomCase.CaseDirs[$side] "$label.png"
        & (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $profiles[$side] -Method screenshot -Params @{returnBinary=$true} -SaveBinaryPath $path -Timeout 8 | Out-Null
    }
}
function Describe($v) {
    "$($v.ts) $(State $v) x=$($v.hero.x) canInput=$($v.hero.canInput) relinquished=$($v.hero.controlRelinquished) dialogue=$($v.dialogue.running) wish=$($v.wish | ConvertTo-Json -Compress)"
}
function Released($v) {
    (State $v) -eq 'Idle' -and !$v.dialogue.running -and !$v.dialogue.open -and !$v.wish.choice -and !$v.wish.acceptUI -and
        $v.hero.canInput -and !$v.hero.controlRelinquished -and !$v.wish.blocked -and $v.wish.accepted -and !$v.wish.completed
}
try {
    $fixture = @{playerFlags=@{bindCutscenePlayed=$true;MetWoodWitch=$true;WoodWitchOfferedFlowerQuest=$false};quests=@{'Shell Flowers'='unseen'}}
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'shell-flowers' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $null = Both 'legacy' @{target=$scene;argument='left1';slot=1} @{target=$scene;argument='left1';slot=2}
    $null = Both 'wait.until' @{scene=$scene;heroCanInput=$true;heroOnGround=$true;roomReady=$true;connected=$true;timeoutMs=12000}
    $entry = View
    foreach ($v in $entry) {
        Write-Host "Entry: $(Describe $v)"
        if ($v.hero.x -ge 16.3 -or $v.wish.accepted -or $v.wish.completed -or !$v.playerData.MetWoodWitch) { throw 'Wrong starting position or quest fixture.' }
    }
    # Wood Witch/Appear Range starts at x=9.78. The NPC prompt is centred at x=18.58.
    Route @(@{ms=3200;keys=@('Right');stopWhen=@{xGte=16.3}},@{ms=180;keys=@()})
    $null = Both 'wait.until' @{scene=$scene;heroCanInput=$true;heroOnGround=$true;fsm=@{name='Wood Witch';fsmName='Dialogue';state='Idle'};timeoutMs=12000}
    $near = View
    foreach ($v in $near) {
        Write-Host "Approach: $(Describe $v) peers=$($v.remoteVisibility.Count)"
        if ($v.remoteVisibility.Count -ne 1 -or $v.hero.x -lt 15.5 -or $v.hero.x -gt 21.8) { throw 'Both clients must be together near the witch.' }
    }
    Route @(@{ms=180;keys=@('Up')},@{ms=200;keys=@()})
    # QuickCast advances text but cannot select a Yes/No option. Keep both at the same barrier.
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $views = View
        if (@($views | Where-Object { (State $_) -eq 'Flower Quest Yes No 2' -and $_.wish.choiceReady -and !$_.wish.accepted }).Count -eq 2) { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'The two native Shell Flowers prompts did not become interactive together.' }
        Route @(@{ms=100;keys=@('QuickCast')},@{ms=240;keys=@()})
    } while ($true)
    $views | ForEach-Object { Write-Host "Simultaneous prompt: $(Describe $_)" }
    Shots 'prompt'
    $confirm = @{scene=$scene;steps=@(@{ms=120;keys=@('MenuSubmit','Jump')},@{ms=220;keys=@()})}
    $neutral = @{scene=$scene;steps=@(@{ms=340;keys=@()})}
    $guestPending = [bool]$HostFirst
    if ($guestPending) { $null = Both 'input.route' $confirm $neutral }
    else { Route $confirm.steps }
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    $captured = $false
    do {
        $views = View
        if ($guestPending) {
            if (!$views[1].wish.choiceReady -or $views[1].wish.accepted) { throw 'Host action disturbed guest prompt.' }
            if (Released $views[0]) {
                $views | ForEach-Object { Write-Host "Host released, guest reading: $(Describe $_)" }
                Shots 'staggered'
                $null = Both 'input.route' $neutral $confirm
                $guestPending = $false
                continue
            }
        }
        if (!$captured -and (($HostFirst -and $views[0].wish.sequenceStates -contains 'Control:Wait for Input') -or
            (!$HostFirst -and $views[0].wish.acceptUI -and $views[1].wish.acceptUI))) {
            $views | ForEach-Object { Write-Host "Acceptance: $(Describe $_)" }
            Shots 'accepted'
            $captured = $true
        }
        if ((Released $views[0]) -and (Released $views[1])) { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Native confirmation or return to input did not finish.' }
        $plans = foreach ($v in $views) {
            $keys = @()
            if ($v.wish.acceptUI -and (!$HostFirst -or $v.wish.sequenceStates -contains 'Control:Wait for Input')) { $keys = @('MenuSubmit','Jump') }
            elseif ($v.dialogue.running) { $keys = @('QuickCast') }
            @{scene=$scene;steps=@(@{ms=110;keys=$keys},@{ms=250;keys=@()})}
        }
        $null = Both 'input.route' $plans[0] $plans[1]
    } while ($true)
    Route @(@{ms=320;keys=@('Left')},@{ms=120;keys=@()})
    $after = View
    foreach ($side in 0,1) {
        $v = $after[$side]
        $distance = $views[$side].hero.x - $v.hero.x
        Write-Host "Side $side moved left $distance : $(Describe $v)"
        if ($distance -lt 1 -or !$v.hero.canInput -or !$v.wish.accepted -or $v.wish.completed -or $v.remoteVisibility.Count -ne 1) { throw "Side $side failed movement or local quest check." }
    }
    $null = Both 'wait.until' @{connected=$true;roomReady=$true;heroCanInput=$true;scene=$scene;timeoutMs=3000}
    Write-Host "PASS simultaneous Wood Witch offer (HostFirst=$HostFirst), both accepted and moved independently."
} catch {
    if ($roomCase) {
        try { View | ForEach-Object { Write-Host "Failure: $(Describe $_)" }; Shots 'failure' } catch { Write-Warning $_ }
    }
    throw
} finally {
    try {
        if ($roomCase) {
            foreach ($side in 0,1) {
                $timeline[$side] | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] 'timeline.json') -Encoding utf8
                Select-RoomTestLog $roomCase.Runs[$side].Data.liveBepInExLog '\[progress\] wish\.' | ForEach-Object { Write-Host $_.Line }
            }
        }
    } finally { Stop-RoomTestClients $started }
}
