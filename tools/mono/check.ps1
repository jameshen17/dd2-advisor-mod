param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $SuiteDir,
    [string] $Report
)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path.TrimEnd('\')
$cecil = Join-Path $game 'BepInEx/core/Mono.Cecil.dll'
if (-not ('MonoApiCheck' -as [type])) {
    Add-Type -Path $cecil
    Add-Type -Path (Join-Path $PSScriptRoot 'MonoApiCheck.cs') -ReferencedAssemblies $cecil,'System.Core.dll'
}
$check = New-Object MonoApiCheck (Join-Path $game 'Darkest Dungeon II_Data/Managed')
try {
    foreach ($name in 'DD2CombatProbe.dll','DD2NativeCombatAction.dll','DD2Advisor.dll') {
        $check.Scan((Resolve-Path -LiteralPath (Join-Path $SuiteDir $name)).Path)
    }
    if ($Report) {
        $path = [IO.Path]::GetFullPath($Report)
        if ($path.StartsWith($game + '\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $path)) {
            throw 'Choose a new report path outside the game.'
        }
        [IO.File]::WriteAllLines($path, $check.Rows)
    }
    if ($check.Failures) { throw "Mono API check failed for $($check.Failures) references." }
    Write-Host "Mono API check passed for $($check.Rows.Count) references across three plugins."
} finally { $check.Dispose() }
