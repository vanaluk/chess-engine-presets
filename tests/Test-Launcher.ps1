# Run from Windows PowerShell or PowerShell 7 on Windows.
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'launchers'
$sources = @(Get-ChildItem -LiteralPath $source -Filter '*.cs' -File | ForEach-Object FullName)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach ($engine in 'STOCKFISH','LC0') {
    $test = Join-Path ([IO.Path]::GetTempPath()) ("ChessTest-" + [guid]::NewGuid().ToString('N') + ".exe")
    try {
        & $csc /nologo /platform:x64 /codepage:65001 /reference:System.Runtime.Serialization.dll /main:LauncherTests "/define:$engine" "/out:$test" $sources (Join-Path $PSScriptRoot 'LauncherTests.cs')
        if ($LASTEXITCODE -ne 0) { throw "Compiler error ($engine)" }
        & $test
        if ($LASTEXITCODE -ne 0) { throw "Test failed ($engine)" }
    } finally {
        if (Test-Path -LiteralPath $test) { Remove-Item -LiteralPath $test }
    }
}
