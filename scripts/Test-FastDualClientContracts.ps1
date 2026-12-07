<#
.SYNOPSIS
    Offline contract and resilience checks for Test-FastDualClient.ps1.
.DESCRIPTION
    Loads only the production function definitions through the PowerShell AST. It never
    launches Silksong, starts clients, binds a port, or touches a user Steam process.
#>
[CmdletBinding()]
param(
    [string]$FastScript = (Join-Path $PSScriptRoot 'Test-FastDualClient.ps1')
)

$ErrorActionPreference = 'Stop'
$resolved = (Resolve-Path -LiteralPath $FastScript -ErrorAction Stop).Path
$source = Get-Content -LiteralPath $resolved -Raw -Encoding UTF8
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -gt 0) {
    throw "Production script AST parse failed: $($parseErrors | ForEach-Object Message -join '; ')"
}

function Import-ProductionFunction([string]$Name) {
    $definition = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $Name
    }, $true) | Select-Object -First 1
    if (!$definition) { throw "Missing production function '$Name'." }
    $functionText = $definition.Extent.Text -replace '^\s*function\s+', 'function global:'
    Invoke-Expression $functionText
}

function Assert-Contract([string]$Label, $Condition, [string]$Details = '') {
    if (!$Condition) {
        if ($Details) { throw "Contract failed [$Label]: $Details" }
        throw "Contract failed [$Label]."
    }
    Write-Host "PASS $Label"
}

foreach ($name in @(
    'Get-FastRequiredEvidenceNames', 'Get-FastMissingEvidence',
    'Get-FastFailureEvidenceCompleteness', 'Get-FastFailureKind',
    'Test-FastPortBindConflict', 'Get-FastPortAttemptLimit',
    'Complete-FastPortAttempt'
)) {
    Import-ProductionFunction $name
}

Assert-Contract 'AST parse' ($parseErrors.Count -eq 0)
Assert-Contract 'auto-port retry limit' ((Get-FastPortAttemptLimit $true $false 2) -eq 3)
Assert-Contract 'explicit-port retry limit' ((Get-FastPortAttemptLimit $false $false 2) -eq 1)
Assert-Contract 'reuse retry limit' ((Get-FastPortAttemptLimit $true $true 2) -eq 1)
Assert-Contract 'bind conflict matcher positive' (Test-FastPortBindConflict 'UDP bind failed: address already in use' $true $false)
Assert-Contract 'bind conflict matcher Windows positive' (Test-FastPortBindConflict 'Only one usage of each socket address is normally permitted (10048).' $true $false)
Assert-Contract 'bind conflict matcher negative' (!(Test-FastPortBindConflict 'RPC timeout while waiting for room ready' $true $false))
Assert-Contract 'explicit port never retries' (!(Test-FastPortBindConflict 'address already in use' $false $false))
Assert-Contract 'reuse never retries' (!(Test-FastPortBindConflict 'address already in use' $true $true))
Assert-Contract 'evidence failure stays partial' ((Get-FastFailureEvidenceCompleteness 'evidence-capture-failure' $true) -eq 'partial')
Assert-Contract 'captured failure bundle is complete' ((Get-FastFailureEvidenceCompleteness 'membership-timeout-or-mismatch' $true) -eq 'complete')
Assert-Contract 'missing failure bundle is partial' ((Get-FastFailureEvidenceCompleteness 'membership-timeout-or-mismatch' $false) -eq 'partial')

$names = @(Get-FastRequiredEvidenceNames 'contract-a' 'contract-b')
Assert-Contract 'dynamic evidence names' (($names -contains 'contract-a-bepinex.log') -and ($names -contains 'contract-b-screenshot'))
$temp = Join-Path ([IO.Path]::GetTempPath()) ('silkconnect-fast-contract-' + [guid]::NewGuid().ToString('N'))
try {
    [void](New-Item -ItemType Directory -Path $temp -Force)
    $evidence = @{}
    foreach ($name in $names) {
        $file = Join-Path $temp $name
        [IO.File]::WriteAllText($file, 'contract')
        $evidence[$name] = $file
    }
    Assert-Contract 'complete evidence inventory' ((@(Get-FastMissingEvidence $evidence $names)).Count -eq 0)
    Remove-Item -LiteralPath $evidence['contract-b-screenshot'] -Force
    $missing = @(Get-FastMissingEvidence $evidence $names)
    Assert-Contract 'missing evidence inventory' (($missing.Count -eq 1) -and ($missing[0] -eq 'contract-b-screenshot'))
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}

$record = [ordered]@{ status = 'failed'; retryable = $false; error = $null; finishedUtc = $null; durationMs = $null }
$started = [DateTime]::UtcNow.AddMilliseconds(-25)
Complete-FastPortAttempt $record 'failed' $started $true 'address already in use'
Assert-Contract 'port attempt duration' ([double]$record.durationMs -ge 0)
Assert-Contract 'port attempt retryability' ($record.retryable -eq $true)
Assert-Contract 'failure kind classification' ((Get-FastFailureKind 'address already in use' 'initialization') -eq 'port-conflict')
Assert-Contract 'reconnect failure classification' ((Get-FastFailureKind 'timeout' 'reconnect-rejoin') -eq 'reconnect-timeout-or-mismatch')
Assert-Contract 'motion failure classification' ((Get-FastFailureKind 'invalid trace' 'motion-trace-validation') -eq 'motion-invalid-or-timeout')
Assert-Contract 'membership failure classification' ((Get-FastFailureKind 'mismatch' 'membership-present') -eq 'membership-timeout-or-mismatch')
Assert-Contract 'process failure classification' ((Get-FastFailureKind 'process exited' 'initialization') -eq 'process-exited')
Assert-Contract 'rpc failure classification' ((Get-FastFailureKind 'RPC timed out' 'initialization') -eq 'rpc-timeout')
Assert-Contract 'schema v2 and timeline contract' ($source -match '(?m)schemaVersion = 2' -and $source -match "Write-JsonEvidence 'timeline.json'")
Assert-Contract 'short-circuit contract' ($source -match 'if \(!\$retryable -or \$attempt -ge \$maxAttempts\) \{ throw \}')
Assert-Contract 'cleanup wait contract' ($source -match 'Wait-FastClientsStopped')
Assert-Contract 'keep failure cleanup contract' ($source -match '\(!\$KeepClients -or \$failureMessage\)')

Write-Host 'FAST DUAL CLIENT CONTRACTS [PASSED]'
