param(
    [string] $Source = (Join-Path $PSScriptRoot '../windows-mcp/probe_pipe.py'),
    [string] $Output
)
$ErrorActionPreference = 'Stop'
$lines = [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Source).Path)
$definitions = @($lines | Where-Object { $_ -match '^\s*PROBE_VERSION\s*=' })
if ($definitions.Count -ne 1 -or $definitions[0] -cnotmatch '^PROBE_VERSION = "(\d+\.\d+\.\d+)"$') {
    throw 'Expected exactly one well-formed PROBE_VERSION definition.'
}
$version = $Matches[1]
if ($Output) {
    $path = [IO.Path]::GetFullPath($Output)
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    $sourceText = 'namespace DD2ProbeContract { internal static class ProbeVersion { internal const string Value = "' + $version + '"; } }'
    if (!(Test-Path -LiteralPath $path) -or [IO.File]::ReadAllText($path) -cne $sourceText) {
        [IO.File]::WriteAllText($path, $sourceText)
    }
} else { return $version }
