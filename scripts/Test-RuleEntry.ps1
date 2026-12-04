[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
# Exercise the real orchestration with disposable executable-result fixtures.
# Invoke-DevTool's native exit handling is separately exercised by Test-DevTools.
$probeRoot = Join-Path ([IO.Path]::GetTempPath()) ('SilkConnect-rule-entry-' + [guid]::NewGuid().ToString('N'))
$probeScripts = Join-Path $probeRoot 'scripts'
$suites = @('ProgressRules','RescueRules','RoomRules','ScalingRules','SkinRules','SpectateRules','TargetingRules','UxRules','VisualRules')
$beforeFailure = $env:SILK_RULE_ENTRY_FAILURE
$beforeEmpty = $env:SILK_RULE_ENTRY_EMPTY
function Require([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
function Must-Fail([scriptblock]$Action) { $threw = $false; try { & $Action | Out-Null } catch { $threw = $true }; Require $threw 'Expected rule entry failure was swallowed.' }
try {
    [void](New-Item -ItemType Directory -Path $probeScripts)
    foreach ($file in 'Test-Rules.ps1','SilkDebug.ps1') { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $probeScripts }
    foreach ($suite in $suites) {
        $dir = Join-Path $probeRoot "tests/$suite"
        [void](New-Item -ItemType Directory -Path $dir -Force)
        [IO.File]::WriteAllText((Join-Path $dir "$suite.csproj"), '<Project />')
    }
    foreach ($project in 'SilkConnect','SilkConnect.TestHarness') {
        $dir = Join-Path $probeRoot "src/$project/bin/Release/netstandard2.1"
        [void](New-Item -ItemType Directory -Path $dir -Force)
        [IO.File]::WriteAllBytes((Join-Path $dir "$project.dll"), [byte[]]@(1,2,3))
    }
    foreach ($file in 'Build.ps1','Test-ScriptSyntax.ps1') { [IO.File]::WriteAllText((Join-Path $probeScripts $file), "'fixture check passed'") }
    [IO.File]::WriteAllText((Join-Path $probeScripts 'Get-SSMP.ps1'), "'fixture-ssmp'")
    $stub = @'
param($Tool, [string[]]$Arguments)
$project = $Arguments[[Array]::IndexOf($Arguments, '--project') + 1]
$name = [IO.Path]::GetFileNameWithoutExtension($project)
if ($env:SILK_RULE_ENTRY_FAILURE -eq $name) { throw "Fixture executable failed: $name" }
if ($name -eq 'RoomRules') {
    $checks = if ($env:SILK_RULE_ENTRY_EMPTY) { 0 } else { 2 }
    @{ status='passed'; passed=$checks; failed=0; total=$checks; groups=@() } | ConvertTo-Json -Compress
} elseif ($name -eq 'SpectateRules') { 'SpectateRules tests: 2 passed, 0 failed.' }
elseif ($name -eq 'UxRules') { 'UxRules passed: 2 assertions.' }
elseif ($name -in @('ProgressRules','RescueRules')) { "$($name): 2 checks passed." }
else { "$name passed 2 checks." }
'@
    [IO.File]::WriteAllText((Join-Path $probeScripts 'Invoke-DevTool.ps1'), $stub)
    $entry = Join-Path $probeScripts 'SilkDebug.ps1'
    $all = (& $entry build | ConvertFrom-Json)
    Require ($all.rules.scope -eq 'all-suites' -and $all.rules.selectedSuites.Count -eq 9 -and $all.rules.passed -eq 18) 'Default build omitted a suite.'
    $partial = (& $entry build -RuleSuite 'TargetingRules,RoomRules' | ConvertFrom-Json)
    Require ($partial.rules.scope -eq 'selected-suites' -and $partial.rules.selectedSuites.Count -eq 2 -and $partial.rules.skippedSuites.Count -eq 7) 'Partial suite scope is incorrect.'
    $filtered = (& $entry build -RuleFilter 'WorldCombat' | ConvertFrom-Json)
    Require ($filtered.rules.scope -eq 'selected-suites' -and $filtered.rules.selectedSuites[0] -eq 'RoomRules' -and $filtered.rules.filter -eq 'WorldCombat') 'Legacy filter scope is not explicit.'
    $skip = (& $entry build -NoRules | ConvertFrom-Json)
    Require ($skip.rules.status -eq 'skipped' -and $skip.rules.scope -eq 'none') 'Skipped rules were presented as passed.'
    $env:SILK_RULE_ENTRY_FAILURE = 'RescueRules'
    Must-Fail { & $entry build }
    $env:SILK_RULE_ENTRY_FAILURE = $null
    $env:SILK_RULE_ENTRY_EMPTY = '1'
    Must-Fail { & $entry build -RuleSuite RoomRules }
    $env:SILK_RULE_ENTRY_EMPTY = $null
    Must-Fail { & $entry build -RuleSuite MissingRules }
    Must-Fail { & $entry build -RuleSuite TargetingRules -RuleFilter invalid }
    Must-Fail { & $entry build -NoRules -RuleSuite RoomRules }
    'Rule entry point integration checks passed (default, partial, filter, skipped, executable failure, zero checks, invalid selections).'
} finally {
    $env:SILK_RULE_ENTRY_FAILURE = $beforeFailure
    $env:SILK_RULE_ENTRY_EMPTY = $beforeEmpty
    if (Test-Path -LiteralPath $probeRoot) {
        $resolved = (Resolve-Path -LiteralPath $probeRoot).Path
        $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
        if ([IO.Path]::GetDirectoryName($resolved) -ne $expectedParent -or [IO.Path]::GetFileName($resolved) -notlike 'SilkConnect-rule-entry-*') { throw 'Refusing unexpected rule probe cleanup path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
