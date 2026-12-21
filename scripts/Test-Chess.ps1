# Windows PowerShell 5.1. With no switches this script only measures. Start-Test.cmd opts into tuning.
[CmdletBinding()]
param(
  [string]$Root,
  [ValidateSet('All','Lc0','Stockfish','Memory')][string]$Mode = 'All',
  [ValidateRange(2,86400)][int]$Seconds = 30,
  [ValidateRange(1,6)][int]$Rounds = 2,
  [string]$ResultsDir,
  [switch]$AutoTune,
  [switch]$ConfigurePageFile,
  [switch]$Restore
)
$ErrorActionPreference = 'Stop'
if (-not $ResultsDir) { $ResultsDir = $PSScriptRoot }
. (Join-Path $PSScriptRoot 'AutoSettings.ps1')
if ($AutoTune -and ($Restore -or $Mode -ne 'All')) { throw 'Automatic tuning needs a full test of both engines.' }
if ($ConfigurePageFile -and !$AutoTune) { throw 'Page file sizing requires automatic tuning.' }
$pageResult = $null
Add-Type -AssemblyName Microsoft.VisualBasic
$ram = New-Object Microsoft.VisualBasic.Devices.ComputerInfo
if (-not $Root) {
  foreach ($dir in @($PSScriptRoot, (Split-Path -Parent $PSScriptRoot), (Join-Path $PSScriptRoot 'chess-analysis'), (Join-Path (Split-Path -Parent $PSScriptRoot) 'chess-analysis'))) {
    if (Test-Path -LiteralPath (Join-Path $dir 'leela\lc0-engine.exe')) { $Root = $dir; break }
  }
}
if (-not $Root) { throw 'Specify -Root with the path to the extracted package folder.' }
$Root = (Resolve-Path -LiteralPath $Root).Path
$lock = $null
try {
if ($AutoTune -or $Restore) {
  try {
    $lock = [IO.FileStream]::new((Join-Path $Root 'tuning.lock'),[IO.FileMode]::OpenOrCreate,
      [IO.FileAccess]::ReadWrite,[IO.FileShare]::None,4096,[IO.FileOptions]::DeleteOnClose)
  } catch { throw 'Another test is active or the folder is read-only.' }
  if ($Restore) { Undo-ChessProfile $Root; return }
  Assert-EnginesClosed $Root
  Write-Host 'Automatic tuning of Lc0 and Stockfish' -ForegroundColor Cyan
  Write-Host 'Leave this window open and keep Arena closed during the test.'
}
$leela = Join-Path $Root 'leela\lc0-engine.exe'
$fish = Join-Path $Root 'stockfish19\stockfish19-engine.exe'
$net = 'BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$csv = Join-Path $ResultsDir "chess-$stamp.csv"
$trace = Join-Path $ResultsDir "ram-$stamp.csv"
$logical = [Environment]::ProcessorCount
$stopFreeGiB = if ($ram.TotalPhysicalMemory -lt 48GB) { 3 } else { 4 }
$startFree = ($stopFreeGiB + 2) * 1GB
$testHash = 512
if ($Mode -ne 'Memory' -and $ram.TotalPhysicalMemory -lt 48GB -and $ram.AvailablePhysicalMemory -lt 6GB) {
  # Keep the whole comparison on the same smaller hash on a busy laptop.
  $testHash = 128
  $startFree = 3.25GB
  $stopFreeGiB = 2
}
$physical = 0
$cpu = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0','ProcessorNameString','CPU').Trim()
try { $physical = [int]((Get-CimInstance Win32_Processor -ErrorAction Stop | Measure-Object NumberOfCores -Sum).Sum) } catch {}
$gpu = ''
if (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue) {
  $gpu = [string](& nvidia-smi.exe --id=0 --query-gpu=name,memory.total,driver_version --format=csv,noheader,nounits | Select-Object -First 1)
}
$desktop = $gpu -match 'RTX 5090\s*,\s*(\d+)' -and [int]$Matches[1] -ge 30000
Write-Host "$cpu | $physical physical, $logical logical | $gpu"
Write-Host "RAM $([math]::Round($ram.TotalPhysicalMemory/1GB,1)) GiB, available $([math]::Round($ram.AvailablePhysicalMemory/1GB,1)) GiB"
if ($Mode -ne 'Stockfish' -and -not $desktop) { Write-Host 'Using the single-stream CUDA test suite.' }
if ($Mode -ne 'Memory' -and $Seconds -gt 600) { throw 'Use -Mode Memory for long measurements.' }
$positions = [ordered]@{
  Spanish = 'r1bqkbnr/1ppp1ppp/p1n5/1B2p3/4P3/5N2/PPPP1PPP/RNBQK2R w KQkq - 0 4'
  Kiwipete = 'r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1'
  Ending = '8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1'
}
function New-LcTrial($label,$stream,$threads,$workers,$gather,$prefetch,$batch) {
  $opts = "--weights=$net --backend=cuda-fp16 --backend-opts=multi_stream=$stream,max_batch=512 --threads=$threads --task-workers=$workers --max-concurrent-searchers=$gather --max-prefetch=$prefetch --minibatch-size=$batch --nncache=2000000 --ramlimit-mb=20000 --multipv=1 --smart-pruning-factor=0 --move-overhead=0 --show-eps"
  [pscustomobject]@{Engine='Lc0'; Label=$label; Exe=$leela; Options=$opts; Threads=$threads
    Workers=$workers; Stream=$stream; Gather=$gather; Prefetch=$prefetch; Batch=$batch}
}
$trials = @()
if ($Mode -ne 'Stockfish') {
  if (-not (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $leela) $net))) { throw "Missing $net" }
  if ($Mode -eq 'Memory') {
    $Rounds = 1
    $positions = [ordered]@{Spanish=$positions.Spanish}
    if ($desktop) {
      $trials += New-LcTrial 'Memory' true 2 1 1 32 0
    } else {
      $trials += New-LcTrial 'Memory' false 2 0 1 32 64
    }
  } elseif ($desktop) {
    $trials += New-LcTrial 'Original' true 4 4 2 256 0
    $trials += New-LcTrial 'Prefetch32' true 4 4 2 32 0
    $trials += New-LcTrial 'Workers1' true 4 1 2 32 0
    $trials += New-LcTrial 'Light' true 2 1 1 32 0
    $trials += New-LcTrial 'Light192' true 2 1 1 32 192
    $trials += New-LcTrial 'Single' false 2 1 1 32 0
  } else {
    $trials += New-LcTrial 'Laptop64' false 2 0 1 32 64
    $trials += New-LcTrial 'LaptopAuto' false 2 0 1 32 0
    $trials += New-LcTrial 'Laptop4' false 4 4 2 256 64
  }
}
if ($Mode -in @('All','Stockfish')) {
  $counts = @($physical, [math]::Max(1,$logical-1), $logical) | Where-Object {$_ -gt 0} | Select-Object -Unique
  foreach ($n in $counts) {
    $trials += [pscustomobject]@{Engine='Stockfish';Label="SF$n";Exe=$fish;Options='';Threads=$n}
  }
}
foreach ($trial in $trials) { if (-not (Test-Path -LiteralPath $trial.Exe -PathType Leaf)) { throw "Missing $($trial.Exe)" } }
if ($ConfigurePageFile) {
  # Request approval up front. Only the page file helper may run elevated.
  . (Join-Path $PSScriptRoot 'PageFile.ps1') -Action Load
  $budget = 120000
  $cfg = Join-Path $Root 'leela\launcher.config'
  if (Test-Path -LiteralPath $cfg) {
    foreach ($line in [IO.File]::ReadAllLines($cfg)) {
      if ($line -match '^\s*tree-max-mb\s*=\s*([1-9]\d{0,7})\s*$') {
        $budget = [math]::Min(120000,[int]$Matches[1])
      }
    }
  }
  Write-Host 'Checking the Windows page file and available SSD space...'
  $pageResult = Request-PageSetup $budget
  Write-Host $pageResult.Message -ForegroundColor Cyan
  try {
    [IO.File]::WriteAllText((Join-Path $Root 'PAGEFILE.txt'),$pageResult.Message,[Text.UTF8Encoding]::new($true))
  } catch { Write-Warning 'Could not write the page file report.' }
}
function Get-UciNumber([string]$line, [string]$key) {
  if ($line -match ("\b" + $key + " (\d+)")) { return [long]$Matches[1] }
  return $null
}
function Send-UciLine($command) {
  $proc.StandardInput.WriteLine($command)
  $proc.StandardInput.Flush()
}
function Read-UciUntil($keyword, [int]$timeout, [switch]$Capture) {
  $captured = [Text.StringBuilder]::new()
  $timer = [Diagnostics.Stopwatch]::StartNew()
  $last = ''
  $recordAt = 0
  $lastNodes = -1
  $changedAt = 0
  $reason = ''
  $read = $proc.StandardOutput.ReadLineAsync()
  while ($timer.Elapsed.TotalSeconds -lt $timeout) {
    $ready = $read.Wait(500)
    if ($ready) {
      $line = $read.Result
      if ($null -eq $line) { throw "Engine closed before $keyword" }
      if ($Capture) { [void]$captured.AppendLine($line) }
      if ($line -match '^id name (.+)') { $script:versionName = $Matches[1] }
      if ($line -match '^(Unknown command|No such option|ERROR|Exception|error )') { throw $line }
      if ($line -match '^info depth .* nodes \d+' -and $line -match ' pv \S') { $last = $line }
      if ($line.StartsWith($keyword)) { return [pscustomobject]@{Info=$last;Answer=$line;Reason=$reason;Lines=$captured.ToString()} }
      $read = $proc.StandardOutput.ReadLineAsync()
    }
    $sec = [int][math]::Floor($timer.Elapsed.TotalSeconds)
    if ($sec -ge $recordAt) {
      $recordAt = $sec + 2
      $free = [math]::Round($ram.AvailablePhysicalMemory/1GB,2)
      if ($free -lt $stopFreeGiB) { throw 'Low free RAM. Ending this test.' }
      if ($tracking -and $Mode -eq 'Memory' -and $keyword -eq 'bestmove' -and $last) {
        $proc.Refresh()
        $nodes = Get-UciNumber $last 'nodes'
        if ($nodes -ne $lastNodes) { $changedAt = $sec; $lastNodes = $nodes }
        [pscustomobject]@{ElapsedSec=$sec;Nodes=$nodes;PrivateMiB=[math]::Round($proc.PrivateMemorySize64/1MB,1);WorkingSetMiB=[math]::Round($proc.WorkingSet64/1MB,1);AvailableGiB=$free} |
          Export-Csv -LiteralPath $trace -NoTypeInformation -Append -Encoding UTF8
        if ($sec -gt $changedAt+90 -and -not $reason) { $reason='No progress for 90s'; Send-UciLine 'stop' }
        if ($reason -and $sec -gt $changedAt+120) { throw 'Search did not respond to stop.' }
      }
    }
  }
  throw "Timeout waiting for $keyword"
}
function Invoke-ChessTrial($spec,$round) {
  # Windows may reclaim the last engine's working set after the process has exited.
  $wait = [Diagnostics.Stopwatch]::StartNew()
  while ($ram.AvailablePhysicalMemory -lt $startFree -and $wait.Elapsed.TotalSeconds -lt 30) {
    Start-Sleep -Milliseconds 750
  }
  if ($ram.AvailablePhysicalMemory -lt $startFree) { throw 'Insufficient free RAM for another trial.' }
  $proc = New-Object System.Diagnostics.Process
  $proc.StartInfo.FileName = $spec.Exe
  $proc.StartInfo.WorkingDirectory = Split-Path -Parent $spec.Exe
  $proc.StartInfo.Arguments = $spec.Options
  $proc.StartInfo.UseShellExecute = $false
  $proc.StartInfo.CreateNoWindow = $true
  $proc.StartInfo.RedirectStandardInput = $true
  $proc.StartInfo.RedirectStandardOutput = $true
  $proc.StartInfo.RedirectStandardError = $true
  $script:versionName = ''
  if (-not (Start-UciProcess $proc)) { throw "Cannot start $($spec.Exe)" }
  $errorsRead = $proc.StandardError.ReadToEndAsync()
  try {
    Send-UciLine 'uci'
    $null = Read-UciUntil 'uciok' 90
    if ($spec.Engine -eq 'Stockfish') {
      Send-UciLine "setoption name Threads value $($spec.Threads)"
      Send-UciLine "setoption name Hash value $testHash"
      Send-UciLine 'setoption name MultiPV value 1'
      Send-UciLine 'setoption name Move Overhead value 0'
      Send-UciLine 'setoption name UCI_ShowWDL value true'
    }
    Send-UciLine 'isready'
    $null = Read-UciUntil 'readyok' 120
    $tracking = $false
    Send-UciLine 'position startpos'
    Send-UciLine 'go movetime 3000'
    $null = Read-UciUntil 'bestmove' 120
    $tracking = $true
    foreach ($key in $positions.Keys) {
      $script:done++
      Write-Host "[$script:done/$total]  $($spec.Label)  $key  $Seconds s  (round $round of $Rounds)"
      Send-UciLine 'ucinewgame'
      Send-UciLine 'isready'
      $null = Read-UciUntil 'readyok' 90
      Send-UciLine "position fen $($positions[$key])"
      Send-UciLine "go movetime $($Seconds*1000)"
      $reply = Read-UciUntil 'bestmove' ($Seconds + 100)
      $info = $reply.Info
      if (-not $info) { throw "Missing UCI info. $($reply.Answer)" }
      $proc.Refresh()
      $nps = Get-UciNumber $info 'nps'
      $nodes = Get-UciNumber $info 'nodes'
      $depth = Get-UciNumber $info 'depth'
      $move = $reply.Answer.Split(' ')[1]
      $ms = Get-UciNumber $info 'time'
      $status = $reply.Reason
      if (-not $status) { if ($ms -lt $Seconds * 900) { $status = 'Early stop' } else { $status = 'OK' } }
      Write-Host "  $move  $nps nps  depth $depth  $status"
      [pscustomobject]@{
        Version=$script:versionName;Profile=$spec.Label;Round=$round;Position=$key;Move=$move
        Depth=$depth;SelDepth=Get-UciNumber $info 'seldepth';Nodes=$nodes;NPS=$nps;EPS=Get-UciNumber $info 'eps'
        TimeMs=$ms;Status=$status;Hashfull=Get-UciNumber $info 'hashfull';TBHits=Get-UciNumber $info 'tbhits'
        PrivateMiB=[math]::Round($proc.PrivateMemorySize64/1MB,1);AvailableGiB=[math]::Round($ram.AvailablePhysicalMemory/1GB,2)
        Cpu=$cpu;Gpu=$gpu;Logical=$logical;Physical=$physical;Threads=$spec.Threads
        Settings=if($spec.Engine -eq 'Stockfish'){"Hash=$testHash MultiPV=1 NumaPolicy=auto"}else{$spec.Options}
        FEN=$positions[$key];Info=$info
      } | Export-Csv -LiteralPath $csv -NoTypeInformation -Append -Encoding UTF8
    }
  } finally {
    if (-not $proc.HasExited) {
      try { Send-UciLine 'stop'; Send-UciLine 'quit'; $proc.StandardInput.Close() } catch {}
      if (-not $proc.WaitForExit(8000)) { $proc.Kill(); $proc.WaitForExit() }
    }
    if ($errorsRead.Wait(3000) -and $errorsRead.Result -match '(?i)error|failed|unknown|exception|out of memory') {
      Write-Warning ($errorsRead.Result.Split([char]10) | Select-Object -Last 12 | Out-String)
    }
    $proc.Dispose()
  }
}
$script:done = 0
$total = $positions.Count * $Rounds * $trials.Count
$minutes = [Math]::Ceiling(($total * $Seconds + $trials.Count * $Rounds * 8) / 60)
Write-Host "Estimated time $minutes min. Measurements $total."
Write-Host "CSV: $csv"
if ($Mode -eq 'Memory') { Write-Host "RAM trace: $trace" }
$failures = 0
for ($round=1; $round -le $Rounds; $round++) {
  $order = $trials.Clone()
  if ($round % 2 -eq 0) { [array]::Reverse($order) }
  foreach ($spec in $order) {
    try { Invoke-ChessTrial $spec $round } catch {
      $failures++
      Write-Warning "$($spec.Label) failed. $($_.Exception.Message)"
      if ($ram.AvailablePhysicalMemory -lt $startFree) { throw }
    }
  }
}
if (Test-Path -LiteralPath $csv) {
  Import-Csv -LiteralPath $csv | Where-Object Status -eq 'OK' | Group-Object Profile,Position | ForEach-Object {
    [pscustomobject]@{Test=$_.Name;Runs=$_.Count;MeanNPS=[int](($_.Group | Measure-Object NPS -Average).Average);Depths=($_.Group.Depth -join '/');Moves=($_.Group.Move -join '/')}
  } | Format-Table -AutoSize
} else { throw 'There were no completed measurements.' }
Write-Host "CSV: $csv"
if ($AutoTune) {
  if ($failures) { Write-Warning 'Failed profiles will be excluded.' }
  Save-ChessWinners $trials @(Import-Csv -LiteralPath $csv) @($positions.Keys) $Rounds $Root $ram $stamp $pageResult
} elseif ($failures) { throw "$failures tests failed. See warnings above." }
} catch {
  if ($Restore) { Write-Host 'Could not restore the settings.' -ForegroundColor Red }
  elseif ($AutoTune) { Write-Host 'Engine profiles unchanged. Close Arena and other large applications, then try again.' -ForegroundColor Yellow }
  if ($pageResult) { Write-Host $pageResult.Message }
  Write-Host $_.Exception.Message -ForegroundColor Red
  Write-Verbose $_.ScriptStackTrace
  exit 1
} finally {
  if ($null -ne $lock) { $lock.Dispose() }
}
