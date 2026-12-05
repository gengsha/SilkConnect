function Start-UdpBudgetRelay([string]$ToolDirectory, [int]$Port, [string]$OutputDirectory,
                             [double]$DelayMs, [double]$JitterMs, [double]$Loss, [int]$Seed) {
    $python = (Get-Command python.exe).Source
    $script = Join-Path $ToolDirectory 'relay.py'
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $arguments = @('"' + $script + '"', "$Port", '"' + $OutputDirectory + '"',
        '--delay-ms', $DelayMs.ToString($invariant), '--jitter-ms', $JitterMs.ToString($invariant),
        '--loss', $Loss.ToString($invariant), '--seed', "$Seed")
    Start-Process -FilePath $python -ArgumentList $arguments -WindowStyle Hidden -PassThru `
        -RedirectStandardError (Join-Path $OutputDirectory 'relay.stderr')
}
