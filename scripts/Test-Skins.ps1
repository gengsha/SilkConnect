[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'ux-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'ux-b',
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$PluginPath,
    [string]$HostSkinRoots = $env:SILKCONNECT_HOST_SKIN_ROOTS,
    [string]$GuestSkinRoots = $env:SILKCONNECT_GUEST_SKIN_ROOTS,
    [switch]$InstalledSamples,
    [switch]$BudgetPressure,
    [switch]$DefaultPeer,
    [switch]$PreviewReceipts,
    [switch]$VisibilityTheme,
    [switch]$Variants,
    [switch]$Rescan,
    [switch]$Lifecycle,
    [ValidateRange(3, 10)][int]$SampleSeconds = 8,
    [ValidateRange(1, 10000)][int]$MaxSwitchFrameMs,
    [ValidateRange(0, 65534)][int]$Port = 0
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Skins test requires two isolated profiles.' }
$focusedCases = @('Rescan','VisibilityTheme','Variants','PreviewReceipts','DefaultPeer','BudgetPressure','Lifecycle' | Where-Object { $PSBoundParameters[$_] })
if ($focusedCases.Count -gt 1 -or ($focusedCases.Count -and (!$InstalledSamples -or $MaxSwitchFrameMs))) {
    throw 'Choose one focused scenario with -InstalledSamples and without -MaxSwitchFrameMs.'
}
$guestSkin = '星见雅'
$guestFp = 'b8d799d2019a8758'
if ($InstalledSamples) {
    # Use the installed directories read-only, with different catalogs on each peer.
    $gamePath = if ($env:SILKSONG_PATH) { $env:SILKSONG_PATH } else { 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
    $library = Join-Path $gamePath 'BepInEx\plugins\SilkConnect\Skins'
    $guestSkin = 'StarrySpider'
    $guestFp = '72eb61144726c5a7'
    $HostSkinRoots = "$library\05.吸血鬼;$library\$guestSkin;$library\Fiendlords PureVessle"
    $GuestSkinRoots = "$library\Vampire Hornet Skin 1.1-856-1-1-1766003069;$library\$guestSkin"
    $wpFp = '801acff5e82678cc'
    $pureFp = 'dc45e6458c052020'
    if ($DefaultPeer) { $HostSkinRoots = $GuestSkinRoots = "$library\WP" }
    if ($PreviewReceipts -or $VisibilityTheme -or $Lifecycle) {
        $HostSkinRoots = $GuestSkinRoots = "$library\WP;$library\$guestSkin"
    }
    if ($PreviewReceipts) {
        $HostSkinRoots += ";$library\Fiendlords PureVessle"
    }
}
$guestPattern = "^scskin:${guestFp}:"
if ([string]::IsNullOrWhiteSpace($HostSkinRoots) -or [string]::IsNullOrWhiteSpace($GuestSkinRoots)) {
    throw 'Pass -InstalledSamples, or -HostSkinRoots and -GuestSkinRoots (SILKCONNECT_HOST_SKIN_ROOTS / SILKCONNECT_GUEST_SKIN_ROOTS).'
}

. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$HostFixture) { $HostFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/host-default.dat')).Path }
if (!$GuestFixture) { $GuestFixture = (Resolve-Path -LiteralPath (Join-Path $repo 'artifacts/fixtures/guest-default.dat')).Path }
if ($Port -eq 0) { $Port = Get-FreeUdpPort }

if (!$PluginPath) {
    $PluginPath = (Resolve-Path -LiteralPath (Join-Path $repo 'src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll')).Path
} else {
    $PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
}
$pluginHash = (Get-FileHash -LiteralPath $PluginPath).Hash
$harnessHash = Get-RoomTestHarnessHash

$runs = @{}
$started = [Collections.Generic.List[string]]::new()
$saves = [Collections.Generic.List[object]]::new()
$logOffsets = @{}
$artifact = Join-Path $repo ("artifacts/skins/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), [guid]::NewGuid().ToString('N').Substring(0, 8))
[void](New-Item -ItemType Directory -Path $artifact -Force)
if ($PreviewReceipts) {
    $brokenRoot = Join-Path $artifact 'ZZBrokenSkin'
    [void](New-Item -ItemType Directory -Path $brokenRoot)
    $HostSkinRoots += ";$brokenRoot"
}

# Use isolated subsets of the installed community pack. All three share the
# exact Knight bytes. Only the guest's matching variant has an extra HUD.
function New-SkinVariant([string]$root, [string[]]$extras, [string]$sample = 'WP') {
    foreach ($collection in (@('Knight') + $extras)) {
        $dest = Join-Path $root $collection
        [void](New-Item -ItemType Directory -Path $dest -Force)
        $last = if ($collection -eq 'Knight') { 3 } else { 0 }
        foreach ($index in 0..$last) {
            Copy-Item -LiteralPath (Join-Path $library "$sample\$collection\atlas$index.png") -Destination $dest -Force
        }
    }
}
if ($Rescan) {
    . (Join-Path $PSScriptRoot 'SkinRescanCase.ps1')
    $HostSkinRoots = Join-Path $artifact 'host-samples'
    $GuestSkinRoots = Join-Path $artifact 'guest-samples'
    $currentPack = Join-Path $HostSkinRoots 'Current'
    $guestPack = Join-Path $GuestSkinRoots 'Local'
    New-SkinVariant $currentPack @()
    New-SkinVariant $guestPack @()
}
if ($Lifecycle) { . (Join-Path $PSScriptRoot 'SkinLifecycleCase.ps1') }
if ($Variants) {
    $plain = Join-Path $artifact 'plain/Twin'
    $armed = Join-Path $artifact 'armed/Twin'
    $incoming = Join-Path $artifact 'incoming'
    $effects = @('Hornet CrestWeapon Dagger Cln','Knight Slash Cln')
    New-SkinVariant $plain @()
    New-SkinVariant $armed $effects
    [void](New-Item -ItemType Directory -Path $incoming)
    $HostSkinRoots = "$plain;$armed"
    $GuestSkinRoots = "$plain;$incoming"
}

function Start-IsolatedSkinClient([string]$profile, [string]$slot, [string]$skinRoots) {
    $options = @{}
    if ($BudgetPressure -and $slot -eq 'Host') { $options.SkinBudgetMiB = 576 }
    & (Join-Path $PSScriptRoot 'Start-Debug.ps1') -Profile $profile -RuntimeSlot $slot -Configuration Release -RoomTest -Visible -DebugMod -StartupTimeout 90 `
        -PrebuiltPluginPath $PluginPath -PrebuiltPluginSha256 $pluginHash -PrebuiltHarnessSha256 $harnessHash -SkinRoots $skinRoots @options | Out-Host
    $started.Add($profile)
    $runs[$profile] = Get-RoomTestRun $profile $pluginHash $harnessHash
    $logOffsets[$profile] = 0
    $null = Wait-LogLine $profile '\[skins\] client\.ready'
    return $runs[$profile]
}

function Seed-Save([string]$profile, [int]$slot, [string]$fixturePath) {
    $storage = $runs[$profile].Data.storage
    $saveDir = Join-Path $storage 'default'
    $dest = Join-Path $saveDir "user$slot.dat"
    foreach ($path in @((Split-Path -Parent $storage), $storage, $saveDir, $dest)) {
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing linked test storage: $path"
        }
    }
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $backup = Join-Path (Split-Path -Parent $runs[$profile].File) 'before-test.dat'
    $hash = $null
    if (Test-Path -LiteralPath $dest) {
        $hash = (Get-FileHash -LiteralPath $dest).Hash
        Copy-Item -LiteralPath $dest -Destination $backup
        if ((Get-FileHash -LiteralPath $backup).Hash -cne $hash) { throw "Backup mismatch for $profile" }
    }
    $saves.Add(@{ profile = $profile; dest = $dest; backup = $backup; hash = $hash; manifest = $runs[$profile].File })
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $fixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) { [IO.File]::Replace($staged, $dest, [NullString]::Value) }
        else { [IO.File]::Move($staged, $dest) }
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }
}

function Send-Chat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Warp-To([string]$profile, [int]$slot, [string]$fromScene, [string]$scene, [string]$gate) {
    $null = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = $scene; argument = $gate; fromScene = $fromScene; slot = $slot
    } 35
    $arrival = Invoke-RoomRpc $runs[$profile].Data 'wait.until' @{
        timeoutMs = 20000; scene = $scene; ready = $true; heroCanInput = $true
    } 25
    if (!$arrival.data.matched) { throw "$profile failed to enter ${scene}: $($arrival.data | ConvertTo-Json -Compress)" }
}

function Mark-LogOffset([string]$profile) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $logOffsets[$profile] = @(Get-Content -LiteralPath $logPath -Encoding UTF8).Count
}

function Wait-LogLine([string]$profile, [string]$pattern, [int]$timeoutSec = 35) {
    $logPath = $runs[$profile].Data.liveBepInExLog
    $offset = [int]$logOffsets[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    do {
        if (!(Get-Process -Id $runs[$profile].Data.pid -ErrorAction SilentlyContinue)) {
            throw "$profile exited early while waiting for '$pattern'."
        }
        $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8)
        for ($i = $offset; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match $pattern) {
                if (!$focusedCases.Count -or $lines[$i] -notmatch '\[skins\] probe\.status ') { Write-Host "[$profile L$($i + 1)] $($lines[$i])" }
                return $lines[$i]
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile log matching '$pattern'."
}

function Restore-SkinSaves {
    $errors = @()
    foreach ($save in $saves) {
        try {
            if (Get-Process -Id $runs[$save.profile].Data.pid -ErrorAction SilentlyContinue) { throw 'client still running' }
            if ($save.hash) {
                if ((Get-FileHash -LiteralPath $save.backup).Hash -cne $save.hash) { throw 'snapshot hash mismatch' }
                Copy-Item -LiteralPath $save.backup -Destination $save.dest -Force
                if ((Get-FileHash -LiteralPath $save.dest).Hash -cne $save.hash) { throw 'restore hash mismatch' }
            } elseif (Test-Path -LiteralPath $save.dest) { Remove-Item -LiteralPath $save.dest }
            $report.restored[$save.profile] = $save.hash
            if ($Rescan -or $Lifecycle) {
                $manifest = Get-Content -Raw -LiteralPath $save.manifest | ConvertFrom-Json
                if (!$manifest.exitedUtc -or $manifest.exitCode -ne 0 -or $manifest.storage -ne $runs[$save.profile].Data.storage) {
                    throw 'Expected a clean exit for this round and the original isolated storage.'
                }
                $report.rounds[-1].restored[$save.profile] = @{
                    manifest = $save.manifest; exitCode = $manifest.exitCode; snapshot = $save.backup; dest = $save.dest
                    sha256 = $save.hash; selected = $(if ($Rescan) { Read-SelectedSkin $save.profile }); log = $manifest.archivedBepInExLog
                    events = $manifest.eventLog; player = $manifest.unityLog
                }
            }
            Write-Host "Restored $($save.profile) isolated save (original SHA256=$($save.hash))"
        } catch { $errors += "$($save.profile): $($_.Exception.Message)" }
    }
    if ($errors.Count) { throw ($errors -join '; ') }
}

function Close-SkinRound {
    try { Stop-RoomTestClients $started } finally { Restore-SkinSaves }
    $started.Clear()
    $saves.Clear()
    $runs.Clear()
}

function Parse-SkinStatus([string]$line) {
    $map = @{}
    foreach ($m in [regex]::Matches($line, '([a-zA-Z0-9_]+)=(?:"([^"]*)"|([^\s]+))')) {
        $map[$m.Groups[1].Value] = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $m.Groups[3].Value }
    }
    return $map
}

function Query-SkinStatus([string]$profile) {
    Mark-LogOffset $profile
    Send-Chat $profile '/scskinprobe status'
    return Parse-SkinStatus (Wait-LogLine $profile '\[skins\] probe\.status ')
}

function Wait-SkinTexture([string]$profile, [string]$field, [string]$expectedPattern, [int]$timeoutSec = 25) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    $last = $null
    do {
        $last = Query-SkinStatus $profile
        if ($last['loading'] -eq 'False' -and $last.atlasLoading -eq 'False' -and $last.releasingBytes -eq '0' -and $last[$field] -match $expectedPattern) {
            return $last
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $profile $field matching '$expectedPattern'; last=$($last | ConvertTo-Json -Compress)"
}

function Assert-True([string]$label, [bool]$condition) {
    $report.assertions++
    if ($condition) { Write-Host "  [PASS] $label"; return }
    # Collect independent failures so UI and frame evidence survive the same run.
    $report.failures += $label
    Write-Warning "  [FAIL] $label"
}

function Assert-TextureBudget([string]$profile, $status, [bool]$active) {
    foreach ($field in 'atlasPinnedBytes','atlasIdleBytes','themeBytes','backupBytes','releasingBytes','textureLimitBytes','budgetSkips','atlasDeferred','cache') {
        if ($status[$field] -notmatch '^\d+$') { throw "Missing or invalid $profile counter: $field" }
    }
    $limit = [long]$status.textureLimitBytes
    $pinned = [long]$status.atlasPinnedBytes
    $idle = [long]$status.atlasIdleBytes
    Assert-True "$profile settled within the core texture budget (pinned=$pinned idle=$idle limit=$limit)" (
        $limit -gt 0 -and $pinned + $idle -le $limit -and $idle -le [Math]::Min([long]128MB, [long]($limit / 4)) -and
        $status.themeBytes -eq '0' -and $status.backupBytes -eq '0' -and $status.releasingBytes -eq '0' -and
        $status.atlasLoading -eq 'False' -and $status.budgetSkips -eq '0' -and $status.atlasDeferred -eq '0' -and
        [int]$status.cache -le 4 -and (($pinned -gt 0) -eq $active)
    )
}

function Get-SkinFrames([string]$profile) {
    $result = (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@native-ui'; argument = 'skin-frames' } 20).data
    if ($result.error) { throw $result.error }
    if (!$result.skinFrames.Count) { throw "No animation materials on $profile" }
    return $result.skinFrames
}

function Assert-BodyFrames([string]$profile, $frames, [string]$fingerprint) {
    # The four body materials are reached by different animation clips. Other collections may stay native.
    $expected = @(foreach ($i in 0..3) { "scskin:${fingerprint}:Knight:atlas$i" })
    $body = @($frames.texture -cmatch '^scskin:[^:]+:Knight:' | Sort-Object -Unique)
    Assert-True "$profile renders all four body atlases for $fingerprint" (
        ($body -join ',') -ceq ($expected -join ',') -and
        @($frames | Where-Object { !$_.texture -or ($_.texture -match '^scskin:' -and $_.texture -cnotmatch "^scskin:${fingerprint}:") }).Count -eq 0
    )
}

function Assert-DefaultPeer([string]$stage, [int]$expectedContainer, [switch]$HostDefault) {
    $fp = $wpFp
    $hostPattern = if ($HostDefault) { '^atlas0$' } else { "^scskin:${fp}:Knight:atlas0$" }
    $local = Wait-SkinTexture $HostProfile 'localTex' $hostPattern
    $other = Wait-SkinTexture $GuestProfile 'remoteTex' $hostPattern
    $check = [ordered]@{ hostStatus = $local; guestStatus = $other }
    $report.cases[$stage] = $check
    $prior = $report.failures.Count
    Assert-True "$stage guest is default on both clients with host full theme enabled" (
        $other.activeFp -eq 'none' -and $local.peer -match '::->Default$' -and $local.fullTheme -eq 'True' -and
        $local.remoteTex -ceq 'atlas0' -and $other.localTex -ceq 'atlas0'
    )
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $shot = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@screenshot' } 20
        if ($shot.reply -notmatch 'path="([^"]+)"') { throw "Missing screenshot on $profile" }
        Copy-Item -LiteralPath $Matches[1] -Destination (Join-Path $artifact "$stage-$profile.png")
        foreach ($target in 'remote-skin-frames','skin-frames') {
            $result = (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@native-ui'; argument = $target } 20).data
            if ($result.error -or !$result.skinFrames.Count) { throw "No $target on ${profile}: $($result.error)" }
            $key = "$profile-$target"
            $check[$key] = @{ live = $result.liveSkin; frames = $result.skinFrames }
            if ($profile -eq $HostProfile -and $target -eq 'remote-skin-frames') {
                Assert-True "$stage SSMP is using the newly cloned avatar" ($result.liveSkin.container -eq $expectedContainer)
            }
            Write-Host "[$stage/$key] live=$($result.liveSkin | ConvertTo-Json -Compress) sampled=$($result.skinFrames.texture -join ',')"
            if (!$HostDefault -and (($profile -eq $HostProfile) -eq ($target -eq 'skin-frames'))) {
                Assert-BodyFrames "$stage $key" $result.skinFrames $fp
                Assert-True "$stage $key live host is skinned" ($result.liveSkin.texture -cmatch "^scskin:${fp}:Knight:")
            } else {
                $body = @($result.skinFrames | Where-Object bodyAtlas -ge 0 | Sort-Object bodyAtlas)
                Assert-True "$stage $key live renderer and all four body atlases are native" (
                    $result.liveSkin.texture -cmatch '^atlas[0-3]$' -and ($body.bodyAtlas -join ',') -ceq '0,1,2,3' -and
                    ($body.texture -join ',') -ceq 'atlas0,atlas1,atlas2,atlas3' -and
                    @($result.skinFrames | Where-Object { !$_.texture -or $_.texture -match '^scskin:' }).Count -eq 0
                )
            }
        }
    }
    $check.passed = $report.failures.Count -eq $prior
}

# Unity timestamps, not RPC round trips. Keep status queries and trace serialization outside steady windows.
function Measure-SkinFrames([string]$label, [scriptblock]$during) {
    $clients = @($hostRun.Data, $guestRun.Data)
    $ready = @{ scene = 'Tut_02'; connected = $true; roomReady = $true; ready = $true; heroCanInput = $true; timeoutMs = 10000 }
    $checks = Invoke-RoomRpcParallel @(foreach ($client in $clients) { @{ RunData = $client; Method = 'wait.until'; Params = $ready } })
    if (!$checks[0].data.matched -or !$checks[1].data.matched) { throw "Both clients must be playable in Tut_02 before $label sampling." }
    $null = Invoke-RoomRpcParallel @(foreach ($client in $clients) {
        @{ RunData = $client; Method = 'debug.motion'; Params = @{ seconds = $SampleSeconds; framesOnly = $true } }
    })
    $timer = [Diagnostics.Stopwatch]::StartNew()
    if ($during) {
        Start-Sleep -Milliseconds 250
        & $during
    }
    Start-Sleep -Milliseconds ([Math]::Max(0, [int]($SampleSeconds * 1000 + 300 - $timer.ElapsedMilliseconds)))
    $traces = Invoke-RoomRpcParallel @(foreach ($client in $clients) {
        @{ RunData = $client; Method = 'debug.motion'; Params = @{ stop = $true } }
    })
    $report.frames[$label] = [ordered]@{}
    foreach ($i in 0, 1) {
        $profile = $clients[$i].profile
        $path = Join-Path $artifact "$label-$profile.json"
        Copy-Item -LiteralPath $traces[$i].data.path -Destination $path
        $trace = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
        $times = $trace.frameTimes
        if ($trace.windowTiming.window.endedBy -ne 'time-limit' -or $times.Count -lt 30 -or
            $trace.framePhases.Count -ne $times.Count -or [Math]::Abs($times[-1] - $times[0] - $SampleSeconds) -gt 0.35) {
            throw "Incomplete $label frame sample for $profile at $path"
        }
        $ms = @(for ($j = 1; $j -lt $times.Count; $j++) {
            if ($times[$j] -le $times[$j-1]) { throw "Non-monotonic frame time: $path" }
            1000 * ($times[$j] - $times[$j-1])
        }) | Sort-Object
        $sample = [ordered]@{
            intervals = $ms.Count; fps = $ms.Count / ($times[-1] - $times[0]); targetFps = $trace.targetFrameRate
            startTime = $times[0]; endTime = $times[-1]
            p95Ms = $ms[[Math]::Ceiling($ms.Count * 0.95) - 1]; maxMs = $ms[-1]
            over50Ms = @($ms | Where-Object { $_ -gt 50 }).Count; gen0Collections = $trace.framePhases[-1][1]; trace = $path
        }
        $report.frames[$label][$profile] = $sample
        Write-Host ('{0}/{1}: {2:F1} FPS, p95={3:F2} ms, max={4:F2} ms, >50 ms={5}, GC={6}' -f `
            $label, $profile, $sample.fps, $sample.p95Ms, $sample.maxMs, $sample.over50Ms, $sample.gen0Collections)
    }
}

function Assert-LoadSampled([string]$profile, [string]$label, [string]$owner, [string]$fingerprint) {
    $line = Wait-LogLine $profile "\[skins\] $owner\.applied .*fp=$fingerprint cols=[1-9]"
    $sample = $report.frames[$label][$profile]
    $time = [double](Parse-SkinStatus $line).t
    $sample["${owner}AppliedAtSeconds"] = $time - $sample.startTime
    Assert-True "$profile $label sample covers $owner application" ($time -ge $sample.startTime -and $time -le $sample.endTime)
}

function Invoke-SkinMenu([string]$profile, [string]$action) {
    $result = (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@native-ui'; argument = $action } 20).data
    if ($result.error) { throw "$profile $action failed: $($result.error)" }
    return $result
}

function Save-SkinShot([string]$profile, [string]$stage) {
    $shot = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@screenshot' } 20
    if ($shot.reply -notmatch 'path="([^"]+)"') { throw "Missing screenshot on $profile" }
    Copy-Item -LiteralPath $Matches[1] -Destination (Join-Path $artifact "$stage-$profile.png")
}

function Capture-LifecycleFrames([string]$stage) {
    foreach ($profile in $HostProfile,$GuestProfile) {
        $localFp, $remoteFp = if ($profile -eq $HostProfile) { $wpFp, $guestFp } else { $guestFp, $wpFp }
        $status = Assert-SkinView $stage $profile $localFp $remoteFp Matched Matched
        $sample = $report.cases["$stage-$profile"]
        $variant = Invoke-SkinMenu $profile 'skin-variant'
        $sample.variant = $variant
        $local = $variant.catalog | Where-Object id -Like "*#$localFp*"
        $remote = $variant.catalog | Where-Object id -Like "*#$remoteFp*"
        Assert-True "$stage $profile committed identity, complete peer declaration and loaded effects" (
            $variant.activeId -ceq $local.id -and $variant.savedId -ceq $local.id -and $variant.matchedId -ceq $remote.id -and
            $variant.fingerprint -ceq "$remoteFp$($remote.appearance)" -and $variant.ticket.Length -eq 32 -and
            $variant.connection -ne '0' -and $status.atlasDeferred -eq '0' -and $status.budgetSkips -eq '0' -and $status.loadFailures -eq '0' -and
            'Hornet CrestWeapon Dagger Cln' -cin $local.core -and 'Knight Slash Cln' -cin $local.core -and
            "scskin:${localFp}:Hornet CrestWeapon Dagger Cln:atlas0" -cin $variant.effects.texture -and
            "scskin:${localFp}:Knight Slash Cln:atlas0" -cin $variant.effects.texture -and
            "scskin:${remoteFp}:Knight Slash Cln:atlas0" -cin @($variant.effects | Where-Object remote).texture)
    }
}

function Set-LifecycleCrest([string]$profile, [int]$slot, [string]$alternate) {
    $catalog = (Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@catalog'; slot = $slot; fromScene = 'Tut_02' } 20).data
    $ids = @($catalog.crests.PSObject.Properties.Name)
    if ($ids.Count -lt 2) { throw "$profile needs at least two native crests for T4" }
    $before = (Invoke-RoomRpc $runs[$profile].Data 'scene.query' @{ playerDataFields = @('CurrentCrestID') } 20).data
    $current = [string]$before.playerData.CurrentCrestID
    if ($alternate -cnotin $ids) { throw "$profile has no $alternate crest ($ids)" }
    $json = @{ crest = @{ id = $alternate }; abilities = @{ 'Swift Step' = $true }; playerFlags = @{ bindCutscenePlayed = $true } } | ConvertTo-Json -Compress
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $applied = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = '@state'; fromScene = 'Tut_02'; slot = $slot; payload = $payload
    } 30
    $verified = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{
        target = '@verify-state'; fromScene = 'Tut_02'; slot = $slot
    } 20
    $after = (Invoke-RoomRpc $runs[$profile].Data 'scene.query' @{ playerDataFields = @('CurrentCrestID','hasDash') } 20).data
    Assert-True "$profile verified $alternate and Swift Step" (
        $applied.status -eq 'stateVerified' -and $verified.status -eq 'stateVerified' -and
        [string]$after.playerData.CurrentCrestID -ceq $alternate -and $after.playerData.hasDash -and
        ($alternate -ne 'Wanderer' -or $current -ceq 'Hunter')
    )
    return [ordered]@{ before = $current; after = [string]$after.playerData.CurrentCrestID; catalog = $ids; state = $verified.data }
}

function Test-SkinLifecycle {
    $report.crests = @{}
    foreach ($profile in $HostProfile,$GuestProfile) {
        Send-Chat $profile '/scskinprobe default'
        Send-Chat $profile '/scskinprobe teammates on'
        Send-Chat $profile '/scskinprobe share on'
        Send-Chat $profile '/scskin fulltheme off'
        $slot = if ($profile -eq $HostProfile) { 1 } else { 2 }
        $report.crests[$profile] = @{ initial = Set-LifecycleCrest $profile $slot Hunter }
    }
    Send-Chat $HostProfile '/scskinprobe select WP'
    Send-Chat $GuestProfile "/scskinprobe select $guestSkin"
    Capture-LifecycleFrames 't4-start'

    $routes = [ordered]@{
        run = @(@{ ms = 320; keys = @('Left') })
        airborne = @(@{ ms = 230; keys = @('Jump') })
        dash = @(@{ ms = 220; keys = @('Left','Dash') })
        attack = @(@{ ms = 220; keys = @('Attack') })
        crestAttack = @(@{ ms = 220; keys = @('Attack') })
    }
    $report.actions = @{}
    foreach ($name in $routes.Keys) {
        if ($name -eq 'crestAttack') {
            $report.crests[$HostProfile].changed = Set-LifecycleCrest $HostProfile 1 Wanderer
            $report.crests[$GuestProfile].changed = Set-LifecycleCrest $GuestProfile 2 Wanderer
            Capture-LifecycleFrames 't4-crest'
        }
        Invoke-LifecycleAction $name $routes[$name] Tut_02 t4-start
    }

    $report.entries = @{}
    foreach ($profile in $HostProfile,$GuestProfile) {
        # The dash lands one tile below the gate. Jump over the step at x=144.73.
        $entry = (Invoke-RoomRpc $runs[$profile].Data 'input.route' @{ scene = 'Tut_02'; steps = @(
            @{ ms = 1800; keys = @('Right'); stopWhen = @{ xGte = 143 } },
            @{ ms = 220; keys = @('Jump','Right') }, @{ ms = 2400; keys = @('Right') }) }).data
        $report.entries[$profile] = $entry
        if ($entry.phase -ne 'entered' -or $entry.scene -ne 'Tut_01' -or $entry.gate -ne 'left2') {
            throw "$profile did not cross Tut_02/right1 into Tut_01/left2; see entries"
        }
        Wait-LifecycleReady $profile Tut_01
        if ($profile -eq $HostProfile) {
            foreach ($side in $HostProfile,$GuestProfile) {
                $apart = Wait-SkinTexture $side receipt '^Waiting$'
                $report.cases["apart-$side"] = $apart
                Assert-True "$side invalidated both views while apart" ($apart.myView -eq 'Waiting' -and !$apart.remoteTex)
                Save-SkinShot $side apart
            }
        }
    }
    Capture-LifecycleFrames 't4-scene'
    foreach ($profile in $HostProfile,$GuestProfile) {
        Assert-True "$profile new receipt on scene visit" ($report.cases["t4-crestAttack-$profile"].variant.ticket -cne $report.cases["t4-scene-$profile"].variant.ticket)
    }

    # Use the existing personal-bench fixture, then stage both on the familiar test tile.
    Warp-To $GuestProfile 2 Tut_01 Bellshrine_Enclave left1
    $checkpoint = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@rescue-wipe-fixture'; argument = 'checkpoint'; slot = 2 }
    if (!$checkpoint.data.prepared) { throw 'Missing personal respawn checkpoint' }
    Warp-To $HostProfile 1 Tut_01 Tut_02 right1
    Warp-To $GuestProfile 2 Bellshrine_Enclave Tut_02 right1
    Capture-LifecycleFrames 't4-beforeDeath'

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/screscue probe damage 10 1'
    $report.death = @{ down = Wait-LogLine $GuestProfile '\[rescue\] client\.down serial=\d+ scene=Tut_02 ' 20 }
    foreach ($profile in $HostProfile,$GuestProfile) { Save-SkinShot $profile 't4-down' }
    Send-Chat $GuestProfile '/screscue giveup'
    $report.death.returning = Wait-LogLine $GuestProfile '\[rescue\] client\.returning serial=\d+ reason=give-up dest=Bellshrine_Enclave' 20
    $report.death.returned = Wait-LogLine $GuestProfile '\[rescue\] client\.returned serial=\d+ scene=Bellshrine_Enclave' 35
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $bench = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ limit = 1; playerDataFields = @('health','atBench') }).data
        if (!$report.death.bench) { $report.death.bench = $bench }
        if ($bench.scene -ne 'Bellshrine_Enclave') { throw 'Guest left personal bench scene' }
        if (!$bench.playerData.atBench -and $bench.hero.canInput) { break }
        $fsm = (Invoke-RoomRpc $guestRun.Data 'fsm.act' @{ name = 'RestBench'; fsmName = 'Bench Control'; action = 'getVars' }).data
        if (!$report.death.stand -and $fsm.state -eq 'Resting') {
            $report.death.stand = (Invoke-RoomRpc $guestRun.Data 'input.route' @{ scene = 'Bellshrine_Enclave'; steps = @(
                @{ ms = 180; keys = @('Jump') }, @{ ms = 600; keys = @() }) }).data
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Wait-LifecycleReady $GuestProfile Bellshrine_Enclave
    $report.death.after = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ limit = 1; playerDataFields = @('health','atBench') }).data
    Assert-True 'Living Guest regained control; Host still in Tut_02' ($report.death.after.playerData.health -gt 0 -and !$report.death.after.playerData.atBench -and
        (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ limit = 1 }).data.scene -eq 'Tut_02')
    Warp-To $HostProfile 1 Tut_02 Bellshrine_Enclave left1
    $report.death.approach = (Invoke-RoomRpc $hostRun.Data 'input.route' @{ scene = 'Bellshrine_Enclave'; steps = @(
        @{ ms = 3400; keys = @('Right'); stopWhen = @{ xGte = 24.5 } }, @{ ms = 350; keys = @() }) }).data
    $distance = $report.death.after.hero.x - $report.death.approach.x
    Assert-True 'Host walked into view of Guest at the bench' ($distance -gt 2 -and $distance -lt 7 -and $report.death.approach.grounded)
    Capture-LifecycleFrames 't4-respawn'
    Test-SkinReconnect $routes.crestAttack
    Invoke-LifecycleAction restoredAttack $routes.crestAttack Bellshrine_Enclave t4-reconnect

    foreach ($profile in $HostProfile,$GuestProfile) { Send-Chat $profile '/scskinprobe default' }
    $null = Assert-SkinView 't4-end' $HostProfile none none Default Default
    $null = Assert-SkinView 't4-end' $GuestProfile none none Default Default
}

function Open-SkinMenu([string]$profile) {
    $null = Invoke-SkinMenu $profile 'skins-open'
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $state = Invoke-SkinMenu $profile 'status'
        $screen = $state.screens | Where-Object name -eq 'SilkConnectSkinsMenuScreen'
        if ($screen -and !$state.fading -and $state.cursorVisible) { return $screen }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Skin manager did not open on $profile"
}

function Assert-SkinMenu([string]$profile, [string]$stage, [string]$receiptPattern, [string]$viewPattern) {
    $screen = Open-SkinMenu $profile
    $incoming = ($screen.labels | Where-Object name -eq 'TeammateSkinsHelp').text
    $outgoing = ($screen.labels | Where-Object name -eq 'ShareMySkinHelp').text
    $rescanY = ($screen.selectables | Where-Object name -eq 'RescanSkins').centerY
    $backY = ($screen.selectables | Where-Object name -eq 'BackButton').centerY
    $report.selectors += @{ stage = $stage; profile = $profile; options = $screen.options; incoming = $incoming; outgoing = $outgoing; rescanY = $rescanY; backY = $backY }
    Assert-True "$stage rescan and back rows are separated" ($null -ne $backY -and $null -ne $rescanY -and $rescanY - $backY -gt 52)
    Assert-True "$stage $profile native controls and both directions ($incoming / $outgoing)" (
        'ShareMySkin' -in $screen.options.name -and 'ShowTeammateSkins' -in $screen.options.name -and
        'PeerSkinChoice' -in $screen.options.name -and $incoming -match $viewPattern -and $outgoing -match $receiptPattern)
    Start-Sleep -Milliseconds 400
    Save-SkinShot $profile "menu-$stage"
    $closed = Invoke-SkinMenu $profile 'click:BackButton'
    Assert-True "$stage $profile native back" ('SilkConnectSkinsMenuScreen' -notin $closed.screens.name)
}

function Assert-SkinView([string]$stage, [string]$profile, [string]$localFp, [string]$remoteFp, [string]$myView, [string]$receipt) {
    $local = if ($localFp -eq 'none') { 'atlas0' } else { "scskin:${localFp}:Knight:atlas0" }
    $remote = if ($remoteFp -eq 'none') { 'atlas0' } else { "scskin:${remoteFp}:Knight:atlas0" }
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    $key = "$stage-$profile"
    do {
        $status = Query-SkinStatus $profile
        $report.cases[$key] = @{ status = $status }
        if ($status.pending -eq 'False' -and $status.loading -eq 'False' -and $status.atlasLoading -eq 'False' -and
            $status.localTex -ceq $local -and $status.remoteTex -ceq $remote -and $status.committedFp -ceq $localFp -and
            $status.myView -ceq $myView -and $status.receipt -ceq $receipt) { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw "$key expected $local / $remote, $myView / $receipt; last=$($status | ConvertTo-Json -Compress)" }
        Start-Sleep -Milliseconds 300
    } while ($true)
    Save-SkinShot $profile $stage
    foreach ($target in 'skin-frames','remote-skin-frames') {
        $result = Invoke-SkinMenu $profile $target
        $report.cases[$key][$target] = @{ live = $result.liveSkin; frames = $result.skinFrames }
        $fp = if ($target -eq 'skin-frames') { $localFp } else { $remoteFp }
        $prefix = if ($fp -eq 'none') { '' } else { "scskin:${fp}:Knight:" }
        $body = @($result.skinFrames | Where-Object bodyAtlas -ge 0 | Sort-Object bodyAtlas)
        $expected = @(0..3 | ForEach-Object { "${prefix}atlas$_" })
        Assert-True "$key $target live renderer and four slots ($fp, $myView / $receipt)" (
            $result.liveSkin.texture -cin $expected -and ($body.bodyAtlas -join ',') -ceq '0,1,2,3' -and
            ($body.texture -join ',') -ceq ($expected -join ','))
        if ($Lifecycle) {
            Assert-True "$key $target live slot and TK2D cache instances" (
                $result.liveSkin.slot -in 0..3 -and $result.liveSkin.texture -ceq $expected[$result.liveSkin.slot] -and
                @($body | Where-Object { !$_.textureId -or $_.sourceId -ne $_.textureId }).Count -eq 0)
        }
    }
    return $status
}

function Set-PrivateHostBeforeJoin {
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $HostProfile '/scskinprobe teammates on'
    Send-Chat $HostProfile '/scskinprobe share on'
    Send-Chat $HostProfile '/scskin fulltheme off'
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe select WP'
    $report.published = Wait-LogLine $HostProfile "\[skins\] announce pack=`"WP`" fp=$wpFp[0-9a-f]{16} share=True"
    Mark-LogOffset $HostProfile
    $report.withdrawOffset = $logOffsets[$HostProfile]
    Send-Chat $HostProfile '/scskinprobe share off'
    $report.withdrawal = Wait-LogLine $HostProfile '\[skins\] announce pack="" fp= share=False'
    Send-Chat $HostProfile '/scskinprobe rescan'
    $null = Wait-LogLine $HostProfile '\[skins\] probe\.rescan packs=2\b'
    $report.beforeJoin = Wait-SkinTexture $HostProfile 'committedFp' "^$wpFp$"
    Assert-True 'WP remains private after rescan before the guest connects' ($report.beforeJoin.share -eq 'False' -and
        $report.beforeJoin.pending -eq 'False' -and $report.beforeJoin.localTex -ceq "scskin:${wpFp}:Knight:atlas0")
    Mark-LogOffset $GuestProfile
    $report.joinOffset = $logOffsets[$GuestProfile]
}

function Read-ThemeSlots([string]$profile, [string]$stage) {
    $slots = @((Invoke-SkinMenu $profile 'skin-theme:WP').materials | Sort-Object collection,slot,materialId)
    $report.cases["$stage-$profile"].themeMaterials = $slots
    Assert-True "$stage $profile has loaded theme materials" ($slots.Count -gt 0 -and
        @($slots | Where-Object { !$_.texture -or !$_.textureId }).Count -eq 0)
    return $slots
}

function Assert-GuestOpacity([string]$stage, [string]$alpha) {
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $visual = Parse-SkinStatus (Wait-LogLine $GuestProfile '\[visuals\] probe\.status ')
    $report.cases["$stage-$GuestProfile"].visual = $visual
    Assert-True "$stage guest renders the host at alpha $alpha" ($visual.remoteFound -eq 'True' -and
        $visual.opacity -eq $alpha -and $visual.remoteAlpha -eq $alpha)
}

function Test-VisibilityTheme {
    Send-Chat $GuestProfile '/scskinprobe teammates on'
    Send-Chat $GuestProfile '/scskinprobe share on'
    Send-Chat $GuestProfile '/scskin fulltheme off'
    Send-Chat $GuestProfile '/scopacity 50'
    Send-Chat $GuestProfile "/scskinprobe select $guestSkin"
    $privateHost = Assert-SkinView 'lateJoin' $HostProfile $wpFp $guestFp Matched Default
    $lateGuest = Assert-SkinView 'lateJoin' $GuestProfile $guestFp none Default Matched
    Assert-GuestOpacity 'lateJoin' '0.5'
    $hostBaseline = @(Read-ThemeSlots $HostProfile 'lateJoin')
    $guestBaseline = @(Read-ThemeSlots $GuestProfile 'lateJoin')
    Assert-True 'No theme material is skinned on either client initially' (@(($hostBaseline + $guestBaseline) | Where-Object texture -match '^scskin:').Count -eq 0)
    $report.privateAnnouncements = @(Get-Content -LiteralPath $hostRun.Data.liveBepInExLog -Encoding UTF8 |
        Select-Object -Skip $report.withdrawOffset | Where-Object { $_ -match '\[skins\] announce ' })
    $report.lateRoster = @(Get-Content -LiteralPath $guestRun.Data.liveBepInExLog -Encoding UTF8 |
        Select-Object -Skip $report.joinOffset | Where-Object { $_ -match '\[skins\] peer\.update ' })
    Assert-True 'Only the empty withdrawal was sent and no hidden roster entry reached the late guest' (
        $report.privateAnnouncements.Count -eq 1 -and $report.privateAnnouncements[0] -ceq $report.withdrawal -and
        $report.lateRoster.Count -eq 0 -and $lateGuest.peer -match '::->Default$' -and $lateGuest.remoteLoads -eq '0')

    Send-Chat $HostProfile '/scskinprobe teammates off'
    $null = Assert-SkinView 'bothOff' $HostProfile $wpFp none Disabled Default
    $null = Assert-SkinView 'bothOff' $GuestProfile $guestFp none Default Disabled
    Send-Chat $HostProfile '/scskinprobe share on'
    $null = Assert-SkinView 'watchOff' $HostProfile $wpFp none Disabled Matched
    $shown = Assert-SkinView 'watchOff' $GuestProfile $guestFp $wpFp Matched Disabled
    Assert-GuestOpacity 'watchOff' '0.5'
    Send-Chat $HostProfile '/scskinprobe teammates on'
    $core = Assert-SkinView 'bothOn' $HostProfile $wpFp $guestFp Matched Matched
    $peer = Assert-SkinView 'bothOn' $GuestProfile $guestFp $wpFp Matched Matched
    Assert-True 'Re-enabling publishes WP once and changing view does not rebroadcast' (
        [int]$core.announces -eq [int]$privateHost.announces + 1 -and $shown.peer -match ":WP:${wpFp}[0-9a-f]{16}->WP$" -and $peer.peer -ceq $shown.peer)

    foreach ($stage in 'themeOn','themeOff') {
        $enabled = $stage -eq 'themeOn'
        $screen = Open-SkinMenu $HostProfile
        $help = ($screen.labels | Where-Object name -eq 'LocalFullThemeHelp').text
        Assert-True "$stage menu describes the local theme boundary" ($help -match 'HUD' -and $help -match '仅本机|local only|本機のみ')
        $null = Invoke-SkinMenu $HostProfile 'click:LocalFullTheme'
        $null = Invoke-SkinMenu $HostProfile 'skins-close'
        $owner = Assert-SkinView $stage $HostProfile $wpFp $guestFp Matched Matched
        $viewer = Assert-SkinView $stage $GuestProfile $guestFp $wpFp Matched Matched
        Assert-GuestOpacity $stage '0.5'
        Assert-True "$stage changes only the local theme, with no announcement or remote reload" (
            $owner.fullTheme -eq $enabled.ToString() -and $owner.loadFailures -eq '0' -and $viewer.fullTheme -eq 'False' -and
            $owner.announces -eq $core.announces -and $viewer.peer -ceq $peer.peer -and $viewer.remoteLoads -eq $peer.remoteLoads)
        $hostSlots = @(Read-ThemeSlots $HostProfile $stage)
        $guestSlots = @(Read-ThemeSlots $GuestProfile $stage)
        Assert-True "$stage guest retains the exact native theme textures" (
            ($guestSlots | ConvertTo-Json -Compress) -ceq ($guestBaseline | ConvertTo-Json -Compress))
        if ($enabled) {
            $swaps = @($hostSlots | Where-Object { $_.texture -ceq "scskin:${wpFp}:$($_.collection):atlas$($_.slot)" })
            Assert-True 'Host uses WP HUD and world materials with full theme on' (
                'HUD Cln' -in $swaps.collection -and 'FullThemeWorld' -in $swaps.tier -and [int]$owner.localCols -gt [int]$core.localCols)
        } else {
            Assert-True 'Disabling the theme restores the exact native textures on the host' (
                ($hostSlots | ConvertTo-Json -Compress) -ceq ($hostBaseline | ConvertTo-Json -Compress))
        }
    }
    Send-Chat $GuestProfile '/scopacity 100'
    Send-Chat $HostProfile '/scskinprobe share off'
    $null = Assert-SkinView 'withdrawn' $HostProfile $wpFp $guestFp Matched Default
    $cleared = Assert-SkinView 'withdrawn' $GuestProfile $guestFp none Default Matched
    Assert-GuestOpacity 'withdrawn' '1'
    Assert-True 'An existing viewer forgets both the name and fingerprint' ($cleared.peer -match '::->Default$')
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $HostProfile '/scskinprobe share on'
    Send-Chat $GuestProfile '/scskinprobe default'
    foreach ($profile in $HostProfile,$GuestProfile) { $null = Assert-SkinView 'end' $profile none none Default Default }
}

function Test-SkinVariants {
    foreach ($profile in $HostProfile,$GuestProfile) {
        Send-Chat $profile '/scskinprobe default'
        Send-Chat $profile '/scskinprobe share on'
        Send-Chat $profile '/scskinprobe teammates on'
        Send-Chat $profile '/scskin fulltheme off'
    }
    $catalog = (Invoke-SkinMenu $HostProfile 'skin-variant').catalog
    $report.variants = $catalog
    $weapon = $catalog | Where-Object crests -eq 1
    $body = $catalog | Where-Object crests -eq 0
    if ($catalog.Count -ne 2 -or !$weapon.id -or !$body.id -or $weapon.id -eq $body.id) { throw 'Expected two distinct Twin variants.' }
    $screen = Open-SkinMenu $HostProfile
    $choices = ($screen.options | Where-Object name -eq 'LocalSkinChoice').values
    $report.variantChoices = $choices
    Assert-True 'Selector distinguishes two identically named skins by appearance' ($choices.Count -eq 3 -and
        $choices[1].Contains("Twin #$($catalog[0].appearance.Substring(0,6))") -and $choices[2].Contains("Twin #$($catalog[1].appearance.Substring(0,6))"))
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    $direction = if ($weapon.id -eq $catalog[0].id) { 'Right' } else { 'Left' }
    $null = Invoke-SkinMenu $HostProfile "move:$direction"
    $null = Invoke-SkinMenu $HostProfile 'click:BackButton'
    $before = Assert-SkinView 'needVariant' $HostProfile $wpFp none Default Variant
    $missing = Assert-SkinView 'needVariant' $GuestProfile none none Variant Default
    Assert-True 'Same body but missing weapon and effect uses native textures' ($missing.peer -ceq "0:Twin:${wpFp}$($weapon.appearance)->Default" -and $missing.remoteLoads -eq '0')
    Assert-SkinMenu $GuestProfile 'needVariant' '原版外观|Default Appearance|標準の外観' '缺少对应变体|Missing variant|該当するバリエーション'

    New-SkinVariant (Join-Path $incoming 'Twin') ($effects + 'HUD Cln')
    Send-Chat $GuestProfile '/scskinprobe rescan'
    $matched = Assert-SkinView 'variantFound' $GuestProfile none $wpFp Matched Default
    $after = Assert-SkinView 'variantFound' $HostProfile $wpFp none Default Matched
    $owner = Invoke-SkinMenu $HostProfile 'skin-variant'
    $viewer = Invoke-SkinMenu $GuestProfile 'skin-variant'
    $report.cases.variantFound = @{ owner = $owner; viewer = $viewer }
    Assert-True 'Extra HUD does not change the selected network variant or require a new declaration' (
        $viewer.catalog.Count -eq 2 -and ($viewer.catalog | Where-Object id -eq $weapon.id).hud -eq 1 -and $weapon.hud -eq 0 -and
        $owner.savedId -ceq $weapon.id -and $owner.activeId -ceq $weapon.id -and $viewer.matchedId -ceq $weapon.id -and
        $after.announces -eq $before.announces -and $matched.remoteLoads -eq '1')
    foreach ($key in $effects) {
        Assert-True "Host binds $key for the selected variant" ("scskin:${wpFp}:${key}:atlas0" -cin $owner.effects.texture)
    }
    $remoteEffects = @($viewer.effects | Where-Object remote)
    Assert-True 'Guest binds the supported remote slash material' ("scskin:${wpFp}:Knight Slash Cln:atlas0" -cin $remoteEffects.texture)

    Send-Chat $HostProfile "/scskinprobe select $($body.id)"
    $swapped = Assert-SkinView 'plainVariant' $HostProfile $wpFp none Default Matched
    $null = Assert-SkinView 'plainVariant' $GuestProfile none $wpFp Matched Default
    $owner = Invoke-SkinMenu $HostProfile 'skin-variant'
    $viewer = Invoke-SkinMenu $GuestProfile 'skin-variant'
    $report.cases.plainVariant = @{ owner = $owner; viewer = $viewer }
    Assert-True 'Switching only the variant updates the saved ID, announces once and restores native effects' (
        $owner.savedId -ceq $body.id -and $owner.activeId -ceq $body.id -and $viewer.matchedId -ceq $body.id -and
        [int]$swapped.announces -eq [int]$after.announces + 1 -and
        @($viewer.effects | Where-Object { $_.remote -and $_.collection -eq 'Knight Slash Cln' -and $_.texture -ceq 'atlas0' }).Count -gt 0 -and
        @(($owner.effects + $viewer.effects) | Where-Object texture -match '^scskin:').Count -eq 0)
    Send-Chat $HostProfile '/scskinprobe default'
    foreach ($profile in $HostProfile,$GuestProfile) { $null = Assert-SkinView 'end' $profile none none Default Default }
}

function Test-PeerReceipts {
    # Guest entered with receipt output paused. A real matching texture alone cannot confirm it to the host.
    $null = Assert-SkinView 'unconfirmed' $GuestProfile none $wpFp Matched Default
    $null = Assert-SkinView 'unconfirmed' $HostProfile $wpFp none Default Unknown
    Assert-SkinMenu $HostProfile 'unconfirmed' '未确认|Unconfirmed|未確認' '原版外观|Default Appearance|標準の外観'
    Send-Chat $GuestProfile '/scskinprobe receipts resume'
    $null = Assert-SkinView 'defaultViewer' $HostProfile $wpFp none Default Matched
    Send-Chat $GuestProfile "/scskinprobe select $guestSkin"
    $null = Assert-SkinView 'differentSkins' $HostProfile $wpFp $guestFp Matched Matched
    $both = Assert-SkinView 'differentSkins' $GuestProfile $guestFp $wpFp Matched Matched
    Assert-SkinMenu $HostProfile 'differentSkins' 'WP' $guestSkin
    Assert-SkinMenu $GuestProfile 'differentSkins' $guestSkin 'WP'

    $null = Open-SkinMenu $GuestProfile
    $null = Invoke-SkinMenu $GuestProfile 'click:ShowTeammateSkins'
    $null = Invoke-SkinMenu $GuestProfile 'skins-close'
    $null = Assert-SkinView 'displayOff' $GuestProfile $guestFp none Disabled Matched
    $null = Assert-SkinView 'displayOff' $HostProfile $wpFp $guestFp Matched Disabled
    Assert-SkinMenu $HostProfile 'displayOff' '已关闭队友皮肤|Teammate skins disabled|仲間のスキン表示はオフ' $guestSkin
    $null = Open-SkinMenu $GuestProfile
    $null = Invoke-SkinMenu $GuestProfile 'click:ShareMySkin'
    $null = Invoke-SkinMenu $GuestProfile 'skins-close'
    $off = Assert-SkinView 'bothOff' $GuestProfile $guestFp none Disabled Default
    $withdrawn = Assert-SkinView 'bothOff' $HostProfile $wpFp none Default Disabled
    Assert-True 'One withdrawal with no advertised name or fingerprint; reverse receipt retained' (
        [int]$off.announces -eq [int]$both.announces + 1 -and $withdrawn.peer -match '::->Default$')
    Send-Chat $GuestProfile '/scskinprobe teammates on'
    $null = Assert-SkinView 'shareOff' $GuestProfile $guestFp $wpFp Matched Default
    $null = Assert-SkinView 'shareOff' $HostProfile $wpFp none Default Matched
    Send-Chat $GuestProfile '/scskinprobe share on'
    $restored = Assert-SkinView 'bothOn' $GuestProfile $guestFp $wpFp Matched Matched
    Assert-True 'Re-enable has one announcement' ([int]$restored.announces -eq [int]$off.announces + 1)
    $null = Assert-SkinView 'bothOn' $HostProfile $wpFp $guestFp Matched Matched

    Send-Chat $GuestProfile '/scskinprobe receipts pause'
    Send-Chat $HostProfile '/scskinprobe select PureVessle'
    $null = Assert-SkinView 'held' $GuestProfile $guestFp none Missing Matched
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe replay'
    $report.replay = Wait-LogLine $HostProfile '\[skins\] probe\.replay accepted=False'
    $null = Assert-SkinView 'staleDenied' $HostProfile $pureFp $guestFp Matched Unknown
    Send-Chat $GuestProfile '/scskinprobe receipts resume'
    $null = Assert-SkinView 'missing' $HostProfile $pureFp $guestFp Matched Missing
    Assert-SkinMenu $HostProfile 'missing' '缺少|Missing|ありません' $guestSkin
}

function Test-SkinBrowsing {
    foreach ($profile in $HostProfile,$GuestProfile) { Send-Chat $profile '/scskinprobe default' }
    $before = Assert-SkinView 'native' $HostProfile none none Default Default
    $other = Assert-SkinView 'native' $GuestProfile none none Default Default
    Measure-SkinFrames 'native'
    Mark-LogOffset $HostProfile
    $offset = $logOffsets[$HostProfile]
    Measure-SkinFrames 'browse' {
        $null = Open-SkinMenu $HostProfile
        $null = Invoke-SkinMenu $HostProfile 'skin-browse'
    }
    $actions = @(Get-Content -LiteralPath $hostRun.Data.liveBepInExLog -Encoding UTF8 | Select-Object -Skip $offset)
    $steps = @($actions -match '\[skins\] preview .*immediate=False')
    $announced = @($actions -match '\[skins\] announce ')
    $report.browse = [ordered]@{ steps = $steps; announcements = $announced }
    if ($steps.Count -ne 15 -or $announced.Count -ne 1) { throw "Expected 15 native selector changes and one announcement. Got $($steps.Count) and $($announced.Count)" }
    $times = @($steps | ForEach-Object { [double](Parse-SkinStatus $_).t })
    $gaps = @(1..14 | ForEach-Object { $times[$_] - $times[$_ - 1] })
    $delay = [double](Parse-SkinStatus $announced[0]).t - $times[-1]
    $report.browse.gaps = $gaps
    $report.browse.delay = $delay
    Assert-True '15 steps at 100 ms target, no premature announcement, final WP only' (
        [Math]::Abs($times[-1] - $times[0] - 1.4) -lt 0.15 -and ($gaps | Measure-Object -Maximum).Maximum -lt 0.5 -and
        $delay -ge 0.49 -and $announced[0] -match "fp=$wpFp[0-9a-f]{16} ")
    $null = Invoke-SkinMenu $HostProfile 'skins-close'
    $after = Assert-SkinView 'browsed' $HostProfile $wpFp none Default Matched
    $remote = Assert-SkinView 'browsed' $GuestProfile none $wpFp Matched Default
    $report.browse.counts = @{
        saves = [int]$after.saved - [int]$before.saved; announcements = [int]$after.announces - [int]$before.announces
        localLoads = [int]$after.localLoads - [int]$before.localLoads; remoteLoads = [int]$remote.remoteLoads - [int]$other.remoteLoads
        hostDecodes = [int]$after.decodes - [int]$before.decodes; guestDecodes = [int]$remote.decodes - [int]$other.decodes
    }
    $counts = $report.browse.counts
    Assert-True 'One save, one announcement, one remote loader' ($counts.saves -eq 1 -and $counts.announcements -eq 1 -and $counts.remoteLoads -eq 1)
    Measure-SkinFrames 'steady'
    foreach ($profile in $HostProfile,$GuestProfile) {
        $baseline = $report.frames.native[$profile]
        $steady = $report.frames.steady[$profile]
        Assert-True "$profile steady FPS and p95 guardrails" ($baseline.targetFps -eq 60 -and $steady.targetFps -eq 60 -and
            $baseline.fps -ge 20 -and $steady.fps -ge 0.85 * $baseline.fps -and $steady.p95Ms -le [Math]::Max(25.0, 1.5 * $baseline.p95Ms))
    }

    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    $null = Invoke-SkinMenu $HostProfile 'move:Left'
    $null = Invoke-SkinMenu $HostProfile 'move:Right'
    $null = Invoke-SkinMenu $HostProfile 'click:BackButton'
    $back = Assert-SkinView 'roundTrip' $HostProfile $wpFp none Default Matched
    Assert-True 'Returning to WP avoids saving and announcing' ($back.saved -eq $after.saved -and $back.announces -eq $after.announces)
    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    $null = Invoke-SkinMenu $HostProfile 'move:Right'
    $preview = Query-SkinStatus $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'click:BackButton'
    $closed = Query-SkinStatus $HostProfile
    $report.cases.close = @{ preview = $preview; closed = $closed }
    Assert-True 'Closing the real menu flushes a valid preview before 500 ms' ($preview.pending -eq 'True' -and $preview.committedFp -eq $wpFp -and
        $closed.pending -eq 'False' -and $closed.committedFp -eq 'none' -and [double]$closed.t - [double]$preview.t -lt 0.5)
    $null = Assert-SkinView 'close' $GuestProfile none none Default Default

    Send-Chat $HostProfile '/scskinprobe select WP'
    $wp = Assert-SkinView 'beforeWithdrawal' $HostProfile $wpFp none Default Matched
    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    $null = Invoke-SkinMenu $HostProfile 'move:Left'
    Send-Chat $HostProfile '/scskinprobe share off'
    $hidden = Query-SkinStatus $HostProfile
    $report.cases.pendingWithdrawal = $hidden
    Assert-True 'Withdraw during StarrySpider preview, before timer expires' ($hidden.pending -eq 'True' -and $hidden.share -eq 'False' -and
        $hidden.activeFp -eq $guestFp -and $hidden.committedFp -eq $wpFp -and [int]$hidden.announces -eq [int]$wp.announces + 1)
    Start-Sleep -Milliseconds 750
    $null = Invoke-SkinMenu $HostProfile 'skins-close'
    $hiddenAfter = Assert-SkinView 'stillHidden' $HostProfile $guestFp none Default Default
    $native = Assert-SkinView 'stillHidden' $GuestProfile none none Default Default
    Assert-True 'Private commit cannot restore a withdrawn appearance' ($hiddenAfter.announces -eq $hidden.announces -and $native.peer -match '::->Default$')
    Send-Chat $HostProfile '/scskinprobe share on'
    $null = Assert-SkinView 'republished' $GuestProfile none $guestFp Matched Default
    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    $null = Invoke-SkinMenu $HostProfile 'move:Left'
    Send-Chat $HostProfile '/scskinprobe default'
    $null = Invoke-SkinMenu $HostProfile 'skins-close'
    Start-Sleep -Milliseconds 750
    $null = Assert-SkinView 'cancelled' $HostProfile none none Default Default
    $null = Assert-SkinView 'cancelled' $GuestProfile none none Default Default

    # Test a ready choice separately: the 4K pack may need longer than 500 ms to decode.
    Send-Chat $HostProfile '/scskinprobe select WP'
    $null = Assert-SkinView 'dwellStart' $HostProfile $wpFp none Default Matched
    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    Mark-LogOffset $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'move:Right'
    $step = Parse-SkinStatus (Wait-LogLine $HostProfile '\[skins\] preview fp=none immediate=False')
    $sent = Parse-SkinStatus (Wait-LogLine $HostProfile '\[skins\] announce pack="" fp= share=True')
    $report.browse.readyDelay = [double]$sent.at - [double]$step.at
    Assert-True 'Ready preview commits at the first frame after 500 ms' ($report.browse.readyDelay -ge 0.4999 -and $report.browse.readyDelay -lt 0.6)
    $null = Invoke-SkinMenu $HostProfile 'skins-close'

    # PNG header and terminator without image data: discoverable, but fails Unity decode.
    # This root belongs to this report; the Steam directories are read-only.
    [void](New-Item -ItemType Directory -Path (Join-Path $brokenRoot 'Knight'))
    [IO.File]::WriteAllBytes((Join-Path $brokenRoot 'Knight/atlas0.png'), [byte[]](137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,64,0,0,0,64,8,6,0,0,0,0,0,0,0,0,0,0,0,73,69,78,68,174,66,96,130))
    Mark-LogOffset $HostProfile
    Send-Chat $HostProfile '/scskinprobe rescan'
    $null = Wait-LogLine $HostProfile '\[skins\] probe\.rescan packs=4'
    Send-Chat $HostProfile '/scskinprobe select WP'
    $valid = Assert-SkinView 'beforeFailure' $HostProfile $wpFp none Default Matched
    $peerValid = Assert-SkinView 'beforeFailure' $GuestProfile none $wpFp Matched Default
    $null = Open-SkinMenu $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'select:LocalSkinChoice'
    Mark-LogOffset $HostProfile
    $null = Invoke-SkinMenu $HostProfile 'move:Right'
    $report.failedAtlas = Wait-LogLine $HostProfile '\[skins\] decode\.failed pack="ZZBrokenSkin"'
    $null = Wait-LogLine $HostProfile '\[skins\] preview\.failed restored previous selection'
    Start-Sleep -Milliseconds 450
    $screen = (Invoke-SkinMenu $HostProfile 'status').screens | Where-Object name -eq 'SilkConnectSkinsMenuScreen'
    $notice = ($screen.labels | Where-Object name -eq 'SkinNotice').text
    $report.failureNotice = $notice
    Assert-True 'Failed preview explains restoration in the menu' ($notice -match '已恢复上次选择|Previous selection restored|前の選択')
    Save-SkinShot $HostProfile 'menu-recovery'
    $null = Invoke-SkinMenu $HostProfile 'skins-close'
    $recovered = Assert-SkinView 'recovered' $HostProfile $wpFp none Default Matched
    $peerRecovered = Assert-SkinView 'recovered' $GuestProfile none $wpFp Matched Default
    Assert-True 'Decode failure restores WP with no write, broadcast or peer reload' ($valid.saved -eq $recovered.saved -and
        $valid.announces -eq $recovered.announces -and $peerRecovered.remoteLoads -eq $peerValid.remoteLoads)
    Send-Chat $HostProfile '/scskinprobe default'
    $null = Assert-SkinView 'end' $GuestProfile none none Default Default
}

$report = [ordered]@{
    status = 'failed'
    startedUtc = (Get-Date).ToUniversalTime().ToString('o')
    port = $Port
    pluginSha256 = $pluginHash
    harnessSha256 = $harnessHash
    hostProfile = $HostProfile
    guestProfile = $GuestProfile
    cases = [ordered]@{}
    failures = @()
    assertions = 0
    manifests = @()
    logs = @()
    rounds = @()
    selectors = @()
    frames = [ordered]@{}
    sampleSeconds = $SampleSeconds
    maxSwitchFrameMs = $MaxSwitchFrameMs
    restored = [ordered]@{}
}

$launchSkinRound = {
    Write-Host "=== Launching isolated clients ($HostProfile, $GuestProfile) on port $Port ==="
    $hostRun = Start-IsolatedSkinClient $HostProfile 'Host' $HostSkinRoots
    $guestRun = Start-IsolatedSkinClient $GuestProfile 'Guest' $GuestSkinRoots
    $report.manifests += @($hostRun.File, $guestRun.File)
    $report.logs += @($hostRun.Data.archivedBepInExLog, $guestRun.Data.archivedBepInExLog)
    if ($hostRun.Data.storage -eq $guestRun.Data.storage) { throw 'Expected separate isolated save directories.' }
    $report.gameVersion = $hostRun.Data.gameVersion
    $report.steamBuild = $hostRun.Data.steamBuild

    Seed-Save $HostProfile 1 $HostFixture
    Seed-Save $GuestProfile 2 $GuestFixture

    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 1 }; TimeoutSeconds = 40 },
        @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@load'; slot = 2 }; TimeoutSeconds = 40 }
    )
    $loaded = Invoke-RoomRpcParallel @(
        @{ RunData = $hostRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 },
        @{ RunData = $guestRun.Data; Method = 'wait.until'; Params = @{ timeoutMs = 25000; ready = $true }; TimeoutSeconds = 30 }
    )
    if (!$loaded[0].data.matched -or !$loaded[1].data.matched) { throw 'Both clients must finish loading their fixtures.' }

    $hostStart = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    $guestStart = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ playerDataFields = @('health') } 20).data.scene
    if ($hostStart -cne 'Tut_02') { Warp-To $HostProfile 1 $hostStart 'Tut_02' 'right1' }
    if ($guestStart -cne 'Tut_01') { Warp-To $GuestProfile 2 $guestStart 'Tut_01' 'left1' }

    $null = Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@room-host'; argument = [string]$Port } 20
    foreach ($client in @($hostRun.Data, $guestRun.Data)) {
        $null = Invoke-RoomRpc $client 'legacy' @{ target = '@room-join'; argument = [string]$Port } 20
        $joined = Invoke-RoomRpc $client 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true } 25
        if (!$joined.data.matched) { throw "$($client.profile) failed to join: $($joined.data | ConvertTo-Json -Compress)" }
        if ($Rescan -or $Lifecycle) { $report.rounds[-1].joined[$client.profile] = $joined.data.matched }
        if ($VisibilityTheme -and $client.profile -eq $HostProfile) { Set-PrivateHostBeforeJoin }
        if ($DefaultPeer -and $client.profile -eq $HostProfile) {
            Send-Chat $HostProfile '/scskin fulltheme on'
            Send-Chat $HostProfile '/scskinprobe select WP'
            $null = Wait-SkinTexture $HostProfile 'localTex' "^scskin:${wpFp}:"
            $fresh = (Invoke-RoomRpc $hostRun.Data 'legacy' @{ target = '@native-ui'; argument = 'skin-new-avatar' } 20).data
            if (!$fresh.container) { throw "Could not create a fresh SSMP avatar: $($fresh.error)" }
            $report.freshAvatar = $fresh
            $expected = @(0..3 | ForEach-Object { "scskin:${wpFp}:Knight:atlas$_" })
            Assert-True 'Fresh avatar inherited all four WP body textures before checkout' (($fresh.inherited -join ',') -ceq ($expected -join ','))
        }
    }
    if ($PreviewReceipts) {
        foreach ($profile in $HostProfile,$GuestProfile) {
            Send-Chat $profile '/scskinprobe default'
            Send-Chat $profile '/scskinprobe teammates on'
            Send-Chat $profile '/scskinprobe share on'
            Send-Chat $profile '/scskin fulltheme off'
        }
        Send-Chat $HostProfile '/scskinprobe select WP'
        Send-Chat $GuestProfile '/scskinprobe receipts pause'
        $report.cases.separateHost = Wait-SkinTexture $HostProfile 'receipt' '^Waiting$'
        $report.cases.separateGuest = Wait-SkinTexture $GuestProfile 'myView' '^Waiting$'
        Assert-SkinMenu $HostProfile 'separate' '等待同场确认|Waiting to meet|同じエリア' '原版外观|Default Appearance|標準の外観'
    }
    Warp-To $GuestProfile 2 'Tut_01' 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 1500

    if ($VisibilityTheme -or $Variants -or $Rescan -or $Lifecycle) {
        # Both fixtures spawn on the same tile. Separate the two sprites in the evidence.
        $hostPosition = (Invoke-RoomRpc $hostRun.Data 'scene.query' @{ limit = 1 }).data.hero
        $guestPosition = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ limit = 1 }).data.hero
        if ([Math]::Abs($guestPosition.x - $hostPosition.x) -lt 2) {
            $null = Invoke-RoomRpc $guestRun.Data 'input.route' @{ scene = 'Tut_02'; steps = @(
                @{ ms = 375; keys = @('Left') }, @{ ms = 350; keys = @() }) } 8
        }
        $position = (Invoke-RoomRpc $guestRun.Data 'scene.query' @{ limit = 1 }).data
        $report.positions = @{ hostX = $hostPosition.x; guestStartX = $guestPosition.x; guestX = $position.hero.x }
        Assert-True 'Both avatars are separated in Tut_02' ($position.scene -eq 'Tut_02' -and [Math]::Abs($position.hero.x - $hostPosition.x) -ge 2)
        if ($Rescan) { $report.rounds[-1].positions = $report.positions }
    }
}

$completed = $false
try {
    if ($Rescan) {
        foreach ($round in 1..3) {
            $report.rounds += @{ number = $round; joined = @{}; restored = @{} }
            if ($round -gt 1) { Assert-RestartConfig $round }
            . $launchSkinRound
            Test-RescanRound $round
            if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
            Close-SkinRound
        }
        $completed = $true
        return
    }
    if ($Lifecycle) { $report.rounds += @{ number = 1; joined = @{}; restored = @{} } }
    . $launchSkinRound
    if ($Lifecycle) {
        Test-SkinLifecycle
        if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
        $completed = $true
        return
    }
    if ($VisibilityTheme -or $Variants) {
        if ($VisibilityTheme) { Test-VisibilityTheme } else { Test-SkinVariants }
        if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
        $completed = $true
        return
    }

    if ($PreviewReceipts) {
        Test-PeerReceipts
        Test-SkinBrowsing
        if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
        $completed = $true
        return
    }

    if ($DefaultPeer) {
        Send-Chat $GuestProfile '/scopacity 100'
        Assert-DefaultPeer 'joinWhileSkinned' $fresh.container
        Send-Chat $HostProfile '/scskinprobe default'
        Assert-DefaultPeer 'resetWhileTogether' $fresh.container -HostDefault
        Send-Chat $HostProfile '/scskinprobe select WP'
        Assert-DefaultPeer 'switchWhileTogether' $fresh.container
        Send-Chat $HostProfile '/scskinprobe default'
        Send-Chat $HostProfile '/scskin fulltheme off'
        $null = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
        if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
        $completed = $true
        return
    }

    # Ensure clean default baseline on both peers
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 500

    if ($BudgetPressure) {
        # Pin the remote body first. The 576 MiB host can keep both bodies
        # resident but cannot also fit the fourth 4K decode's transient copy.
        Write-Host '=== Budget pressure: release remote, recover local without re-selection ==='
        $baseline = Wait-SkinTexture $HostProfile 'remoteTex' '^(?!scskin:).+'
        if ([long]$baseline.textureLimitBytes -ne 576MB) { throw 'Pressure test requires 576 MiB on the isolated host.' }
        Send-Chat $GuestProfile "/scskinprobe select $guestSkin"
        $null = Wait-SkinTexture $GuestProfile 'localTex' $guestPattern
        $peer = Wait-SkinTexture $HostProfile 'remoteTex' $guestPattern
        Mark-LogOffset $HostProfile
        $startLine = $logOffsets[$HostProfile]
        Send-Chat $HostProfile '/scskinprobe select PureVessle'
        $null = Wait-LogLine $HostProfile '\[skins\] budget\.deferred fp=dc45e6458c052020 key=Knight:3\b'
        $blocked = Wait-SkinTexture $HostProfile 'localTex' '^scskin:dc45e6458c052020:'
        $before = Get-SkinFrames $HostProfile
        Assert-True 'Fourth atlas is deferred while the guest is visible' (
            $blocked.remoteTex -ceq $peer.remoteTex -and [int]$blocked.atlasDeferred -gt 0 -and $blocked.budgetSkips -eq '0' -and
            @($before | Where-Object { $_.clip -ceq 'Airborne' -and $_.texture -ceq 'atlas3' }).Count -eq 1
        )
        Mark-LogOffset $HostProfile
        Send-Chat $GuestProfile '/scskinprobe default'
        $guestDefault = Wait-SkinTexture $GuestProfile 'localTex' '^(?!scskin:).+'
        Assert-TextureBudget $GuestProfile $guestDefault $false
        $null = Wait-LogLine $HostProfile '\[skins\] budget\.recovered fp=dc45e6458c052020 key=Knight:3\b'
        $recovered = Wait-SkinTexture $HostProfile 'remoteTex' '^(?!scskin:).+'
        $after = Get-SkinFrames $HostProfile
        Assert-TextureBudget $HostProfile $recovered $true
        Assert-BodyFrames $HostProfile $after 'dc45e6458c052020'
        $actions = @(Get-Content -LiteralPath $hostRun.Data.liveBepInExLog -Encoding UTF8 | Select-Object -Skip $startLine)
        Assert-True 'One host selection recovers Airborne without a decode error' (
            @($actions -match '\[skins\] probe\.select ').Count -eq 1 -and @($actions -match '\[skins\] decode\.failed ').Count -eq 0 -and
            @($after | Where-Object { $_.clip -ceq 'Airborne' -and $_.texture -ceq 'scskin:dc45e6458c052020:Knight:atlas3' }).Count -eq 1
        )
        Send-Chat $HostProfile '/scskinprobe default'
        $reset = Wait-SkinTexture $HostProfile 'localTex' '^(?!scskin:).+'
        Assert-TextureBudget $HostProfile $reset $false
        $report.cases.budgetRecovery = [ordered]@{
            passed = $report.failures.Count -eq 0; blocked = $blocked; recovered = $recovered; before = $before; after = $after; guestDefault = $guestDefault
        }
        if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
        $completed = $true
        return
    }

    # --- Case 1: Discovery across all 4 real samples + Mod Config Embedded Skin Manager UI ---
    Write-Host "`n=== Case 1: Real Sample Discovery & Embedded Skin Manager UI (ShowTeammateSkins Default ON) ==="
    $h0 = Wait-SkinTexture $HostProfile 'remoteTex' '^(?!scskin:).+'
    $g0 = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True "Host discovered 3 real samples (Vampire ZH, $guestSkin, PureVessel)" ($h0['packs'] -eq '3')
    Assert-True "Guest discovered 2 real samples (Vampire EN, $guestSkin)" ($g0['packs'] -eq '2')
    Assert-True 'ShowTeammateSkins defaults to True on both clients' ($h0['showTeammates'] -eq 'True' -and $g0['showTeammates'] -eq 'True')
    foreach ($status in @($h0, $g0)) {
        Assert-True 'Native body and core-only mode before sampling' ($status.localTex -match '^(?!scskin:).+' -and $status.activeFp -eq 'none' -and $status.fullTheme -eq 'False')
    }

    $skinScreen = 'SilkConnectSkinsMenuScreen'
    foreach ($attempt in 1..2) {
        $null = Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'skins-open' } 20
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $state = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
            if ($state.error) { throw $state.error }
            if ($skinScreen -in $state.screens.name -and !$state.fading -and $state.cursorVisible) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        Assert-True "Live gameplay skin menu takes mouse input (open $attempt)" ($state.gameState -eq 'PLAYING' -and $skinScreen -in $state.screens.name -and !$state.fading -and $state.cursorVisible)
        $screen = @($state.screens | Where-Object name -eq $skinScreen)
        $choice = @($screen[0].options | Where-Object name -eq 'LocalSkinChoice')
        $report.selectors += $screen[0].options
        Write-Host "  [UI] $($choice | ConvertTo-Json -Depth 5 -Compress)"
        Assert-True 'Exactly one selector with native and both installed skins' (
            $screen.Count -eq 1 -and $choice.Count -eq 1 -and $choice[0].values.Count -eq 3 -and
            $choice[0].valueText.TrimEnd("`r", "`n") -ceq $choice[0].values[0] -and
            @($choice[0].values -match 'Vampire').Count -eq 1 -and @($choice[0].values -match $guestSkin).Count -eq 1
        )
        if ($attempt -eq 1) {
            Mark-LogOffset $GuestProfile
            $scanClick = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'click:RescanSkins' } 20).data
            if ($scanClick.error) { throw $scanClick.error }
            $null = Wait-LogLine $GuestProfile '\[skins\] scan\.done roots=\d+ packs=2\b'
        }
        $closed = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'click:BackButton' } 20).data
        if ($closed.error) { throw $closed.error }
        Assert-True "Mouse Back deactivates the skin screen immediately (close $attempt)" (!$closed.settingsOpen -and $skinScreen -notin $closed.screens.name)
    }
    Start-Sleep -Milliseconds 300
    $state = (Invoke-RoomRpc $guestRun.Data 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
    Assert-True 'Gameplay takes back the cursor with no leftover skin panel' (!$state.cursorVisible -and $skinScreen -notin $state.screens.name)

    $report.cases.discoveryAndUi = [ordered]@{
        passed = $report.failures.Count -eq 0
        hostPacks = $h0['packs']
        guestPacks = $g0['packs']
        showTeammatesDefault = $g0['showTeammates']
    }

    # --- Case 2: Independent Multi-Skin + Cross-Language Fingerprint Matching ---
    $priorFailures = $report.failures.Count
    Write-Host "`n=== Case 2: Host=05.吸血鬼 vs Guest=$guestSkin + Cross-Language Fingerprint Match ==="
    $nativeFrames = Get-SkinFrames $GuestProfile
    $hostNative = Get-SkinFrames $HostProfile
    Measure-SkinFrames 'native'
    Mark-LogOffset $HostProfile
    Mark-LogOffset $GuestProfile
    Measure-SkinFrames 'switch' {
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $hostRun.Data; Method = 'legacy'; Params = @{ target = '@room-chat'; argument = '/scskinprobe select 05.吸血鬼' } },
            @{ RunData = $guestRun.Data; Method = 'legacy'; Params = @{ target = '@room-chat'; argument = "/scskinprobe select $guestSkin" } }
        )
    }
    $hSel = Wait-LogLine $HostProfile '\[skins\] probe\.select '
    Assert-True 'Host selected 05.吸血鬼 (fp=b0fdb8db9576beb3)' ($hSel -match 'ok=True' -and $hSel -match 'fp=b0fdb8db9576beb3')

    $gSel = Wait-LogLine $GuestProfile '\[skins\] probe\.select '
    Assert-True "Guest selected $guestSkin (fp=$guestFp)" ($gSel -match 'ok=True' -and $gSel -match "fp=$guestFp")
    Assert-LoadSampled $HostProfile switch local 'b0fdb8db9576beb3'
    Assert-LoadSampled $HostProfile switch remote $guestFp
    Assert-LoadSampled $GuestProfile switch local $guestFp
    Assert-LoadSampled $GuestProfile switch remote 'b0fdb8db9576beb3'
    $hAfter = Wait-SkinTexture $HostProfile 'remoteTex' $guestPattern
    Assert-True 'Host sees its own Vampire and the guest skin independently' ($hAfter.localTex -match '^scskin:b0fdb8db9576beb3:' -and $hAfter.activeFp -eq 'b0fdb8db9576beb3')

    $gAfterRemote = Wait-SkinTexture $GuestProfile 'remoteTex' '^scskin:b0fdb8db9576beb3:'
    Assert-True 'Guest remote Host Hornet matched 05.吸血鬼 -> Vampire Hornet Skin 1.1 by fingerprint' (
        $gAfterRemote['remoteTex'] -match '^scskin:b0fdb8db9576beb3:' -and
        $gAfterRemote['localTex'] -match $guestPattern -and $gAfterRemote.activeFp -eq $guestFp -and
        $gAfterRemote['peer'] -match '05\.吸血鬼:b0fdb8db9576beb3[0-9a-f]{16}->Vampire Hornet Skin 1\.1'
    )
    Measure-SkinFrames 'steady'
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        $before = if ($profile -eq $HostProfile) { $hAfter } else { $gAfterRemote }
        $after = Query-SkinStatus $profile
        $report.frames.steady[$profile].textures = $after
        Assert-TextureBudget $profile $after $true
        $report.frames.steady[$profile].materials = Get-SkinFrames $profile
        Assert-BodyFrames $profile $report.frames.steady[$profile].materials $after.activeFp
        $shot = Invoke-RoomRpc $runs[$profile].Data 'legacy' @{ target = '@screenshot' } 20
        if ($shot.reply -notmatch 'path="([^"]+)"') { throw "Missing screenshot on $profile" }
        Copy-Item -LiteralPath $Matches[1] -Destination (Join-Path $artifact "steady-$profile.png")
        foreach ($field in 'localTex','remoteTex','activeFp','atlasPinnedBytes','atlasIdleBytes','cache','loading') {
            if ($before[$field] -cne $after[$field]) { throw "$profile changed $field during steady sampling" }
        }
    }
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe select MissingSkin999'
    $null = Wait-LogLine $GuestProfile "\[skins\] probe\.select .*ok=False .*fp=$guestFp"
    $unchanged = Query-SkinStatus $GuestProfile
    Assert-True 'Missing selection leaves both bound textures intact' ($unchanged.localTex -ceq $gAfterRemote.localTex -and $unchanged.remoteTex -ceq $gAfterRemote.remoteTex -and $unchanged.loading -eq 'False')

    $report.cases.multiSkinAndFingerprint = [ordered]@{
        passed = $report.failures.Count -eq $priorFailures
        hostLocalTex = $hAfter['localTex']
        hostRemoteTex = $hAfter['remoteTex']
        guestLocalTex = $gAfterRemote['localTex']
        guestRemoteTex = $gAfterRemote['remoteTex']
        guestPeerMatch = $gAfterRemote['peer']
    }

    # --- Case 2.5: ShowTeammateSkins OFF -> Native Hornet, ON -> Restores Vampire ---
    $priorFailures = $report.failures.Count
    Write-Host "`n=== Case 2.5: ShowTeammateSkins Toggle (OFF Reverts Remote, ON Restores) ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe teammates off'
    $null = Wait-LogLine $GuestProfile '\[skins\] probe\.teammates show=False'
    $gHidden = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True 'Turning ShowTeammateSkins OFF restores only the original remote texture' (
        $gHidden['showTeammates'] -eq 'False' -and
        $gHidden.localTex -ceq $gAfterRemote.localTex -and $gHidden.remoteTex -ceq $g0.remoteTex
    )

    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scskinprobe teammates on'
    $null = Wait-LogLine $GuestProfile '\[skins\] probe\.teammates show=True'
    $gShown = Wait-SkinTexture $GuestProfile 'remoteTex' '^scskin:b0fdb8db9576beb3:'
    Assert-True 'Turning ShowTeammateSkins back ON restores both independent skins' (
        $gShown['showTeammates'] -eq 'True' -and
        $gShown.remoteTex -ceq $gAfterRemote.remoteTex -and $gShown.localTex -ceq $gAfterRemote.localTex
    )

    $report.cases.teammateVisibilityToggle = [ordered]@{
        passed = $report.failures.Count -eq $priorFailures
        remoteTexWhenOff = $gHidden['remoteTex']
        remoteTexWhenOn = $gShown['remoteTex']
    }

    # --- Case 3: Teammate Opacity Compatibility With Custom Skins ---
    $priorFailures = $report.failures.Count
    Write-Host "`n=== Case 3: Teammate Opacity 50% While Wearing Independent Skins ==="
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scopacity 50'
    $null = Wait-LogLine $GuestProfile '\[visuals\] opacity\.set value=0\.5 '
    Start-Sleep -Milliseconds 400
    Mark-LogOffset $GuestProfile
    Send-Chat $GuestProfile '/scvisualprobe status'
    $vStat = Wait-LogLine $GuestProfile '\[visuals\] probe\.status '
    $gCheck = Query-SkinStatus $GuestProfile
    Assert-True 'Remote Hornet is 50% translucent while retaining Vampire skin' (
        $vStat -match 'remoteAlpha=0\.5' -and $gCheck['remoteTex'] -match '^scskin:b0fdb8db9576beb3:'
    )
    Send-Chat $GuestProfile '/scopacity 100'
    Start-Sleep -Milliseconds 250

    $report.cases.opacityCompatibility = [ordered]@{
        passed = $report.failures.Count -eq $priorFailures
        remoteTexWithOpacity50 = $gCheck['remoteTex']
    }

    # --- Case 4: Graceful Fallback For Uninstalled Remote Skin (Pure Vessel) ---
    $priorFailures = $report.failures.Count
    Write-Host "`n=== Case 4: Host Switches to Fiendlords PureVessle (Not Installed on Guest) ==="
    Mark-LogOffset $HostProfile
    $swapOffset = $logOffsets[$HostProfile]
    Measure-SkinFrames 'swap' { Send-Chat $HostProfile '/scskinprobe select PureVessle' }
    Assert-LoadSampled $HostProfile swap local 'dc45e6458c052020'
    $hPureSel = Wait-LogLine $HostProfile '\[skins\] probe\.select '
    Assert-True 'Host selected Fiendlords PureVessle (fp=dc45e6458c052020)' ($hPureSel -match 'ok=True' -and $hPureSel -match 'fp=dc45e6458c052020')

    $hPure = Wait-SkinTexture $HostProfile 'localTex' '^scskin:dc45e6458c052020:'
    Assert-True 'Host hot-swapped to Pure Vessel without changing the guest' ($hPure.remoteTex -ceq $hAfter.remoteTex)

    $gFallback = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True 'Guest reverted only the uninstalled remote skin to native' (
        $gFallback['peer'] -match 'Fiendlords PureVessle:dc45e6458c052020[0-9a-f]{16}->Default' -and
        $gFallback.localTex -ceq $gAfterRemote.localTex -and $gFallback.remoteTex -ceq $g0.remoteTex
    )

    # The previous loader skipped the fourth 4K atlas until a manual re-selection.
    # Verify the very first application before another command can repair it.
    $declines = @(Select-String -LiteralPath $hostRun.Data.liveBepInExLog -Pattern '\[skins\] budget\.skipped ' |
        Where-Object LineNumber -gt $swapOffset)
    $pureFrames = Get-SkinFrames $HostProfile
    Assert-TextureBudget $HostProfile $hPure $true
    Assert-BodyFrames $HostProfile $pureFrames 'dc45e6458c052020'
    Assert-True 'No dropped atlas during swap, including the airborne animation' (
        $declines.Count -eq 0 -and @($pureFrames | Where-Object {
            $_.clip -ceq 'Airborne' -and $_.texture -ceq 'scskin:dc45e6458c052020:Knight:atlas3'
        }).Count -eq 1
    )

    $report.cases.uninstalledFallback = [ordered]@{
        passed = $report.failures.Count -eq $priorFailures
        hostLocalTex = $hPure['localTex']
        guestLocalTex = $gFallback['localTex']
        guestRemoteTex = $gFallback['remoteTex']
        guestPeer = $gFallback['peer']
        hostBudgetDeclines = @($declines | ForEach-Object Line)
        hostSwapFrames = $pureFrames
        hostCounters = $hPure
    }

    $priorFailures = $report.failures.Count
    $skinnedFrames = Get-SkinFrames $GuestProfile
    Assert-BodyFrames $GuestProfile $skinnedFrames $guestFp

    # --- Case 5: Reversible Hot Reset to Native Default (Zero Restart) ---
    Write-Host "`n=== Case 5: Reversible Reset to Native Default Without Restart ==="
    Send-Chat $HostProfile '/scskinprobe default'
    Send-Chat $GuestProfile '/scskinprobe default'
    $hDef = Wait-SkinTexture $HostProfile 'remoteTex' '^(?!scskin:).+'
    $gDef = Wait-SkinTexture $GuestProfile 'remoteTex' '^(?!scskin:).+'
    Assert-True 'Host restored both original textures' ($hDef.localTex -ceq $h0.localTex -and $hDef.remoteTex -ceq $h0.remoteTex -and $hDef.activeFp -eq 'none')
    Assert-True 'Guest restored both original textures' ($gDef.localTex -ceq $g0.localTex -and $gDef.remoteTex -ceq $g0.remoteTex -and $gDef.activeFp -eq 'none')
    Assert-TextureBudget $HostProfile $hDef $false
    Assert-TextureBudget $GuestProfile $gDef $false
    $restoredFrames = Get-SkinFrames $GuestProfile
    $hostRestored = Get-SkinFrames $HostProfile
    Assert-True 'Reset restores every sampled clip, material and texture to the native baseline on both clients' (
        $restoredFrames.Count -eq $skinnedFrames.Count -and
        @(($restoredFrames + $hostRestored) | Where-Object { !$_.texture -or $_.texture -match '^scskin:' }).Count -eq 0 -and
        ($restoredFrames | ConvertTo-Json -Compress) -ceq ($nativeFrames | ConvertTo-Json -Compress) -and
        ($hostRestored | ConvertTo-Json -Compress) -ceq ($hostNative | ConvertTo-Json -Compress)
    )

    $report.cases.reversibleReset = [ordered]@{
        passed = $report.failures.Count -eq $priorFailures
        hostRestoredTex = $hDef['localTex']
        guestRestoredTex = $gDef['localTex']
        hostCounters = $hDef
        guestCounters = $gDef
        guestNativeFrames = $nativeFrames
        guestSkinnedFrames = $skinnedFrames
        guestRestoredFrames = $restoredFrames
        hostNativeFrames = $hostNative
        hostRestoredFrames = $hostRestored
    }

    # Interrupt a cold load while a request is outstanding. A later completion must not rebind the old pack.
    $priorFailures = $report.failures.Count
    Send-Chat $HostProfile '/scskinprobe select PureVessle'
    $inFlight = Query-SkinStatus $HostProfile
    Send-Chat $HostProfile '/scskinprobe default'
    Assert-True 'Interrupted a pending host texture request' ($inFlight.loading -eq 'True' -and $inFlight.atlasLoading -eq 'True')
    $null = Wait-SkinTexture $HostProfile 'localTex' '^(?!scskin:).+'
    Start-Sleep -Milliseconds 600
    $cancelled = Query-SkinStatus $HostProfile
    Assert-TextureBudget $HostProfile $cancelled $false
    Assert-True 'No late material change after reset during decoding' (
        $cancelled.activeFp -eq 'none' -and $cancelled.loading -eq 'False' -and
        ((Get-SkinFrames $HostProfile) | ConvertTo-Json -Compress) -ceq ($hostNative | ConvertTo-Json -Compress)
    )
    $report.cases.interruptedLoad = @{ passed = $report.failures.Count -eq $priorFailures; before = $inFlight; after = $cancelled }

    # Relative steady-state guardrails for the same scene, frame cap and client. Report transition spikes separately.
    foreach ($profile in @($HostProfile, $GuestProfile)) {
        Assert-True "$profile no atlas decode failures" (!(Select-String -LiteralPath $runs[$profile].Data.liveBepInExLog -Pattern '\[skins\] decode\.failed ' -Quiet))
        $baseline = $report.frames.native[$profile]
        $steady = $report.frames.steady[$profile]
        Assert-True "$profile steady FPS >= 85% of native and p95 <= max(25 ms, 1.5x native)" (
            $baseline.targetFps -eq 60 -and $steady.targetFps -eq 60 -and $baseline.fps -ge 20 -and
            $steady.fps -ge 0.85 * $baseline.fps -and $steady.p95Ms -le [Math]::Max(25.0, 1.5 * $baseline.p95Ms)
        )
        if ($MaxSwitchFrameMs) {
            foreach ($label in 'switch','swap') {
                Assert-True "$profile longest $label frame <= $MaxSwitchFrameMs ms" ($report.frames[$label][$profile].maxMs -le $MaxSwitchFrameMs)
            }
        }
    }
    if ($report.failures.Count) { throw "Skin checks failed: $($report.failures -join '; ')" }
    $completed = $true
} catch {
    $report.error = $_.Exception.Message
    throw
} finally {
    try {
        if ($started.Count) { Close-SkinRound }
        if ($completed) { $report.status = 'passed' }
    } catch {
        $report.cleanupError = $_.Exception.Message
        throw
    } finally {
        $report.finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
        $reportPath = Join-Path $artifact 'report.json'
        $report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $reportPath -Encoding UTF8
        Write-Host "Skins test report written to: $reportPath"
    }
}
if ($report.status -ne 'passed') { exit 1 }
Write-Host 'Skin manager gameplay and performance checks passed.'
