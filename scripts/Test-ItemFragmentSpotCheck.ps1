[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28361,
    [switch]$ReuseClients,
    [switch]$LegacyBellhartPouch
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$started = [Collections.Generic.List[string]]::new()

function Read-Items([string]$Profile, [int]$Slot, [string]$Label = $null) {
    if ($Label -and $roomCase -and $roomCase.CaseDirs) {
        $side = if ($Profile -eq $HostProfile) { 0 } else { 1 }
        $file = & $debug -Profile $Profile -Slot $Slot -ProgressProbe Progress-Items -Label $Label -ArchiveDir $roomCase.CaseDirs[$side]
        return [pscustomobject]@{ file = $file; state = (Get-Content -Raw -LiteralPath $file | ConvertFrom-Json) }
    }
    $raw = & $debug -Profile $Profile -Slot $Slot -ProgressProbe Progress-Items -NoArchive
    return [pscustomobject]@{ file = '(in-memory)'; state = ($raw | ConvertFrom-Json) }
}

function Read-Inventory([string]$Profile, [int]$Slot) {
    $raw = & $debug -Profile $Profile -Slot $Slot -Inventory -NoArchive
    return ($raw | ConvertFrom-Json)
}

function Apply-State([string]$Profile, [int]$Slot, [hashtable]$State, [string]$Tag) {
    $side = if ($Profile -eq $HostProfile) { 0 } else { 1 }
    $file = Join-Path $roomCase.CaseDirs[$side] "state-$Tag.json"
    [IO.File]::WriteAllText($file, ($State | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    & $debug -Profile $Profile -Slot $Slot -StateFile $file -NoArchive | Out-Null
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

function Wait-For([scriptblock]$Condition, [int]$TimeoutSeconds, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $last = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        $last = & $Condition
        if ($last.ok) { return $last.value }
        Start-Sleep -Milliseconds 200
    }
    $detail = if ($last -and $last.detail) { " Last state: $($last.detail)" } else { '' }
    throw "Timed out waiting for $Description.$detail"
}

$expectedIds = @(
    # 1. Simple Keys (2: world + shop)
    'SinnerRoadSimpleKey', 'BonebottomSimpleKey',
    # 2. Craftmetal (2: shop + shop)
    'BonebottomShopCraftmetal', 'SongclaveShopCraftmetal',
    # 3. Pale Oil (2: world + festival)
    'WhisperingVaultsPaleOil', 'FleaFestivalPaleOil',
    # 4. Memory Lockets (2: shop + multi-variant world)
    'BellhartShopMemoryLocket', 'Bone18MemoryLocket',
    # 5. Unique Keys (2: Architect Key + unified Ward Key)
    'ArchitectKey', 'WardKey',
    # 6. Tool Pouch & Tool Kit Upgrades (2 + 2: caravan/shop + quest each)
    'ToolPouchCaravan', 'ToolPouchJournal',
    'ToolKitForge', 'ToolKitCrowFeathers',
    # 7. Mask Shards (2 non-fixed + 2 world = 4 -> full +1 Mask upgrade)
    'MaskShopBonebottom', 'MaskQuestAntTrapper', 'MaskCrawl_02', 'MaskBone_East_20',
    # 8. Spool Fragments (2 non-fixed: shop + NPC = 2 -> full +1 Max Silk upgrade)
    'SpoolShopBellhart', 'SpoolCaravanJudge',
    # 9. Permanent Tools (Red + Blue + Upgraded replacement)
    'ToolStingShard', 'ToolMultibind', 'ToolDazzleBindUpgraded'
)

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) @($HostFixture,$GuestFixture) $Port 'item-fragment-spotcheck' `
        @{ cheats = @{ invincible = $true } } $ReuseClients.IsPresent $started

    # Put both clients in neutral safe rooms (Tut_02) before seeding Host progress.
    & $debug -Profile $GuestProfile -Slot 2 -Scene Tut_02 -Gate right1 | Out-Null
    & $debug -Profile $HostProfile -Slot 1 -Scene Tut_02 -Gate right1 | Out-Null

    if ($LegacyBellhartPouch) {
        # A pre-retirement save has the consumed level and the original purchase flag.
        Apply-State $GuestProfile 2 @{
            playerFlags = @{ PurchasedBelltownToolPouch = $true }
            stats = @{ toolPouchUpgrades = 1; maskShards = 1 }
        } 'guest-legacy-pouch-and-unidentified-mask'
    }

    $beforeGuest = Read-Items $GuestProfile 2 'guest-before'
    $beforeGuestInv = Read-Inventory $GuestProfile 2
    $b = $beforeGuest.state

    # Record baseline log length on Guest so popup/commit assertions inspect only this case.
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $guestLogStart = @(Get-Content -LiteralPath $guestLog).Count

    # Seed 2 sources per category on Host (matching exact native state for each source).
    $hostSeed = @{
        playerFlags = @{
            CollectedDustCageKey          = $true
            PurchasedBonebottomFaithToken = $true
            PurchasedBonebottomToolMetal  = $true
            MerchantEnclaveToolMetal      = $true
            PurchasedBelltownMemoryLocket = $true
            PurchasedArchitectKey         = $true
            MerchantEnclaveWardKey        = $true
            PurchasedForgeToolKit         = $true
            PurchasedBonebottomHeartPiece = $true
            PurchasedBelltownSpoolSegment = $true
            MetCaravanTroupeLeaderJudge   = $true
        }
        sceneBools = @{
            Aqueduct_05_caravan  = @{ 'Caravan Troupe Leader Fleatopia NPC' = $true }
            Dust_06              = @{ 'Collectable Item SimpleKey' = $true }
            Library_03           = @{ 'Collectable Item Pickup' = $true }
            Aqueduct_05_festival = @{ 'Collectable Item Pickup Reward 3' = $true }
            Bone_18              = @{ 'Collectable Item Pickup' = $true }
            Crawl_02             = @{ 'Heart Piece' = $true }
            Bone_East_20         = @{ 'Heart Piece' = $true }
        }
        quests = @{
            Journal         = 'completed'
            'Crow Feathers' = 'completed'
            'Ant Trapper'   = 'completed'
        }
        tools = @('Sting Shard', 'Multibind', 'Dazzle Bind Upgraded')
        stats = @{
            masks             = $b.masks + 1
            extraSilk         = ($b.silkMax - 9) + 1
            toolPouchUpgrades = $b.toolPouchUpgrades + 2
            toolKitUpgrades   = $b.toolKitUpgrades + 2
        }
    }
    Apply-State $HostProfile 1 $hostSeed 'host-seed'
    $hostSeeded = Read-Items $HostProfile 1 'host-seeded'

    if ($LegacyBellhartPouch) {
        $null = Wait-For {
            $state = (Read-Items $GuestProfile 2).state
            $block = Select-String -LiteralPath $guestLog -Pattern 'union-blocked slot=2 kind=Fragment:Mask .*reason=MissingReceipts limit=5 remainder=1 .*known=0 '
            @{ ok = ($state.toolPouchUpgrades -eq 3 -and $block); value = $state; detail = "pouch=$($state.toolPouchUpgrades)" }
        } 30 'legacy pouch to count once while the unverified mask shard blocks grants'
        $blocked = (Read-Items $GuestProfile 2 'guest-blocked-mask').state
        Assert-True ($blocked.masks -eq 5 -and $blocked.maskShards -eq 1 -and @($blocked.fragmentClaims | Where-Object { $_ -like 'Mask*' }).Count -eq 0) 'Unidentified shard was modified or fabricated a receipt'
        # Supply the exact marker of the pre-existing shard. It is not another grant.
        Apply-State $GuestProfile 2 @{ sceneBools = @{ Peak_06 = @{ 'Heart Piece' = $true } } } 'guest-identified-mask'
    }

    # Verify Guest converges across all 9 categories (23 claims total across 8 item/fragment groups + tools).
    $guestAfter = Wait-For {
        $snap = (Read-Items $GuestProfile 2).state
        $allClaims = @(
            $snap.pickupClaims + $snap.shopCollectableClaims + $snap.upgradeClaims +
            $snap.fragmentClaims + $snap.toolClaims
        )
        $missing = @($expectedIds | Where-Object { $allClaims -cnotcontains $_ })
        @{
            ok     = ($missing.Count -eq 0)
            value  = $snap
            detail = "missing=[$($missing -join ',')] keys=$($snap.simpleKeys) metal=$($snap.craftmetal) oil=$($snap.paleOil) lockets=$($snap.memoryLockets) pouch=$($snap.toolPouchUpgrades) kit=$($snap.toolKitUpgrades) masks=$($snap.masks)/$($snap.maskShards) silk=$($snap.silkMax)/$($snap.spoolParts)"
        }
    } 45 'Guest to receive all spot-checked item, upgrade, fragment, and tool grants'

    $guestAfterSaved = Read-Items $GuestProfile 2 'guest-after-sync'
    $g = $guestAfterSaved.state

    # Wait for all expected IDs to be committed to Guest Slot 2 on disk.
    $null = Wait-For {
        $lines = @(Get-Content -LiteralPath $guestLog | Select-Object -Skip $guestLogStart)
        $committed = [Collections.Generic.HashSet[string]]::new()
        foreach ($line in $lines) {
            if ($line -match '\[progress\] committed slot=2 ids=(\S+)') {
                foreach ($id in ($Matches[1] -split ',')) { [void]$committed.Add($id) }
            }
        }
        $uncommitted = @($expectedIds | Where-Object { !$committed.Contains($_) })
        @{
            ok     = ($uncommitted.Count -eq 0)
            value  = $committed
            detail = "uncommitted=[$($uncommitted -join ',')]"
        }
    } 25 'Guest Slot 2 save commits for all spot-checked IDs'

    # Validate exact counts, flags, receipts, and local-state preservation on Guest.
    function Assert-GuestState($state, [string]$Phase) {
        Assert-True ($state.simpleKeys -eq ($b.simpleKeys + 2)) "$Phase`: expected simpleKeys=$($b.simpleKeys + 2), got $($state.simpleKeys)"
        Assert-True ($state.collectedDustCageKey -eq $true) "$Phase`: expected collectedDustCageKey=true"
        Assert-True ($state.craftmetal -eq ($b.craftmetal + 2)) "$Phase`: expected craftmetal=$($b.craftmetal + 2), got $($state.craftmetal)"
        Assert-True ($state.paleOil -eq ($b.paleOil + 2)) "$Phase`: expected paleOil=$($b.paleOil + 2), got $($state.paleOil)"
        Assert-True ($state.needleUpgrades -eq $b.needleUpgrades) "$Phase`: expected needleUpgrades unchanged ($($b.needleUpgrades)), got $($state.needleUpgrades)"
        Assert-True ($state.memoryLockets -eq ($b.memoryLockets + 2)) "$Phase`: expected memoryLockets=$($b.memoryLockets + 2), got $($state.memoryLockets)"
        Assert-True ($state.architectKey -eq ($b.architectKey + 1)) "$Phase`: expected architectKey=$($b.architectKey + 1), got $($state.architectKey)"
        Assert-True ($state.wardKey -eq ($b.wardKey + 1)) "$Phase`: expected wardKey=$($b.wardKey + 1), got $($state.wardKey)"
        Assert-True ($state.collectedWardKey -eq $true -and $state.merchantEnclaveWardKey -eq $true) "$Phase`: expected WardKey to set BOTH collectedWardKey and MerchantEnclaveWardKey"
        Assert-True ($state.toolPouchUpgrades -eq ($b.toolPouchUpgrades + 2)) "$Phase`: expected toolPouchUpgrades=$($b.toolPouchUpgrades + 2), got $($state.toolPouchUpgrades)"
        Assert-True ($state.toolKitUpgrades -eq ($b.toolKitUpgrades + 2)) "$Phase`: expected toolKitUpgrades=$($b.toolKitUpgrades + 2), got $($state.toolKitUpgrades)"
        Assert-True ($state.upgradeCoopReceipts -ccontains 'ToolPouchJournal' -and $state.upgradeCoopReceipts -ccontains 'ToolKitCrowFeathers') "$Phase`: expected quest upgrade coop receipts"
        Assert-True ($state.masks -eq ($b.masks + 1) -and $state.maskShards -eq $b.maskShards) "$Phase`: expected +1 full Mask ($($b.masks + 1)/$($b.maskShards)), got $($state.masks)/$($state.maskShards)"
        Assert-True ($state.silkMax -eq ($b.silkMax + 1) -and $state.spoolParts -eq $b.spoolParts) "$Phase`: expected +1 full Spool ($($b.silkMax + 1)/$($b.spoolParts)), got $($state.silkMax)/$($state.spoolParts)"
        Assert-True ($state.fragmentCoopReceipts -ccontains 'MaskShopBonebottom' -and $state.fragmentCoopReceipts -ccontains 'MaskQuestAntTrapper') "$Phase`: expected Mask coop receipts"
        Assert-True ($state.fragmentCoopReceipts -ccontains 'SpoolShopBellhart' -and $state.fragmentCoopReceipts -ccontains 'SpoolCaravanJudge') "$Phase`: expected Spool coop receipts"
        Assert-True ($state.antTrapperCompleted -eq $false) "$Phase`: expected Guest Ant Trapper quest to remain local (not auto-completed)"
        Assert-True ($state.metCaravanJudge -eq $false) "$Phase`: expected Guest MetCaravanTroupeLeaderJudge to remain local (false)"
        Assert-True ($state.toolClaims -ccontains 'ToolStingShard' -and $state.toolClaims -ccontains 'ToolMultibind' -and $state.toolClaims -ccontains 'ToolDazzleBindUpgraded') "$Phase`: expected Red/Blue/Upgraded tools unlocked"
        Assert-True ($state.crest -eq $b.crest) "$Phase`: expected Guest equipped crest unchanged ($($b.crest)), got $($state.crest)"
    }

    Assert-GuestState $g 'live-sync'

    # Verify Guest's local Journal / Crow Feathers quests stayed uncompleted & loadout slots stayed unchanged.
    $afterGuestInv = Read-Inventory $GuestProfile 2
    Assert-True (($afterGuestInv.quests.PSObject.Properties['Journal'] -eq $null) -or ($afterGuestInv.quests.Journal -ne 'completed')) 'Expected Guest Journal quest to stay uncompleted'
    Assert-True (($afterGuestInv.quests.PSObject.Properties['Crow Feathers'] -eq $null) -or ($afterGuestInv.quests.'Crow Feathers' -ne 'completed')) 'Expected Guest Crow Feathers quest to stay uncompleted'
    Assert-True (($afterGuestInv.tools -ccontains 'Sting Shard') -and ($afterGuestInv.tools -ccontains 'Multibind') -and ($afterGuestInv.tools -ccontains 'Dazzle Bind Upgraded')) 'Expected tools present in Guest inventory'
    Assert-True ($afterGuestInv.tools -cnotcontains 'Dazzle Bind') 'Expected superseded base Dazzle Bind NOT unlocked when Dazzle Bind Upgraded is shared'
    Assert-True (($afterGuestInv.slots | ConvertTo-Json -Compress) -eq ($beforeGuestInv.slots | ConvertTo-Json -Compress)) 'Expected Guest equipped crest slots unchanged by remote tool grants'

    # Verify native popups rendered cleanly without missing localization or missing atlas sprites.
    $null = Wait-For {
        $lines = @(Get-Content -LiteralPath $guestLog | Select-Object -Skip $guestLogStart)
        $badPopups = @($lines | Where-Object { $_ -match '\[progress\] popup unavailable|sprite=<missing>|name="!!' })
        if ($badPopups.Count -gt 0) { throw "Invalid popup logged: $($badPopups[0])" }
        $pouchPop = @($lines | Where-Object { $_ -match '\[progress\] popup slot=2 id=ToolPouch' })
        $kitPop = @($lines | Where-Object { $_ -match '\[progress\] popup slot=2 id=ToolKit' })
        $toolPop = @($lines | Where-Object { $_ -match '\[progress\] popup slot=2 id=ToolStingShard' })
        @{
            ok     = ($pouchPop.Count -ge 1 -and $kitPop.Count -ge 1 -and $toolPop.Count -ge 1)
            value  = $true
            detail = "pouchPop=$($pouchPop.Count) kitPop=$($kitPop.Count) toolPop=$($toolPop.Count)"
        }
    } 30 'native upgrade and tool popups to display cleanly'

    # Native save-reload + reconnect persistence & zero-duplication verification.
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -ProgressProbe Return-Title | Out-Null
    $null = Wait-RoomTestStatus $GuestProfile { param($s) $s.menuReady -and !$s.roomReady -and !$s.connected } 'ItemFragment reload preparation'
    & $debug -Profile $GuestProfile -Slot 2 -Load | Out-Null
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Null
    $null = Wait-RoomTestStatus $GuestProfile { param($s) $s.roomReady -and $s.connected } 'ItemFragment guest reconnect'
    Start-Sleep -Seconds 3

    $guestReloaded = Read-Items $GuestProfile 2 'guest-after-reload'
    Assert-GuestState $guestReloaded.state 'after-reload-reconnect'

    Write-Host ("ItemFragment spot-check PASSED (2+ sources x 9 categories, 23 claims synced, persisted & deduplicated). " +
        "Evidence: host=$($hostSeeded.file), guestSync=$($guestAfterSaved.file), guestReload=$($guestReloaded.file)")
} finally {
    Stop-RoomTestClients $started
}
