[CmdletBinding()]
param(
    [string[]]$Path,
    [switch]$SkipWindowsPowerShell
)

$ErrorActionPreference = 'Stop'
$files = if ($Path) { $Path | ForEach-Object { Get-Item -LiteralPath $_ } }
    else { Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File }
$problemCount = 0
foreach ($file in $files) {
    $tokens = $null
    $parseErrors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
    foreach ($problem in $parseErrors) {
        Write-Host ('{0}:{1}:{2} {3}' -f $file.FullName, $problem.Extent.StartLineNumber, $problem.Extent.StartColumnNumber, $problem.Message)
        $problemCount++
    }
}
if ($problemCount) { throw "PowerShell syntax check found $problemCount error(s)." }
"PowerShell syntax OK ($(@($files).Count) scripts)."

if (!$SkipWindowsPowerShell -and $PSVersionTable.PSEdition -eq 'Core') {
    $legacyPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (Test-Path -LiteralPath $legacyPowerShell -PathType Leaf) {
        foreach ($file in @($files)) {
            $legacyOutput = & $legacyPowerShell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath `
                -SkipWindowsPowerShell -Path $file.FullName 2>&1
            $legacyCode = $LASTEXITCODE
            if ($legacyCode -ne 0) {
                $legacyOutput | ForEach-Object { Write-Host $_ }
                throw "Windows PowerShell 5.1 syntax check failed for $($file.FullName)."
            }
        }
        "Windows PowerShell 5.1 syntax OK ($(@($files).Count) scripts)."
    }
}
