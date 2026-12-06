# chess-engine-presets

Optimal parameters for chess engines, starting with Leela Chess Zero.

UCI presets for long analysis. This repository currently covers Leela Chess Zero (Lc0) on NVIDIA RTX: the BT4-it332 network, the `cuda-fp16` backend, and local Syzygy tablebases. The engine binary, the network file, and the tablebases are not stored in git. They are large and are downloaded separately.

Checked on an RTX 5070 Laptop with 8 GB of VRAM, NVIDIA driver 621.47, Windows. Lc0 0.32.1 CUDA 12 runs BT4 on that GPU (compute capability 12.0). `rtx5090-64gb.config` is the same engine and network for an RTX 5090, 64 GB of RAM, and a recent desktop i7, with the GPU fed by two CUDA streams.

## What to download

### Engine

Stable build: [Lc0 0.32.1](https://github.com/LeelaChessZero/lc0/releases/tag/v0.32.1), file `lc0-v0.32.1-windows-gpu-nvidia-cuda12.zip`.

Direct link:

https://github.com/LeelaChessZero/lc0/releases/download/v0.32.1/lc0-v0.32.1-windows-gpu-nvidia-cuda12.zip

Use the **cuda12** archive, not `cpu`, `onnx-dml`, or `nodll`. The `nodll` package does not include the CUDA libraries, and the engine will not start without them. Extract the whole archive. `cublas64_12.dll`, `cublasLt64_12.dll`, `cudart64_12.dll`, and the other files from the package must stay next to `lc0.exe`.

[Lc0 0.33.0-rc0](https://github.com/LeelaChessZero/lc0/releases/tag/v0.33.0-rc0) (`lc0-v0.33.0-rc0-windows-gpu-nvidia-cuda12.zip`) evaluates the same network about 8% faster on the same RTX 5070. It is a release candidate. This repository uses 0.32.1 for an unattended long run. The configs also work with 0.33: the option names are the same.

The NVIDIA driver has to be current. An old driver will not see an RTX 50-series (Blackwell) GPU.

### Network

BT4-it332. This is the network Lc0 sends to TCEC and CCC. The file is about 365 MB:

https://storage.lczero.org/files/networks-contrib/BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz

The list of strong networks, and why this one is first: [Best networks](https://lczero.org/play/networks/bestnets/).

That page also links `BT4-1024x15x32h-swa-6147500.pb.gz` (about 330 MB, without the policy tune). This preset needs the file whose name ends in `policytune-332`. BT5 is weaker than BT4 at the same node count and is slower, so it is not used here. Smaller networks (BT3, T82, and the rest of that table) are for a GPU that cannot hold BT4. BT4 fits on an RTX 5070 with 8 GB and on an RTX 5090.

### Endgame tablebases

Lc0 reads Syzygy only: `.rtbw` (win, draw, or loss), `.rtbz` (distance to a capture, pawn move, or mate), and `.rtbm` when that file is present. It does not read Nalimov tablebases.

File mirror: [tablebase.sesse.net/syzygy](http://tablebase.sesse.net/syzygy/).

| Set | Directory | Size | When to get it |
| --- | --- | --- | --- |
| 3–5 pieces | [3-4-5](http://tablebase.sesse.net/syzygy/3-4-5/) | 939 MiB | Always. Download the whole directory |
| 6-piece WDL | [6-WDL](http://tablebase.sesse.net/syzygy/6-WDL/) | 67.8 GiB | When about 70 GB is free on an SSD. Lc0 probes these files during search |
| 6-piece DTZ | [6-DTZ](http://tablebase.sesse.net/syzygy/6-DTZ/) | 81.4 GiB | When the position being analysed already has 6 pieces |
| 7 pieces | 7-WDL and 7-DTZ | 16.7 TiB | Skip |

Lc0 does not query the online tablebase during search: there are too many probes. A position of up to 7 pieces that is already on the board can be queried through the Lichess API with `scripts/probe-tb.ps1`. Up to 6 pieces, the API also returns depth to mate. That replaces Nalimov for a one-shot lookup, not for the search tree.

## Where to put the files

```text
C:\lc0\
  lc0.exe
  cublas64_12.dll
  cublasLt64_12.dll
  cudart64_12.dll
  the other files from the engine archive
  lc0.config
  nets\
    BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz
  syzygy\
    3-4-5\
      *.rtbw
      *.rtbz
    6-WDL\          optional
```

`lc0.config` is a copy of a preset:

- RTX 5090, 64 GB: [`lc0/rtx5090-64gb.config`](lc0/rtx5090-64gb.config)
- RTX 5070 Laptop, 32 GB: [`lc0/rtx5070-laptop.config`](lc0/rtx5070-laptop.config)

Edit `weights` and `syzygy-paths` if the files are not under `C:\lc0`. On Windows, separate Syzygy directories with a semicolon:

```text
syzygy-paths=C:\lc0\syzygy\3-4-5;C:\lc0\syzygy\6-WDL
```

If 6-piece WDL is installed, lower `ramlimit-mb` to `28000` in the 64 GB preset so Windows can keep hot tablebase pages in the file cache.

## How to load it in a GUI

Any UCI GUI works. Lc0 documents [Nibbler, Banksia, Cute Chess, ChessBase, and others](https://lczero.org/play/gui/). Add the engine as `C:\lc0\lc0.exe`.

Lc0 reads `lc0.config` from its own directory. No extra GUI setting is required while that file sits next to `lc0.exe`. If the config lives elsewhere, set the UCI option `ConfigFile` to its full path.

Two settings are not in the config file:

- **Ponder**, when the GUI can think on the opponent's time. In correspondence chess that uses the opponent's clock.
- Move time is set by the GUI, not by the config. Seven days is `604800000` ms, fourteen days is `1209600000` ms. Many GUIs cannot pass more than about 24 days. When the tree hits `ramlimit-mb`, Lc0 still returns a best move if time remains.

`CPuct` and `PolicyTemperature` are omitted on purpose. The Lc0 0.32.1 defaults are tuned for BT4-it332.

## Filling the RTX 5090 and the i7

Lc0 does not get faster by pinning a thread to every logical processor. The search shares one lock, and the official task-worker heuristic stops at 4 even on a many-core CPU. The 5090 preset therefore uses the CPU only where it keeps the GPU busy:

| Setting | Value | Role |
| --- | --- | --- |
| `backend-opts` | `multi_stream=true,max_batch=512` | Two CUDA streams. The card evaluates one batch while the next is uploaded. `max_batch` keeps each workspace inside 32 GB |
| `threads` | 4 | Search threads that walk the tree and build batches |
| `max-concurrent-searchers` | 2 | Two batches may be in flight, matching the two streams |
| `task-workers` | 4 | Extra CPU threads for tree updates. This is the top of Lc0's own heuristic |
| `minibatch-size` | 0 | The backend picks `2 * SM count`. On an RTX 5090 that is about 340 positions per batch, capped by `max_batch` |
| `max-prefetch` | 256 | Speculative evals so the GPU is not idle when a full batch is not ready yet |

That is 8 CPU threads of real Lc0 work. On a recent i7 the remaining cores are left for Windows, the chess GUI, and reading Syzygy. Raising `threads` toward the full processor count makes those threads wait on each other and the GPU waits with them.

`minibatch-size=0` is already the GPU-sized batch. On the RTX 5070 Laptop, batches from 48 to 192 ran at nearly the same speed once the 72 W limit was hit, so a hand-picked batch did not help. The same rule is what produces the large batch on the 5090.

Do not copy `multi_stream=true` onto the 8 GB laptop preset. With two full workspaces that card sat at about 7.8 GB and the search dropped from about 5,000 nodes/s to about 240. Two threads and a single stream already hold that GPU at its power limit. The laptop file stays at `threads=2`.

If Task Manager on the 5090 shows GPU compute well under about 95% for more than a few seconds, try `threads=6` and `max-concurrent-searchers=3`. If nodes per second fall instead of rising, go back to 4 and 2.

## Why the search runs out of memory

Lc0 keeps the whole search tree in RAM. On an RTX 5070 Laptop, 250,000 nodes from the starting position used about 414 MB (about 1.7 KB per node) in 50 seconds, around 5,000 nodes per second. Of 64 GB, about 45–50 GB can go to the tree, which is on the order of 25–35 million nodes. Past that, `ramlimit-mb` stops new nodes from being added. A week on one position does not grow the tree further. A faster GPU only reaches the same ceiling sooner.

To spend a long time control, search each opponent reply as its own tree. The first run, up to the memory limit, produces the best move and the main line. Then set the position after an alternative reply and search again up to `ramlimit-mb`. `multipv` is 1 in these presets, so the whole memory budget goes to one best move. A separate short run with `multipv=3` shows the neighbouring moves, and each of those lines is shallower.

## Check that it works

From `C:\lc0`, once `lc0.config` is next to `lc0.exe`:

```text
lc0.exe
uci
isready
position fen k7/2Q5/K7/8/8/8/8/8 w - - 0 1
go nodes 300
quit
```

The log should show the network loading, then `Loading Syzygy tablebases`, then `Found ... WDL`. On this position (white king on a6, queen on c7, black king on a8) the expected result is `bestmove c7c8`, mate in one, and `tbhits` greater than zero in the `info` line. If Syzygy does not load, `syzygy-paths` does not point at the directory that contains the `.rtbw` and `.rtbz` files.

A position of up to seven pieces, without local files:

```powershell
powershell -File scripts\probe-tb.ps1 "4k3/8/8/8/8/8/8/4K2Q w - - 0 1"
```

For this queen-versus-king position the API returns `win`, mate in 13 plies, with `Qb7` and `Qh7` as the shortest moves. In the move list, `loss` means the opponent is lost after that move, so the move wins.
