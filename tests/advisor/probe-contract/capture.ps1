param(
    [Parameter(Mandatory)][string] $Compiler,
    [Parameter(Mandatory)][string] $Managed,
    [Parameter(Mandatory)][string] $Stage,
    [string] $MutatedProbe,
    [string] $Case
)
$ErrorActionPreference = 'Stop'
$probe = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../../combat-probe')).Path
$exe = Join-Path $Stage 'CaptureTests.exe'
$json = Join-Path $Managed 'Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $Stage 'Newtonsoft.Json.dll') -Force
$version = Join-Path $Stage 'FakeProbeVersion.cs'
[IO.File]::WriteAllText($version, 'namespace DD2ProbeContract { internal static class ProbeVersion { internal const string Value = "fixture"; } }')
$sources = @(Get-ChildItem -LiteralPath $probe -File -Filter '*.cs' | Where-Object Name -notin @('Compatibility.cs','ProbeCompatibility.cs','ModGuard.cs') | ForEach-Object FullName)
if ($MutatedProbe) {
    $sources = @($sources | Where-Object { [IO.Path]::GetFileName($_) -ne 'Probe.cs' })
    $sources += $MutatedProbe
}
& $Compiler /nologo "/out:$exe" "/r:$json" "/r:$Managed/netstandard.dll" @sources $version (Join-Path $PSScriptRoot '../../../native-combat-action/NativeObservedSelection.cs') (Join-Path $PSScriptRoot 'FakeGame.cs') (Join-Path $PSScriptRoot 'CaptureTests.cs')
if ($LASTEXITCODE) { throw 'Fake game harness compilation failed.' }
$testArgs = @((Join-Path $PSScriptRoot 'expected-capture.json'))
if ($Case) { $testArgs += $Case }
& $exe @testArgs
return $LASTEXITCODE
