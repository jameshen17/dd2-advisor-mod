param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $Directory,
    [string] $Compiler
)
$ErrorActionPreference = 'Stop'
$dll = Join-Path $Directory 'DD2CombatProbe.dll'
# Build from source instead of trusting an installed DLL or an arbitrary path.
& (Join-Path $PSScriptRoot 'build.ps1') -GameDir $GameDir -Output $dll -Compiler $Compiler | Out-Host
$cecil = Join-Path (Resolve-Path -LiteralPath $GameDir).Path 'BepInEx/core/Mono.Cecil.dll'
Add-Type -Path $cecil
$built = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll)
try {
    $mvid = $built.MainModule.Mvid
    $plugin = $built.MainModule.GetType('DD2CombatProbe.Probe').CustomAttributes |
        Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' }
    $version = $plugin.ConstructorArguments[2].Value
} finally { $built.Dispose() }
$sha256 = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$file = Join-Path $Directory 'ProbeContract.cs'
$reviewed = & (Join-Path $PSScriptRoot 'compatibility/generate.ps1')
$guard = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Compatibility.cs'))
$turn = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'compatibility/TurnGuard.cs'))
[IO.File]::WriteAllText($file, @"
$reviewed
$guard
$turn
namespace DD2ProbeContract {
    internal static class ProbeVersion {
        internal const string Value = "$version";
        internal const string Mvid = "$mvid";
        internal const string Sha256 = "$sha256";
    }
}
"@, [Text.UTF8Encoding]::new($true))
return $file
