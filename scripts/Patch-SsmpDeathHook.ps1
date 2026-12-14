# Derive the target game runtime DLL from the exact SSMP v0.3.1 upstream binary.
# Upstream source: https://github.com/Extremelyd1/SSMP/tree/v0.3.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GamePath,
    [Parameter(Mandatory)][string]$InputDll,
    [Parameter(Mandatory)][string]$OutputDll
)
$ErrorActionPreference = 'Stop'
$config = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-target.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$gameDll = Join-Path $GamePath 'Hollow Knight Silksong_Data/Managed/Assembly-CSharp.dll'
$cecil = Join-Path $GamePath 'BepInEx/core/Mono.Cecil.dll'
if ((Get-FileHash -LiteralPath $gameDll).Hash -cne $config.expectedHashes.'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll' -or
    (Get-FileHash -LiteralPath $InputDll).Hash -cne $config.upstream.ssmpBaseDllSha256 -or
    (Get-FileHash -LiteralPath $cecil).Hash -cne '7AE470288FFF4A402899C254D0A76CEFEF55877F5C54F96E83C797CC5BB6E2F6') {
    throw 'SSMP death hook generation requires the pinned game, SSMP and Mono.Cecil inputs.'
}
Add-Type -Path (Resolve-Path -LiteralPath $cecil).Path
$native = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $gameDll).Path)
$ssmp = $null
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
foreach ($directory in @((Split-Path -Parent $native.FileName), (Split-Path -Parent (Resolve-Path -LiteralPath $cecil).Path), (Split-Path -Parent (Resolve-Path -LiteralPath $InputDll).Path))) {
    $resolver.AddSearchDirectory($directory)
}
$reader = [Mono.Cecil.ReaderParameters]::new()
$reader.AssemblyResolver = $resolver
try {
    $ssmp = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $InputDll).Path, $reader)
    if ($native.Mvid -ne [guid]$config.gameAssemblyMvid -or $ssmp.Mvid -ne [guid]'fe22fb50-e31d-4908-b219-74ddb9b086d0') {
        throw 'Unexpected module identity for SSMP death hook generation.'
    }
    $die = $native.GetType('HeroController').Methods | Where-Object Name -CEQ 'Die'
    $deathTypes = $die.Parameters[1].ParameterType
    $frost = $deathTypes.Fields | Where-Object Name -CEQ 'Frost'
    if ($die.Parameters.Count -ne 2 -or $deathTypes.FullName -cne 'HeroController/DeathTypes' -or $frost.Constant -ne 1) {
        throw 'Unexpected native death signature or Frost value.'
    }

    $hooks = $ssmp.GetType('SSMP.Hooks.EventHooks')
    $initialize = $hooks.Methods | Where-Object Name -CEQ 'Initialize'
    $callback = $hooks.Methods | Where-Object Name -CEQ 'OnHeroControllerDie'
    $eventCall = $callback.Body.Instructions | Where-Object { $_.Operand.DeclaringType.FullName -ceq 'System.Action`2<System.Boolean,System.Boolean>' }
    $originalCall = $callback.Body.Instructions | Where-Object { $_.Operand.DeclaringType.FullName -ceq 'System.Func`4<HeroController,System.Boolean,System.Boolean,System.Collections.IEnumerator>' }
    $loadCallback = $initialize.Body.Instructions | Where-Object { $_.OpCode.Name -ceq 'ldftn' -and $_.Operand -eq $callback }
    $ctor = $loadCallback.Next
    $cacheStore = $ctor.Next.Next
    if ($callback.Parameters.Count -ne 4 -or $eventCall.Previous.OpCode.Name -cne 'ldarg.3' -or !$originalCall -or
        $ctor.OpCode.Name -cne 'newobj' -or $cacheStore.OpCode.Name -cne 'stsfld' -or
        $cacheStore.Operand.Name -cne '<11>__OnHeroControllerDie') {
        throw 'Unexpected SSMP death hook IL layout.'
    }

    $enumReference = $ssmp.ImportReference($deathTypes)
    $originalDelegate = [Mono.Cecil.GenericInstanceType]::new($callback.Parameters[0].ParameterType.ElementType)
    foreach ($arg in $callback.Parameters[0].ParameterType.GenericArguments) { $originalDelegate.GenericArguments.Add($arg) }
    $originalDelegate.GenericArguments[2] = $enumReference
    $callbackDelegate = [Mono.Cecil.GenericInstanceType]::new($cacheStore.Operand.FieldType.ElementType)
    foreach ($arg in $cacheStore.Operand.FieldType.GenericArguments) { $callbackDelegate.GenericArguments.Add($arg) }
    $callbackDelegate.GenericArguments[0] = $originalDelegate
    $callbackDelegate.GenericArguments[3] = $enumReference
    $callback.Parameters[0].ParameterType = $originalDelegate
    $callback.Parameters[3].ParameterType = $enumReference
    $cacheStore.Operand.FieldType = $callbackDelegate
    $ctor.Operand.DeclaringType = $callbackDelegate
    $originalCall.Operand.DeclaringType = $originalDelegate

    # SSMP subscribers still receive (nonLethal, frostDeath). The native original receives the untouched enum.
    $il = $callback.Body.GetILProcessor()
    $il.InsertBefore($eventCall, $il.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1))
    $il.InsertBefore($eventCall, $il.Create([Mono.Cecil.Cil.OpCodes]::Ceq))

    $ssmp.Mvid = [guid]$config.upstream.ssmpModuleMvid
    $writer = [Mono.Cecil.WriterParameters]::new()
    $writer.Timestamp = [uint32]0
    $ssmp.Write([IO.Path]::GetFullPath($OutputDll), $writer)
} finally {
    if ($ssmp) { $ssmp.Dispose() }
    $resolver.Dispose()
    $native.Dispose()
}
