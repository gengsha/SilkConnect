[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Tool,
    [string[]]$Arguments = @(),
    [ValidateNotNullOrEmpty()][int[]]$SuccessExitCodes = @(0)
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$application = Get-Command -Name $Tool -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$application) { throw "Required executable '$Tool' was not found on PATH." }

# Clear an inherited status before starting. A downstream consumer can stop the pipeline before WaitForExit.
$global:LASTEXITCODE = 0
if ($application.Extension -eq '.exe') {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $application.Path
    $info.WorkingDirectory = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Console]::OutputEncoding
    $info.StandardErrorEncoding = [Console]::OutputEncoding
    if ($info.PSObject.Properties['ArgumentList']) {
        foreach ($value in $Arguments) { $info.ArgumentList.Add([string]$value) }
    } else {
        # Windows PowerShell 5.1 needs quoting for the standard Windows argv parser.
        $encoded = foreach ($value in $Arguments) {
            $escaped = ([string]$value -replace '(\\*)"', '$1$1\"') -replace '(\\+)\z', '$1$1'
            '"' + $escaped + '"'
        }
        $info.Arguments = $encoded -join ' '
    }

    $process = [System.Diagnostics.Process]::Start($info)
    try {
        # Read stderr concurrently so a full pipe cannot hold up stdout.
        $stderr = $process.StandardError.ReadToEndAsync()
        while ($null -ne ($line = $process.StandardOutput.ReadLine())) { $line }
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        $global:LASTEXITCODE = $exitCode
        $diagnostics = $stderr.GetAwaiter().GetResult()
        if ($diagnostics) {
            if ($exitCode -in $SuccessExitCodes) { Write-Warning -Message $diagnostics.TrimEnd() }
            else { Write-Error -Message $diagnostics.TrimEnd() -ErrorAction Continue }
        }
    } finally {
        try {
            # Select-Object -First and other early consumers can stop this script while the child is live.
            if (!$process.HasExited) {
                try { $process.Kill() }
                catch { if (!$process.HasExited) { throw } }
                if (!$process.WaitForExit(2000)) { throw "$($application.Name) did not exit after the output pipeline stopped." }
            }
        } finally {
            $process.Dispose()
        }
    }
} else {
    # Preserve PowerShell's handling of batch files and other application shims.
    if ($PSVersionTable.PSEdition -eq 'Desktop') { $ErrorActionPreference = 'Continue' }
    $global:LASTEXITCODE = $null
    & $application.Path @Arguments
    $exitCode = $global:LASTEXITCODE
    if ($null -eq $exitCode) { throw "Unable to start $($application.Name)." }
}
if ($exitCode -notin $SuccessExitCodes) { throw "$($application.Name) exited with code $exitCode." }
$global:LASTEXITCODE = 0
