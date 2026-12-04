$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot '..\artifacts\upstream\ssmp-0.3.1'
[void](New-Item -ItemType Directory -Path $cache -Force)
$files = [ordered]@{
    'SSMP.dll' = 'AF2B6E4ACB60A1E8362FE8E691DF207C3E0FD5217475ED8994CDD0CC0CE2AAF8'
    'BouncyCastle.Cryptography.dll' = '7419A1723E300F6B772BF8153138F92DA1BC47FC7D7FE096BDFACDFF88D6751F'
}
$zipPath = Join-Path $cache 'SSMP.zip'
if (!(Test-Path -LiteralPath $zipPath -PathType Leaf)) {
    $temp = Join-Path $cache ('download-' + [guid]::NewGuid().ToString('N'))
    try {
        Invoke-WebRequest -Uri 'https://github.com/Extremelyd1/SSMP/releases/download/v0.3.1/SSMP.zip' -OutFile $temp
        if ((Get-FileHash -LiteralPath $temp).Hash -ne '5E47A43FE715BFC46DEDFCEB0634DC2754D3CA0292B2DE1371021A25EB7FEC83') { throw 'SSMP archive checksum mismatch.' }
        if (!(Test-Path -LiteralPath $zipPath)) { Move-Item -LiteralPath $temp -Destination $zipPath }
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}
if ((Get-FileHash -LiteralPath $zipPath).Hash -ne '5E47A43FE715BFC46DEDFCEB0634DC2754D3CA0292B2DE1371021A25EB7FEC83') { throw 'SSMP archive checksum mismatch.' }
$dest = Join-Path $cache 'bin'
[void](New-Item -ItemType Directory -Path $dest -Force)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    foreach ($name in $files.Keys) {
        $path = Join-Path $dest $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($name), $path, $false)
        }
        if ((Get-FileHash -LiteralPath $path).Hash -ne $files[$name]) { throw "SSMP file checksum mismatch ($name)." }
    }
} finally { $zip.Dispose() }
(Resolve-Path -LiteralPath $dest).Path
