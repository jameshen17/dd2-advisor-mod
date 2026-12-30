param([Parameter(Mandatory)][string] $Newtonsoft)
$ErrorActionPreference = 'Stop'
$folder = Join-Path ([IO.Path]::GetTempPath()) ("dd2-advisor-test-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
try {
    $Newtonsoft = (Resolve-Path -LiteralPath $Newtonsoft).Path
    Copy-Item -LiteralPath $Newtonsoft -Destination (Join-Path $folder 'Newtonsoft.Json.dll')
    $sources = @(Get-ChildItem "$PSScriptRoot/../../advisor-mod/Core" -Filter '*.cs' | ForEach-Object FullName)
    $sources += @(Get-ChildItem $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName)
    $sources += (Resolve-Path "$PSScriptRoot/../../advisor-mod/Transport/Client.cs").Path
    $sources += (Resolve-Path "$PSScriptRoot/../../native-combat-action/NativeObservedSelection.cs").Path
    $sources += (Resolve-Path "$PSScriptRoot/../../native-combat-action/NativeRequestPolicy.cs").Path
    $versionSource = Join-Path $folder 'ProbeVersion.cs'
    & (Join-Path $PSScriptRoot '../../combat-probe/generate-probe-version.ps1') -Output $versionSource
    $sources += $versionSource
    $exe = Join-Path $folder 'Tests.exe'
    $framework = "$env:windir/Microsoft.NET/Framework64/v4.0.30319"
    & "$framework/csc.exe" /nologo /codepage:65001 "/out:$exe" "/r:$folder/Newtonsoft.Json.dll" "/r:$framework/netstandard.dll" @sources
    if ($LASTEXITCODE) { throw 'C# test compile failed' }
    & $exe "$PSScriptRoot/fixtures"
    if ($LASTEXITCODE) { throw 'C# tests failed' }
} finally {
    if ([IO.Path]::GetDirectoryName($folder).TrimEnd('\') -eq ([IO.Path]::GetTempPath()).TrimEnd('\') -and
        [IO.Path]::GetFileName($folder) -match '^dd2-advisor-test-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $folder -Recurse -Force
    }
}
