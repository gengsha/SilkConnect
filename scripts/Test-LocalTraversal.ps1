[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [ValidateSet('Peak_01', 'Coral_24', 'Shadow_19')][string]$Scene,
    [string]$GuestProfile = 'native-bell-b',
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$profiles = @($HostProfile, $GuestProfile)
$fixtures = @(
    (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat')
)
$started = [Collections.Generic.List[string]]::new()

function Call-Side([int]$side, [string]$method, [hashtable]$parameters) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters 25).data
}

try {
    $fixture = @{ crest = @{ id = 'Hunter' }; cheats = @{ invincible = $false }; abilities = @{ Clawline = $true }; playerFlags = @{ bindCutscenePlayed = $true } }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'local-traversal' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true

    $routes = @(
        @{ scene = 'Peak_01'; gate = 'left1'; names = '^Peaks Drifter(?: \(\d+\))?$'
           path = 'Peaks Drifter (21)[0]'; keys = @('SuperDash') },
        @{ scene = 'Coral_24'; gate = 'left1'; names = '^Coral Crust Tree (?:(?:Activator|Spike Grey|Spike Red)(?: \(\d+\))?|Plat .+)$'
           path = 'coral_crust_tree (5)[0]/Coral Crust Tree Activator[0]'; keys = @('Attack') },
        @{ scene = 'Shadow_19'; gate = 'left1'; names = '^Swamp Bounce Pod(?: \(\d+\))?$'
           path = 'Swamp Bounce Pod (7)[0]'; keys = @('Down', 'Attack') }
    )
    foreach ($route in $routes) {
        if ($Scene -and $route.scene -ine $Scene) { continue }
        foreach ($side in 0,1) {
            $null = Call-Side $side 'legacy' @{ target = $route.scene; argument = $route.gate; slot = $side + 1 }
            $null = Call-Side $side 'wait.until' @{ scene = $route.scene; ready = $true; connected = $true; roomReady = $true; timeoutMs = 16000 }
        }
        # A completed world scan confirms that the exclusion was used in this visit.
        foreach ($side in 0,1) {
            $run = $roomCase.Runs[$side].Data
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $native = Call-Side $side 'scene.query' @{ nameRegex = $route.names; limit = 100 }
                $world = Call-Side $side 'legacy' @{ target = '@combat'; slot = $side + 1 }
                $baseline = Select-RoomTestLog -LiteralPath $run.liveBepInExLog `
                    -Pattern "\[world-combat\] baseline visit=$($native.visit) .*authority=(True|False)" | Select-Object -First 1
                if ($native.scene -ceq $route.scene -and $world.scene -ceq $route.scene -and $baseline) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTime]::UtcNow -lt $deadline)
            $evidence = @{ native = $native; world = $world.worldObjects; baseline = $baseline.Line }
            $evidence | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$($route.scene).json") -Encoding utf8
            if (!$baseline -or $native.scene -cne $route.scene -or $world.scene -cne $route.scene -or
                !@($native.objects | Where-Object active).Count) {
                throw "$($run.profile) did not observe the native objects in the room's $($route.scene) visit."
            }
            if (@($world.worldObjects | Where-Object { $_.prefab -cmatch $route.names }).Count) {
                throw "$($run.profile) still replicates a traversal object in $($route.scene)."
            }
            if ($route.scene -ceq 'Peak_01' -and !@($native.objects | Where-Object {
                $_.active -and $_.health.enabled -and !$_.health.dead -and @($_.colliders | Where-Object enabled).Count
            }).Count) {
                throw "$($run.profile) has no live Peaks Drifter with native collision enabled."
            }
            Write-Host "$($run.profile) $($route.scene) native objects=$(@($native.objects).Count) shared traversal actors=0"
        }
        foreach ($side in 0,1) {
            $null = Call-Side $side 'wait.until' @{ scene = $route.scene; heroCanInput = $true; timeoutMs = 8000 }
        }
        $pair = Invoke-RoomRpcParallel @(
            @{ RunData = $roomCase.Runs[0].Data; Method = 'input.route'; TimeoutSeconds = 25; Params = @{
                scene = $route.scene; traversal = @{ path = $route.path }; steps = @(@{ ms = 1500; keys = @() })
            } },
            @{ RunData = $roomCase.Runs[1].Data; Method = 'input.route'; TimeoutSeconds = 25; Params = @{
                scene = $route.scene; traversal = @{ path = $route.path; approach = $true }
                steps = @(@{ ms = 150; keys = $route.keys }, @{ ms = 500; keys = @() })
            } }
        )
        foreach ($side in 0,1) {
            $pair[$side].data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$($route.scene)-action.json") -Encoding utf8
        }
        $idle = $pair[0].data.traversal
        $acted = $pair[1].data.traversal
        if (!$idle -or !$acted -or $idle.hits -ne 0 -or $acted.hits -ne 1) {
            throw "$($route.scene) expected one native contact on Guest and zero on Host. $($pair | ConvertTo-Json -Depth 5 -Compress)"
        }
        if ($route.scene -ceq 'Peak_01' -and ($acted.forwardTravel -lt 2.5 -or $acted.healthAfter -ne $acted.healthBefore)) {
            throw "Guest Clawline did not travel forward safely. $($acted | ConvertTo-Json -Compress)"
        }
        if ($route.scene -ceq 'Shadow_19' -and $acted.riseAfterContact -lt 1) {
            throw "Guest green pod did not produce an upward bounce. $($acted | ConvertTo-Json -Compress)"
        }
        Write-Host "$($route.scene) Guest action verified locally. $($acted | ConvertTo-Json -Compress)"

    }
}
finally {
    if ($started.Count -gt 0) { Stop-RoomTestClients $started }
}
