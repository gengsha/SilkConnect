[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateNotNullOrEmpty()][string]$Pattern,
    [Parameter(Position = 1)][string[]]$Path = @((Join-Path $PSScriptRoot '..')),
    [string[]]$Glob = @(),
    [switch]$Literal
)

$ErrorActionPreference = 'Stop'
foreach ($target in $Path) {
    $literalTarget = $target
    if ($target.StartsWith('\\?\', [StringComparison]::Ordinal)) { $literalTarget = $target.Substring(4) }
    if ($literalTarget -match '[*?]' -and !(Test-Path -LiteralPath $target)) {
        throw "Search path '$target' contains a wildcard. Pass an existing directory as -Path and the file filter as -Glob."
    }
}

$rgTool = & (Join-Path $PSScriptRoot 'Get-OptionalTool.ps1') 'rg'
if (!$rgTool.Available) {
    # Check common Windows install paths for rg before falling back to PowerShell.
    $candidates = @(
        (Join-Path $env:USERPROFILE '.cargo\bin\rg.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Microsoft VS Code\resources\app\node_modules\@vscode\ripgrep\bin\rg.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft VS Code\resources\app\node_modules\@vscode\ripgrep\bin\rg.exe'),
        (Join-Path $env:USERPROFILE 'scoop\shims\rg.exe')
    )
    $foundRg = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if ($foundRg) {
        $rgTool = [pscustomobject]@{ Name = 'rg'; Available = $true; Path = $foundRg }
    }
}

if ($rgTool.Available) {
    $rgArguments = @('--line-number', '--with-filename')
    if ($Literal) { $rgArguments += '--fixed-strings' }
    foreach ($item in $Glob) { $rgArguments += @('--glob', $item) }
    # rg uses code 1 for no matching lines. Code 2 still fails, e.g. for bad paths or regexes.
    $rgArguments += @('-e', $Pattern, '--') + $Path
    & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool $rgTool.Path -Arguments $rgArguments -SuccessExitCodes 0,1
    return
}

# Transparent PowerShell fallback when ripgrep is unavailable, preserving rg exit semantics.
$regex = $null
if (!$Literal) {
    try { $regex = [regex]::new($Pattern, [Text.RegularExpressions.RegexOptions]::CultureInvariant) }
    catch { throw "Find-Source fallback exited with code 2. Invalid regular expression '$Pattern': $($_.Exception.Message)" }
}

$globMatchers = @()
foreach ($g in $Glob) {
    $negated = $g.StartsWith('!', [StringComparison]::Ordinal)
    $raw = if ($negated) { $g.Substring(1) } else { $g }
    $globMatchers += [pscustomobject]@{
        Negated = $negated
        Wildcard = [System.Management.Automation.WildcardPattern]::new($raw, [System.Management.Automation.WildcardOptions]::IgnoreCase)
    }
}

function Test-MatchesGlobs([string]$FileName, [string]$FullPath) {
    $positive = @($globMatchers | Where-Object { !$_.Negated })
    $negative = @($globMatchers | Where-Object { $_.Negated })
    if ($positive.Count -gt 0) {
        $ok = $false
        foreach ($m in $positive) {
            if ($m.Wildcard.IsMatch($FileName) -or $m.Wildcard.IsMatch($FullPath.Replace('\', '/'))) { $ok = $true; break }
        }
        if (!$ok) { return $false }
    }
    foreach ($m in $negative) {
        if ($m.Wildcard.IsMatch($FileName) -or $m.Wildcard.IsMatch($FullPath.Replace('\', '/'))) { return $false }
    }
    return $true
}

$files = [Collections.Generic.List[IO.FileInfo]]::new()
foreach ($target in $Path) {
    if (!(Test-Path -LiteralPath $target)) {
        throw "Find-Source fallback exited with code 2. Path not found: '$target'."
    }
    $item = Get-Item -LiteralPath $target -Force
    if ($item -is [IO.FileInfo]) {
        if (Test-MatchesGlobs $item.Name $item.FullName) { $files.Add($item) }
    } else {
        foreach ($f in (Get-ChildItem -LiteralPath $item.FullName -Recurse -File -ErrorAction SilentlyContinue)) {
            if ($f.FullName -match '\\(\.git|bin|obj|artifacts)\\') { continue }
            if (Test-MatchesGlobs $f.Name $f.FullName) { $files.Add($f) }
        }
    }
}

foreach ($f in $files) {
    $lineNumber = 0
    try {
        $reader = [IO.File]::OpenText($f.FullName)
        try {
            while ($null -ne ($line = $reader.ReadLine())) {
                $lineNumber++
                $hit = if ($Literal) { $line.IndexOf($Pattern, [StringComparison]::Ordinal) -ge 0 }
                    else { $regex.IsMatch($line) }
                if ($hit) {
                    Write-Output ("{0}:{1}:{2}" -f $f.FullName, $lineNumber, $line)
                }
            }
        } finally { $reader.Dispose() }
    } catch { }
}
$global:LASTEXITCODE = 0
