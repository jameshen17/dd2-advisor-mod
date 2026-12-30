param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $Output,
    [string] $PolicyCommit,
    [string] $ProbeCompiler
)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path
$managed = Join-Path $game 'Darkest Dungeon II_Data/Managed'
$Output = [IO.Path]::GetFullPath($Output)
$relative = $Output.Substring([Math]::Min($Output.Length, $game.Length))
if ($Output.Equals($game, [StringComparison]::OrdinalIgnoreCase) -or
    ($Output.StartsWith($game, [StringComparison]::OrdinalIgnoreCase) -and $relative.StartsWith('\'))) {
    throw 'Build outside the game directory.'
}
$compiler = $ProbeCompiler
if (!$compiler) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
}
if (!$compiler) { throw 'Specify a Roslyn compiler with -ProbeCompiler.' }
$refs = @('IronCrown','netstandard','Newtonsoft.Json','UnityEngine','UnityEngine.CoreModule','UnityEngine.UI',
    'UnityEngine.UIModule','UnityEngine.TextRenderingModule','Unity.InputSystem',
    'UnityEngine.IMGUIModule','Unity.TextMeshPro') | ForEach-Object { "/r:$managed/$_.dll" }
$sources = @('Plugin.cs','AutoBattlePlugin.cs','Core/AdvisorAutoStart.cs','Input.cs','Bindings/Combat.cs','Bindings/ModalInput.cs','Bindings/ProbeStamp.cs','Bindings/ScreenGate.cs',
    'Core/AutoBattle.cs','Core/AutoBattleHistory.cs','Core/ServiceHeartbeat.cs','Core/Anchor.cs','Core/Decision.cs','Core/Hotkeys.cs','Core/Layout.cs','Core/PanelText.cs',
    'Core/MarkerPlan.cs','Core/SnapshotStamp.cs','Core/UiStyle.cs','Core/UiPlan.cs','Core/PanelPlan.cs','Core/SettingsPlan.cs','Core/SettingsState.cs','Core/ModalOwnership.cs','Core/ModalClose.cs','Core/ProbeLayout.cs','Core/Reducer.cs','Transport/Client.cs',
    'Ui/Hud.cs','Ui/Marks.cs','Ui/Projection.cs','Bindings/Settings.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
New-Item -ItemType Directory -Path (Split-Path $Output) -Force | Out-Null
if (!$PolicyCommit) {
    $repo = Split-Path -Parent $PSScriptRoot
    $pins = foreach ($name in Get-Content -LiteralPath (Join-Path $repo 'packaging/runtime/sources.txt')) {
        if ($name -match '^(python|native-combat-action|tools)/') {
            $path = Join-Path $repo $name
            if ($name.EndsWith('.py')) {
                $sourceHash = [Security.Cryptography.SHA256]::Create()
                try {
                    $content = [IO.File]::ReadAllText($path).Replace("`r`n", "`n")
                    [BitConverter]::ToString($sourceHash.ComputeHash([Text.Encoding]::UTF8.GetBytes($content))).Replace('-', '')
                } finally { $sourceHash.Dispose() }
            } else { (Get-FileHash -LiteralPath $path).Hash }
        }
    }
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::ASCII.GetBytes(($pins -join "`n"))
        $PolicyCommit = [BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-', '').Substring(0,12).ToLowerInvariant()
    } finally { $hash.Dispose() }
}
if ($PolicyCommit -notmatch '^[0-9a-f]{7,40}$') { throw 'Invalid policy version.' }
$stage = Join-Path ([IO.Path]::GetTempPath()) ('dd2-probe-contract-' + [Guid]::NewGuid().ToString('N'))
$generate = Join-Path $PSScriptRoot '../combat-probe/generate-contract.ps1'
$metadata = Join-Path $stage 'PolicyMetadata.cs'
try {
    $contract = & $generate -GameDir $game -Directory $stage -Compiler $ProbeCompiler
    [IO.File]::WriteAllText($metadata, '[assembly: System.Reflection.AssemblyDescription("' + $PolicyCommit + '")]')
    & $compiler /nologo /deterministic+ /optimize+ /debug- "/pathmap:$PSScriptRoot=/_/source,$stage=/_/generated" /codepage:65001 /target:library "/out:$Output" "/r:$game/BepInEx/core/BepInEx.dll" "/r:$game/BepInEx/core/0Harmony.dll" @refs @sources $metadata $contract
    if ($LASTEXITCODE) { throw 'Advisor build failed' }
} finally {
    if ((Test-Path -LiteralPath $stage) -and
        [IO.Path]::GetDirectoryName($stage) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stage) -match '^dd2-probe-contract-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
