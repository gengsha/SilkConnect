[CmdletBinding()]
param(
    [string]$HostProfile = 'lace-current-a',
    [string]$GuestProfile = 'lace-current-b',
    [switch]$UsePrebuilt,
    [switch]$VerifySceneTransition
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$scene = 'Abyss_Cocoon'
$boss = 'Boss Control[0]/Lost Lace Boss[0]'
$finale = 'Boss Control[0]/Superjump Sequence[0]'
$fixtures = @('host', 'guest') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" }
function Rpc([int]$Side, [string]$Method, [hashtable]$Parameters, [int]$Timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$Side].Data $Method $Parameters $Timeout).data
}
function View([int]$Side) {
    Rpc $Side 'scene.query' @{ includeMusic = $true; nameRegex = '^(Lost Lace Boss|Intro Control|Superjump Sequence)$'; limit = 8 }
}
function Save-Evidence([int]$Side, [string]$Name, $Data) {
    $Data | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$Side] "$Name.json") -Encoding utf8
}
function Wait-View([int]$Side, [string]$Name, [scriptblock]$Predicate, [int]$Seconds = 25) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $snapshot = View $Side
        if (& $Predicate $snapshot) { Save-Evidence $Side $Name $snapshot; return $snapshot }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    Save-Evidence $Side "failed-$Name" $snapshot
    throw "Side $Side did not satisfy '$Name'. See $($roomCase.CaseDirs[$Side])."
}
function Set-NativeState([int]$Side, [string]$Path, [string]$Machine, [string]$State) {
    $result = Rpc $Side 'fsm.act' @{ path = $Path; fsmName = $Machine; action = 'setState'; state = $State }
    Save-Evidence $Side ($State -replace ' ', '-') $result
}
function Read-CaseAudio([int]$Side) {
    @(Select-RoomTestLog $roomCase.Runs[$Side].Data.liveBepInExLog '\[audio-state\]' | ForEach-Object Line)
}
try {
    # Audio regression: native scene entry and native intro, then execute the
    # shipped phase/finale states directly. This tests audio ownership without
    # pretending to be a complete combat/defeat test.
    $fixture = @{ crest = @{ id = 'Hunter' }; cheats = @{ invincible = $true }
        stats = @{ masks = 9; health = 9 }; playerFlags = @{ bindCutscenePlayed = $true } }
    $roomPort = Get-FreeUdpPort
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $roomPort 'lost-lace-audio' $fixture $false $started `
        -SkipBuild:$UsePrebuilt -SequentialJoin $true
    foreach ($side in 0,1) {
        $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{
            target = $scene; argument = 'door_entry'; slot = $side + 1
        } 35
        Save-Evidence $side 'native-entry' $entry
        if ($entry.status -cne 'arrived' -or $entry.reply -cnotmatch 'actualGate="door_entry"') { throw "Side $side missed the native entry." }
        $ready = Rpc $side 'wait.until' @{ scene = $scene; connected = $true; roomReady = $true
            heroOnGround = $true; heroCanInput = $true; timeoutMs = 15000 } 20
        if (!$ready.matched) { throw "Side $side was not connected and playable in $scene." }
    }
    $null = Invoke-RoomRpcParallel @(foreach ($side in 0,1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'input.route'; TimeoutSeconds = 12; Params = @{
            scene = $scene; steps = @(@{ ms = 2300; keys = @('Right') })
        } }
    })
    foreach ($side in 0,1) {
        $null = Wait-View $side 'native-intro-complete' { param($v)
            $intro = ($v.objects | Where-Object name -CEQ 'Intro Control').fsms | Where-Object name -CEQ 'Control'
            $v.scene -ceq $scene -and $v.hero.canInput -and $intro.state -in @('Begin Battle', 'Begin Battle 2') -and
                $v.music.cue -and $v.music.cue -ne 'None' -and $v.music.playingClips.Count -gt 0
        } 40
    }
    $opening = (View 0).music.cue
    Set-NativeState 0 $boss 'Death Control' 'Mid Death Stagger'
    $middle = Wait-View 0 'native-middle-music' { param($v) $v.music.cue -and $v.music.cue -cne $opening } 10
    $null = Wait-View 1 'shared-middle-music' { param($v) $v.music.cue -ceq $middle.music.cue } 10
    Write-Host "Shared middle-death transition cue: $($middle.music.cue)"

    Set-NativeState 0 $boss 'Control' 'P3 Start'
    $third = Wait-View 0 'native-p3-music' { param($v)
        $v.music.cue -and $v.music.cue -cne $middle.music.cue -and $v.music.playingClips.Count -gt 0
    } 15
    $null = Wait-View 1 'shared-p3-music' { param($v) $v.music.cue -ceq $third.music.cue -and $v.music.playingClips.Count -gt 0 } 10
    Write-Host "Shared phase-three cue: $($third.music.cue)"

    # A late room join must receive the current fight cue, not an old phase.
    $null = Rpc 1 'legacy' @{ target = '@room-leave' }
    $left = Rpc 1 'wait.until' @{ connected = $false; timeoutMs = 8000 } 12
    if (!$left.matched) { throw 'Guest failed to leave the room for late-join verification.' }
    $null = Rpc 1 'legacy' @{ target = '@room-join'; argument = [string]$roomPort }
    $joined = Rpc 1 'wait.until' @{ scene = $scene; connected = $true; roomReady = $true; timeoutMs = 15000 } 20
    if (!$joined.matched) { throw 'Guest failed to rejoin the current native scene.' }
    $null = Wait-View 1 'late-join-current-music' { param($v) $v.music.cue -ceq $third.music.cue } 10

    # Only the guest starts its personal finale. Host fight music stays intact.
    Set-NativeState 1 $finale 'Control' 'Lace Rise Anim'
    $personal = Wait-View 1 'personal-finale-music' { param($v)
        $v.music.cue -and $v.music.cue -cne $third.music.cue -and $v.music.playingClips.Count -gt 0 -and
            !@($v.music.playingClips | Where-Object { $third.music.playingClips -contains $_ }).Count
    } 15
    $null = Wait-View 0 'host-fight-still-playing' { param($v) $v.music.cue -ceq $third.music.cue } 5
    Set-NativeState 0 $boss 'Control' 'P3 Start'
    $stable = Wait-View 1 'personal-finale-preserved' { param($v)
        $lines = Read-CaseAudio 1
        $v.music.cue -ceq $personal.music.cue -and @($lines | Where-Object { $_ -match 'skipped during local finale' }).Count -gt 0
    } 10
    if ($stable.music.listenerPaused -or $stable.music.listenerVolume -ne 0) { throw 'Guest audio engine paused or violated default mute.' }
    $null = Wait-View 1 'personal-finale-interactible' { param($v)
        (($v.objects | Where-Object name -CEQ 'Superjump Sequence').fsms | Where-Object name -CEQ 'Control').state -ceq 'Interactible'
    } 20
    if ($VerifySceneTransition) {
        # Start the guest's native finale writer and immediately leave through the
        # real GameManager scene transition while delayed audio applies can still be alive.
        Set-NativeState 1 $finale 'Control' 'Lace Rise Anim'
        $transport = Invoke-RoomRpc $roomCase.Runs[1].Data 'legacy' @{ target = 'Tut_01'; argument = 'left1'; fromScene = $scene; slot = 2 } 35
        Save-Evidence 1 'native-transport' $transport
        $arrived = Rpc 1 'wait.until' @{ scene = 'Tut_01'; connected = $true; roomReady = $true
            heroOnGround = $true; heroCanInput = $true; timeoutMs = 20000 } 25
        if (!$arrived.matched) { throw 'Guest did not become playable in Tut_01 after native transport.' }
        $transportView = Wait-View 1 'transport-audio-cleared' { param($v)
            $oldCue = $v.music.cue -match 'LostLace|Lost Lace|LastDivePrologue'
            $oldClip = @($v.music.playingClips | Where-Object { $_ -match 'LostLace|Lost Lace|LastDivePrologue' }).Count -gt 0
            $v.scene -ceq 'Tut_01' -and !$oldCue -and !$oldClip -and !$v.music.listenerPaused -and
                $v.music.listenerVolume -eq 0
        } 20
        Save-Evidence 1 'transport-audio' $transportView
        $transportLines = Read-CaseAudio 1
        Save-Evidence 1 'transport-audio-events' $transportLines
        if (!@($transportLines | Where-Object { $_ -match '\[audio-state\] scene-reset' }).Count) {
            throw 'Native transport completed without audio scene-reset evidence.'
        }
        Write-Host "PASS: native transport cleared old Lost Lace music and preserved active audio state. $($roomCase.CaseDirs[1])"
        return
    }
    Set-NativeState 0 $finale 'Control' 'Lace Rise Anim'
    $null = Wait-View 0 'host-personal-finale' { param($v)
        $v.music.cue -ceq $personal.music.cue -and !$v.music.listenerPaused -and $v.music.listenerVolume -eq 0
    } 15
    foreach ($side in 0,1) {
        $lines = Read-CaseAudio $side
        Save-Evidence $side 'audio-events' $lines
        if (!@($lines | Where-Object { $_ -match 'suppressed local .*Superjump Sequence' }).Count -or
            @($lines | Where-Object { $_ -match ('\[audio-state\] send subtype=1 cue=' + [regex]::Escape($personal.music.cue) + ' ') }).Count) {
            throw "Side $side published personal finale music or never observed its native writer."
        }
    }
    Write-Host "PASS: native intro, shared middle/P3 cues, late-join current cue, personal finale isolation and protection. $($roomCase.CaseDirs -join ', ')"
} catch {
    if ($roomCase) { foreach ($side in 0,1) { try { Save-Evidence $side 'failure-state' (View $side); Save-Evidence $side 'audio-events' (Read-CaseAudio $side) } catch {} } }
    throw
} finally {
    Stop-RoomTestClients $started
}
