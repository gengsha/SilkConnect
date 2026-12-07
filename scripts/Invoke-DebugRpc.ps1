[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$Profile,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Method,
    [hashtable]$Params = @{},
    [string]$ParamsJson,
    [ValidateRange(2, 125)][int]$Timeout = 30,
    [string]$SaveBinaryPath,
    [switch]$AsObject
)

$ErrorActionPreference = 'Stop'
$profileRoot = Join-Path $PSScriptRoot "..\artifacts\profiles\$Profile"
$run = Get-ChildItem -LiteralPath (Join-Path $profileRoot 'runs') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run.json') } |
    Sort-Object Name | Select-Object -Last 1
if (!$run) { throw "Profile '$Profile' has no recorded launch." }
$manifest = Get-Content -LiteralPath (Join-Path $run.FullName 'run.json') -Raw | ConvertFrom-Json
if (!$manifest.storageVerified -or !$manifest.warpEnabled) {
    throw "Start profile '$Profile' with Start-Debug.ps1 -EnableWarp first."
}
$runtimeRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\test-runtime'))
if ($manifest.runtimeSlot -notin @('Host', 'Guest', 'ThirdClient')) { throw "Profile '$Profile' has no recognized fixed runtime slot." }
$expectedGame = [IO.Path]::GetFullPath((Join-Path $runtimeRoot ([string]$manifest.runtimeSlot)))
$gameLink = Get-Item -LiteralPath (Join-Path $profileRoot 'game') -Force
if (!($gameLink.Attributes -band [IO.FileAttributes]::ReparsePoint) -or @($gameLink.Target).Count -ne 1 -or
    [IO.Path]::GetFullPath([string]$gameLink.Target) -ine $expectedGame -or
    !(Test-Path -LiteralPath (Join-Path $expectedGame '.silkconnect-test-slot') -PathType Leaf)) {
    throw "Profile '$Profile' game link does not match its fixed runtime slot."
}
$game = $expectedGame
$process = Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue
if (!$process -or $process.Path -ne (Join-Path $game 'Hollow Knight Silksong.exe')) {
    throw "Profile '$Profile' is not running."
}
if (!$manifest.PSObject.Properties['rpcPort'] -or !$manifest.rpcPort -or !$manifest.PSObject.Properties['run'] -or !$manifest.run) {
    throw "Profile '$Profile' does not expose a loopback HTTP RPC endpoint in run.json."
}

$paramObject = if ($ParamsJson) { $ParamsJson | ConvertFrom-Json } else { $Params }
$requestId = [guid]::NewGuid().ToString('N')
$payload = [ordered]@{
    id = $requestId
    method = $Method
    params = $paramObject
    timeoutMs = ($Timeout * 1000)
}
$bodyJson = $payload | ConvertTo-Json -Depth 12 -Compress

$req = [System.Net.HttpWebRequest]::Create("http://127.0.0.1:$($manifest.rpcPort)/rpc")
$req.Method = 'POST'
$req.ContentType = 'application/json; charset=utf-8'
$req.Timeout = ($Timeout + 5) * 1000
$req.ReadWriteTimeout = ($Timeout + 5) * 1000
$req.Headers.Add('X-SilkConnect-Run', [string]$manifest.run)
$bytes = [Text.Encoding]::UTF8.GetBytes($bodyJson)
$req.ContentLength = $bytes.Length
$stream = $req.GetRequestStream()
try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }

$resp = $null
try {
    try { $resp = [System.Net.HttpWebResponse]$req.GetResponse() }
    catch [System.Net.WebException] {
        if ($_.Exception.Response) { $resp = [System.Net.HttpWebResponse]$_.Exception.Response }
        else { throw "RPC call '$Method' to '$Profile' failed: $($_.Exception.Message)" }
    }

    if ($resp.ContentType -like 'image/png*') {
        $outPath = if ($SaveBinaryPath) { $SaveBinaryPath } else { Join-Path $run.FullName "$requestId.png" }
        $parentDir = Split-Path -Parent $outPath
        if ($parentDir) { [void](New-Item -ItemType Directory -Path $parentDir -Force) }
        $rs = $resp.GetResponseStream()
        $fs = [IO.File]::Create($outPath)
        try { $rs.CopyTo($fs) } finally { $fs.Dispose(); $rs.Dispose() }
        $result = [ordered]@{ ok = $true; status = 'captured'; path = $outPath }
        if ($AsObject) { return [pscustomobject]$result }
        Write-Output ($result | ConvertTo-Json -Compress)
        return
    }

    $reader = [IO.StreamReader]::new($resp.GetResponseStream(), [Text.Encoding]::UTF8)
    try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $envelope = $text | ConvertFrom-Json
    if (!$envelope.ok) {
        throw "RPC '$Method' returned '$($envelope.status)': $text"
    }
    if ($AsObject) { return $envelope }
    Write-Output ($envelope | ConvertTo-Json -Depth 12 -Compress)
} finally {
    if ($resp) { $resp.Dispose() }
}
