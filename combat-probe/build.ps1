param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $Output,
    [string] $Compiler
)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path.TrimEnd('\')
$outputPath = [IO.Path]::GetFullPath($Output)
if ($outputPath.Equals($game, [StringComparison]::OrdinalIgnoreCase) -or
    $outputPath.StartsWith($game + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Build outside the game directory.'
}
if ([IO.Path]::GetFileName($outputPath) -ne 'DD2CombatProbe.dll') {
    throw 'The probe assembly filename must be DD2CombatProbe.dll.'
}
if (!$Compiler) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $Compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' |
            Select-Object -First 1
    }
    if (!$Compiler) { throw 'Specify the path to a Roslyn csc.exe with -Compiler.' }
}
$Compiler = (Resolve-Path -LiteralPath $Compiler).Path
$managed = Join-Path $game 'Darkest Dungeon II_Data/Managed'
$core = Join-Path $game 'BepInEx/core'
$refs = @('IronCrown','UnityEngine','UnityEngine.CoreModule','LoadingSequencer','Newtonsoft.Json','netstandard') |
    ForEach-Object { Join-Path $managed "$_.dll" }
$refs += @('BepInEx', '0Harmony') | ForEach-Object { Join-Path $core "$_.dll" }
# Only stage the generated version source. Path mapping keeps the pinned DLL reproducible.
$stage = Join-Path ([IO.Path]::GetTempPath()) ('dd2-probe-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $generated = Join-Path $stage 'ProbeVersion.cs'
    & (Join-Path $PSScriptRoot 'generate-probe-version.ps1') -Output $generated
    $reviewed = Join-Path $stage 'Reviewed.cs'
    & (Join-Path $PSScriptRoot 'compatibility/generate.ps1') -Output $reviewed
    $sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Sort-Object Name | ForEach-Object FullName)
    $arguments = @($refs | ForEach-Object { "/r:$_" })
    $built = Join-Path $stage 'DD2CombatProbe.dll'
    & $Compiler /nologo /target:library /optimize+ /deterministic+ /debug- /codepage:65001 "/pathmap:$PSScriptRoot=/_/probe,$stage=/_/generated" "/out:$built" @arguments @sources $generated $reviewed
    if ($LASTEXITCODE) { throw 'Combat probe build failed.' }
    New-Item -ItemType Directory -Path (Split-Path -Parent $outputPath) -Force | Out-Null
    Copy-Item -LiteralPath $built -Destination $outputPath -Force
} finally {
    if ([IO.Path]::GetDirectoryName($stage) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stage) -match '^dd2-probe-build-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
