[CmdletBinding()]
param([Parameter(Mandatory)][string]$Config)
$settings = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Config)) | ConvertFrom-Json
$processId = [int]$settings.processId
$paths = @($settings.paths)
$limit = [long]$settings.maxBytes
while (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
    foreach ($file in $paths) {
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            try { $length = (Get-Item -LiteralPath $file -Force).Length } catch { continue }
            if ($length -gt $limit) {
                [IO.File]::WriteAllText([string]$settings.marker, "Stopped PID $processId because log exceeded $([int]($limit / 1MB)) MiB: $file ($length bytes)")
                Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue
                exit 2
            }
        }
    }
    Start-Sleep -Seconds 2
}
exit 0
