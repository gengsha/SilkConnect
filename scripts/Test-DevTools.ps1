[CmdletBinding()]
param(
    [switch]$WithGameAssets,
    [string]$GamePath = $env:SILKSONG_PATH
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$run = Join-Path $PSScriptRoot 'Invoke-DevTool.ps1'
$find = Join-Path $PSScriptRoot 'Find-Source.ps1'
$readJsonLines = Join-Path $PSScriptRoot 'Read-JsonLines.ps1'

function Assert-Throws([scriptblock]$Action, [string]$Expected) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -like $Expected) { return }
        throw
    }
    throw "Expected failure matching '$Expected'."
}

$syntax = Join-Path $PSScriptRoot 'Test-ScriptSyntax.ps1'
& $syntax
$debugWarp = Get-Command (Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1')
foreach ($name in 'SongWalk', 'SongExit') {
    $parameters = ($debugWarp.ParameterSets | Where-Object Name -EQ $name).Parameters
    if (!($parameters | Where-Object { $_.Name -eq 'Slot' -and $_.IsMandatory })) {
        throw "The $name command does not require an isolated save slot."
    }
}
# The host shell lets us assert exit-code handling without relying on particular game data.
$shell = (Get-Process -Id $PID).Path
& $run -Tool $shell -Arguments @('-NoProfile', '-Command', 'exit 7') -SuccessExitCodes (0..7)
if ($LASTEXITCODE -ne 0) { throw 'The accepted native exit code leaked to the caller.' }
Assert-Throws { & $run -Tool $shell -Arguments @('-NoProfile', '-Command', 'exit 8') -SuccessExitCodes (0..7) } '*exited with code 8.*'
Assert-Throws { & $run -Tool 'silkconnect-devtools-missing-executable' } '*was not found on PATH.*'

$root = Join-Path ([IO.Path]::GetTempPath()) ('SilkConnect tools ' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $root 'source dir'
$destination = Join-Path $root 'target dir'
$wanted = Join-Path $source 'wanted.ps1'
$ignored = Join-Path $source 'ignored.txt'
$jsonLines = Join-Path $source 'fixture [test].jsonl'
try {
    [void](New-Item -ItemType Directory -Path $source, $destination)
    [IO.File]::WriteAllText($wanted, 'expected [literal] text')
    [IO.File]::WriteAllText($ignored, 'expected [literal] text')
    $found = @(& $find '[literal]' $source -Glob '*.ps1','*.cs' -Literal)
    if ($found.Count -ne 1 -or !$found[0].EndsWith('wanted.ps1:1:expected [literal] text', [StringComparison]::Ordinal)) {
        throw 'Literal search or glob filtering failed.'
    }
    $none = @(& $find 'absent pattern' $source -Literal)
    if ($none.Count -ne 0 -or $LASTEXITCODE -ne 0) { throw 'A search with no match must return empty success.' }
    Assert-Throws { & $find 'anything' (Join-Path $source '*.ps1') } '*Pass an existing directory as -Path and the file filter as -Glob.*'
    Assert-Throws { & $find 'anything' (Join-Path $root 'missing dir') 2>$null } '*exited with code 2.*'
    Assert-Throws { & $find '(' $source 2>$null } '*exited with code 2.*'
    [IO.File]::WriteAllText($wanted, 'if (')
    Assert-Throws { & $syntax -Path $wanted 6>$null } '*syntax check found*'
    [IO.File]::WriteAllText($wanted, 'expected [literal] text')
    & $run -Tool 'robocopy' -Arguments @($source, $destination, 'wanted.ps1', '/NJH', '/NJS', '/NP', '/NFL', '/NDL') -SuccessExitCodes (0..7)
    if ($LASTEXITCODE -ne 0 -or [IO.File]::ReadAllText((Join-Path $destination 'wanted.ps1')) -cne 'expected [literal] text') {
        throw 'Robocopy did not finish successfully or preserve the fixture.'
    }
    [IO.File]::WriteAllLines($jsonLines, @('[]', '["one"]', '["two",3]', '{"key":"value"}'))
    $records = @(& $readJsonLines $jsonLines)
    if ($records.Count -ne 4 -or $records[0].Count -ne 0 -or $records[1][0] -cne 'one' -or
        $records[2][1] -ne 3 -or $records[3].key -cne 'value') {
        throw 'JSON Lines parsing failed to preserve one record per line.'
    }
    $first = & $readJsonLines $jsonLines | Select-Object -First 1
    if ($first -isnot [array] -or $first.Length -ne 0) { throw 'JSON Lines parsing lost the first empty array.' }
    [IO.File]::WriteAllLines($jsonLines, @('{"ok":true}', 'broken'))
    Assert-Throws { & $readJsonLines $jsonLines } '*at line 2.*'
    if ($WithGameAssets) {
        $pythonArgs = @('-c', 'import json, os, sys; print(json.dumps([os.getcwd(), *sys.argv[1:]]))')
        $specialArguments = @('a"b', '', 'with space', 'C:\space here\', '%WINDIR%', 'a\" b', "with slash\`n")
        $expected = @($source) + $specialArguments
        Push-Location -LiteralPath $source
        try {
            $actual = & $run -Tool python -Arguments ($pythonArgs + $specialArguments) | ConvertFrom-Json
        } finally {
            Pop-Location
        }
        if ((ConvertTo-Json -InputObject @($actual) -Compress) -cne (ConvertTo-Json -InputObject $expected -Compress)) {
            throw 'Native argv or working directory changed across the PowerShell boundary.'
        }
        $stderrArgs = @('-c', 'import sys; print("diagnostic", file=sys.stderr); print("payload")')
        $notice = & $run -Tool python -Arguments $stderrArgs 2>$null 3>$null
        if ($notice -cne 'payload' -or $LASTEXITCODE -ne 0) { throw 'A native diagnostic changed success or polluted stdout.' }
        $earlyConsumerArgs = @('-u', '-c', 'import os, time; print(os.getpid(), flush=True); time.sleep(20)')
        Assert-Throws { & $run -Tool $shell -Arguments @('-NoProfile', '-Command', 'exit 8') } '*exited with code 8.*'
        $childId = & $run -Tool python -Arguments $earlyConsumerArgs | Select-Object -First 1
        if ($LASTEXITCODE -ne 0) { throw 'An earlier tool failure leaked into the stopped pipeline.' }
        if ($childId -notmatch '^[0-9]+$') { throw 'The native pipeline did not return a process ID.' }
        $child = Get-Process -Id ([int]$childId) -ErrorAction SilentlyContinue
        if ($child -and !$child.HasExited) {
            Stop-Process -InputObject $child -ErrorAction SilentlyContinue
            throw 'The native tool kept running after the output pipeline stopped.'
        }
    }
} finally {
    foreach ($entry in @((Join-Path $destination 'wanted.ps1'), $wanted, $ignored, $jsonLines, $destination, $source, $root)) {
        if (Test-Path -LiteralPath $entry) { Remove-Item -LiteralPath $entry }
    }
}
if ($WithGameAssets) {
    $ilArgs = @{ Type = 'BellBench'; Method = @('Open', 'Opened') }
    if ($GamePath) { $ilArgs.GamePath = $GamePath }
    $il = @(& (Join-Path $PSScriptRoot 'Read-GameIL.ps1') @ilArgs)
    foreach ($signature in @('System.Void BellBench::Open()', 'System.Void BellBench::Opened()')) {
        if ($il -cnotcontains $signature) { throw "Missing CIL method $signature." }
    }
    $playMakerArgs = @{ AssemblyName = 'PlayMaker.dll'; Type = 'PlayMakerFixedUpdate'; Method = @('FixedUpdate'); Json = $true }
    if ($GamePath) { $playMakerArgs.GamePath = $GamePath }
    $playMaker = & (Join-Path $PSScriptRoot 'Read-GameIL.ps1') @playMakerArgs | ConvertFrom-Json
    if (!$playMaker.mvid -or $playMaker.types.Count -ne 1 -or $playMaker.types[0].methods[0].il.Count -eq 0) {
        throw 'Read-GameIL selected-assembly CIL probe failed.'
    }
    $fieldArgs = @{ FieldRefs = 'hasSuperJump'; Limit = 15; Json = $true }
    if ($GamePath) { $fieldArgs.GamePath = $GamePath }
    $fieldRefs = & (Join-Path $PSScriptRoot 'Read-GameIL.ps1') @fieldArgs | ConvertFrom-Json
    if ($fieldRefs.count -lt 1) { throw 'Read-GameIL -FieldRefs did not find hasSuperJump references.' }

    $callerArgs = @{ Callers = 'BellBench::Open'; Limit = 15; Json = $true }
    if ($GamePath) { $callerArgs.GamePath = $GamePath }
    $callers = & (Join-Path $PSScriptRoot 'Read-GameIL.ps1') @callerArgs | ConvertFrom-Json
    if ($null -eq $callers.mvid) { throw 'Read-GameIL -Callers -Json missing mvid.' }

    $sceneArgs = @((Join-Path $PSScriptRoot 'silksong_assets.py'), 'Bone_01c', '--object-id', '5110', '--typetree')
    if ($GamePath) { $sceneArgs += @('--game-path', $GamePath) }
    $scene = & $run -Tool python -Arguments $sceneArgs | ConvertFrom-Json
    if ($scene.scene -cne 'Bone_01c' -or !$scene.unityVersion -or $scene.objects.Count -ne 1 -or
        $scene.objects[0].pathId -cne '5110' -or $scene.objects[0].data.fsm.name -cne 'Unlock Behaviour') {
        throw 'The local scene query did not return the native toll FSM.'
    }
    $fsmArgs = @((Join-Path $PSScriptRoot 'silksong_assets.py'), 'Bone_01c', '--find-fsm', 'Unlock Behaviour')
    if ($GamePath) { $fsmArgs += @('--game-path', $GamePath) }
    $fsmHits = & $run -Tool python -Arguments $fsmArgs | ConvertFrom-Json
    if ($fsmHits.count -lt 1 -or !($fsmHits.matches | Where-Object { $_.pathId -eq '5110' })) {
        throw 'silksong_assets.py --find-fsm did not locate the native toll FSM.'
    }
    $flagArgs = @((Join-Path $PSScriptRoot 'silksong_assets.py'), 'Song_04', '--find-flag', 'song_04_battleCompleted')
    if ($GamePath) { $flagArgs += @('--game-path', $GamePath) }
    $flagHits = & $run -Tool python -Arguments $flagArgs | ConvertFrom-Json
    if ($flagHits.count -lt 1) {
        throw 'silksong_assets.py --find-flag did not locate song_04_battleCompleted.'
    }
    $wrongIdArgs = $sceneArgs.Clone()
    $wrongIdArgs[3] = '0'
    Assert-Throws { & $run -Tool python -Arguments $wrongIdArgs 2>$null } '*exited with code 2.*'
    'Local CIL and scene bundle probes passed.'
}
& (Join-Path $PSScriptRoot 'Test-RuleEntry.ps1')
'PowerShell development commands passed.'
# Expected native failures above can leave a stale status for same-process callers.
$global:LASTEXITCODE = 0
