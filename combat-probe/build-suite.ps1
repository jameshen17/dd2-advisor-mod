param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $OutputDir,
    [string] $Compiler
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'build.ps1') -GameDir $GameDir -Compiler $Compiler -Output (Join-Path $OutputDir 'DD2CombatProbe.dll')
& (Join-Path $repo 'advisor-mod/build.ps1') -GameDir $GameDir -ProbeCompiler $Compiler -Output (Join-Path $OutputDir 'DD2Advisor.dll')
& (Join-Path $repo 'native-combat-action/build.ps1') -GameDir $GameDir -ProbeCompiler $Compiler -Output (Join-Path $OutputDir 'DD2NativeCombatAction.dll')

# Reject missing APIs and Mono stubs before sealing or packaging this build.
& (Join-Path $repo 'tools/mono/check.ps1') -GameDir $GameDir -SuiteDir $OutputDir

# Bind the exact output hashes and module IDs from this build.
Add-Type -Path (Join-Path $GameDir 'BepInEx/core/Mono.Cecil.dll')
$rows = @()
$suite = $null
$version = & (Join-Path $PSScriptRoot 'generate-probe-version.ps1')
foreach ($name in 'DD2CombatProbe.dll','DD2NativeCombatAction.dll','DD2Advisor.dll') {
    $path = Join-Path $OutputDir $name
    $dll = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($path)
    try {
        $plugins = @($dll.MainModule.Types | ForEach-Object { $_.CustomAttributes } |
            Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' })
        if ($plugins.Count -ne 1 -or $plugins[0].ConstructorArguments[2].Value -cne $version) {
            throw "Plugin version mismatch in $name"
        }
        & (Join-Path $repo 'native-combat-action/verify-combat.ps1') -Module $dll.MainModule
        if ($name -eq 'DD2Advisor.dll') {
            $uiVersion = ($dll.MainModule.GetType('DD2Advisor.UiStyle').Fields | Where-Object Name -CEQ Version).Constant
            if ($uiVersion -cne $version) { throw 'UI and plugin versions differ.' }
        }
        $stamp = ($dll.MainModule.GetType('DD2ProbeContract.Reviewed').Fields | Where-Object Name -CEQ Suite).Constant
        if (!$stamp -or ($suite -and $stamp -cne $suite)) { throw 'Mixed plugin builds.' }
        $suite = $stamp
        $sha = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
        $rows += "$name|$sha|$($dll.MainModule.Mvid)"
    } finally { $dll.Dispose() }
}
$destination = Join-Path ([IO.Path]::GetFullPath($OutputDir)) 'DD2Suite.sha256'
[IO.File]::WriteAllLines($destination, [string[]](@("suite|$suite") + $rows))
