param([string]$GamePath = $env:SILKSONG_PATH)

$ErrorActionPreference = 'Stop'
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
$target = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$cache = Join-Path $PSScriptRoot '..\artifacts\upstream\ssmp-0.3.1'
[void](New-Item -ItemType Directory -Path $cache -Force)
$files = [ordered]@{
    'SSMP.dll' = $target.upstream.ssmpBaseDllSha256
    'BouncyCastle.Cryptography.dll' = $target.upstream.ssmpFiles.'BouncyCastle.Cryptography.dll'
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
$runtime = Join-Path $cache ('game-' + $target.gameVersion)
[void](New-Item -ItemType Directory -Path $runtime -Force)
foreach ($file in $target.upstream.ssmpFiles.PSObject.Properties) {
    $path = Join-Path $runtime $file.Name
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        $temp = Join-Path $runtime ('build-' + [guid]::NewGuid().ToString('N'))
        try {
            $inputPath = Join-Path $dest $file.Name
            if ($file.Name -ceq 'SSMP.dll') {
                & (Join-Path $PSScriptRoot 'Patch-SsmpDeathHook.ps1') -GamePath $GamePath -InputDll $inputPath -OutputDll $temp
            } else {
                Copy-Item -LiteralPath $inputPath -Destination $temp
            }
            if ((Get-FileHash -LiteralPath $temp).Hash -cne $file.Value) { throw "SSMP generated file checksum mismatch ($($file.Name))." }
            try { [IO.File]::Move($temp, $path) }
            catch [IO.IOException] { if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw } }
        } finally {
            if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
        }
    }
    if ((Get-FileHash -LiteralPath $path).Hash -cne $file.Value) { throw "SSMP runtime file checksum mismatch ($($file.Name))." }
}
(Resolve-Path -LiteralPath $runtime).Path
