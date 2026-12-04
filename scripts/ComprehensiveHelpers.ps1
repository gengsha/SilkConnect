# Shared helpers for SilkConnect comprehensive integration test suites.
# Dot-sourced by scripts/Test-Comprehensive.ps1 and comprehensive scenario scripts.

$ErrorActionPreference = 'Stop'

function Assert-NoLeftoverSilksongProcesses {
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    while ($true) {
        $alive = @(Get-Process -Name '*Silksong*' -ErrorAction SilentlyContinue)
        if ($alive.Count -eq 0) { return }
        if ([DateTime]::UtcNow -ge $deadline) {
            $desc = ($alive | ForEach-Object { "$($_.ProcessName)(PID=$($_.Id))" }) -join ', '
            throw "Leftover Silksong process(es) still running: $desc"
        }
        Start-Sleep -Milliseconds 200
    }
}

function Get-RepoRoot {
    return (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}

function Get-SourceInputDigest([string]$RepoRoot) {
    $srcDir = Join-Path $RepoRoot 'src'
    $files = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File |
        Where-Object {
            $rel = $_.FullName.Substring($RepoRoot.Length + 1) -replace '\\', '/'
            $rel -notmatch '/(bin|obj)/' -and $_.Extension -in '.cs', '.csproj', '.json', '.props', '.targets'
        } |
        Sort-Object { $_.FullName.Substring($RepoRoot.Length + 1) -replace '\\', '/' })
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($RepoRoot.Length + 1) -replace '\\', '/'
        $entries.Add([ordered]@{
            path   = $rel
            sha256 = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
            bytes  = [long]$f.Length
        })
    }
    $json = ($entries | ConvertTo-Json -Depth 4 -Compress)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($json))
        $digest = ([BitConverter]::ToString($hashBytes)).Replace('-', '')
    } finally {
        $sha.Dispose()
    }
    return [ordered]@{
        count  = $entries.Count
        digest = $digest
    }
}

function Get-AssemblyMvid([string]$DllPath, [string]$GamePath) {
    $cecil = Join-Path $GamePath 'BepInEx\core\Mono.Cecil.dll'
    if (!(Test-Path -LiteralPath $cecil -PathType Leaf)) { return $null }
    if (!([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq 'Mono.Cecil' })) {
        Add-Type -LiteralPath $cecil
    }
    $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($DllPath)
    try { return $asm.MainModule.Mvid.ToString() }
    finally { $asm.Dispose() }
}

function Get-CandidateIdentity([string]$RepoRoot, [string]$GamePath = $env:SILKSONG_PATH) {
    if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
    $targetPath = Join-Path $PSScriptRoot 'game-target.json'
    $target = Get-Content -LiteralPath $targetPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $targetChecks = [ordered]@{}
    foreach ($prop in $target.expectedHashes.PSObject.Properties) {
        $full = Join-Path $GamePath $prop.Name
        if (!(Test-Path -LiteralPath $full -PathType Leaf)) {
            throw "Game target file missing: $full"
        }
        $actual = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
        if ($actual -cne $prop.Value) {
            throw "Game target hash mismatch for $($prop.Name): expected $($prop.Value), actual $actual"
        }
        $targetChecks[$prop.Name] = $actual
    }
    $assemblyPath = Join-Path $GamePath 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
    $gameMvid = Get-AssemblyMvid $assemblyPath $GamePath
    if ($gameMvid -and $gameMvid -cne $target.gameAssemblyMvid) {
        throw "Game Assembly-CSharp.dll MVID mismatch: expected $($target.gameAssemblyMvid), actual $gameMvid"
    }

    $pluginDll = Join-Path $RepoRoot 'src\SilkConnect\bin\Release\netstandard2.1\SilkConnect.dll'
    $harnessDll = Join-Path $RepoRoot 'src\SilkConnect.TestHarness\bin\Release\netstandard2.1\SilkConnect.TestHarness.dll'
    $pluginHash = if (Test-Path -LiteralPath $pluginDll -PathType Leaf) { (Get-FileHash -LiteralPath $pluginDll -Algorithm SHA256).Hash } else { $null }
    $harnessHash = if (Test-Path -LiteralPath $harnessDll -PathType Leaf) { (Get-FileHash -LiteralPath $harnessDll -Algorithm SHA256).Hash } else { $null }
    $pluginMvid = if ($pluginHash) { Get-AssemblyMvid $pluginDll $GamePath } else { $null }
    $harnessMvid = if ($harnessHash) { Get-AssemblyMvid $harnessDll $GamePath } else { $null }
    $srcDigest = Get-SourceInputDigest $RepoRoot

    return [ordered]@{
        gameVersion       = $target.gameVersion
        steamBuild        = $target.steamBuild
        gameAssemblyMvid  = $gameMvid
        gameTargetChecks  = $targetChecks
        pluginSha256      = $pluginHash
        pluginMvid        = $pluginMvid
        testHarnessSha256 = $harnessHash
        testHarnessMvid   = $harnessMvid
        sourceInputCount  = $srcDigest.count
        sourceInputDigest = $srcDigest.digest
    }
}

function Seed-ComprehensiveSaveBeforeStart([string]$RepoRoot, [string]$Profile, [int]$Slot, [string]$FixturePath) {
    $profileRoot = Join-Path $RepoRoot "artifacts/profiles/$Profile"
    [void](New-Item -ItemType Directory -Path $profileRoot -Force)
    $profileFile = Join-Path $profileRoot 'profile.json'
    if (Test-Path -LiteralPath $profileFile -PathType Leaf) {
        $identity = Get-Content -Raw -LiteralPath $profileFile | ConvertFrom-Json
    } else {
        $company = 'SC' + [guid]::NewGuid().ToString('N').Substring(0, 9)
        $identity = [pscustomobject]@{
            profile    = $Profile
            company    = $company
            createdUtc = [DateTime]::UtcNow.ToString('o')
        }
        $identity | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $profileFile -Encoding UTF8
    }
    if ($identity.company -cnotmatch '^SC[0-9a-f]{9}$') { throw "Invalid isolated company identity for '$Profile'." }
    $storage = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) "LocalLow/$($identity.company)/Hollow Knight Silksong"
    $saveDir = Join-Path $storage 'default'
    foreach ($p in @((Split-Path -Parent $storage), $storage, $saveDir)) {
        if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to seed a linked save directory '$p'."
        }
    }
    [void](New-Item -ItemType Directory -Path $saveDir -Force)
    $dest = Join-Path $saveDir "user$Slot.dat"
    $staged = Join-Path $saveDir ("seed-{0}.dat.tmp" -f [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $FixturePath -Destination $staged
        if (Test-Path -LiteralPath $dest) {
            [IO.File]::Replace($staged, $dest, [NullString]::Value)
        } else {
            [IO.File]::Move($staged, $dest)
        }
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }
}

function Get-SceneBoolValue($QueryData, [string]$Scene, [string]$Id) {
    $hit = @($QueryData.sceneBools | Where-Object { $_.scene -ceq $Scene -and $_.id -ceq $Id })
    if ($hit.Count -ne 1) {
        throw "Expected exactly one sceneBool entry for '${Scene}:${Id}', found $($hit.Count)."
    }
    return [bool]$hit[0].value
}

function Parse-LogKeyValues([string]$Line) {
    $map = @{}
    foreach ($m in [regex]::Matches($Line, '([a-zA-Z0-9_]+)=(?:"([^"]*)"|([^\s]+))')) {
        $map[$m.Groups[1].Value] = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $m.Groups[3].Value }
    }
    return $map
}

function Audit-BepInExLog([string]$LogPath) {
    $result = [ordered]@{
        logPath                  = $LogPath
        exists                   = $false
        totalLines               = 0
        silkConnectErrors        = @()
        knownLifecycleOrUpstream = @()
        expectedIsolationNoise   = @()
        otherWarningsOrErrors    = @()
    }
    if (!$LogPath -or !(Test-Path -LiteralPath $LogPath -PathType Leaf)) { return $result }
    $result.exists = $true
    $lines = @(Get-Content -LiteralPath $LogPath -Encoding UTF8)
    $result.totalLines = $lines.Count

    $scErr = [Collections.Generic.List[string]]::new()
    $known = [Collections.Generic.List[string]]::new()
    $noise = [Collections.Generic.List[string]]::new()
    $other = [Collections.Generic.List[string]]::new()

    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $isWarnErr = ($line -match '^\[(Error|Warning|Fatal)\s*:') -or
                     ($line -match '\[progress\] warning:') -or
                     ($line -match 'NullReferenceException|InvalidOperationException|KeyNotFoundException')
        if (!$isWarnErr) { continue }
        $entry = "L$($i + 1): $line"

        # Bucket 1: Known isolated-environment noise (not SilkConnect product bugs)
        if ($line -match 'Unable to start Unity log writer' -or
            $line -match 'DllNotFoundException: steam_api64' -or
            $line -match '\[Warning:\s*DebugMod\] Entry not found in language sheet' -or
            $line -match '\[Warning:\s*HarmonyX\] AccessTools\.Field: Could not find field for type') {
            $noise.Add($entry)
            continue
        }

        # Bucket 2: Known upstream SSMP / documented pre-integration lifecycle risks
        if ($line -match '\[SSMP\.Networking\.' -or
            $line -match '\[SSMP\.Game\.SteamManager\]' -or
            $line -match '\[Error\s*:\s*SSMP\]' -or
            $line -match '\[Warning:\s*SSMP\]' -or
            $line -match 'SkinSyncClient.*addon|addon.*SkinSyncClient') {
            $known.Add($entry)
            continue
        }

        # Bucket 3: SilkConnect plugin warnings, errors, or exceptions (hard fail)
        if ($line -match 'SilkConnect' -or
            $line -match '\[progress\] warning:' -or
            $line -match 'NetServer is not started, cannot send data') {
            $scErr.Add($entry)
            continue
        }

        $other.Add($entry)
    }

    $result.silkConnectErrors = @($scErr)
    $result.knownLifecycleOrUpstream = @($known)
    $result.expectedIsolationNoise = @($noise)
    $result.otherWarningsOrErrors = @($other)
    return $result
}
