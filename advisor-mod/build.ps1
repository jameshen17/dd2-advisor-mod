param(
    [Parameter(Mandatory)][string] $GameDir,
    [string] $Output,
    [string] $PolicyCommit,
    [string] $ProbeCompiler
)
$ErrorActionPreference = 'Stop'
if (-not $Output) { $Output = Join-Path $PSScriptRoot '../local/build/DD2Advisor.dll' }
& (Join-Path $PSScriptRoot 'compile.ps1') -GameDir $GameDir -Output $Output -PolicyCommit $PolicyCommit -ProbeCompiler $ProbeCompiler
