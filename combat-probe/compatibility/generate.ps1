param([string] $Output)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Get-Digest([string] $text) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','').ToLowerInvariant() }
    finally { $hash.Dispose() }
}

# Deliberately independent of the local installation and of compare.ps1.
$approved = '09f19f7e4325070d0639d2b36793211614cb6502118eb1b63b48f45baa826426'
$lines = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'approved.txt'))
if ((Get-Digest (($lines -join "`n") + "`n")) -cne $approved -or $lines -match 'MISSING_OR_AMBIGUOUS') {
    throw 'Unreviewed compatibility manifest.'
}
$values = @{}
foreach ($line in $lines) {
    $kind,$name,$value = $line.Split('|')
    $values.Add("$kind|$name", $value)
}
$sourceVersions = & (Join-Path $PSScriptRoot 'versions.ps1')
foreach ($key in $sourceVersions.Keys) {
    if ($sourceVersions[$key] -cne $values[$key]) { throw "Unreviewed version change: $key" }
}
$bindings = ($lines -match '^(read|action)\|') -join "`n"
$rules = $values['rules|sha256']
if ($rules -cnotmatch '^[a-f0-9]{64}$') { throw 'Missing rule digest.' }

# Pin even same-version mixes across worktrees. Ignore CRLF and absolute paths.
$files = @('combat-probe/*.cs','combat-probe/compatibility/*.cs','native-combat-action/combat-sources.txt','advisor-mod/*.cs',
    'advisor-mod/Bindings/*.cs','advisor-mod/Core/*.cs','advisor-mod/Transport/*.cs','advisor-mod/Ui/*.cs',
    'combat-probe/compatibility/generate.ps1','combat-probe/compatibility/versions.ps1','combat-probe/generate-contract.ps1',
    'combat-probe/generate-probe-version.ps1','combat-probe/build-suite.ps1','combat-probe/build.ps1','advisor-mod/compile.ps1','native-combat-action/build.ps1','native-combat-action/verify-combat.ps1',
    'advisor-mod/protocol/v1.schema.json')
# Match the selected source set. A staged overlay compiles the Native*.cs target.
$overlay = Test-Path -Path (Join-Path $repo 'native-combat-action/NativeInternal-*.cs')
if ($overlay) {
    $files += 'native-combat-action/Native*.cs'
} else {
    $files += @(Get-Content -LiteralPath (Join-Path $repo 'native-combat-action/combat-sources.txt') |
        ForEach-Object { "native-combat-action/$_" })
}
$inputs = [string[]]@(foreach ($pattern in $files) {
    foreach ($file in Get-ChildItem -Path (Join-Path $repo $pattern) -File) {
        if (!$overlay -and $file.Name.EndsWith(".Internal.cs")) { continue }
        $relative = $file.FullName.Substring($repo.Length + 1).Replace('\','/')
        $relative + '|' + (Get-Digest ([IO.File]::ReadAllText($file.FullName).Replace("`r`n","`n")))
    }
})
[Array]::Sort($inputs, [StringComparer]::Ordinal)
$suite = Get-Digest ($approved + "`n" + ($inputs -join "`n"))
$source = @"
namespace DD2ProbeContract {
    internal static class Reviewed {
        internal const string Suite = "$suite";
        internal const string GameMvid = "$($values['game|mvid'])";
        internal const string GameHash = "$($values['game|sha256'])";
        internal const string Rules = "$rules";
        internal const string Probe = "$($values['plugin|probe'])";
        internal const string Native = "$($values['plugin|native'])";
        internal const string Advisor = "$($values['plugin|advisor'])";
        internal const string Protocols = "$($values['protocol|probe'])/$($values['protocol|native'])/$($values['protocol|advisor'])";
        internal const string Bindings = @"$bindings";
    }
}
"@
if ($Output) { [IO.File]::WriteAllText($Output, $source) } else { return $source }
