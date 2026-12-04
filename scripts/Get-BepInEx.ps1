$ErrorActionPreference = 'Stop'
$target = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$bep = $target.upstream.bepinex
if (!$bep -or !$bep.archiveName -or !$bep.archiveSha256 -or !$bep.downloadUrl) {
    throw 'Missing upstream.bepinex definition in scripts/game-target.json.'
}
$cache = Join-Path $PSScriptRoot ("..\artifacts\upstream\bepinex-$($bep.version)")
[void](New-Item -ItemType Directory -Path $cache -Force)
$zipPath = Join-Path $cache $bep.archiveName
if (!(Test-Path -LiteralPath $zipPath -PathType Leaf)) {
    $temp = Join-Path $cache ('download-' + [guid]::NewGuid().ToString('N'))
    try {
        Invoke-WebRequest -Uri $bep.downloadUrl -OutFile $temp
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -cne $bep.archiveSha256) {
            throw "BepInEx archive checksum mismatch for $($bep.archiveName)."
        }
        if (!(Test-Path -LiteralPath $zipPath -PathType Leaf)) {
            Move-Item -LiteralPath $temp -Destination $zipPath
        }
    } finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp -Force }
    }
}
if ((Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash -cne $bep.archiveSha256) {
    throw "Cached BepInEx archive checksum mismatch: $zipPath"
}
(Resolve-Path -LiteralPath $zipPath).Path
