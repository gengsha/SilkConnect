$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../artifacts/upstream/debugmod-1.2.1'
[void](New-Item -ItemType Directory -Path $root -Force)
$archive = Join-Path $root 'DebugMod_MANUAL.zip'
$hash = '4E7BB23E62CA7CA0958527CDB9DF5FB07A10BBC08951605BB139AF69AA0850B3'
if (!(Test-Path -LiteralPath $archive)) {
    $temp = "$archive.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $url = 'https://github.com/hk-speedrunning/Silksong.DebugMod/releases/download/v1.2.1/DebugMod_MANUAL.zip'
        & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'curl.exe' -Arguments @('-fsSL', '--max-time', '45', '-o', $temp, $url)
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $hash) { throw 'DebugMod download failed verification.' }
        try { [IO.File]::Move($temp, $archive) } catch [IO.IOException] { if (!(Test-Path -LiteralPath $archive)) { throw } }
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $hash) { throw 'DebugMod archive checksum mismatch.' }
(Get-Item -LiteralPath $archive).FullName
