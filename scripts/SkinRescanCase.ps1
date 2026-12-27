# Dot-sourced by Test-Skins.ps1 -Rescan. Both scan roots are private copies
# inside this report. The launcher owns process lifetime and save restoration.
$currentId = "Current#${wpFp}${wpFp}"
$updatedId = "Current#${guestFp}${guestFp}"
$movedId = "Moved#${guestFp}${guestFp}"
$hiddenId = "Hidden#${guestFp}${guestFp}"
$copyId = "Copy#${guestFp}${guestFp}"
$spareId = "Spare#${wpFp}${wpFp}"
$localId = "Local#${wpFp}${wpFp}"
$installedId = "Installed#${guestFp}${guestFp}"
$incompleteText = '扫描未完成|Scan incomplete|スキャンが完了しません'
$updatedText = '已验证并更新|verified and updated|確認して更新'
$removedText = '当前皮肤已移除|Current skin removed|スキンが削除'

function Read-SelectedSkin([string]$profile) {
    $path = Join-Path $repo "artifacts/profiles/$profile/BepInEx/config/org.silkconnect.skins.cfg"
    $lines = @(Select-String -LiteralPath $path -Encoding UTF8 -Pattern '^SelectedSkin\s*=\s*(.*)$')
    if ($lines.Count -ne 1) { throw "Expected one SelectedSkin in $path" }
    return $lines[0].Matches[0].Groups[1].Value.Trim()
}

function Assert-RestartConfig([int]$round) {
    foreach ($profile in $HostProfile,$GuestProfile) {
        $expected = if ($round -eq 3) { '' } elseif ($profile -eq $HostProfile) { $hiddenId } else { $localId }
        $prior = $report.rounds[-2].restored[$profile]
        $disk = Read-SelectedSkin $profile
        Assert-True "$profile round $round starts from the previous exit's actual config" (
            $prior.selected -ceq $expected -and $disk -ceq $expected -and
            (Get-FileHash -LiteralPath $prior.dest).Hash -ceq $prior.sha256)
    }
    # Leave the selected ID untouched. Only Guest's installed sample is damaged.
    if ($round -eq 2) { [IO.File]::WriteAllBytes((Join-Path $guestPack 'Knight/atlas1.png'), [byte[]](1,2,3)) }
}

function Invoke-RescanButton([string]$profile, [string]$stage, [string]$notice, [switch]$Preview, [switch]$Cancel) {
    $null = Open-SkinMenu $profile
    if ($Preview) {
        $null = Invoke-SkinMenu $profile 'select:LocalSkinChoice'
        $null = Invoke-SkinMenu $profile 'move:Right'
        $previewState = Invoke-SkinMenu $profile 'skin-selection'
        Assert-True 'Default preview pending while WP is still committed' ($previewState.pending -and !$previewState.active -and $previewState.committed -ceq $currentId)
    }
    Mark-LogOffset $profile
    $before = Read-SelectedSkin $profile
    $null = Invoke-SkinMenu $profile 'click:RescanSkins'
    $state = Invoke-SkinMenu $profile 'skin-selection'
    $report.cases["$stage-click"] = $state
    if ($state.loading) {
        Assert-True "$stage keeps the prior commit during decoding" ($state.saved -ceq $before -and (Read-SelectedSkin $profile) -ceq $before -and !$state.pending)
    }
    if ($Cancel) {
        Assert-True 'Replacement is in flight before choosing default' ($state.loading -and $state.committed -ceq $currentId)
        Send-Chat $profile '/scskinprobe default'
        Start-Sleep -Milliseconds 900
    } else {
        $outcome = if ($notice -eq $incompleteText) { 'incomplete' } else { 'done' }
        $report.cases["$stage-scan"] = Wait-LogLine $profile "\[skins\] scan\.$outcome "
    }
    Start-Sleep -Milliseconds 450
    $screen = (Invoke-SkinMenu $profile 'status').screens | Where-Object name -eq 'SilkConnectSkinsMenuScreen'
    $message = $screen.labels | Where-Object name -eq 'SkinNotice'
    $detail = $screen.labels | Where-Object name -eq 'LocalSkinDetail'
    $report.cases["$stage-notice"] = $message.text
    if ($notice) {
        Assert-True "$stage visible notice replaces the detail line ($($message.text))" (
            $message.enabled -and $message.canvasAlpha -gt 0 -and $message.text -match $notice -and $detail -and !$detail.enabled)
    }
    Save-SkinShot $profile "scan-$stage"
    $null = Invoke-SkinMenu $profile 'click:BackButton'
}

function Assert-RescanSide([string]$stage, [string]$profile, [string]$wearing, [string[]]$catalog,
    [string]$advertised, [string]$receipt, [string]$expectedSaved, [string]$notice) {
    $fp = if ($wearing) { $wearing.Split('#')[1].Substring(0,16) } else { 'none' }
    $wire = if ($advertised) { $advertised.Split('#')[1] } else { '' }
    $matchId = if ($wire) { $catalog | Where-Object { $_.EndsWith("#$wire") } | Select-Object -First 1 }
    $remoteFp = if ($matchId) { $wire.Substring(0,16) } else { 'none' }
    $view = if (!$wire) { 'Default' } elseif ($matchId) { 'Matched' } else { 'Missing' }
    $key = "$stage-$profile"
    $null = Assert-SkinView $stage $profile $fp $remoteFp $view $receipt
    $state = Invoke-SkinMenu $profile 'skin-selection'
    $disk = Read-SelectedSkin $profile
    $report.cases[$key].selection = $state
    $report.cases[$key].disk = $disk
    Assert-True "$key catalog, active, commit, in-memory setting and on-disk ID" (
        ($state.catalog -join ',') -ceq ($catalog -join ',') -and $state.active -ceq $wearing -and !$state.loading -and !$state.pending -and
        $state.committed -ceq $wearing -and $state.saved -ceq $expectedSaved -and $disk -ceq $expectedSaved)
    Assert-True "$key peer name, full fingerprint and matched ID" ($state.name -ceq $advertised.Split('#')[0] -and
        $state.fingerprint -ceq $wire -and $state.matched -ceq "$matchId")
    $screen = Open-SkinMenu $profile
    $choice = $screen.options | Where-Object name -eq 'LocalSkinChoice'
    $message = ($screen.labels | Where-Object name -eq 'SkinNotice').text
    $incoming = ($screen.labels | Where-Object name -eq 'TeammateSkinsHelp').text
    $outgoing = ($screen.labels | Where-Object name -eq 'ShareMySkinHelp').text
    $report.selectors += @{ key = $key; choice = $choice; notice = $message; incoming = $incoming; outgoing = $outgoing }
    $index = [array]::IndexOf($catalog, $wearing) + 1
    $labelsOk = $choice.values.Count -eq $catalog.Count + 1
    for ($i = 0; $i -lt $catalog.Count; $i++) {
        $labelsOk = $labelsOk -and $choice.values[$i+1].StartsWith($catalog[$i].Split('#')[0] + ' (')
    }
    $patterns = @{ Default = '原版外观|Default Appearance|標準の外観'; Matched = '已显示|Showing|表示中'; Missing = '缺少|Missing|ありません' }
    Assert-True "$key reopened native selector and both status lines" ($labelsOk -and
        $choice.valueText.Trim() -ceq $choice.values[$index] -and $message -match $notice -and
        $incoming -match $patterns[$view] -and $outgoing -match $patterns[$receipt])
    Start-Sleep -Milliseconds 400
    Save-SkinShot $profile "menu-$stage"
    $closed = Invoke-SkinMenu $profile 'click:BackButton'
    if ('SilkConnectSkinsMenuScreen' -in $closed.screens.name) { throw "Failed to close $key" }
}

function Assert-RescanPair([string]$stage, [string]$wearing, [string[]]$hostCatalog, [string[]]$guestCatalog,
    [string]$guestWearing = '', [string]$hostNotice = '', [string]$guestNotice = '', [switch]$Private, [switch]$ColdFailure) {
    $published = if ($Private) { '' } else { $wearing }
    $receipt = if (!$published) { 'Default' } elseif ($published -eq $updatedId -and $installedId -notin $guestCatalog) { 'Missing' } else { 'Matched' }
    $guestReceipt = if ($guestWearing) { 'Matched' } else { 'Default' }
    $guestSaved = if ($ColdFailure) { $localId } else { $guestWearing }
    Assert-RescanSide $stage $HostProfile $wearing $hostCatalog $guestWearing $receipt $wearing $hostNotice
    Assert-RescanSide $stage $GuestProfile $guestWearing $guestCatalog $published $guestReceipt $guestSaved $guestNotice
}

function Test-RescanRound([int]$round) {
    $installed = @($installedId,$localId)
    $both = @($hiddenId,$spareId)
    $hiddenPath = Join-Path $HostSkinRoots 'Hidden'
    if ($round -eq 3) {
        Assert-RescanPair 'restartDeleted' '' @($spareId) @($installedId)
        foreach ($profile in $HostProfile,$GuestProfile) {
            $sent = @(Select-String -LiteralPath $runs[$profile].Data.liveBepInExLog -Pattern '\[skins\] announce ')
            Assert-True "$profile restart after deletion announces only native" ($sent.Count -gt 0 -and !($sent.Line -notmatch 'pack="" fp= '))
        }
        return
    }
    if ($round -eq 2) {
        Assert-RescanPair 'restart' $hiddenId $both @($installedId) -ColdFailure -guestNotice $incompleteText
        Assert-True 'Restart restored Host without rewriting and kept the failed Guest selection unpublished' (
            $report.cases["restart-$HostProfile"].status.saved -eq '0' -and $report.cases["restart-$GuestProfile"].status.saved -eq '0' -and
            !(Select-String -LiteralPath $guestRun.Data.liveBepInExLog -Pattern '\[skins\] announce pack="[^"]+' -Quiet))
        New-SkinVariant $guestPack @()
        Invoke-RescanButton $GuestProfile 'repaired' ''
        Assert-RescanPair 'repaired' $hiddenId $both $installed $localId
        foreach ($side in 'host','guest') {
            $profile = if ($side -eq 'host') { $HostProfile } else { $GuestProfile }
            $path = if ($side -eq 'host') { $hiddenPath } else { $guestPack }
            $before = Query-SkinStatus $profile
            # Move out of the search root to retain the removed sample as evidence.
            Move-Item -LiteralPath $path -Destination (Join-Path $artifact "deleted-$side")
            Invoke-RescanButton $profile "deleted-$side" $removedText
            if ($side -eq 'host') { Assert-RescanPair 'deleted-host' '' @($spareId) $installed $localId -hostNotice $removedText }
            else { Assert-RescanPair 'deleted-guest' '' @($spareId) @($installedId) -guestNotice $removedText }
            $after = Query-SkinStatus $profile
            Assert-True "$side deletion clears once and withdraws once" ([int]$after.saved -eq [int]$before.saved + 1 -and [int]$after.announces -eq [int]$before.announces + 1)
        }
        return
    }

    foreach ($profile in $HostProfile,$GuestProfile) {
        Send-Chat $profile '/scskinprobe default'
        Send-Chat $profile '/scskinprobe teammates on'
        Send-Chat $profile '/scskinprobe share on'
        Send-Chat $profile '/scskin fulltheme off'
    }
    Send-Chat $HostProfile '/scskinprobe select Current'
    Assert-RescanPair 'selected' $currentId @($currentId) @($localId)
    $baseline = $report.cases["selected-$HostProfile"].status
    $secondary = Join-Path $currentPack 'Knight/atlas3.png'
    $original = [IO.File]::ReadAllBytes($secondary)
    foreach ($stage in 'offline','locked','truncated','badHeader','copying','brokenZip','decode') {
        $lock = $null
        $holding = Join-Path $artifact 'holding'
        try {
            switch ($stage) {
                'offline' { Move-Item -LiteralPath $HostSkinRoots -Destination $holding }
                'locked' { $lock = [IO.File]::Open($secondary, 'Open', 'ReadWrite', 'None') }
                'truncated' { [IO.File]::WriteAllBytes($secondary, $original[0..4095]) }
                'badHeader' { [IO.File]::WriteAllBytes($secondary, [byte[]](0,1,2)) }
                'copying' { Move-Item -LiteralPath $secondary -Destination $holding }
                'brokenZip' { [IO.File]::WriteAllBytes((Join-Path $HostSkinRoots 'New.zip'), [byte[]](80,75,3,4)) }
                'decode' { [IO.File]::WriteAllBytes($secondary, ($original[0..32] + $original[-12..-1])) }
            }
            Invoke-RescanButton $HostProfile $stage $incompleteText -Preview:($stage -eq 'locked')
            if ($stage -eq 'decode') { $report.decoderFailure = Wait-LogLine $HostProfile '\[skins\] decode.failed pack="Current" key=Knight:3' }
            Assert-RescanPair $stage $currentId @($currentId) @($localId) -hostNotice $incompleteText
            $after = $report.cases["$stage-$HostProfile"].status
            Assert-True "$stage no save, announcement or remote reload" ($after.saved -eq $baseline.saved -and $after.announces -eq $baseline.announces -and
                $report.cases["$stage-$GuestProfile"].status.remoteLoads -eq $report.cases["selected-$GuestProfile"].status.remoteLoads)
        } finally {
            if ($lock) { $lock.Dispose() }
            if ($stage -eq 'offline') { Move-Item -LiteralPath $holding -Destination $HostSkinRoots }
            elseif ($stage -eq 'copying') { Move-Item -LiteralPath $holding -Destination $secondary }
            elseif ($stage -eq 'brokenZip') { Move-Item -LiteralPath (Join-Path $HostSkinRoots 'New.zip') -Destination (Join-Path $artifact 'bad-archive.zip') }
            else { [IO.File]::WriteAllBytes($secondary, $original) }
        }
    }
    Invoke-RescanButton $HostProfile 'oldPreview' '' -Preview
    Assert-RescanPair 'oldPreview' $currentId @($currentId) @($localId)
    Invoke-RescanButton $HostProfile 'newChoice' '' -Cancel
    Assert-RescanPair 'newChoice' '' @($currentId) @($localId)
    Send-Chat $HostProfile '/scskinprobe select Current'
    $before = Assert-SkinView 'beforeUpdate' $HostProfile $wpFp none Default Matched
    New-SkinVariant $currentPack @() 'StarrySpider'
    Invoke-RescanButton $HostProfile 'updated' $updatedText
    Assert-RescanPair 'updated' $updatedId @($updatedId) @($localId) -hostNotice $updatedText
    $updated = $report.cases["updated-$HostProfile"].status
    Assert-True 'Update saved and declared exactly once after successful decode' ([int]$updated.saved -eq [int]$before.saved + 1 -and [int]$updated.announces -eq [int]$before.announces + 1)
    New-SkinVariant (Join-Path $GuestSkinRoots 'Installed') @() 'StarrySpider'
    Invoke-RescanButton $GuestProfile 'installed' '已扫描到|Discovered|検出'
    Assert-RescanPair 'installed' $updatedId @($updatedId) $installed
    Assert-True 'Same-room installation resolves once without another declaration' (
        $report.cases["installed-$HostProfile"].status.announces -eq $updated.announces -and
        [int]$report.cases["installed-$GuestProfile"].status.remoteLoads -eq [int]$report.cases["updated-$GuestProfile"].status.remoteLoads + 1)
    $movedPath = Join-Path $HostSkinRoots 'Moved'
    Move-Item -LiteralPath $currentPack -Destination $movedPath
    Invoke-RescanButton $HostProfile 'renamed' $updatedText
    Assert-RescanPair 'renamed' $movedId @($movedId) $installed -hostNotice $updatedText
    Move-Item -LiteralPath $movedPath -Destination $hiddenPath
    $copy = Join-Path $HostSkinRoots 'Copy'
    New-SkinVariant $copy @() 'StarrySpider'
    $ambiguous = '无法确认原皮肤|choose again|特定できません'
    Invoke-RescanButton $HostProfile 'ambiguous' $ambiguous
    Assert-RescanPair 'ambiguous' '' @($copyId,$hiddenId) $installed -hostNotice $ambiguous
    Send-Chat $HostProfile '/scskinprobe select Copy'
    $null = Assert-SkinView 'explicit' $HostProfile $guestFp none Default Matched
    Mark-LogOffset $HostProfile
    $withdrawAt = $logOffsets[$HostProfile]
    Send-Chat $HostProfile '/scskinprobe share off'
    Move-Item -LiteralPath $copy -Destination (Join-Path $artifact 'removed-copy')
    New-SkinVariant (Join-Path $HostSkinRoots 'Spare') @()
    Invoke-RescanButton $HostProfile 'privateMove' $updatedText
    Assert-RescanPair 'privateMove' $hiddenId $both $installed -Private -hostNotice $updatedText
    $sent = @(Get-Content -LiteralPath $hostRun.Data.liveBepInExLog -Encoding UTF8 | Select-Object -Skip $withdrawAt) -match '\[skins\] announce '
    Assert-True 'Private move issues only the empty withdrawal' ($sent.Count -eq 1 -and $sent[0] -match 'pack="" fp= share=False')
    Send-Chat $HostProfile '/scskinprobe share on'
    Send-Chat $GuestProfile '/scskinprobe select Local'
    Assert-RescanPair 'beforeRestart' $hiddenId $both $installed $localId
}
