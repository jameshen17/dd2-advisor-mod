param(
    [Parameter(Mandatory)][string] $Cecil,
    [Parameter(Mandatory)][string[]] $Assemblies,
    [string[]] $Sources,
    [string] $NativeVersion
)
$ErrorActionPreference = 'Stop'
[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Cecil).Path) | Out-Null
$badCodepoints = @(
    [string][char]0xfffd,
    ([string][char]0x951f + [char]0x65a4 + [char]0x62f7),
    ([string][char]0x70eb + [char]0x70eb + [char]0x70eb),
    ([string][char]0x5c6f + [char]0x5c6f + [char]0x5c6f),
    ([string][char]0x9286 + [char]0x6fb6 + [char]0x5bb8)
)
$broken = '\?{2,}|' + (($badCodepoints | ForEach-Object { [Regex]::Escape($_) }) -join '|') +
          '|[\u00c2\u00c3][\u0080-\u00bf]|\u00e2[\u0080-\u00bf\u20ac]'
$wording = Join-Path $PSScriptRoot 'private-wording.txt'
$retired = if (Test-Path -LiteralPath $wording) { [IO.File]::ReadAllText($wording).Trim() }
function Assert-PlayerText([string] $Value, [string] $Location) {
    if ($retired -and $Value -match $retired) { throw "Retired player wording at $Location" }
}
function Assert-Text([string] $Value, [string] $Location) {
    if ([Regex]::IsMatch($Value, $broken)) { throw "Corrupt UI text at $Location" }
}
$literals = @'
(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])*'
'@
foreach ($file in $Sources) {
    $source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $file).Path, [Text.UTF8Encoding]::new($false, $true))
    foreach ($token in [Regex]::Matches($source, $literals.Trim())) {
        if (!$token.Value.StartsWith('//') -and !$token.Value.StartsWith('/*')) {
            Assert-Text $token.Value "${file}:$($token.Index)"
        }
    }
}
foreach ($name in @('reasons.py', 'combat.py', 'labels.py')) {
    $source = Join-Path $PSScriptRoot "../../advisor-service/$name"
    Assert-PlayerText ([IO.File]::ReadAllText($source)) $source
}
$readme = Join-Path $PSScriptRoot '../../advisor-mod/README.md'
Assert-PlayerText ([IO.File]::ReadAllText($readme)) $readme
foreach ($file in $Assemblies) {
    $playerAssembly = [IO.Path]::GetFileName($file) -eq 'DD2Advisor.dll'

    $module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $file).Path)
    try {
        if ($NativeVersion -and [IO.Path]::GetFileName($file) -eq 'DD2NativeCombatAction.dll') {
            $type = $module.GetType('NativeCombatAction')
            $plugin = @($type.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' })
            if ($plugin.Count -ne 1 -or $plugin[0].ConstructorArguments[2].Value -cne $NativeVersion) {
                throw 'Native combat action assembly version does not match the package.'
            }
        }
        foreach ($type in $module.GetTypes()) {
            foreach ($field in $type.Fields) {
                if ($field.HasConstant -and $field.Constant -is [string]) {
                    Assert-Text $field.Constant "$file / $($field.FullName)"
                    if ($playerAssembly) { Assert-PlayerText $field.Constant "$file / $($field.FullName)" }
                }
            }
            foreach ($method in $type.Methods) {
                if (!$method.HasBody) { continue }
                foreach ($instruction in $method.Body.Instructions) {
                    if ($instruction.OpCode.Code -eq [Mono.Cecil.Cil.Code]::Ldstr) {
                        Assert-Text $instruction.Operand "$file / $($method.FullName)"
                        if ($playerAssembly) { Assert-PlayerText $instruction.Operand "$file / $($method.FullName)" }
                    }
                }
            }
        }
    } finally { $module.Dispose() }
}
Write-Output 'UI source literals and compiled strings verified'
