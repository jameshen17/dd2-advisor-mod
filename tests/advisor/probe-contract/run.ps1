param(
    [Parameter(Mandatory)][string] $GameDir,
    [string] $Compiler,
    [string] $Python = 'python',
    [string[]] $Archive,
    [string] $Report
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$game = (Resolve-Path -LiteralPath $GameDir).Path
$managed = Join-Path $game 'Darkest Dungeon II_Data/Managed'
$core = Join-Path $game 'BepInEx/core'
$stage = Join-Path ([IO.Path]::GetTempPath()) ('dd2-probe-test-' + [Guid]::NewGuid().ToString('N'))
if (!$Compiler) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $Compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
}
if (!$Compiler) { throw 'A Roslyn csc.exe is required.' }
$framework = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'

New-Item -ItemType Directory -Path $stage | Out-Null
try {
    & (Join-Path $repo 'combat-probe/build-suite.ps1') -GameDir $game -OutputDir $stage -Compiler $Compiler

    Write-Output 'PASS combat_only_assembly'
    $capture = @(& (Join-Path $PSScriptRoot 'capture.ps1') -Compiler $Compiler -Managed $managed -Stage $stage)
    $capture | Where-Object { $_ -is [string] } | Out-Host
    if ($capture[-1] -ne 0) { throw 'Independent game-object capture failed.' }


    $original = [IO.File]::ReadAllText((Join-Path $repo 'combat-probe/Probe.cs'))
    $mutated = Join-Path $stage 'ProbeMutation.cs'
    $variant = [regex]::Replace($original, '(?m)^[ \t]*\["auto_self"\] = [^\r\n]+\r?\n', '')
    if ($variant -ceq $original) { throw 'The auto_self mutation is no longer applicable.' }
    [IO.File]::WriteAllText($mutated, $variant)
    $negative = @(& (Join-Path $PSScriptRoot 'capture.ps1') -Compiler $Compiler -Managed $managed -Stage $stage -MutatedProbe $mutated -Case raw_fields)
    if ($negative[-1] -ne 1 -or $negative -notcontains 'FAIL raw_fields: capture.legal[0] keys') {
        throw 'Removing auto_self must fail the independent field test.'
    }
    Write-Output 'PASS removing_auto_self_is_detected'


    $exe = Join-Path $stage 'Contract.exe'
    & (Join-Path $framework 'csc.exe') /nologo "/out:$exe" "/r:$managed/Newtonsoft.Json.dll" "/r:$managed/netstandard.dll" (Join-Path $PSScriptRoot 'Contract.cs')
    if ($LASTEXITCODE) { throw 'Test harness build failed.' }
    $versionScript = Join-Path $repo 'combat-probe/generate-probe-version.ps1'
    $version = & $versionScript
    $duplicateVersion = Join-Path $stage 'duplicate-version.py'
    [IO.File]::WriteAllLines($duplicateVersion, @('PROBE_VERSION = "1.2.3"', 'PROBE_VERSION = "9.9.9"'))
    $rejected = $false
    try { & $versionScript -Source $duplicateVersion | Out-Null }
    catch { $rejected = $_.Exception.Message -eq 'Expected exactly one well-formed PROBE_VERSION definition.' }
    if (!$rejected) { throw 'Duplicate version definitions must fail.' }
    Write-Output 'PASS duplicate_version_rejected'

    $wire = Join-Path $stage 'wire.jsonl'
    & $exe $stage $managed $core $version (Join-Path $stage 'fake-frame.json') $wire
    if ($LASTEXITCODE) { throw 'Real-DLL wire test failed.' }
    $coverageFile = Join-Path $stage 'archive-coverage.json'
    $verify = @((Join-Path $PSScriptRoot 'verify.py'), $wire, $coverageFile)
    foreach ($file in $Archive) { $verify += @('--archive', (Resolve-Path -LiteralPath $file).Path) }
    & $Python -B @verify
    if ($LASTEXITCODE) { throw 'Broker contract test failed.' }


    Add-Type -Path (Join-Path $core 'Mono.Cecil.dll')
    $inputFiles = @('IronCrown','UnityEngine','UnityEngine.CoreModule','LoadingSequencer','Newtonsoft.Json',
        'netstandard','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.TextRenderingModule',
        'Unity.InputSystem','UnityEngine.IMGUIModule','Unity.TextMeshPro') | ForEach-Object { Join-Path $managed "$_.dll" }
    $inputFiles += @('BepInEx', '0Harmony', 'Mono.Cecil') | ForEach-Object { Join-Path $core "$_.dll" }
    $inputFiles += $Compiler, (Join-Path $framework 'csc.exe')
    $hashes = [ordered]@{}
    foreach ($file in $inputFiles) {
        $name = Split-Path -Leaf $file
        if ($hashes.Contains($name)) { $name = "Framework/$name" }
        $hashes[$name] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    }

    $sources = [ordered]@{}
    git -C $repo ls-files --cached --others --exclude-standard -- combat-probe advisor-mod native-combat-action windows-mcp/probe_pipe.py advisor-service/observation.py |
        Where-Object { $_ -notlike '*.Internal.cs' -and ($_ -match '\.(cs|ps1|csproj)$' -or
            $_ -in @('native-combat-action/combat-sources.txt','windows-mcp/probe_pipe.py','advisor-service/observation.py')) } |
        ForEach-Object { $sources[$_] = (Get-FileHash -LiteralPath (Join-Path $repo $_) -Algorithm SHA256).Hash.ToLowerInvariant() }
    $testHashes = [ordered]@{}
    Get-ChildItem -LiteralPath $PSScriptRoot -File |
        Where-Object Name -in @('Contract.cs','CaptureTests.cs','FakeGame.cs','capture.ps1','expected-capture.json','run.ps1','verify.py') |
        ForEach-Object { $testHashes[$_.Name] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    $modules = [ordered]@{}
    foreach ($dll in (Get-ChildItem -LiteralPath $stage -Filter 'DD2*.dll')) {
        $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll.FullName)
        try {
            $modules[$dll.Name] = [ordered]@{
                mvid = $asm.MainModule.Mvid.ToString()
                sha256 = (Get-FileHash -LiteralPath $dll.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            }
        } finally { $asm.Dispose() }
    }
    $archiveHashes = @($Archive | Where-Object { $_ } | ForEach-Object {
        (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()
    })

    $passed = @($capture | Where-Object { $_ -is [string] -and $_.StartsWith('PASS ') } |
        ForEach-Object { $_.Substring(5) })
    $passed += 'combat_only_assembly', 'removing_auto_self_is_detected', 'duplicate_version_rejected', 'real_dll_pipe_reflection_and_pins', 'broker_freshness_duplicates_and_legacy'
    $scalarCount = ($capture | Where-Object { $_ -is [string] -and $_ -match '^CAPTURE_SCALARS=' }) -replace '^CAPTURE_SCALARS=', ''
    $coverage = ConvertFrom-Json ([IO.File]::ReadAllText($coverageFile))
    $result = [ordered]@{
        revision = (git -C $repo rev-parse HEAD)
        policy = (git -C $repo log -1 --format=%h -- python/dd2trainer native-combat-action)
        roslyn = (& $Compiler /version)
        referenceSha256 = $hashes
        sourceSha256 = $sources
        testSha256 = $testHashes
        passed = $passed
        captureScalars = [int]$scalarCount
        archiveSha256 = $archiveHashes
        archiveCoverage = @($coverage.archives | ForEach-Object { $_ })
        approvedBindingsSha256 = (Get-FileHash -LiteralPath (Join-Path $repo 'combat-probe/compatibility/approved.txt')).Hash.ToLowerInvariant()
        suiteManifestSha256 = (Get-FileHash -LiteralPath (Join-Path $stage 'DD2Suite.sha256')).Hash.ToLowerInvariant()
        modules = $modules
    }
    if ($Report) {
        $reportPath = [IO.Path]::GetFullPath($Report)
        if ($reportPath.StartsWith($game.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Write the report outside the game directory.'
        }
        [IO.File]::WriteAllText($reportPath, ($result | ConvertTo-Json -Depth 10))
    }
    $modules | ConvertTo-Json -Depth 3
} finally {
    if ([IO.Path]::GetDirectoryName($stage) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stage) -match '^dd2-probe-test-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
