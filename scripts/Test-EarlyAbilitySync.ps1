[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt,
    [switch]$DistantScenes
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$profiles = @($HostProfile, $GuestProfile)
$fixtures = @(
    (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat')
)
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null

function Call-Side([int]$side, [string]$method, [hashtable]$parameters) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters).data
}

function Read-Unlocks([int]$side, [string]$target = '@progress-unlocks') {
    Call-Side $side 'legacy' @{ target = $target; slot = $side + 1 }
}

try {
    $caseName = if ($DistantScenes) { 'early-ability-sync-distant' } else { 'early-ability-sync' }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) $caseName @{} $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $sources = @(
        @{ id = 'Silkspear'; scene = 'Mosstown_02'; flag = 'hasNeedleThrow' },
        @{ id = 'SwiftStep'; scene = 'Bone_East_05'; flag = 'hasDash' },
        @{ id = 'ClingGrip'; scene = 'Shellwood_10'; flag = 'hasWalljump' }
    )
    $distantScene = 'Belltown_07'
    if ($DistantScenes) {
        $null = Call-Side 0 'legacy' @{ target = $distantScene; argument = 'left1'; slot = 1 }
        $null = Call-Side 0 'wait.until' @{ scene = $distantScene; heroCanInput = $true; timeoutMs = 12000 }
    }
    foreach ($source in $sources) {
        $id = $source.id
        for ($side = 0; $side -lt 2; $side++) {
            $atShrine = $side -eq 1 -or !$DistantScenes
            if ($atShrine) {
                $null = Call-Side $side 'legacy' @{ target = $source.scene; argument = 'left1'; slot = $side + 1 }
                $null = Call-Side $side 'wait.until' @{ scene = $source.scene; heroCanInput = $true; timeoutMs = 12000 }
            }
            $before = Read-Unlocks $side
            $expectedScene = if ($atShrine) { $source.scene } else { $distantScene }
            if ($before.scene -cne $expectedScene -or ($atShrine -and $before.shrineState -cne 'Idle') -or
                $before.receipts -ccontains $id) {
                throw "Expected $id to be unowned on side $side in $expectedScene, with the shrine idle where present."
            }
            if ($id -ceq 'Silkspear' -and $side -eq 0 -and $before.equippedSilkSkills.Count -ne 0) {
                throw 'The receiving crest must start with an empty skill slot.'
            }
        }
        $hostBefore = Call-Side 0 'scene.query' @{ playerDataFields = @($source.flag) }
        if ($hostBefore.playerData.($source.flag) -ne $false) { throw "Host already owns $id." }
        $null = Read-Unlocks 1 '@progress-unlock-grant'
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        do {
            $popup = Select-RoomTestLog -LiteralPath $hostLog -Pattern "\[progress\] popup slot=1 id=$id name=`"[^`"]+`" sprite=(?!<missing>)\S+$" | Select-Object -First 1
            if ($popup) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$popup) { throw "The host did not show a native popup for $id." }
        $ledger = Select-RoomTestLog -LiteralPath $hostLog -Pattern "\[progress\] ledger player=\d+ id=$id`$" | Select-Object -First 1
        $commit = Select-RoomTestLog -LiteralPath $hostLog -Pattern "\[progress\] committed slot=1 ids=(?:[^, ]+,)*$id(?:,|$)" | Select-Object -First 1
        $offered = Select-RoomTestLog -LiteralPath $guestLog -Pattern "\[progress\] committed slot=2 ids=(?:[^, ]+,)*$id(?:,|$)" | Select-Object -First 1
        if (!$ledger -or !$commit -or !$offered -or $commit.LineNumber -ge $popup.LineNumber) {
            throw "Expected guest acquisition to reach the room and complete the host save before the $id popup."
        }
        $guestGrant = Read-Unlocks 1
        if ($guestGrant.scene -cne $source.scene -or $guestGrant.receipts -cnotcontains $id) {
            throw "Guest did not acquire $id from its native shrine."
        }
        $after = Read-Unlocks 0
        $hostAfter = Call-Side 0 'scene.query' @{ playerDataFields = @($source.flag) }
        $flags = $hostAfter.playerData
        if ($after.scene -cne $hostBefore.scene -or $hostAfter.visit -ne $hostBefore.visit -or
            $after.receipts -cnotcontains $id -or $flags.($source.flag) -ne $true) {
            throw "The host did not receive $id while staying in $($hostBefore.scene)."
        }
        if (!$DistantScenes -and $after.shrineState -cne 'Ability Collected') {
            throw "The receiving shrine did not register $id as collected."
        }
        if ($id -ceq 'Silkspear' -and (!$after.hasSilkSpecial -or $after.equippedSilkSkills -cnotcontains 'Silk Spear')) {
            throw 'Shared Silkspear did not equip into the empty skill slot.'
        }
        @{
            state = $after; flags = $flags; popup = $popup.Line; commit = $commit.Line; ledger = $ledger.Line
            guestGrant = $guestGrant
            receiverBefore = @{ scene = $hostBefore.scene; visit = $hostBefore.visit; flags = $hostBefore.playerData }
            receiverAfter = @{ scene = $hostAfter.scene; visit = $hostAfter.visit; flags = $flags }
        } | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[0] "$id.json") -Encoding utf8
        Write-Host "$id synced from guest in $($source.scene) to host in $($hostAfter.scene) without a host scene transition. $($popup.Line)"
    }
}
finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
