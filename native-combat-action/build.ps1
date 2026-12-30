[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $GameDir,
    [string] $Output,
    [string] $ProbeCompiler
)
$ErrorActionPreference = 'Stop'
if (-not $Output) {
    $Output = Join-Path $PSScriptRoot '..\local\build\DD2NativeCombatAction.dll'
}
$managed = Join-Path $GameDir 'Darkest Dungeon II_Data\Managed'
$refs = @('IronCrown','UnityEngine','UnityEngine.CoreModule','Newtonsoft.Json','netstandard','UnityEngine.UI') |
    ForEach-Object { "/r:$managed\$_.dll" }
$compiler = $ProbeCompiler
if (!$compiler) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
}
if (!$compiler) { throw 'Specify a Roslyn compiler with -ProbeCompiler.' }
$sources = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'combat-sources.txt') | ForEach-Object {
    if ($_ -cnotmatch '^[A-Za-z]+\.cs$') { throw "Invalid combat source: $_" }
    (Get-Item -LiteralPath (Join-Path $PSScriptRoot $_)).FullName
})
$Output = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path (Split-Path $Output) -Force | Out-Null
$stage = Join-Path ([IO.Path]::GetTempPath()) ('dd2-probe-contract-' + [Guid]::NewGuid().ToString('N'))
try {
    $generate = Join-Path $PSScriptRoot '../combat-probe/generate-contract.ps1'
    $contract = & $generate -GameDir $GameDir -Directory $stage -Compiler $ProbeCompiler
    & $compiler /nologo /deterministic+ /optimize+ /debug- "/pathmap:$PSScriptRoot=/_/source,$stage=/_/generated" /target:library "/out:$Output" "/r:$GameDir\BepInEx\core\BepInEx.dll" "/r:$GameDir\BepInEx\core\0Harmony.dll" @refs @sources $contract
    if ($LASTEXITCODE -ne 0) { throw "Native action compilation failed: $LASTEXITCODE" }
} finally {
    if ((Test-Path -LiteralPath $stage) -and
        [IO.Path]::GetDirectoryName($stage) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stage) -match '^dd2-probe-contract-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
