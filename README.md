# Chess engine presets for long analysis on Windows

This project configures [Lc0](https://lczero.org/) and [Stockfish 19](https://github.com/official-stockfish/Stockfish/releases/tag/sf_19) for UCI analysis, one engine at a time. The desktop target is an RTX 5090 with 32 GiB VRAM and 64 GiB system RAM. The laptop profile was tested on an RTX 5070 Laptop with 8 GiB VRAM and 32 GiB system RAM. The desktop settings are starting values for measurement on that machine.

- [Portable setup guide](package/INSTRUCTIONS.txt)
- [Desktop Lc0](lc0/rtx5090-64gb.config) · [Laptop Lc0](lc0/rtx5070-laptop.config) · [Stockfish launcher](stockfish/stockfish19.config)
- [Windows launcher source](launchers/AnalysisLauncher.cs) · [Benchmark](scripts/Test-Chess.ps1) · [File sources](package/SOURCES.txt)

## Using the portable build

Extract the entire archive. With Arena closed, double-click `Start-Test.cmd` in the package root once for automatic tuning on that computer. The test saves both profiles in `auto-settings.ini` at the top of the extracted folder. Starting an engine only loads its matching profile or uses the built-in defaults. It does not run the benchmark. In Arena or another UCI GUI, add the two programs below as new engines to avoid carrying over old GUI settings.

| UCI program | Use |
| --- | --- |
| `leela\lc0.exe` | Compare candidate moves and alternative plans on the GPU |
| `stockfish19\stockfish19.exe` | Check critical replies and run extended single-line searches on the CPU |

The `*-engine.exe` files are the upstream binaries used by the launchers. The package includes the network, CUDA libraries and full 3–5 piece Syzygy WDL and DTZ sets. Both engines can run offline. By default, the launchers also [check selected endings online](#automatic-endgame-lookups). You can move the folder as a unit. Enable infinite analysis in the GUI. Save the variations to PGN, then unload the first engine before starting the other to release its memory.

When available, supply the move history from the game. In Lc0 classic, [MultiPV displays the best children of the same search tree](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/search/classic/search.cc#L244-L277). Use MultiPV 3 to inspect alternatives and PerPVCounters to see visits per line. Return to total counters when monitoring the tree budget. In [Stockfish](https://github.com/official-stockfish/Stockfish/blob/sf_19/src/search.cpp#L284-L352), each additional line takes search work. Use MultiPV 1 for the deepest check of a candidate. Test its strongest counterplay by moving to the resulting position. Compare moves and evaluations over time within each engine, since the engines compute node counts and depth differently.

### Time controls and search limits

Both launchers default to `infinite=yes` for analysis. Clock fields such as movetime and wtime are removed. An unrestricted timed search becomes `go infinite`. A timed command restricted to one move, e.g. `go movetime 150 searchmoves a2a3`, becomes `go infinite searchmoves a2a3`. Explicit depth, nodes and mate limits survive the conversion. Ponder commands are forwarded unchanged.

For timed play, change the setting to `infinite=no` in `leela\launcher.config` and `stockfish19\stockfish19.config`, then restart. Each launcher writes the latest search event to `analysis-status.txt` beside its executable if the folder is writable. Keep a separate PGN for permanent analysis.

## Memory and CPU settings

The desktop launchers reserve 8 GiB of available RAM when sizing the search at startup. Under 48 GiB installed RAM they select smaller budgets. Without a tuned profile Lc0 then uses the single-stream laptop fallback. This fallback is based on **system RAM**, so choose the laptop preset explicitly if a machine with a small GPU has more RAM. The normal low-RAM guard stops the search after three consecutive checks below 4 GiB. Tuned Lc0 infinite searches with verified SSD paging use the separate thresholds below. Check free memory and paging during a long run. A large file cache or other applications can change the amount available.

**Stockfish.** The default thread count is one less than the number of logical processors, with a minimum of one. The default hash ceiling is 49152 MiB. If 48 GiB is available when the launcher starts on a desktop, that yields a 40 GiB hash. A full 48 GiB hash needs at least 56 GiB available. On smaller systems the hash reserve is 6 GiB. The launcher keeps NumaPolicy at the engine default `auto`, sets Threads before Hash, and skips stale GUI startup values for those options. Changing [NUMA policy or Threads reallocates the hash](https://github.com/official-stockfish/Stockfish/blob/sf_19/src/engine.cpp#L199-L240). Without automatic tuning, later UCI edits to Hash are capped at the startup allocation and `STOCKFISH_THREADS` overrides the thread setting. With a tuned profile, its thread count takes precedence and cached GUI edits to Threads and Hash are ignored. `STOCKFISH_HASH_MB` and `STOCKFISH_SYZYGY` override the corresponding configuration inputs. The engine can replace old hash entries and continue a long search after the table fills.

**Lc0.** The [classic search](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/search/classic/wrapper.cc#L108-L119) calculates a [visit budget](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/search/classic/stoppers/stoppers.cc#L84-L101). With the supplied builds and a two-million-entry cache, the estimate is 280 million bytes for the cache and 184 bytes per visit. At `ramlimit-mb=20000` this allows about 107.17 million visits from a fresh root. The launcher may reduce the limit at startup, using a planning estimate of 450 bytes per visit and another 2 GiB for startup. Actual growth varies by position, cache occupancy and repeated visits. See [Lc0 memory guidance](https://lczero.org/play/troubleshoot/memory/).

### Automatic SSD page file sizing

Double-clicking `Start-Test.cmd` runs the [page file helper](scripts/PageFile.ps1) before the benchmarks. It checks physical RAM, current system commit, the configured Lc0 tree ceiling, the active page file, crash dump policy and free space. It can increase the Windows range for a single standard page file on a verified fixed NTFS SSD. With no page file it considers the system volume. It skips ambiguous, mixed or unsupported layouts and never moves a file to another drive.

If an increase is possible, the helper shows the proposed range and requests administrator approval through Windows UAC. Only the sizing helper requires elevation. It rechecks available resources and switches automatic management to a custom range when needed. Declining leaves Windows settings unchanged and engine tuning continues. A successful change is verified against [Win32_PageFileSetting](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-pagefilesetting). Restart Windows after the test if prompted in `PAGEFILE.txt` or `RESULT.txt`. Windows may defer activation until startup. No automatic restart is performed. The launcher checks active paging again on every launch.

Sizing is a planning estimate. The target includes current system commit, 10 GiB for engine startup and headroom, and 350 bytes per visit at the selected tree ceiling, less physical RAM. The result is rounded up to 4 GiB steps and capped at 256 GiB. The calculation leaves at least 32 GiB or 10 percent of the volume free, whichever is larger. The initial size covers the existing allocation, at least 8 GiB, and on the system drive a conservative RAM + 257 MiB allowance for larger [crash dumps](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/how-to-determine-the-appropriate-page-file-size-for-64-bit-versions-of-windows). The maximum is a growth ceiling. Larger existing sizes are preserved. Disk space and memory demand can change after setup.

The original policy is saved in the administrator-owned registry value `HKLM\SOFTWARE\ChessEnginePresets\PageFileBackup`. A failed write triggers rollback. Windows changes are independent of engine calibration and can persist even if the benchmark is interrupted. Close the engines and use `tools\Restore-Pagefile.cmd` to undo the Windows change separately. The helper leaves later manual edits intact.

Run `powershell.exe -NoProfile -File .\tools\PageFile.ps1 -Action Preview` from the extracted folder for a read-only preview using the standard tree budget. Use `.\Start-Test.cmd -AutoTune` to tune the engines only.

### Growing a live Lc0 tree

Run `Start-Test.cmd` once after installing this release. The script checks the active Windows page files and stores `lc-growth=auto` and `lc-paging=ssd` or `ram` with the selected profile. The [launcher](launchers/Session.cs) checks the volumes again at startup. It requires local volumes reporting no seek penalty and at least 12 GiB free on each. If any check fails, growth is limited by available physical memory. Run `leela\lc0.exe --storage-info` for a read-only diagnostic. Only the setup helper can adjust the [Windows page file](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/introduction-to-the-page-file) size. The engine launchers have read-only access to this configuration. Windows determines when to page and may use little or no SSD space.

On a visit limit during `go infinite`, the launcher sends an internal Stop and consumes the intermediate bestmove. It raises RamLimitMb by up to 2,000 engine MB and repeats the same position and search, preserving searchmoves. Lc0 reuses the live tree. A GUI Stop cancels a pending restart. Depth, node, mate, ponder and custom command-line searches do not participate. The preflight requires a real extension from 281 to 282 engine MB on a small test tree. A missing extension prevents activation.

The [growth policy](launchers/TreeBudget.cs) estimates 512 bytes per added visit. It reserves 3 GiB of remaining Windows commit capacity and, without SSD paging, 4 GiB of available physical RAM. The upper bound `tree-max-mb=120000` in `leela\launcher.config` is an estimate, not an allocation. The guard checks every 1.5 seconds. It stops immediately below 2 GiB of commit headroom or 512 MiB of available RAM. In paging mode three readings below 1 GiB of available RAM also stop the search. Every ten seconds it checks disk space and samples paging-volume latency when available. Six consecutive readings of at least 100 ms with NPS below one fifth of the observed peak stop the search. These are conservative heuristics, not a guarantee against memory pressure.

During tuned infinite analysis, `leela\analysis-*.log` records the position, up to ten current PVs, scores and resource readings about once a minute and at transitions. Keep these private. A latency of -1 means no sample is available. The pageTotalMiB and pageUsedMiB fields cover all Windows processes. The log and PGN preserve lines only. After exiting Lc0 the tree cannot be reloaded. A finite machine cannot guarantee multiple days of uninterrupted growth. At the final visit limit check `analysis-status.txt`, save lines, press Stop and investigate a reply. The launcher never chooses a new position for you.

## Lc0 profiles

| Option | Desktop 5090 | Laptop 5070 |
| --- | ---: | ---: |
| Backend | cuda-fp16 | cuda-fp16 |
| multi_stream | true | false |
| max_batch | 512 | 512 |
| threads | 2 | 2 |
| task-workers | 1 | 0 |
| max-concurrent-searchers | 1 | 1 |
| minibatch-size | 0 | 64 |
| max-prefetch | 32 | 32 |
| nncache | 2000000 | 2000000 |
| ramlimit-mb | 20000 | 8000 |

[Task workers are allocated per search thread](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/search/classic/search.h#L190-L214). The desktop preset uses two search threads and two helpers. A 4/4 configuration creates four search threads and sixteen helpers. [MaxConcurrentSearchers](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/search/classic/search.cc#L1093-L1145) limits batch gathering and releases its slot before network inference. The [CUDA backend](https://github.com/LeelaChessZero/lc0/blob/v0.33.0-rc0/src/neural/backends/cuda/network_cuda.cc#L955-L988) can run overlapping evaluations with multi_stream enabled. Automatic minibatch size uses a backend recommendation. Compare throughput and search results before increasing concurrency.

### Standalone Lc0 installation

Use the full CUDA 12 Windows archive from [0.33.0-rc0](https://github.com/LeelaChessZero/lc0/releases/tag/v0.33.0-rc0) or [0.32.1](https://github.com/LeelaChessZero/lc0/releases/tag/v0.32.1). The portable build pins 0.33.0-rc0, a release candidate. The individual presets also parse on 0.32.1. These versions use different flag names for history filling and both default to fen_only, so the preset omits the flag. Leave CPuct and PolicyTemperature at their engine defaults.

Extract the engine with its full set of DLLs into `C:\lc0`. Save [BT4-it332](https://storage.lczero.org/files/networks-contrib/BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz) under `C:\lc0\nets`. See [Lc0's network recommendations](https://lczero.org/play/networks/bestnets/). Put Syzygy files under `C:\lc0\syzygy\3-4-5`. Copy one of the Lc0 presets to `C:\lc0\lc0.config`, adjusting paths for your installation. Without the launcher, monitor memory manually and reduce the visit limit if necessary. The portable builder rewrites these paths relative to the engine directory.

## Endgame tables

The package builder verifies 145 WDL and 145 DTZ files (983,957,920 bytes). The [manifest](scripts/syzygy-345.sha256) comes from the [Syzygy checksums](https://github.com/niklasf/syzygy-tables.info/blob/master/checksums/sha256). Place optional 6-piece WDL and DTZ files in `syzygy\6-WDL` and `syzygy\6-DTZ`, or list their existing directories one per line in `syzygy-extra.txt` at the package root. Both launchers read that file on startup. The same layout works for 7-WDL and 7-DTZ. The size of a tablebase on disk alone does not determine the RAM limit.

Test a position with `position fen k7/2Q5/K7/8/8/8/8/8 w - - 0 1` followed by `go nodes 900`. Wait for bestmove before quitting. Check for mate in one and positive tbhits. More than one mating move is legal.

## Automatic endgame lookups

During infinite analysis the portable launchers query the [Lichess tablebase](https://github.com/lichess-org/lila-tablebase#http-api) over HTTPS for standard positions with six or seven pieces, counting both kings, and no castling rights. Start the usual launcher and analyze in Arena. No sign-in or additional table files are required. Calibration, ponder and searches with explicit depth, node or mate limits skip the service. The default clock conversion described above still applies.

A separate window displays the outcome, side to move, first move in service order and up to four alternatives. Close the window to suppress popups until reloading the engine. The same lookup also produces a UCI message and a timestamped `tablebase.txt` beside the launcher. Check the root FEN when reading an older report.

- `[TB]` describes the board being analyzed. With `searchmoves`, the overall position result remains visible and the suggested move and its outcome are restricted to the requested moves.
- `[TB-PV]` describes an ending **only if the listed moves are played**. The launcher checks the first eligible position along each of the first three principal variations once its move sequence has remained stable for two seconds. A result for a variation cannot establish the value of the starting position. The launcher never overrides UCI scores, search or bestmove. It does not probe internal nodes or increase engine tbhits.
- DTZ counts half-moves to a pawn move, capture or mate under the tablebase policy. A tilde marks possible rounding. Check the 50-move counter and repetition history before claiming a result. A FEN does not contain earlier repetitions.

**Privacy and controls.** The shipped [online-tablebase.config](package/online-tablebase.config) enables this feature. Each lookup sends the queried FEN, including side to move and counters. PGN, player names and computer profiles stay local. The service can see the requesting IP. Use only where allowed. Set `enabled=no` and reload both engines for fully offline analysis. Missing configuration also disables requests. Set `variations=no` for board-only queries or `window=no` to keep only UCI and file output. The [manual script](scripts/probe-tb.ps1) remains independent.

Both launchers share up to 128 cached replies for 30 days in `%LOCALAPPDATA%\ChessEnginePresets\tablebase`. Requests are serialized, spaced by at least ten seconds and paused for at least 65 seconds on service errors. Each search budgets 12 successful uncached probes per hour. The report retains the last 12 checked endings from that search. Keep reports and caches private. The engine continues locally while the worker waits or retries. Only local Syzygy files are available inside the engine search.

## Automatic tuning on the target PC

Double-click `Start-Test.cmd` with no arguments. The copy in `tools` also works. After the optional administrator prompt for paging, the Windows PowerShell 5.1 script uses the raw engine binaries for timing, with a warm-up and two rounds of three positions per candidate in opposite orders. Allow about 30 minutes on the desktop. All processing is local. Start with the engines closed and at least 6 GiB free on the desktop. A laptop short of memory uses a smaller test hash and can wait up to 30 seconds between trials for memory to be released.

- **Lc0** compares six profiles for a desktop RTX 5090 with 32 GiB VRAM identified by nvidia-smi on GPU 0. They vary search threads, helpers, concurrency, prefetch, minibatch and stream mode. Other hardware uses three single-stream variants.
- **Stockfish** compares physical cores when known, logical processors minus one, and all logical processors. Duplicate counts are tested once. To keep trials comparable the test hash is 512 MiB (128 MiB on a busy laptop). The operational hash and Lc0 visit limits are sized anew at every normal startup.
- **Selection** uses only complete runs with positive depth, nodes, and nodes per second and a valid move. Within each engine, depth and NPS are divided by the best value for the same position and round. Each score is the geometric mean of these ratios with 60% weight on depth and 40% on speed. Within 1% of the top score the lower thread count including helpers wins. This ranks measured performance on the test suite. It cannot establish long-run playing strength or guarantee the best move.
- **Activation** writes a candidate to `auto-settings.pending`. Both launchers must report the correct selection and finish a restricted UCI search. Only then does a single file replacement activate `auto-settings.ini` for both engines. Interrupted or failed checks leave the previous selection intact. The current configuration files, Syzygy paths and analysis clock preferences stay in place. The result is matched to the Windows computer name, logical processor count and rounded total RAM. Run the test again after hardware changes.
- **Recovery** is available via `tools\Restore-Settings.cmd`. It restores the previous selection, or the built-in presets after the first tuning. Earlier selections are stored in `tuning-backups`. The summary `RESULT.txt` is in the package root. Detailed CSVs stay beside the script by default.

### Diagnostic modes

Calling the script with arguments runs diagnostics without applying changes unless `-AutoTune` is specified. To run automatic selection explicitly, use `Start-Test.cmd -AutoTune`. Single-engine and memory modes are measurement only. The Memory run records private memory, working set and available RAM for a fixed reference profile.

~~~powershell
.\scripts\Start-Test.cmd -Root D:\Chess\chess-analysis -Mode Lc0 -Seconds 60 -Rounds 2
.\scripts\Start-Test.cmd -Root D:\Chess\chess-analysis -Mode Stockfish -Seconds 60 -Rounds 2
.\scripts\Start-Test.cmd -Root D:\Chess\chess-analysis -Mode Memory -Seconds 7200
~~~

## Building and testing the portable archive

Use Windows x64, the .NET Framework 4 x64 compiler, Python 3.10+ and curl.exe. Obtain the original engine packages and network from [SOURCES.txt](package/SOURCES.txt). The builder pins the executable and network SHA-256 hashes. Use the extracted Windows x64 Stockfish 19 executable and its license. Paths below are examples. Choose a fresh output directory for every build.

~~~powershell
# Skip the download if you already have the complete files locally.
python -B scripts\fetch_syzygy.py D:\Chess\tables
.\tests\Test-Launcher.ps1
.\tests\Test-AutoSettings.ps1
.\tests\Test-PageFile.ps1
python -B scripts\build_package.py --lc0 D:\Chess\lc0-0.33.0-rc0 --stockfish D:\Chess\stockfish\stockfish-windows-x86-64.exe --license D:\Chess\stockfish\Copying.txt --network D:\Chess\BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz --tables D:\Chess\tables --output D:\Chess\dist
python -m zipfile -e D:\Chess\dist\chess-analysis.zip D:\Chess\unpacked
python -B tests\smoke.py D:\Chess\unpacked\chess-analysis
# Optional network integration test with synthetic positions and the default configuration.
python -B tests\online.py D:\Chess\unpacked\chess-analysis
# Use a disposable copy for the abbreviated calibration and extension test.
D:\Chess\unpacked\chess-analysis\Start-Test.cmd -AutoTune -Seconds 3 -Rounds 1
python -B tests\growth.py D:\Chess\unpacked\chess-analysis --history
~~~

The page file tests simulate Windows changes and recovery without writing any system settings. The unit tests exercise clock conversion, growth limits, physical and virtual memory calculations, profile ranking and recovery. The integration test runs both launchers against the extracted engines, checks searchmoves, Stop, node limits and three- and five-piece tablebase hits, and deliberately triggers a small Lc0 visit limit. It writes status files only inside the test copy. Keep engines, DLLs, weights, tables, archives and generated logs outside Git.
