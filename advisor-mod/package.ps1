param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $SimulatorExtension,
    [Parameter(Mandatory)][string] $SimulatorSha256,
    [string] $Python = 'python.exe',
    [string] $PythonZip,
    [string] $Compiler,
    [string] $StrategyVersion = '1.0.0',
    [string] $Output,
    [string] $PatchForManifest
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Version = & (Join-Path $PSScriptRoot '../combat-probe/generate-probe-version.ps1')
if (!$Output) { $Output = Join-Path $repo "local/build/DD2Advisor-$Version.zip" }
$game = (Resolve-Path -LiteralPath $GameDir).Path.TrimEnd('\')
$Output = [IO.Path]::GetFullPath($Output)
if ($Output.StartsWith($game + '\', [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetExtension($Output) -ne '.zip' -or (Test-Path -LiteralPath $Output)) {
    throw 'Supply a new ZIP path outside the game.'
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('dd2-suite-' + [guid]::NewGuid().ToString('N'))
try {
    $options = @('--output', $Output, '--version', $Version, '--strategy-version', $StrategyVersion,
                 '--simulator', $SimulatorExtension, '--simulator-sha256', $SimulatorSha256)
    if ($PythonZip) { $options += @('--python-zip', $PythonZip) }
    if ($PatchForManifest) { $options += @('--patch-for', $PatchForManifest) }
    else {
        [void][IO.Directory]::CreateDirectory($work)
        & (Join-Path $repo 'combat-probe/build-suite.ps1') -GameDir $game -OutputDir $work -Compiler $Compiler
        $options += @('--suite', $work)
    }
    & $Python -B (Join-Path $repo 'packaging/runtime/release.py') @options
    if ($LASTEXITCODE) { throw 'Release assembly failed.' }
} finally {
    if ((Test-Path -LiteralPath $work) -and (Resolve-Path -LiteralPath $work).Path -eq $work) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
