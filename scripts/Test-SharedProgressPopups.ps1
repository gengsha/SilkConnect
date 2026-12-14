[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$profiles = @($HostProfile, $GuestProfile)
$fixtures = @('host-default.dat', 'guest-default.dat' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" })
$started = [Collections.Generic.List[string]]::new()
$passes = [ordered]@{}
$failures = [ordered]@{}

function Call-Side([int]$side, [string]$method, [hashtable]$parameters) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters).data
}

function Invoke-Probe([int]$side, [string]$target, [string]$argument = '') {
    Call-Side $side 'legacy' @{ target = $target; slot = $side + 1; argument = $argument }
}

function Set-Fixture([int]$side, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 8 -Compress
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Call-Side $side 'legacy' @{ target = '@state'; slot = $side + 1; payload = $payload }
}

function Move-Side([int]$side, [string]$scene, [string]$gate) {
    $null = Invoke-Probe $side $scene $gate
    $null = Call-Side $side 'wait.until' @{ scene = $scene; heroCanInput = $true; timeoutMs = 12000 }
}

function Wait-Check([string]$description, [scriptblock]$predicate, [int]$seconds = 12) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $result = & $predicate
        if ($result) { return $result }
        Start-Sleep -Milliseconds 175
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $description."
}

function Read-Claims([int]$side, [string[]]$ids) {
    Invoke-Probe $side '@progress-popup-claims' ($ids -join ',')
}

function Assert-Unowned([int]$side, [string[]]$ids) {
    $claims = Read-Claims $side $ids
    foreach ($id in $ids) {
        if ($claims.$id -ne $false) { throw "Slot $($side + 1) must start without $id." }
    }
}

function Wait-Popup([int]$side, [string]$id) {
    $slot = $side + 1
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    Wait-Check "$id popup on slot $slot" {
        Select-String -LiteralPath $log -Encoding UTF8 -Pattern "\[progress\] popup slot=$slot id=$id " | Select-Object -First 1
    }
}

function Assert-Popup([int]$side, [string]$id, [string]$icon, [string]$title) {
    $slot = $side + 1
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    $popup = Wait-Popup $side $id
    $commit = Select-String -LiteralPath $log -Encoding UTF8 -Pattern "\[progress\] committed slot=$slot ids=(?:[^, ]+,)*$id(?:,|$)" | Select-Object -First 1
    $match = [regex]::Match($popup.Line, 'name="(?<name>.+)" sprite=(?<sprite>.+)$')
    $shownName = $match.Groups['name'].Value
    $sprite = $match.Groups['sprite'].Value -replace '\(Clone\)$', ''
    if (!$commit -or $commit.LineNumber -ge $popup.LineNumber) { throw "$id popped up before its successful save." }
    if (!$match.Success -or [string]::IsNullOrWhiteSpace($shownName) -or $shownName -notmatch $title -or
        !$sprite -or $sprite -eq '<missing>' -or ($icon -and $sprite -cne $icon)) {
        throw "Unexpected $id name or icon. $($popup.Line)"
    }
    $claims = Read-Claims $side @($id)
    if ($claims.$id -ne $true) { throw "Slot $slot does not own $id after the popup." }
    $passes[$id] = [ordered]@{ slot = $slot; name = $shownName; sprite = $sprite; logLine = $popup.LineNumber }
    Write-Host "PASS $id [slot $slot] $shownName / $sprite"
}

function Test-Sample([hashtable]$sample) {
    $id = $sample.id
    try {
        if ($sample.receiverScene) { Move-Side 1 $sample.receiverScene $sample.receiverGate }
        Assert-Unowned 1 @($id)
        if ($sample.receiver) { Set-Fixture 1 $sample.receiver }
        Set-Fixture 0 $sample.source
        Assert-Popup 1 $id $sample.icon $sample.title
    } catch { Add-Failure $id $_ }
}

function Add-Failure([string]$id, $problem) {
    $failures[$id] = $problem.Exception.Message
    Write-Host "FAIL $id $($failures[$id])"
}

try {
    $port = Get-FreeUdpPort
    $fixture = @{ stats = @{ rosaries = 40 }; playerFlags = @{ UnlockedFastTravel = $true; defeatedBellBeast = $true; bindCutscenePlayed = $true } }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $port 'shared-popups' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $hostVersion = $roomCase.Runs[0].Data
    Write-Host "Game $($hostVersion.gameVersion) / Steam $($hostVersion.steamBuild) / plugin $($hostVersion.pluginSha256) / harness $($hostVersion.testHarnessSha256)"
    Move-Side 0 'Tut_02' 'right1'
    Move-Side 1 'Belltown_07' 'left1'

    $samples = @(
        @{ id = 'SwiftStep'; source = @{ abilities = @{ 'Swift Step' = $true } }; icon = 'Inv_0029_spell_core_outer_icons_0000_1_sprint'; title = 'Swift Step|疾风步|疾風步' },
        @{ id = 'Silkspear'; source = @{ silkSkills = @('Silkspear') }; title = 'Silk.?spear|丝之矛|絲之矛' },
        @{ id = 'CrestWanderer'; source = @{ unlockCrests = @('Wanderer') }; title = 'Wanderer|漫游者|漫遊者' },
        @{ id = 'FleaBone_06'; source = @{ playerFlags = @{ SavedFlea_Bone_06 = $true } }; icon = 'QI_Flea'; title = 'Flea rescued|跳蚤已获救|跳蚤已獲救' },
        @{ id = 'NeedleStrike'; source = @{ abilities = @{ 'Needle Strike' = $true } }; icon = 'Hornet_Inv_pane_icons_0003_needle_sharpened'; title = 'available to learn|可学习|可學習' },
        @{ id = 'MelodyConductor'; source = @{ playerFlags = @{ HasMelodyConductor = $true } }; icon = 'QI_Main__0000_conductor_lit'; title = 'Conductor|指挥家|指揮家' },
        @{ id = 'Journal'; source = @{ abilities = @{ "Hunter's Journal" = $true } }; icon = 'Hornet_Inv_pane_icons_0003_journal'; title = 'Journal|日志|日誌|笔记|筆記' },
        @{ id = 'CoralBellshrineKey'; source = @{ sceneBools = @{ Bellshrine_Coral = @{ 'Collectable Item Pickup' = $true } } }; title = 'Simple Key|简易钥匙|簡易鑰匙' },
        @{ id = 'BonebottomShopCraftmetal'; source = @{ playerFlags = @{ PurchasedBonebottomToolMetal = $true } }; title = 'Craftmetal|制造金属|製造金屬' },
        @{ id = 'DivingBellKey'; source = @{ playerFlags = @{ BallowGivenKey = $true } }; title = 'Diving Bell|潜钟钥匙|潛鐘鑰匙' },
        @{ id = 'SlabKeyA'; source = @{ keys = @{ 'Key of the Indolent' = 1 } }; title = 'Key of the Indolent|怠惰之钥|怠惰之鑰' },
        @{ id = 'ToolMagnetiteDice'; source = @{ tools = @('Magnetite Dice') }; title = 'Dice|骰' },
        @{ id = 'ToolPouchPilgrimsRest'; source = @{ playerFlags = @{ PurchasedPilgrimsRestToolPouch = $true } }; title = 'Tool Pouch|工具袋|工具包' },
        @{ id = 'ToolKitForge'; source = @{ playerFlags = @{ PurchasedForgeToolKit = $true } }; title = 'Tool Kit|制作匣|製作匣' },
        @{ id = 'MaskBone_East_20'; source = @{ sceneBools = @{ Bone_East_20 = @{ 'Heart Piece' = $true } } }; title = 'Mask|面具' },
        @{ id = 'SpoolBone_11b'; source = @{ sceneBools = @{ Bone_11b = @{ 'Silk Spool' = $true } } }; title = 'Spool|灵丝轴碎片|靈絲軸碎片' },
        @{ id = 'MapDeepDocks'; source = @{ playerFlags = @{ HasDocksMap = $true } }; title = 'Deep Docks|深坞|深塢' },
        @{ id = 'MapUnderworks'; source = @{ playerFlags = @{ HasCitadelUnderstoreMap = $true } }; title = 'Underworks|Understore|下层|下層|工厂|工廠' },
        @{ id = 'TubeGrandBellway'; source = @{ playerFlags = @{ UnlockedCityBellwayTube = $true } }; icon = 'pin_tube_station_shop_icon'; title = 'Tube station opened|管道站已开启|管道站已開啟' },
        @{ id = 'BenchMossGrotto'; source = @{ sceneBools = @{ Bone_01c = @{ bell_toll_machine = $true } } }; icon = 'pin_bench_shop_icon'; title = 'Bench unlocked|长椅已解锁|長椅已解鎖' },
        @{ id = 'BaySubmersible'; source = @{ playerFlags = @{ UnlockedBaySubmersible = $true } }; icon = 'T_Compass'; title = 'Seaswimmer|泅海' },
        @{ id = 'QuestShakraFinal'; receiver = @{ quests = @{ 'Shakra Final Quest' = 'accepted' } }; source = @{ quests = @{ 'Shakra Final Quest' = 'completed' } }; title = 'Quest completed|任务已完成|任務已完成' },
        @{ id = 'GreatGourmandCompleted'; receiver = @{ quests = @{ 'Great Gourmand' = 'accepted' } }; source = @{ quests = @{ 'Great Gourmand' = 'completed' } }; title = 'Quest completed|任务已完成|任務已完成' },
        @{ id = 'BayReturnWall'; receiverScene = 'Bay_04'; receiverGate = 'left1'; source = @{ playerFlags = @{ bay04_brokeReturnWall = $true }; sceneBools = @{ Bay_04 = @{ BayReturnOnewayWall = $true } } }; icon = 'T_Compass'; title = 'Bay return passage opened|海湾回程通道已打开|海灣回程通道已打開' }
    )
    foreach ($sample in $samples) { Test-Sample $sample }
    foreach ($reward in @(@{ id = 'ToolShakraRing'; title = 'Ring|环|環|戒' }, @{ id = 'GreatGourmandPaleOil'; title = 'Pale Oil|苍白|蒼白|莹白|瑩白' })) {
        try { Assert-Popup 1 $reward.id '' $reward.title } catch { Add-Failure $reward.id $_ }
    }

    $station = 'BellwayDeepDocks'
    try {
        Move-Side 1 'Bellway_02' 'left1'
        Assert-Unowned 1 @($station)
        $null = Invoke-Probe 1 '@progress-bellway-open'
        $before = Wait-Check 'Deep Docks native confirmation' {
            $state = Invoke-Probe 1 '@progress-bellways'
            if ($state.childState -ceq 'Confirm' -and $state.nativeYesReady) { $state }
        }
        if ($before.rosaries -ne 40) { throw 'Expected 40 rosaries before confirmation.' }
        Set-Fixture 0 @{ playerFlags = @{ UnlockedDocksStation = $true } }
        $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
        $null = Wait-Check "$station receipt" {
            Select-String -LiteralPath $guestLog -Encoding UTF8 -Pattern "\[progress\] received id=$station`$" | Select-Object -First 1
        }
        if ((Invoke-Probe 1 '@progress-bellways').owned -ccontains $station) { throw 'Expected the station to wait for confirmation.' }
        $null = Invoke-Probe 1 '@progress-bellway-confirm'
        Assert-Popup 1 $station 'pin_stag_station_shop_icon' 'Bellway opened|钟道已开启|鐘道已開啟'
        $after = Invoke-Probe 1 '@progress-bellways'
        if ($after.rosaries -ne 40 -or $after.heroControlRelinquished -or $after.tolls[0].floorClosed -ne $false) {
            throw 'Expected unchanged rosaries, returned controls and an open floor.'
        }
    } catch { Add-Failure $station $_ }

    try {
        Set-Fixture 0 @{ playerFlags = @{ BayMansionAttendantPutUpBoards = $true; MetBayMansionAttendant = $true } }
        Set-Fixture 1 @{ playerFlags = @{ BayMansionAttendantPutUpBoards = $true; MetBayMansionAttendant = $true } }
        Move-Side 0 'Bay_Mansion_Interior' 'left1'
        Move-Side 1 'Bay_Mansion_Interior' 'left1'
        Assert-Unowned 1 @('ReelbugAngel')
        $deposit = Invoke-Probe 0 '@progress-popup-deposit-reelbug'
        if ($deposit.ReelbugAngel -ne $true) { throw "Native deposit did not settle. $($deposit | ConvertTo-Json -Compress)" }
        Assert-Popup 1 'ReelbugAngel' 'QI_gather' 'Reelbug deposited|已存入卷虫|已存入卷蟲'
        if ($passes['ReelbugAngel'].name -match '^已存入.*Reelbug Angel$') { throw 'The localized reelbug popup exposed an internal asset ID.' }
    } catch { Add-Failure 'ReelbugAngel' $_ }

    try {
        Move-Side 1 'Belltown_07' 'left1'
        $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
        $offset = @(Get-Content -LiteralPath $guestLog -Encoding UTF8).Count
        $null = Invoke-Probe 1 '@room-leave'
        $null = Call-Side 1 'wait.until' @{ connected = $false; timeoutMs = 12000 }
        $null = Invoke-Probe 1 '@room-join' ([string]$port)
        $null = Call-Side 1 'wait.until' @{ connected = $true; roomReady = $true; timeoutMs = 12000 }
        $ids = @($passes.Keys)
        $rewardSources = @{ ToolShakraRing = 'QuestShakraFinal'; GreatGourmandPaleOil = 'GreatGourmandCompleted' }
        $expectedReceipts = @($ids | ForEach-Object { if ($rewardSources.ContainsKey($_)) { $rewardSources[$_] } else { $_ } } |
            Select-Object -Unique)
        if (!$ids.Count) { throw 'No successful samples to replay.' }
        $null = Wait-Check 'replay of all successful sample IDs' {
            $received = @(Get-Content -LiteralPath $guestLog -Encoding UTF8 | Select-Object -Skip $offset | ForEach-Object {
                if ($_ -match '\[progress\] received id=(\w+)$') { $Matches[1] }
            })
            @($expectedReceipts | Where-Object { $_ -cnotin $received }).Count -eq 0
        }
        # Legacy RPC limits the argument to 160 characters. Keep each batch under that limit.
        $replayedClaims = @{}
        for ($i = 0; $i -lt $ids.Count; $i += 5) {
            $batch = $ids[$i..([Math]::Min($i + 4, $ids.Count - 1))]
            $claims = Read-Claims 1 $batch
            foreach ($id in $batch) { $replayedClaims[$id] = $claims.$id }
        }
        foreach ($id in $ids) {
            $popups = @(Select-String -LiteralPath $guestLog -Encoding UTF8 -Pattern "\[progress\] popup slot=2 id=$id ")
            if ($replayedClaims[$id] -ne $true -or $popups.Count -ne 1) { throw "Replay changed ownership or duplicated the $id popup." }
        }
        Write-Host "PASS room replay retained all $($ids.Count) samples with one popup each."
    } catch { Add-Failure 'RoomReplay' $_ }

    $report = Join-Path $roomCase.CaseDirs[1] 'popup-report.json'
    @{ passes = $passes; failures = $failures; game = $hostVersion.gameVersion; steamBuild = $hostVersion.steamBuild;
        plugin = $hostVersion.pluginSha256; harness = $hostVersion.testHarnessSha256 } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $report -Encoding utf8
    Write-Host "Evidence $report"
    if ($failures.Count) { throw "$($failures.Count) checks failed, $($passes.Count) popup samples passed." }
    Write-Host "All $($passes.Count) shared progress popup samples passed, including replay."
}
finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
