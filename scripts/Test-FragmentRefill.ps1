[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
$scene = 'Tut_02'
$fields = @('health', 'CurrentMaxHealth', 'maxHealthBase', 'heartPieces', 'silk', 'CurrentSilkMax', 'silkMax', 'silkSpoolParts')

function Rpc([int]$Side, [string]$Method, [hashtable]$Params, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Params $Timeout).data
}
function Award-OnHost([hashtable]$Awards) {
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($Awards | ConvertTo-Json -Depth 8)))
    $null = Rpc 0 'legacy' @{ target = '@state'; slot = 1; payload = $payload } 30
}
function Wait-Fragments([int]$Masks, [int]$MaskParts, [int]$SilkMax, [int]$SpoolParts) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $status = (Rpc 1 'scene.query' @{ playerDataFields = $fields }).playerData
        if ($status.maxHealthBase -eq $Masks -and $status.heartPieces -eq $MaskParts -and
            $status.silkMax -eq $SilkMax -and $status.silkSpoolParts -eq $SpoolParts) { return $status }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Unexpected guest fragment state: $($status | ConvertTo-Json -Compress)"
}
function Save-Evidence([string]$Label, $Status) {
    $Status | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[1] "$Label.json") -Encoding utf8
}

try {
    $initial = @{
        cheats = @{ invincible = $true }
        playerFlags = @{ bindCutscenePlayed = $true }
        sceneBools = @{ Crawl_02 = @{ 'Heart Piece' = $true }; Bone_East_20 = @{ 'Heart Piece' = $true } }
        stats = @{ masks = 5; maskShards = 2; extraSilk = 0; spoolFragments = 0; health = 2; silk = 1; silkHearts = 0 }
    }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'fragment-refill' `
        $initial $false $started -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true
    foreach ($side in 0, 1) {
        $from = (Rpc $side 'scene.query' @{}).scene
        $null = Rpc $side 'legacy' @{ target = $scene; argument = 'right1'; fromScene = $from; slot = $side + 1 } 35
        $null = Rpc $side 'wait.until' @{ scene = $scene; roomReady = $true; heroCanInput = $true; timeoutMs = 15000 } 20
    }
    $before = Wait-Fragments 5 2 9 0
    Save-Evidence 'before' $before
    if ($before.health -ne 2 -or $before.silk -ne 1) { throw 'Guest must start with two health and one silk.' }

    Award-OnHost @{
        playerFlags = @{ PurchasedBonebottomHeartPiece = $true; PurchasedBelltownSpoolSegment = $true }
        stats = @{ maskShards = 3; spoolFragments = 1 }
    }
    $partial = Wait-Fragments 5 3 9 1
    Save-Evidence 'partial' $partial
    if ($partial.health -ne $before.health -or $partial.silk -ne $before.silk) {
        throw 'Incomplete upgrades changed current resources.'
    }

    Award-OnHost @{
        playerFlags = @{ MerchantEnclaveShellFragment = $true; MerchantEnclaveSpoolPiece = $true }
        stats = @{ masks = 6; maskShards = 0; extraSilk = 1; spoolFragments = 0 }
    }
    $completed = Wait-Fragments 6 0 10 0
    Save-Evidence 'completed' $completed
    if ($completed.health -ne $completed.CurrentMaxHealth -or $completed.silk -ne $completed.CurrentSilkMax) {
        throw "Completed fragments did not refill to the new capacities: $($completed | ConvertTo-Json -Compress)"
    }
    Write-Host "PASS: Guest health $($before.health) -> $($completed.health), silk $($before.silk) -> $($completed.silk), both only on completion. Evidence: $($roomCase.CaseDirs[1])"
} finally {
    Stop-RoomTestClients $started
}
