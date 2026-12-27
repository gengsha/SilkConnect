[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
function Probe-Wish([int]$side, [string]$action = '') {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target = "@progress-gourmand$action"; slot = $side + 1}).data
}
function Wish-Lines([int]$side) {
    Select-RoomTestLog $roomCase.Runs[$side].Data.liveBepInExLog '\[progress\] wish\.\w+ id=GreatGourmandCompleted\b'
}
try {
    $state = @{playerFlags = @{bindCutscenePlayed = $true}; cheats = @{invincible = $true}}
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'wish-log' $state $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    $guest = $roomCase.Runs[1].Data
    if ((Probe-Wish 0).accepted -or (Probe-Wish 1).accepted) { throw 'Expected an unaccepted wish on both sides.' }
    $null = Invoke-RoomRpc $guest 'legacy' @{target = 'Song_09b'; argument = 'left1'; slot = 2} 35
    $null = Invoke-RoomRpc $guest 'wait.until' @{scene = 'Song_09b'; heroCanInput = $true; timeoutMs = 12000} 15
    # Reuse the native servant dialogue driver from Test-Gourmand, but leave the
    # accepted prompt on screen until the single long-wait snapshot is observed.
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        $current = Probe-Wish 1 '-talk'
        do {
            if ([DateTime]::UtcNow -gt $deadline) { throw "Servant dialogue timed out: $($current | ConvertTo-Json -Compress)" }
            if ($current.accepted -and $current.servantState -eq 'Offer Quest' -and
                !(Wish-Lines 1 | Where-Object Line -Match 'wish\.Waiting .*stage=Result')) {
                Start-Sleep -Milliseconds 200
                $current = Probe-Wish 1
            } else {
                $current = Probe-Wish 1 '-advance'
                Start-Sleep -Milliseconds 135
            }
        } until ($current.heroCanInput -and $current.servantState -in @('Idle', 'Rest Active'))
    } until ($current.accepted)
    do {
        $lines = @(Wish-Lines 1)
        if ($lines.Line -match 'wish\.InputReady .*stage=Result') { break }
        Start-Sleep -Milliseconds 100
    } until ([DateTime]::UtcNow -gt $deadline)
    $lines.Line | ForEach-Object { Write-Host $_ }
    $steps = @($lines | ForEach-Object { if ($_.Line -match 'wish\.(\w+)') { $Matches[1] } })
    $stepText = $steps -join ','
    if ($stepText -notin @('Prompt,Begin,Result,InputReady', 'Prompt,Begin,Result,Waiting,InputReady') -or
        @($lines | Where-Object Line -Match 'wish\.Result .*accepted=True completed=False').Count -ne 1 -or
        @($lines | Where-Object Line -Match 'wish\.InputReady .*stage=Result').Count -ne 1) {
        throw 'Missing or duplicate guest acceptance or recovery event.'
    }
    if ($stepText -eq 'Prompt,Begin,Result,Waiting,InputReady' -and
        $lines[3].Line -notmatch 'wish\.Waiting .*acceptUI=True') {
        throw 'Long guest wish wait did not record acceptUI=True.'
    }
    if ((Probe-Wish 0).accepted -or @(Wish-Lines 0).Count) { throw 'Local acceptance leaked to host.' }
    $journal = Join-Path (Split-Path -Parent $guest.liveBepInExLog) 'SilkConnect-wishes.log'
    $last = Get-Content -LiteralPath $journal -Tail 1
    if ($last -notmatch 'wish\.InputReady id=GreatGourmandCompleted scene=Song_09b' -or (Get-Item -LiteralPath $journal).Length -gt 16384) {
        throw 'Bounded guest journal missing recovery event or oversized.'
    }
    Write-Host 'PASS guest native wish acceptance, one long wait, input recovery, bounded journal and host isolation.'
} finally { Stop-RoomTestClients $started }
