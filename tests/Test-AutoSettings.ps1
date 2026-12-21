# Offline tests for ranking, rejecting incomplete data, atomic activation and rollback.
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\AutoSettings.ps1')
# Check bytes on the wire even if this test is run from an OEM console.
$original = [Console]::InputEncoding
$reader = [Diagnostics.Process]::new()
try {
    [Console]::InputEncoding = [Text.UTF8Encoding]::new($true)
    $reader.StartInfo.FileName = Join-Path $PSHOME 'powershell.exe'
    if ($PSVersionTable.PSEdition -eq 'Core') { $reader.StartInfo.FileName = Join-Path $PSHOME 'pwsh.exe' }
    $reader.StartInfo.Arguments = '-NoProfile -NonInteractive -Command "[Console]::OpenStandardInput().ReadByte()"'
    $reader.StartInfo.UseShellExecute = $false
    $reader.StartInfo.CreateNoWindow = $true
    $reader.StartInfo.RedirectStandardInput = $true
    $reader.StartInfo.RedirectStandardOutput = $true
    if (-not (Start-UciProcess $reader)) { throw 'Cannot start stdin probe' }
    $reader.StandardInput.WriteLine('uci')
    $reader.StandardInput.Close()
    if (-not $reader.WaitForExit(15000)) { $reader.Kill(); throw 'stdin probe timed out' }
    if ($reader.ExitCode -ne 0 -or $reader.StandardOutput.ReadToEnd().Trim() -ne '117') {
        throw 'The first byte of uci must be the letter u'
    }
    if ([Console]::InputEncoding.GetPreamble().Length -ne 3) { throw 'Console encoding was not restored' }
} finally {
    [Console]::InputEncoding = $original
    $reader.Dispose()
}

function New-Sample($name,$key,$round,$depth,$nps) {
    [pscustomobject]@{Profile=$name;Position=$key;Round=$round;Depth=$depth;NPS=$nps;Move='e2e4';Status='OK';Nodes=5000}
}
$specs = @(
    [pscustomobject]@{Engine='Stockfish';Label='SF8';Threads=8}
    [pscustomobject]@{Engine='Stockfish';Label='SF12';Threads=12}
    [pscustomobject]@{Engine='Stockfish';Label='SF16';Threads=16}
)
$rows = foreach ($round in 1..2) {
    foreach ($key in 'A','B') {
        New-Sample 'SF8' $key $round 30 1000
        New-Sample 'SF12' $key $round 30 1010
        New-Sample 'SF16' $key $round 20 1300
    }
}
function Check-Winner($want) {
    $winner=Select-ChessProfile $specs $rows @('A','B') 2
    if ($winner.Label -ne $want) { throw "Unexpected ranking: $($winner.Label)" }
}
Check-Winner 'SF8'
$rows[0].Status = 'Early stop'
Check-Winner 'SF12'
$rows[1].Position = 'B'
Check-Winner 'SF16'
$rows[2].Depth = 0
$refused = $false
try { Check-Winner 'none' } catch { $refused = $_.Exception.Message -like 'One engine has no complete*' }
if (-not $refused) { throw 'Invalid samples were not rejected' }

$dir = Join-Path ([IO.Path]::GetTempPath()) ('test-presets-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$tmp = Join-Path $dir 'auto-settings.pending'
$current = Join-Path $dir 'auto-settings.ini'
$stamp = '20300101-100000-123'
try {
    [IO.File]::WriteAllText($tmp, "previous=default")
    Set-ChessProfile $dir $tmp 'default'
    # Simulate a failure in the second launcher's preflight. Nothing should become active.
    function Get-ChessStorage { 'mode=ssd volumes=C: diskFreeMiB=24000 commitFreeMiB=26000' }
    function Test-ChessCandidate { throw 'simulated failure' }
    $pair = @(
        [pscustomobject]@{Engine='Lc0';Label='Light';Threads=2;Stream='true';Workers=1;Gather=1;Prefetch=32;Batch=0}
        $specs[1]
    )
    $data = @((New-Sample 'Light' 'A' 1 20 3000),(New-Sample 'SF12' 'A' 1 25 9000000))
    $rejected=$false
    try { Save-ChessWinners $pair $data @('A') 1 $dir ([pscustomobject]@{TotalPhysicalMemory=64GB}) $stamp }
    catch { $rejected = $_.Exception.Message -eq 'simulated failure' }
    if (-not $rejected -or [IO.File]::Exists($tmp) -or [IO.File]::ReadAllText($current) -ne 'previous=default') {
        throw 'Preflight failure must not change live settings'
    }
    [IO.File]::WriteAllText($tmp, "previous=$stamp")
    Set-ChessProfile $dir $tmp $stamp
    if ([IO.File]::ReadAllText($current) -ne "previous=$stamp") { throw 'Replacement failed' }
    Undo-ChessProfile $dir
    if ([IO.File]::ReadAllText($current) -ne 'previous=default') { throw 'Rollback failed' }
    Undo-ChessProfile $dir
    if (Test-Path -LiteralPath $current) { throw 'Default restore failed' }
} finally {
    if (Test-Path -LiteralPath $dir) {
        foreach ($name in @('auto-settings.pending','auto-settings.ini','RESULT.txt')) {
            $file = Join-Path $dir $name
            if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
        }
        $sub = Join-Path $dir 'tuning-backups'
        if (Test-Path -LiteralPath $sub) {
            Get-ChildItem -LiteralPath $sub -File -Filter '*.ini' | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
            [IO.Directory]::Delete($sub)
        }
        [IO.Directory]::Delete($dir)
    }
}
Write-Host 'Auto-tuning tests passed.'
