[CmdletBinding()]
param(
    [string]$HostProfile = 'lace-current-a',
    [string]$GuestProfile = 'lace-current-b',
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
$started = [Collections.Generic.List[string]]::new()
$scene = 'Tut_02'
$visualQuery = @{ pathContains = 'RescueCocoonVisual'; includeRenderers = $true }

function Call-Side([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout
}

function Wait-RescueLog([int]$Side, [string]$Pattern) {
    $path = $roomCase.Runs[$Side].Data.liveBepInExLog
    $until = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $match = Select-RoomTestLog $path $Pattern | Select-Object -First 1
        if ($match) { return $match.Line }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Missing '$Pattern' in $path."
}

try {
    if ($HostProfile -eq $GuestProfile) { throw 'Two isolated profiles are required.' }
    $roomCase = Initialize-RoomTestCase @($HostProfile, $GuestProfile) $fixtures (Get-FreeUdpPort) 'rescue-cocoon-visual' @{
        playerFlags = @{ bindCutscenePlayed = $true }
    } $false $started -SkipBuild:$UsePrebuilt -SequentialJoin $true
    foreach ($side in 0, 1) {
        $current = (Call-Side $side 'scene.query' @{}).data.scene
        if ($current -cne $scene) {
            $null = Call-Side $side 'legacy' @{ target = $scene; argument = 'right1'; fromScene = $current; slot = $side + 1 } 35
        }
        if (!(Call-Side $side 'wait.until' @{ scene = $scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20).data.matched) {
            throw "Side $side did not reach $scene ready for the rescue."
        }
    }
    $null = Call-Side 1 'legacy' @{ target = '@room-chat'; argument = '/screscue probe damage 10 1' }
    $downLine = Wait-RescueLog 1 '\[rescue\] client\.down serial=1 scene=Tut_02'
    Write-Host $downLine
    if ($downLine -notmatch 'inPlace=True') {
        throw "Expected an in-place cocoon when Tut_02 has no nearby native marker. Actual: $downLine"
    }
    $cocoonQuery = @{ nameRegex = '^SilkConnectRescueCocoon_'; limit = 1 }
    $until = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $cocoons = (Call-Side 0 'scene.query' $cocoonQuery).data.objects
        if ($cocoons.Count -gt 0) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    if (!$cocoons.Count) { throw "No teammate cocoon spawned in $scene." }
    $null = Call-Side 0 'legacy' @{ target = '@room-chat'; argument = '/screscue probe slash' }
    Write-Host (Wait-RescueLog 0 '\[rescue\] client\.cocoonHitFx serial=1 effect=\S+ audio=\S+')

    $visual = (Call-Side 0 'scene.query' $visualQuery).data
    $visual | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[0] 'teammate-cocoon.json')
    $shot = Join-Path $roomCase.CaseDirs[0] 'teammate-cocoon.png'
    $null = & (Join-Path $PSScriptRoot 'Invoke-DebugRpc.ps1') -Profile $HostProfile -Method 'screenshot' `
        -Params @{ returnBinary = $true } -SaveBinaryPath $shot -Timeout 8
    $spriteLayers = @($visual.objects | Where-Object { $_.spriteRenderer.enabled -and $_.spriteRenderer.sprite })
    if ($spriteLayers.Count -ne 2) { throw "Expected exactly two native sprite layers, found $($spriteLayers.Count). See $shot." }
    foreach ($name in 'Normal', 'Back_Thread') {
        $layer = $spriteLayers | Where-Object name -CEQ $name
        if (!$layer -or !$layer.active -or !$layer.renderers.isVisible -or $layer.renderers.spriteAlpha -le 0) {
            throw "The teammate's $name sprite is not visible. See $shot."
        }
        Write-Host "Visible $name sprite: $($layer.spriteRenderer.sprite)"
    }

    $null = Call-Side 0 'legacy' @{ target = '@room-chat'; argument = '/screscue probe slash' }
    Write-Host (Wait-RescueLog 0 '\[rescue\] client\.cocoonBreakFx serial=1 particles=True audio=\S+')
    $revivedLine = Wait-RescueLog 1 '\[rescue\] client\.revived kind=needle serial=1 .*hp=1'
    Write-Host $revivedLine
    $downPosition = [regex]::Match($downLine, 'pos=\((?<x>-?[0-9.]+),(?<y>-?[0-9.]+)\)')
    $revivedPosition = [regex]::Match($revivedLine, 'pos=\((?<x>-?[0-9.]+),(?<y>-?[0-9.]+)\)')
    if (!$downPosition.Success -or !$revivedPosition.Success -or
        [math]::Abs(([double]$downPosition.Groups['x'].Value) - [double]$revivedPosition.Groups['x'].Value) -gt 0.05 -or
        [math]::Abs(([double]$downPosition.Groups['y'].Value) - [double]$revivedPosition.Groups['y'].Value) -gt 0.05) {
        throw "Expected in-place needle revival. Down='$downLine' revived='$revivedLine'"
    }
    $revive = (Call-Side 1 'wait.until' @{ scene = $scene; heroCanInput = $true; timeoutMs = 10000 }).data
    $after = (Call-Side 0 'scene.query' $visualQuery).data
    $guest = (Call-Side 1 'scene.query' @{ playerDataFields = @('HeroCorpseScene', 'health') }).data
    if (!$revive.matched -or $after.objects.Count -ne 0 -or $guest.playerData.health -ne 1 -or $guest.playerData.HeroCorpseScene) {
        throw 'Expected the cocoon to disappear and the guest to regain control at one mask without a native corpse.'
    }
    Write-Host "PASS: native teammate cocoon sprites, needle rescue and break particles. Screenshot: $shot"
} finally {
    Stop-RoomTestClients $started
}
