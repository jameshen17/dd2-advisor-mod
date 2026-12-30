$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Read-Version([string] $file, [string] $pattern) {
    $found = [regex]::Matches([IO.File]::ReadAllText((Join-Path $repo $file)), $pattern)
    if ($found.Count -ne 1) { throw "Cannot locate version in $file" }
    return $found[0].Groups[1].Value
}
$actual = @{}
$version = & (Join-Path $PSScriptRoot '../generate-probe-version.ps1')
foreach ($plugin in 'probe','advisor','native') { $actual.Add("plugin|$plugin", $version) }
$actual.Add('protocol|native', (Read-Version 'native-combat-action/NativeRequestPolicy.cs' 'const int Protocol = (\d+)'))
$actual.Add('protocol|advisor', (Read-Version 'advisor-mod/Core/Decision.cs' 'Number\(row, "v", \d+\) != (\d+)'))
$actual.Add('protocol|probe', (Read-Version 'combat-probe/ProbeFrame.cs' 'frame\["version"\] = (\d+)'))
return $actual
