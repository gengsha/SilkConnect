[CmdletBinding(DefaultParameterSetName = 'Inspect')]
param(
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'Inspect')][ValidateNotNullOrEmpty()][string[]]$Type,
    [Parameter(Position = 1, ParameterSetName = 'Inspect')][string[]]$Method = @(),
    [Parameter(Mandatory, ParameterSetName = 'Callers')][ValidateNotNullOrEmpty()][string]$Callers,
    [Parameter(Mandatory, ParameterSetName = 'FieldRefs')][ValidateNotNullOrEmpty()][string]$FieldRefs,
    [string]$GamePath = $env:SILKSONG_PATH,
    [ValidatePattern('^[A-Za-z0-9_.-]+\.dll$')][string]$AssemblyName = 'Assembly-CSharp.dll',
    [Parameter(ParameterSetName = 'Inspect')][switch]$Fields,
    [Parameter(ParameterSetName = 'Inspect')][switch]$SignaturesOnly,
    [Parameter(ParameterSetName = 'Inspect')][switch]$Decompile,
    [ValidateRange(1, 2000)][int]$Limit = 200,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
if (!$GamePath) { $GamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong' }
$cecil = Join-Path $GamePath 'BepInEx/core/Mono.Cecil.dll'
$target = Join-Path (Join-Path $GamePath 'Hollow Knight Silksong_Data/Managed') $AssemblyName
foreach ($path in @($cecil, $target)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required assembly missing: $path" }
}
Add-Type -LiteralPath $cecil

$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($target)
try {
    $module = $assembly.MainModule
    Write-Verbose "Assembly MVID $($module.Mvid) from $target"
    $allTypes = @($module.GetTypes())

    if ($PSCmdlet.ParameterSetName -eq 'Callers') {
        $pattern = if ($Callers.Contains('*') -or $Callers.Contains('?')) { $Callers } else { "*$Callers*" }
        $hits = [Collections.Generic.List[object]]::new()
        $callCodes = @('Call', 'Callvirt', 'Newobj', 'Ldftn', 'Ldvirtftn')
        :outer foreach ($t in $allTypes) {
            foreach ($m in $t.Methods) {
                if (!$m.HasBody) { continue }
                foreach ($ins in $m.Body.Instructions) {
                    if ($ins.OpCode.Code.ToString() -notin $callCodes) { continue }
                    $op = $ins.Operand
                    if ($null -eq $op) { continue }
                    $full = $op.FullName
                    $short = if ($op.DeclaringType) { "$($op.DeclaringType.Name)::$($op.Name)" } else { $op.Name }
                    if ($full -clike $pattern -or $short -clike $pattern) {
                        $hits.Add([ordered]@{
                            caller = $m.FullName
                            offset = ('IL_{0:X4}' -f $ins.Offset)
                            op = $ins.OpCode.Name
                            target = $full
                        })
                        if ($hits.Count -ge $Limit) { break outer }
                    }
                }
            }
        }
        if ($Json) {
            Write-Output ([ordered]@{ query = $Callers; mvid = $module.Mvid.ToString(); count = $hits.Count; truncated = ($hits.Count -ge $Limit); results = @($hits) } | ConvertTo-Json -Depth 5 -Compress)
        } else {
            foreach ($h in $hits) { Write-Output "$($h.caller) @ $($h.offset) [$($h.op)] -> $($h.target)" }
        }
        return
    }

    if ($PSCmdlet.ParameterSetName -eq 'FieldRefs') {
        $pattern = if ($FieldRefs.Contains('*') -or $FieldRefs.Contains('?')) { $FieldRefs } else { "*$FieldRefs*" }
        $hits = [Collections.Generic.List[object]]::new()
        $fieldOps = @{
            'Ldfld' = 'read'; 'Ldsfld' = 'read'
            'Ldflda' = 'addr'; 'Ldsflda' = 'addr'
            'Stfld' = 'write'; 'Stsfld' = 'write'
        }
        :outer2 foreach ($t in $allTypes) {
            foreach ($m in $t.Methods) {
                if (!$m.HasBody) { continue }
                foreach ($ins in $m.Body.Instructions) {
                    $code = $ins.OpCode.Code.ToString()
                    if (!$fieldOps.ContainsKey($code)) { continue }
                    $op = $ins.Operand
                    if ($null -eq $op) { continue }
                    $full = $op.FullName
                    $short = if ($op.DeclaringType) { "$($op.DeclaringType.Name)::$($op.Name)" } else { $op.Name }
                    if ($full -clike $pattern -or $short -clike $pattern -or $op.Name -ceq $FieldRefs) {
                        $hits.Add([ordered]@{
                            access = $fieldOps[$code]
                            caller = $m.FullName
                            offset = ('IL_{0:X4}' -f $ins.Offset)
                            field = $full
                        })
                        if ($hits.Count -ge $Limit) { break outer2 }
                    }
                }
            }
        }
        if ($Json) {
            Write-Output ([ordered]@{ query = $FieldRefs; mvid = $module.Mvid.ToString(); count = $hits.Count; truncated = ($hits.Count -ge $Limit); results = @($hits) } | ConvertTo-Json -Depth 5 -Compress)
        } else {
            foreach ($h in $hits) { Write-Output "[$($h.access)] $($h.caller) @ $($h.offset) -> $($h.field)" }
        }
        return
    }

    $ilspy = $null
    if ($Decompile) {
        $ilspy = & (Join-Path $PSScriptRoot 'Get-OptionalTool.ps1') 'ilspycmd'
        if (!$ilspy.Available) {
            Write-Warning "ilspycmd is not installed on PATH (install with: dotnet tool install -g ilspycmd). Falling back to CIL."
        }
    }

    $jsonResults = [Collections.Generic.List[object]]::new()
    foreach ($typePattern in $Type) {
        $matchingTypes = @($allTypes | Where-Object { $_.Name -clike $typePattern -or $_.FullName -clike $typePattern })
        if ($matchingTypes.Count -eq 0) { throw "No managed type matched '$typePattern' in $target." }
        foreach ($definition in $matchingTypes) {
            if ($Decompile -and $ilspy -and $ilspy.Available) {
                $managedDir = Split-Path -Parent $target
                $decompiled = & (Join-Path $PSScriptRoot 'Invoke-DevTool.ps1') -Tool $ilspy.Path `
                    -Arguments @('-r', $managedDir, '-t', $definition.FullName, $target)
                if ($Json) {
                    $jsonResults.Add([ordered]@{ type = $definition.FullName; decompiled = ($decompiled -join "`n") })
                } else {
                    $decompiled | Write-Output
                }
                continue
            }

            $typeObj = [ordered]@{ type = $definition.FullName; fields = @(); methods = @() }
            if ($Fields) {
                foreach ($f in $definition.Fields) {
                    if ($Json) { $typeObj.fields += $f.FullName } else { Write-Output $f.FullName }
                }
            }
            if ($Method.Count -eq 0) {
                if (!$Fields) {
                    foreach ($m in $definition.Methods) {
                        if ($Json) { $typeObj.methods += [ordered]@{ signature = $m.FullName } } else { Write-Output $m.FullName }
                    }
                }
                if ($Json) { $jsonResults.Add($typeObj) }
                continue
            }
            foreach ($implementation in $definition.Methods) {
                if (@($Method | Where-Object { $implementation.Name -clike $_ }).Count -eq 0) { continue }
                if ($Json) {
                    $ilLines = if (!$SignaturesOnly -and $implementation.HasBody) {
                        @($implementation.Body.Instructions | ForEach-Object { $_.ToString() })
                    } else { @() }
                    $typeObj.methods += [ordered]@{ signature = $implementation.FullName; il = $ilLines }
                } else {
                    Write-Output $implementation.FullName
                    if (!$SignaturesOnly -and $implementation.HasBody) {
                        $implementation.Body.Instructions | ForEach-Object { Write-Output ('  ' + $_.ToString()) }
                    }
                }
            }
            if ($Json) { $jsonResults.Add($typeObj) }
        }
        foreach ($methodPattern in $Method) {
            $matched = $matchingTypes.Methods | Where-Object { $_.Name -clike $methodPattern } | Select-Object -First 1
            if (!$matched) { throw "No method matched '$methodPattern' in type selection '$typePattern'." }
        }
    }
    if ($Json) {
        Write-Output ([ordered]@{ mvid = $module.Mvid.ToString(); types = @($jsonResults) } | ConvertTo-Json -Depth 6 -Compress)
    }
} finally {
    $assembly.Dispose()
}
