[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 0,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

if ($Port -le 0) { $Port = Get-FreeUdpPort }
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @(
    (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat')
)
$started = [Collections.Generic.List[string]]::new()
$roomCase = $null

function Call-Side([int]$side, [string]$method, [hashtable]$arguments = @{}, [int]$timeout = 20) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $arguments $timeout).data
}

function Legacy([int]$side, [string]$target, [string]$argument = '', [string]$payload = '') {
    $args = @{ target = $target; slot = $side + 1 }
    if ($argument.Length -gt 0) { $args.argument = $argument }
    if ($payload.Length -gt 0) { $args.payload = $payload }
    Call-Side $side 'legacy' $args 30
}

function Apply-State([int]$side, [hashtable]$state) {
    $json = ConvertTo-Json -InputObject $state -Depth 12 -Compress
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    Legacy $side '@state' '' $payload | Out-Null
}

function Read-Inventory([int]$side) { Legacy $side '@inventory' }

function Quest-State($inventory) {
    $property = $inventory.quests.PSObject.Properties['Brolly Get']
    if (!$property) { return 'unseen' }
    return [string]$property.Value
}

function Save-Evidence([int]$side, [string]$name, $data) {
    $path = Join-Path $roomCase.CaseDirs[$side] "$name.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $data -Depth 18))
}

function Wait-Log([int]$side, [string]$pattern, [int]$seconds = 25) {
    $data = $roomCase.Runs[$side].Data
    $path = $data.liveBepInExLog
    $offset = [int]$roomCase.LogOffsets[$path]
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        if (!(Get-Process -Id $data.pid -ErrorAction SilentlyContinue)) {
            throw "$($data.profile) exited while waiting for '$pattern'."
        }
        $lines = @(Get-Content -LiteralPath $path -Encoding UTF8)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $pattern) { return $lines[$i] }
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $($data.profile) log '$pattern'."
}

function Wait-Condition([scriptblock]$condition, [string]$failure, [int]$seconds = 20) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $value = & $condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $failure
}

try {
    $fixture = @{
        cheats = @{ invincible = $true }
        quests = @{ 'Brolly Get' = 'unseen' }
    }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'brolly-progress' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true -HostTrustGuestProgress $false

    for ($side = 0; $side -lt 2; $side++) {
        $before = Call-Side $side 'scene.query' @{}
        $entry = Legacy $side 'Bone_East_Umbrella' 'left1'
        $null = Call-Side $side 'wait.until' @{ scene = 'Bone_East_Umbrella'; heroCanInput = $true; timeoutMs = 15000 }
        Save-Evidence $side 'entry' @{ from = $before.scene; warp = $entry; scene = (Call-Side $side 'scene.query' @{}) }
    }

    # The guest owns the ability, but neither player has accepted or completed its wish.
    Apply-State 1 @{ abilities = @{ "Drifter's Cloak" = $true } }
    [void](Wait-Log 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*DriftersCloak(?:,|$)')
    [void](Wait-Log 0 '\[progress\] received id=DriftersCloak$')
    [void](Wait-Log 0 '\[progress\] committed slot=1 ids=(?:[^, ]+,)*DriftersCloak(?:,|$)')
    $cloakPopup = Wait-Log 0 '\[progress\] popup slot=1 id=DriftersCloak name="[^"]+" sprite=I_spine_cloak'

    $hostAfterCloak = Read-Inventory 0
    $guestAfterCloak = Read-Inventory 1
    if ($hostAfterCloak.abilities."Drifter's Cloak" -ne $true -or $guestAfterCloak.abilities."Drifter's Cloak" -ne $true) {
        throw 'Brolly ownership did not converge while both clients were in Bone_East_Umbrella.'
    }
    if ((Quest-State $hostAfterCloak) -ne 'unseen' -or (Quest-State $guestAfterCloak) -ne 'unseen') {
        throw 'Sharing hasBrolly incorrectly accepted or completed Brolly Get.'
    }
    $hostReceipt = Call-Side 0 'scene.query' @{
        playerDataFields = @('hasBrolly')
        sceneBools = @(@{ scene = 'SilkConnect'; id = 'Bone_East_Umbrella/DriftersCloakEligibility' })
    }
    if ($hostReceipt.playerData.hasBrolly -ne $true -or $hostReceipt.sceneBools[0].value -ne $true) {
        throw 'The host did not persist the native ability flag and Brolly eligibility receipt.'
    }
    Save-Evidence 0 'ability-shared-unaccepted' @{ inventory = $hostAfterCloak; scene = $hostReceipt; popup = $cloakPopup }
    Save-Evidence 1 'ability-owner-before-task' $guestAfterCloak

    # A guest-origin completion must pass the narrowly scoped whitelist while TrustGuestProgress stays off.
    Apply-State 1 @{ quests = @{ 'Brolly Get' = 'completed' } }
    $guestCompletion = Wait-Log 1 '\[progress\] committed slot=2 ids=(?:[^, ]+,)*QuestBrollyGet(?:,|$)'
    [void](Wait-Log 0 '\[progress\] received id=QuestBrollyGet$')

    $hostBeforeAcceptance = Wait-Condition {
        $inventory = Read-Inventory 0
        if ((Quest-State $inventory) -eq 'unseen') { $inventory }
    } 'Remote completion forced the host quest before local acceptance.'
    Save-Evidence 0 'remote-completion-unaccepted' @{ inventory = $hostBeforeAcceptance; sourceLog = $guestCompletion }

    # Model the local native acceptance event after the room completion already exists.
    Apply-State 0 @{ quests = @{ 'Brolly Get' = 'accepted' } }
    $hostAccepted = Read-Inventory 0
    if ((Quest-State $hostAccepted) -ne 'accepted') { throw 'The host could not enter the accepted local quest state.' }
    [void](Wait-Log 0 '\[progress\] quest\.settled slot=1 id=QuestBrollyGet ')
    $hostAfterSettlement = Read-Inventory 0
    $guestAfterSettlement = Read-Inventory 1
    if ((Quest-State $hostAfterSettlement) -ne 'completed') { throw 'Accepted host Brolly Get did not settle from the room completion fact.' }
    if ((Quest-State $guestAfterSettlement) -ne 'completed') { throw 'The guest completion source was not retained locally.' }
    foreach ($inventory in @($hostAfterSettlement, $guestAfterSettlement)) {
        if ($inventory.collectables.PSObject.Properties['Common Spine']) {
            throw 'The task test unexpectedly depended on or consumed Common Spine items.'
        }
    }
    $hostPopupCount = @(Select-RoomTestLog -LiteralPath $roomCase.Runs[0].Data.liveBepInExLog -Pattern '\[progress\] popup slot=1 id=DriftersCloak' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$roomCase.Runs[0].Data.liveBepInExLog] }).Count
    if ($hostPopupCount -ne 1) { throw "Expected one cloak popup despite the later quest settlement; found $hostPopupCount." }
    Save-Evidence 0 'accepted-then-settled' $hostAfterSettlement
    Save-Evidence 1 'guest-completion-source' $guestAfterSettlement

    Write-Host 'Brolly progression passed: guest-only cloak ownership synced in the native room, did not force task acceptance, guest completion stayed untrusted except for the Brolly whitelist, and the host settled only after accepting without Common Spine items.'
}
finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
