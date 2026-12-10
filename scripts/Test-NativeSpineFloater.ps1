[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28561,
    [switch]$UsePrebuilt,
    [switch]$VerifyPerformance
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$arena = 'Bone_East_14'
$recording = @($false, $false)

function Call-Side([int]$side, [string]$method, [hashtable]$arguments, [int]$timeout = 10) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $arguments $timeout).data
}

function Save-Evidence([int]$side, [string]$label, $data) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "$label.json"), (ConvertTo-Json -InputObject $data -Depth 16))
}

function Read-SpineState([int]$side) {
    Call-Side $side 'legacy' @{target = '@combat-spine'; argument = 'state'; slot = $side + 1}
}

function Read-Pickups([int]$side) {
    (Call-Side $side 'legacy' @{target = '@combat-spine'; argument = 'pickups'; slot = $side + 1}).pickups
}

function Wait-Spine($selection, [string]$failure, [int]$seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $match = & $selection
        if ($match) { return $match }
        Start-Sleep -Milliseconds 210
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $failure
}

try {
    $fixture = @{cheats = @{invincible = $true}; quests = @{'Brolly Get' = 'accepted'}}
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-spine-floater' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    for ($side = 0; $side -lt 2; $side++) {
        if ($VerifyPerformance) {
            $capture = Call-Side $side 'debug.motion' @{seconds = 120; frameCounters = $true}
            if (!$capture.started) { throw "Could not start the frame recorder on side $side." }
            $recording[$side] = $true
            $null = Call-Side $side 'debug.syncTrace' @{enabled = $true}
        }
        $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target = $arena; argument = 'right2'; slot = $side + 1} 35
        Save-Evidence $side 'entry' $entry
        $placement = Call-Side $side 'legacy' @{target = '@combat-spine'; argument = 'approach'; slot = $side + 1}
        Save-Evidence $side 'approach' $placement
        $ready = Call-Side $side 'wait.until' @{
            scene = $arena; heroCanInput = $true; heroOnGround = $true; heroXMin = 64; heroXMax = 67; timeoutMs = 5000
        }
        Save-Evidence $side 'staged' $ready
    }
    $midRoomNames = '^Spine Floater - (?:static|dynamic)$'
    $arrangement = Call-Side 0 'scene.query' @{nameRegex = $midRoomNames; includeInactive = $true}
    Save-Evidence 0 'floater-before-attack' $arrangement
    $floater = $arrangement.objects | Where-Object { $_.active -and $_.health -and !$_.health.dead } | Select-Object -First 1
    if (!$floater) { throw 'Neither mid-room Spine Floater variant was active in the native scene.' }
    $ownerStart = Read-SpineState 0
    $guestStart = Read-SpineState 1
    $control = Call-Side 0 'fsm.act' @{name = $floater.name; includeInactive = $false; fsmName = 'Control'; action = 'getVars'}
    if ($control.state -ceq 'Idle') {
        $trigger = Call-Side 0 'fsm.act' @{name = $floater.name; includeInactive = $false; fsmName = 'Control'; action = 'sendEvent'; event = 'ATTACK'}
        Save-Evidence 0 'native-volley' $trigger
    }
    Write-Host "Waiting for both clients to locally fire spines from $($floater.path)."
    $shot = Wait-Spine {
        $owner = Read-SpineState 0
        $guest = Read-SpineState 1
        $ownerSpines = @($owner.spines | Where-Object { [Math]::Abs($_.x - 62.75) -lt 18 -and $_.state -cin @('Fire', 'Thunk') })
        $guestSpines = @($guest.spines | Where-Object { [Math]::Abs($_.x - 62.75) -lt 18 -and $_.state -cin @('Fire', 'Thunk') })
        $lodged = $guestSpines | Where-Object { $_.state -ceq 'Thunk' -and $_.hasResponder } |
            Sort-Object { [Math]::Abs($_.x - 62.75) } | Select-Object -First 1
        if ($ownerSpines.Count -and $lodged) { @{owner = $ownerSpines; guest = $guestSpines; target = $lodged} }
    } 'No volley generated a native lodged spine on the guest while the host had active spines.' 20
    Save-Evidence 0 'native-spines' $shot.owner
    Save-Evidence 1 'native-spines' $shot.guest

    $ownerPickupsBefore = @(Read-Pickups 0)
    $guestPickupsBefore = @(Read-Pickups 1)
    Save-Evidence 0 'pickups-before-strike' $ownerPickupsBefore
    Save-Evidence 1 'pickups-before-strike' $guestPickupsBefore
    $strike = Call-Side 1 'legacy' @{target = '@combat-spine'; argument = "$($shot.target.instance)"; slot = 2}
    Save-Evidence 1 'guest-needle' $strike
    $pickup = Wait-Spine {
        Read-Pickups 1 | Where-Object { $_.instance -notin $guestPickupsBefore.instance } | Select-Object -First 1
    } 'Guest needle did not create a local Common Spine.' 6
    Save-Evidence 1 'guest-pickup' $pickup
    $readyPickup = Wait-Spine {
        Read-Pickups 1 | Where-Object { $_.instance -eq $pickup.instance -and $_.ready } | Select-Object -First 1
    } 'The local Common Spine never became eligible for native pickup.' 4
    $collect = Call-Side 1 'legacy' @{target = '@combat-spine'; argument = "collect:$($readyPickup.instance)"; slot = 2}
    Save-Evidence 1 'guest-collect' $collect
    $ownerPickupsAfter = @(Read-Pickups 0)
    Save-Evidence 0 'pickups-after-strike' $ownerPickupsAfter
    if (@($ownerPickupsAfter | Where-Object { $_.instance -notin $ownerPickupsBefore.instance }).Count -ne 0) {
        throw 'A Common Spine appeared on the host during the guest-only spike strike.'
    }
    $guestAfter = Read-SpineState 1
    $ownerAfter = Read-SpineState 0
    if ($guestAfter.commonSpine -ne ($guestStart.commonSpine + 1) -or $ownerAfter.commonSpine -ne $ownerStart.commonSpine) {
        throw "Expected only the guest's local Common Spine count to increase. Host: $($ownerStart.commonSpine) -> $($ownerAfter.commonSpine). Guest: $($guestStart.commonSpine) -> $($guestAfter.commonSpine)."
    }
    for ($side = 0; $side -lt 2; $side++) {
        $world = Call-Side $side 'legacy' @{target = '@combat'; slot = $side + 1}
        $networkSpines = @($world.worldObjects | Where-Object prefab -CEQ 'Spine Floater Spine')
        if ($networkSpines.Count -ne 0) { throw "Side $side registered a local spine in the world-combat ledger." }
        Save-Evidence $side 'world-combat' $world.worldObjects
        $sideLog = $roomCase.Runs[$side].Data.liveBepInExLog
        $networkDrops = @(Select-String -LiteralPath $sideLog -Pattern '\[world-drop\] spawn .* item=Common Spine ' |
            Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$sideLog] })
        if ($networkDrops.Count -ne 0) { throw "Side $side registered Common Spine as a shared drop." }
    }
    Save-Evidence 0 'after-collect' $ownerAfter
    Save-Evidence 1 'after-collect' $guestAfter
    Write-Host 'Both sides fired native spines. Guest needle and pickup advanced only the guest Common Spine count. No spine or pickup became a network entity.'
} finally {
    try {
        for ($side = 0; $side -lt 2; $side++) {
            if (!$recording[$side]) { continue }
            try {
                $capture = Call-Side $side 'debug.motion' @{stop = $true} 20
                if (!$capture.path -or !(Test-Path -LiteralPath $capture.path -PathType Leaf)) {
                    throw "No frame trace was saved on side $side."
                }
                Copy-Item -LiteralPath $capture.path -Destination (Join-Path $roomCase.CaseDirs[$side] 'frame-trace.json')
            } catch { Write-Warning $_.Exception.Message }
            try {
                $trace = Call-Side $side 'debug.syncTrace' @{enabled = $false; export = $true} 20
                if (!$trace.path -or !(Test-Path -LiteralPath $trace.path -PathType Leaf)) {
                    throw "No sync trace was saved on side $side."
                }
                Copy-Item -LiteralPath $trace.path -Destination (Join-Path $roomCase.CaseDirs[$side] 'sync-trace.csv')
            } catch { Write-Warning $_.Exception.Message }
        }
    } finally {
        Stop-RoomTestClients $started
    }
}
