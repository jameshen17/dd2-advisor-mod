param([Parameter(Mandatory)][string] $Newtonsoft,
      [Parameter(Mandatory)][string] $Output, [switch] $AutoPlay)
$ErrorActionPreference = 'Stop'
$Output = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$framework = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$builder = Join-Path $framework 'csc.exe'
$stage = Join-Path $Output 'render-runtime'
New-Item -ItemType Directory -Force -Path $stage | Out-Null
$source = (Resolve-Path "$PSScriptRoot/render/RenderUi.cs").Path
$libs = @(Get-ChildItem "$PSScriptRoot/../../advisor-mod/Core" -Filter '*.cs' | ForEach-Object FullName)
Copy-Item -LiteralPath $Newtonsoft -Destination "$stage/Newtonsoft.Json.dll"
$versionSource = Join-Path $stage 'ProbeVersion.cs'
& (Join-Path $PSScriptRoot '../../combat-probe/generate-probe-version.ps1') -Output $versionSource
$libs += $versionSource
$exe = Join-Path $stage 'RenderUi.exe'
& $builder /nologo /codepage:65001 "/out:$exe" "/r:$stage/Newtonsoft.Json.dll" "/r:$framework/netstandard.dll" /r:System.Drawing.dll $source @libs
if ($LASTEXITCODE) { throw 'Offline UI render compilation failed' }
if ($AutoPlay) { & $exe $Output --autoplay } else { & $exe $Output }
if ($LASTEXITCODE) { throw 'Offline UI render failed' }
Remove-Item -LiteralPath $exe, $versionSource, "$stage/Newtonsoft.Json.dll"
Remove-Item -LiteralPath $stage
