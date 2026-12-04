[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateNotNullOrEmpty()][string]$Path
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
if ($file.PSIsContainer) { throw "Expected a JSON Lines file at '$Path'." }

$reader = [IO.File]::OpenText($file.FullName)
try {
    $lineNumber = 0
    while ($null -ne ($line = $reader.ReadLine())) {
        $lineNumber++
        try {
            if ([string]::IsNullOrWhiteSpace($line)) { throw 'A JSON Lines record cannot be blank.' }
            # Preserve one output record per line in both PowerShell versions.
            if ($PSVersionTable.PSVersion.Major -ge 6) {
                $record = ConvertFrom-Json -InputObject $line -NoEnumerate
            } else {
                $record = ConvertFrom-Json -InputObject $line
            }
        } catch {
            throw "Invalid JSON Lines record in '$($file.FullName)' at line $lineNumber. $($_.Exception.Message)"
        }
        ,$record
    }
} finally {
    $reader.Dispose()
}
