[CmdletBinding()]
param([string[]]$Path)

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
