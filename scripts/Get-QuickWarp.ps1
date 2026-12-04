$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..\artifacts\upstream\quickwarp-1.1.2'
[void](New-Item -ItemType Directory -Path $root -Force)
$root = (Resolve-Path -LiteralPath $root).Path
$dll = Join-Path $root 'QuickWarp.dll'
$dllHash = '94DA306E6CF60F4689C02E5077D9EC2DDD2E0B0F4D29DB4650E1DB53AF9B9B70'
if ((Test-Path -LiteralPath $dll) -and (Get-FileHash -LiteralPath $dll).Hash -eq $dllHash) { return $dll }
$zip = Join-Path $root ('quickwarp-' + [guid]::NewGuid().ToString('N') + '.zip')
$url = 'https://github.com/hk-speedrunning/Silksong.QuickWarp/releases/download/v1.1.2/hk_speedrunning-QuickWarp-1.1.2.zip'
try {
    $downloadArgs = @('--ssl-revoke-best-effort', '-fLsS', '--max-time', '55', '-o', $zip, $url)
    & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool 'curl.exe' -Arguments $downloadArgs
    if ((Get-FileHash -LiteralPath $zip).Hash -ne 'B85DBA9D5382D72879FB3DD0C93D171EF84B1CF17A17D07096FABDB46AD3A529') {
        throw 'QuickWarp archive checksum mismatch.'
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $root -Force
    if ((Get-FileHash -LiteralPath $dll).Hash -ne $dllHash) { throw 'QuickWarp DLL checksum mismatch.' }
    $dll
} finally {
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
}
