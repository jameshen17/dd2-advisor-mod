param(
    [Parameter(Mandatory)][string] $GameDir,
    [string] $Baseline = (Join-Path $PSScriptRoot 'approved.txt'),
    [string] $Candidate
)
# Read metadata only. Neither comparison nor candidate generation approves a build.
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path.TrimEnd('\')
$data = Join-Path $game 'Darkest Dungeon II_Data'
$dll = Join-Path $data 'Managed/IronCrown.dll'
$excel = (Resolve-Path -LiteralPath (Join-Path $data 'StreamingAssets/Excel')).Path
Add-Type -Path (Join-Path $game 'BepInEx/core/Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll)
$actual = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
function Add-Bindings([string] $scope, [string] $owner, [string] $names) {
    $types = @($assembly.MainModule.Types | Where-Object Name -CEQ $owner)
    foreach ($name in $names.Split(' ')) {
        $type = if ($types.Count -eq 1) { $types[0] }
        $key = if ($type) { $type.FullName } else { $owner }
        $members = @($type.Fields + $type.Methods | Where-Object Name -CEQ $name)
        $signature = if ($members.Count -eq 1) {
            $member = $members[0]
            $access = if ($member.IsStatic) { 'static' } else { 'instance' }
            $access + ' ' + $member.FullName
        } else { 'MISSING_OR_AMBIGUOUS' }
        $actual.Add("$scope|${key}::$name", $signature)
    }
}
try {
    $actual.Add('game|sha256', (Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant())
    $actual.Add('game|mvid', $assembly.MainModule.Mvid.ToString())
    $versions = & (Join-Path $PSScriptRoot 'versions.ps1')
    foreach ($key in $versions.Keys) { $actual.Add($key, $versions[$key]) }
    Add-Bindings read 'Singleton`1' m_instance
    Add-Bindings read ModMgr 'mods LoadingMods'
    Add-Bindings read ModInfo 'id modName path on isLoaded type'
    Add-Bindings read BattleStateMachine 'm_BattleTurnOrder m_BattleTeams SetState HandleEventBattlePass HandleEventSelectActor'
    Add-Bindings read BattleTurnOrder 'm_TurnOrder m_TotalTurns m_CurrentTurn m_Round'
    Add-Bindings read MapMgrBhv m_map
    Add-Bindings read Team m_SummonController
    Add-Bindings read ActorInstance 'm_RoundCount ApplyStressDamage get_DeathActorDataId'
    Add-Bindings read ResourceActor 'get_DataClassId m_DeathClassResource'
    Add-Bindings read SkillButtonBhv m_ButtonBhv
    Add-Bindings read CombatActorHitboxBhv 'm_CachedActorBhv m_hitboxImage'
    Add-Bindings read ActorInfoUiBhv m_HealthBarObj
    Add-Bindings read AcademicViewUiBhv m_enemyResistancePosition
    Add-Bindings read ActorBhv m_CachedActorInstance
    Add-Bindings read Battle Destroy
    Add-Bindings read DungeonConfirmationDialogBhv Show
    Add-Bindings read RunManager HandleEventRunGameOver
    Add-Bindings read RunBhv EndRun
    foreach ($type in ('EventSkillFinalizeResults EventBattleResult EventBattleExit EventRunEnded EventActorHealthDamage ' +
        'EventActorHealthHeal EventActorDeath EventStressHeal EventStressTriggerApplied EventTokenAdded EventTokenRemoved ' +
        'EventTokenConsumed EventTokenNegated EventTokenReplaced').Split(' ')) { Add-Bindings read $type Trigger }
    Add-Bindings action ActorInstance SetSelectedSkill
    Add-Bindings action EventBattlePass Trigger
    Add-Bindings action EventSelectActor Trigger
} finally { $assembly.Dispose() }

$tables = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $excel -Recurse -File -Force) {
    if ($file.Extension -ine '.csv') { continue }
    $relative = $file.FullName.Substring($excel.Length + 1).Replace('\','/')
    $tables.Add("table|$relative", (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant())
}
$canonical = @($tables.GetEnumerator() | ForEach-Object { $_.Key + '|' + $_.Value })
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $digest = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($canonical -join "`n") + "`n"))
    $actual.Add('rules|sha256', [BitConverter]::ToString($digest).Replace('-', '').ToLowerInvariant())
} finally { $sha.Dispose() }
$lines = @($actual.GetEnumerator() | ForEach-Object { $_.Key + '|' + $_.Value })
$old = [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Baseline).Path)
if ($Candidate) {
    $output = [IO.Path]::GetFullPath($Candidate)
    if ($output.StartsWith($game + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Write outside the game directory.' }
    $stream = [IO.File]::Open($output, [IO.FileMode]::CreateNew)
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($lines -join "`n") + "`n")
        $stream.Write($bytes, 0, $bytes.Length)
    } finally { $stream.Dispose() }
}
$diff = @(Compare-Object -ReferenceObject $old -DifferenceObject $lines -CaseSensitive)
foreach ($entry in $diff) { Write-Output ($entry.SideIndicator + ' ' + $entry.InputObject) }
if (!$diff) { Write-Output 'Compatible metadata and rule tables.' }
