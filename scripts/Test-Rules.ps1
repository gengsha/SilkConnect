[CmdletBinding()]
param(
    [string[]]$Suite = @('All'),
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$Filter,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$Suite = @($Suite | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() })
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$available = @(Get-ChildItem -LiteralPath (Join-Path $repo 'tests') -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName ($_.Name + '.csproj'))
} | Sort-Object Name | Select-Object -ExpandProperty Name)
if (!$available.Count) { throw 'No rule suites discovered.' }
if (!$Suite.Count -or @($Suite | Where-Object { !$_.Trim() }).Count) { throw 'Select at least one rule suite.' }
if ($Suite -contains 'All') {
    if ($Suite.Count -ne 1) { throw 'All cannot be combined with individual rule suites.' }
    $selected = $available
} else {
    foreach ($name in $Suite) { if ($available -notcontains $name) { throw "Unknown rule suite '$name'. Available: $($available -join ', ')." } }
    $selected = @($available | Where-Object { $Suite -contains $_ })
}
if ($Filter -and ($selected.Count -ne 1 -or $selected[0] -ne 'RoomRules')) {
    throw '-Filter is supported only with -Suite RoomRules. Other suites run in full.'
}
if (!$OutputPath) { $OutputPath = Join-Path $repo ('artifacts/rules/' + [guid]::NewGuid().ToString('N') + '/report.json') }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
[void](New-Item -ItemType Directory -Path (Split-Path -Parent $OutputPath) -Force)
$results = [Collections.Generic.List[object]]::new()
foreach ($name in $selected) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lines = [Collections.Generic.List[string]]::new()
    $status = 'passed'; $passed = 0; $failed = 0; $message = $null; $detail = $null
    try {
        $arguments = @('run', '--project', (Join-Path $repo "tests/$name/$name.csproj"), '-c', $Configuration)
        if ($name -eq 'RoomRules') {
            $ssmp = & (Join-Path $PSScriptRoot 'Get-SSMP.ps1')
            $arguments += "-p:SsmpPath=$ssmp"
            $arguments += @('--', '--json')
            if ($Filter) { $arguments += @('--filter', $Filter) }
        }
        & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool dotnet -Arguments $arguments | ForEach-Object { $lines.Add([string]$_) }
        if ($name -eq 'RoomRules') {
            $json = @($lines | Where-Object { $_.TrimStart().StartsWith('{') }) | Select-Object -Last 1
            if (!$json) { throw 'RoomRules returned no JSON result.' }
            $detail = $json | ConvertFrom-Json
            $passed = [int]$detail.passed; $failed = [int]$detail.failed
            if ($detail.status -ne 'passed' -or $failed -gt 0) { throw 'RoomRules reported failed checks.' }
        } else {
            # Fail closed when the executable's known summary is missing or changes.
            $text = $lines -join [Environment]::NewLine
            $escaped = [regex]::Escape($name)
            $pattern = "(?m)^$escaped(?:: (?<checks>\d+) checks passed\.| passed (?<checks>\d+) checks\.| passed: (?<checks>\d+) assertions\.| tests: (?<checks>\d+) passed, (?<failures>\d+) failed\.)\r?$"
            $matches = [regex]::Matches($text, $pattern)
            if ($matches.Count -ne 1) { throw "Missing or ambiguous $name summary." }
            $passed = [int]$matches[0].Groups['checks'].Value
            if ($matches[0].Groups['failures'].Success) { $failed = [int]$matches[0].Groups['failures'].Value }
            if ($failed -gt 0) { throw "$name reported $failed failed checks." }
        }
        if ($passed -le 0) { throw "$name executed zero checks." }
    } catch { $status = 'failed'; $message = $_.Exception.Message }
    $log = Join-Path (Split-Path -Parent $OutputPath) ($name + '.log')
    [IO.File]::WriteAllLines($log, $lines, [Text.UTF8Encoding]::new($false))
    $results.Add([ordered]@{ suite = $name; status = $status; passed = $passed; failed = $failed; error = $message; seconds = [math]::Round($watch.Elapsed.TotalSeconds, 3); log = $log; detail = $detail })
}
$failedSuites = @($results | Where-Object { $_.status -eq 'failed' }).Count
$report = [ordered]@{
    status = $(if ($failedSuites) { 'failed' } else { 'passed' })
    scope = $(if ($selected.Count -eq $available.Count -and !$Filter) { 'all-suites' } else { 'selected-suites' })
    configuration = $Configuration; filter = $Filter
    availableSuites = $available; selectedSuites = @($selected)
    skippedSuites = @($available | Where-Object { $selected -notcontains $_ })
    passed = [int](($results | ForEach-Object { $_.passed } | Measure-Object -Sum).Sum)
    failedSuites = $failedSuites; suites = @($results.ToArray()); report = $OutputPath
}
$json = $report | ConvertTo-Json -Depth 16 -Compress
[IO.File]::WriteAllText($OutputPath, $json, [Text.UTF8Encoding]::new($false))
Write-Output $json
if ($failedSuites) { throw "$failedSuites rule suite(s) failed. See $OutputPath" }
