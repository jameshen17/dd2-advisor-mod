param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $SuiteDir,
    [Parameter(Mandatory)][string] $OutputDir
)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'check.ps1') -GameDir $GameDir -SuiteDir $SuiteDir
$stage = [IO.Path]::GetFullPath($OutputDir)
if ($stage.StartsWith((Resolve-Path -LiteralPath $GameDir).Path.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $stage)) { throw 'Supply a new fixture directory outside the game.' }
[void][IO.Directory]::CreateDirectory($stage)
# Compile a caller against one surface, then check against a different profile.
$compiler = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$api = Join-Path $stage 'System.Fixture.dll'
$source = Join-Path $stage 'Fixture.cs'
$caller = Join-Path $stage 'Caller.dll'
[IO.File]::WriteAllText($source, 'public class Api { public static void A() {} public static void B() {} } public interface IApi { void C(); }')
& $compiler /nologo /target:library "/out:$api" $source
if ($LASTEXITCODE) { throw 'API fixture build failed.' }
[IO.File]::WriteAllText($source, 'public class Caller { public static void Run(IApi x) { Api.A(); Api.B(); x.C(); } }')
& $compiler /nologo /target:library "/out:$caller" "/r:$api" $source
if ($LASTEXITCODE) { throw 'Caller fixture build failed.' }
[IO.File]::WriteAllText($source, 'public interface IApi {} public class Api {
    public static void A() { throw new System.NotImplementedException(); }
    public static void B() { throw new System.PlatformNotSupportedException("unavailable"); }
}')
& $compiler /nologo /optimize+ /target:library "/out:$api" $source
if ($LASTEXITCODE) { throw 'Runtime fixture build failed.' }
$check = New-Object MonoApiCheck $stage
try {
    $check.Scan($caller)
    foreach ($pattern in 'NotImplementedException.*Api::A','PlatformNotSupportedException.*Api::B',
                          'missing\t.*IApi::C','missing assembly.*System.Object') {
        if (!($check.Rows -match $pattern)) { throw "Undetected Mono incompatibility: $pattern" }
    }
    Write-Host 'PASS missing assembly, missing method and both unsupported stubs rejected'
} finally { $check.Dispose() }
