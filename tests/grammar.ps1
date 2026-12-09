param([string]$ProductPath)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$scratch = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('pisces-grammar-checks-' + [Guid]::NewGuid().ToString('N'))))
$check = Join-Path $scratch.FullName 'GrammarChecks.exe'
$built = Join-Path $scratch.FullName 'Pisces.exe'

try {
    if (!$ProductPath) {
        & (Join-Path $repo 'build.ps1') -OutputPath $built
        $ProductPath = $built
    }
    $ProductPath = (Resolve-Path -LiteralPath $ProductPath).Path
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /codepage:65001 /platform:x64 "/out:$check" (Join-Path $PSScriptRoot 'GrammarChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the grammar checks.' }
    & $check $ProductPath
    if ($LASTEXITCODE -ne 0) { throw 'Grammar checks failed.' }
} finally {
    [IO.File]::Delete($check)
    [IO.File]::Delete($built)
    $scratch.Delete()
}
