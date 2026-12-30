param([Parameter(Mandatory)][string] $GameDir, [string] $Compiler)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$game = (Resolve-Path -LiteralPath $GameDir).Path
$data = Join-Path $game 'Darkest Dungeon II_Data'
$managed = Join-Path $data 'Managed'
$core = Join-Path $game 'BepInEx/core'
$probe = Join-Path $repo 'combat-probe'
$native = Join-Path $repo 'native-combat-action'
$stage = Join-Path ([IO.Path]::GetTempPath()) ('dd2-guard-' + [Guid]::NewGuid().ToString('N'))
if (!$Compiler) {
    $vswhere = Join-Path $env:ProgramFiles 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (!(Test-Path $vswhere)) { $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe' }
    $Compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
}
try {
    & "$probe/build-suite.ps1" -GameDir $game -OutputDir $stage -Compiler $Compiler
    & "$probe/compatibility/generate.ps1" -Output "$stage/Reviewed.cs"
    $sandbox = Join-Path $stage 'candidate/compatibility'
    New-Item -ItemType Directory -Path $sandbox | Out-Null
    Copy-Item "$probe/compatibility/generate.ps1" $sandbox
    Copy-Item "$probe/compatibility/approved.txt" $sandbox
    Add-Content -LiteralPath "$sandbox/approved.txt" -Value 'table|extra.csv|unknown'
    $blocked = $false
    try { & "$sandbox/generate.ps1" }
    catch { $blocked = $_.Exception.Message -eq 'Unreviewed compatibility manifest.' }
    if (!$blocked) { throw 'An unapproved manifest was accepted.' }
    $refs = @('IronCrown','UnityEngine','UnityEngine.CoreModule','LoadingSequencer','Newtonsoft.Json','netstandard') |
        ForEach-Object { "/r:$managed/$_.dll" }
    & $Compiler /nologo /codepage:65001 "/out:$stage/GuardTests.exe" "/r:$core/BepInEx.dll" @refs "$stage/Reviewed.cs" "$probe/Compatibility.cs" "$probe/ModGuard.cs" "$PSScriptRoot/GuardTests.cs"
    if ($LASTEXITCODE) { throw 'Guard test build failed.' }
    # Run reflection on a runtime that supports default interface methods.
    $runtime = @(dotnet --list-runtimes | ForEach-Object {
        if ($_ -match '^Microsoft\.NETCore\.App (\d+\.\d+\.\d+) ') { [version]$Matches[1] }
    } | Where-Object { $_.Major -ge 6 } | Sort-Object -Descending)[0]
    if (!$runtime) { throw 'The reflection test requires a .NET runtime (6 or newer).' }
    $runtimeConfig = @{runtimeOptions=@{framework=@{name='Microsoft.NETCore.App';version=$runtime.ToString()}}}
    $runtimeConfig | ConvertTo-Json -Depth 4 | Set-Content -Encoding Ascii "$stage/GuardTests.runtimeconfig.json"
    & dotnet "$stage/GuardTests.exe" $stage $managed $core "$data/StreamingAssets/Excel"
    if ($LASTEXITCODE) { throw 'Compatibility tests failed.' }
    $sources = @("$native/CombatOnly.cs", "$native/NativeCombatAction.cs", "$native/NativeAdvisorBattle.cs", "$native/NativeRequestPolicy.cs",
        "$probe/compatibility/TurnGuard.cs", "$probe/ModGuard.cs", "$PSScriptRoot/FakeGame.cs", "$PSScriptRoot/ActionTests.cs")
    $sources += @(Get-ChildItem "$repo/advisor-mod/Core" -Filter "*.cs" | ForEach-Object FullName)
    & $Compiler /nologo /codepage:65001 /nowarn:0169,0649,0414 "/out:$stage/ActionTests.exe" "/r:$managed/Newtonsoft.Json.dll" "/r:$managed/netstandard.dll" @sources
    if ($LASTEXITCODE) { throw 'Action test build failed.' }
    & "$stage/ActionTests.exe" $stage $managed
    if ($LASTEXITCODE) { throw 'Action tests failed.' }
} finally {
    if ([IO.Path]::GetDirectoryName($stage) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stage) -match '^dd2-guard-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
