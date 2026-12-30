param([Parameter(Mandatory)] $Module)
$ErrorActionPreference = 'Stop'

$native = $Module.Name -ceq 'DD2NativeCombatAction.dll'
$probe = $Module.Name -ceq 'DD2CombatProbe.dll'
if (!$native -and !$probe -and $Module.Name -cne 'DD2Advisor.dll') { throw 'Unexpected plugin name.' }
$reads = @('ListUtils::Contains','JsonSerializationUtils::PerFieldToJson','ActorContainerInstance`1::ToJson')
$allowed = @('ActorInstance::SetSelectedSkill', 'EventSelectActor::Trigger', 'EventBattlePass::Trigger')
# Allow only the reviewed cross-plugin bindings, with exact call counts.
$bindings = @{}
if ($native) {
    $bindings['NativeCombatAction::DispatchInput/PropertyInfo::SetValue'] = 2
    $bindings['NativeCombatAction::RefreshAfterItem/MethodBase::Invoke'] = 1
    $bindings['NativeCombatAction::CaptureTerminal/MethodBase::Invoke'] = 1
}
foreach ($type in $Module.GetTypes()) {
    foreach ($method in $type.Methods) {
        if (!$method.HasBody) { continue }
        foreach ($ins in $method.Body.Instructions) {
            $a = $ins.Operand
            if ($a -is [Mono.Cecil.FieldReference] -and $a.DeclaringType.Scope.Name -ceq 'IronCrown' -and
                $ins.OpCode.Name -cin 'stfld','stsfld','ldflda','ldsflda') { throw "Unexpected write to field: $a" }
            if ($a -isnot [Mono.Cecil.MethodReference]) { continue }
            $call = $a.DeclaringType.Name + '::' + $a.Name
            if ($a.DeclaringType.Scope.Name -ceq 'IronCrown' -and $a.Name -cnotmatch '^(get_|Get[A-Z]|Has[A-Z]|Is[A-Z])' -and
                !($probe -and $call -cin $reads) -and !($native -and $call -cin $allowed)) {
                throw "Unexpected write or game operation: $call"
            }
            if (($a.DeclaringType.Namespace -ceq 'System.Reflection' -and $a.Name -cmatch '^(SetValue|SetValueDirect|Invoke|InvokeMember|GetSetMethod)$') -or
                $call -ceq 'Type::InvokeMember') {
                $key = $type.FullName + '::' + $method.Name + '/' + $call
                if (!$bindings[$key]) { throw "Unexpected write or reflection call: $key" }
                $bindings[$key]--
            }
        }
    }
}
if ($bindings.Values -ne 0) { throw 'Missing reviewed binding.' }
if (!$native) { return }

# Check the compiled entry points as well as the source list. Inspect private helpers too.
$api = @('.ctor', 'get_ActionFailure', 'get_AdvisorExclusive', 'get_CompatibilityFailure',
    'get_CompatibilityReady', 'BeginAdvisorBattle', 'EndAdvisorBattle', 'ReadAdvisorBattle',
    'ReadAdvisorReceipt', 'SubmitAdvisorAction')
$type = $Module.GetType('NativeCombatAction')
if (!$type) { throw 'Missing combat action type.' }
$actual = @($type.Methods | Where-Object IsPublic | ForEach-Object Name)
if ($actual.Count -ne $api.Count -or (Compare-Object $api $actual -CaseSensitive)) {
    throw "Unexpected combat action API: $actual"
}
$found = @()
foreach ($member in $Module.GetMemberReferences()) {
    if ($member -isnot [Mono.Cecil.MethodReference]) { continue }
    if ($member.DeclaringType.Namespace -eq 'BepInEx.Configuration' -or $member.Name -ceq 'get_Config') {
        throw 'The combat action component must not load configuration.'
    }
    if ($member.DeclaringType.Scope.Name -cne 'IronCrown' -or $member.Name -cmatch '^(get_|Get[A-Z]|Has[A-Z]|Is[A-Z])') { continue }
    $call = $member.DeclaringType.Name + '::' + $member.Name
    if ($call -cnotin $allowed) { throw "Unexpected game operation: $call" }
    $found += $call
}
if ($found.Count -ne $allowed.Count -or (Compare-Object $allowed $found -CaseSensitive)) {
    throw "Incomplete combat action surface: $found"
}
