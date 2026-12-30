param([Parameter(Mandatory)] $SuiteDir, [Parameter(Mandatory)] $Cecil)
$ErrorActionPreference = 'Stop'
Add-Type -Path $Cecil
$verify = Join-Path $PSScriptRoot '../../native-combat-action/verify-combat.ps1'
foreach ($name in 'DD2NativeCombatAction.dll','DD2CombatProbe.dll','DD2Advisor.dll') {
    $m = [Mono.Cecil.ModuleDefinition]::ReadModule((Join-Path $SuiteDir $name))
    try {
        & $verify -Module $m
        $owner = $m.GetTypes() | Where-Object { $_.Methods.Count } | Select-Object -First 1
        $method = $owner.Methods | Where-Object HasBody | Select-Object -First 1
        $game = $m.GetTypeReferences() | Where-Object { $_.Scope.Name -ceq 'IronCrown' } | Select-Object -First 1
        $field = [Mono.Cecil.FieldReference]::new('TestField', $m.TypeSystem.Int32, $game)
        $setter = [Reflection.FieldInfo].GetMethod('SetValue', [type[]]@([object],[object]))
        $il = $method.Body.GetILProcessor()
        foreach ($op in 'Stfld','Stsfld','Callvirt') {
            if ($op -eq 'Callvirt') { $ins = $il.Create([Mono.Cecil.Cil.OpCodes]::Callvirt, $m.ImportReference($setter)) }
            else { $ins = $il.Create([Mono.Cecil.Cil.OpCodes]::$op, $field) }
            $il.Append($ins)
            $blocked = $false
            try { & $verify -Module $m }
            catch { if ($_.Exception.Message -notmatch '^Unexpected write') { throw }; $blocked = $true }
            finally { $il.Remove($ins) }
            if (!$blocked) { throw "Write guard missed $name $op" }
        }
    } finally { $m.Dispose() }
}
Write-Output 'Write guard passed for three plugins and nine rejected mutations.'
