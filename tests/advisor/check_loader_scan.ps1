param([Parameter(Mandatory)][string]$Core, [Parameter(Mandatory)][string]$Release)
$ErrorActionPreference = 'Stop'
$Core = (Resolve-Path -LiteralPath $Core).Path
Add-Type -Path (Join-Path $Core 'Mono.Cecil.dll')
$loader = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $Core 'BepInEx.dll'))
try {
    $type = $loader.MainModule.GetType('BepInEx.Bootstrap.TypeLoader')
    $method = $type.Methods | Where-Object Name -eq FindPluginTypes
    $handler = $method.Body.ExceptionHandlers | Where-Object { $_.CatchType.FullName -eq 'System.BadImageFormatException' }
    if (!$handler) { throw 'Missing native DLL skip handler in TypeLoader.' }
    $body = $method.Body.Instructions | Where-Object {
        $_.Offset -ge $handler.HandlerStart.Offset -and $_.Offset -lt $handler.HandlerEnd.Offset
    }
    $calls = $body | ForEach-Object { [string]$_.Operand }
    if (!($calls -match 'Logger::LogDebug') -or ($calls -match 'Logger::Log(Error|Warning)')) {
        throw 'Loader no longer treats non-managed files as debug-only.'
    }
    $skipped = 0
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $Release 'runtime') -Recurse -File -Filter '*.dll') {
        try {
            $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($file.FullName)
            $assembly.Dispose()
            throw ("Unexpected CLR assembly in runtime: " + $file.Name)
        } catch {
            if ($_.Exception.GetBaseException() -isnot [BadImageFormatException]) { throw }
            ++$skipped
        }
    }
    if (!$skipped) { throw 'Runtime not found.' }
    Write-Output "BepInEx $($loader.Name.Version) skips $skipped native DLLs via the debug-only handler."
} finally { $loader.Dispose() }
