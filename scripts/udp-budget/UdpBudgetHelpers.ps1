function Start-UdpBudgetRelay([string]$ToolDirectory, [int]$Port, [string]$OutputDirectory,
                             [double]$DelayMs, [double]$JitterMs, [double]$Loss, [int]$Seed, [bool]$SeparateFronts = $false) {
    $python = (Get-Command python.exe).Source
    $script = Join-Path $ToolDirectory 'relay.py'
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $arguments = @('"' + $script + '"', "$Port", '"' + $OutputDirectory + '"',
        '--delay-ms', $DelayMs.ToString($invariant), '--jitter-ms', $JitterMs.ToString($invariant),
        '--loss', $Loss.ToString($invariant), '--seed', "$Seed")
    if ($SeparateFronts) { $arguments += '--separate-fronts' }
    Start-Process -FilePath $python -ArgumentList $arguments -WindowStyle Hidden -PassThru `
        -RedirectStandardError (Join-Path $OutputDirectory 'relay.stderr')
}

function Start-UdpScenarioCapture([string]$OutputDirectory, [int]$Port, [double]$DelayMs,
                                  [double]$JitterMs, [double]$Loss, [int]$Seed) {
    $output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
    $relay = Start-UdpBudgetRelay $PSScriptRoot $Port $output $DelayMs $JitterMs $Loss $Seed $true
    $portsFile = Join-Path $output 'relay-ports.json'
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(6)
        while (!(Test-Path -LiteralPath $portsFile)) {
            if ($relay.HasExited -or [DateTime]::UtcNow -gt $deadline) {
                throw "UDP relay failed to start. See $output"
            }
            Start-Sleep -Milliseconds 50
        }
        $opened = Get-Content -LiteralPath $portsFile -Raw | ConvertFrom-Json
        return [pscustomobject]@{ Process=$relay; Directory=$output; Ports=@([int]$opened.host,[int]$opened.guest); Windows=[ordered]@{} }
    } catch {
        Stop-UdpScenarioCapture ([pscustomobject]@{ Process=$relay; Directory=$output })
        throw
    }
}

function Add-UdpScenarioWindow($Capture, [string]$Name, [string]$StartedUtc) {
    if ($null -eq $Capture) { return }
    $Capture.Windows[$Name] = @($StartedUtc,[DateTime]::UtcNow.ToString('O'))
    $Capture.Windows | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Capture.Directory 'windows.json') -Encoding UTF8
}

function Stop-UdpScenarioCapture($Capture) {
    if ($null -eq $Capture) { return }
    if (!$Capture.Process.HasExited) {
        New-Item -ItemType File -Path (Join-Path $Capture.Directory 'relay.stop') | Out-Null
        if (!$Capture.Process.WaitForExit(4000)) {
            Stop-Process -InputObject $Capture.Process
            throw "UDP relay did not stop cleanly. See $($Capture.Directory)"
        }
    }
    if ($Capture.Process.ExitCode -ne 0) { throw "UDP relay failed. See $($Capture.Directory)" }
}
