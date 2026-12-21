"""Assemble a portable Windows installation from local upstream files. No downloads."""
import argparse
from pathlib import Path
import os
import shutil
import subprocess
import zipfile

from fetch_syzygy import checksum, hashes

ROOT = Path(__file__).resolve().parents[1]
PACKAGE_NAME = "chess-analysis"
CSC = Path(os.environ.get("WINDIR", "C:/Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
NET = "BT4-1024x15x32h-swa-6147500-policytune-332.pb.gz"
PINNED = {
    "lc0.exe": "2a62f1cd300610d0d601201d8613ebe12cdc6b904dd880516357fac931181700",
    "stockfish.exe": "45bc8e4969147db9c2eb533810637994619bff0eacc81ccfd9854394901bcbd0",
    NET: "e6ada9d6c4a769bfab3aa0848d82caeb809aa45f83e6c605fc58a31d21bdd618",
}


def compile_exe(path, symbol):
    subprocess.run([str(CSC), "/nologo", "/optimize+", "/target:exe", "/platform:x64",
                    "/codepage:65001", "/reference:System.Runtime.Serialization.dll",
                    "/define:" + symbol, "/out:" + str(path),
                    *(str(p) for p in sorted((ROOT / "launchers").glob("*.cs")))], check=True)


def assemble(args):
    base = args.output / PACKAGE_NAME
    archive = args.output / f"{PACKAGE_NAME}.zip"
    if base.exists() or archive.exists():
        raise FileExistsError("Choose a fresh output directory")
    for name, path in [("lc0.exe", args.lc0 / "lc0.exe"),
                       ("stockfish.exe", args.stockfish), (NET, args.network)]:
        if checksum(path) != PINNED[name]:
            raise ValueError("Unexpected engine/network checksum: " + str(path))
    tables = hashes()
    for name, digest in tables.items():
        if checksum(args.tables / name) != digest:
            raise ValueError("Invalid table: " + name)
    lc, sf = base / "leela", base / "stockfish19"
    tb = base / "syzygy/3-4-5"
    for folder in (lc, sf, tb, base / "tools", base / "source"):
        folder.mkdir(parents=True)
    for name in tables:
        shutil.copyfile(args.tables / name, tb / name)
    for name in ["cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll",
                 "mimalloc-override.dll", "mimalloc-redirect.dll", "mimalloc-LICENSE",
                 "COPYING", "CUDA.txt", "README.txt"]:
        shutil.copyfile(args.lc0 / name, lc / name)
    shutil.copyfile(args.lc0 / "lc0.exe", lc / "lc0-engine.exe")
    shutil.copyfile(args.network, lc / NET)
    shutil.copyfile(args.stockfish, sf / "stockfish19-engine.exe")
    shutil.copyfile(args.license, sf / "Copying.txt")
    compile_exe(lc / "lc0.exe", "LC0")
    compile_exe(sf / "stockfish19.exe", "STOCKFISH")
    preset = (ROOT / "lc0/rtx5090-64gb.config").read_text(encoding="utf-8")
    preset = preset.replace("C:\\lc0\\nets\\", "").replace("C:\\lc0\\syzygy", "..\\syzygy")
    if "weights=" + NET not in preset or r"syzygy-paths=..\syzygy\3-4-5" not in preset:
        raise ValueError("Portable path substitution failed")
    (lc / "lc0.config").write_text(preset, encoding="utf-8")
    for src, dst in [
        ("lc0/launcher.config", lc / "launcher.config"),
        ("stockfish/stockfish19.config", sf / "stockfish19.config"),
        ("package/INSTRUCTIONS.txt", base / "INSTRUCTIONS.txt"),
        ("package/syzygy-extra.txt", base / "syzygy-extra.txt"),
        ("package/SOURCES.txt", base / "SOURCES.txt"),
        ("package/Start-Test.cmd", base / "Start-Test.cmd"),
        ("package/online-tablebase.config", base / "online-tablebase.config"),
        ("scripts/Test-Chess.ps1", base / "tools/Test-Chess.ps1"),
        ("scripts/Start-Test.cmd", base / "tools/Start-Test.cmd"),
        ("scripts/Restore-Settings.cmd", base / "tools/Restore-Settings.cmd"),
        ("scripts/AutoSettings.ps1", base / "tools/AutoSettings.ps1"),
        ("scripts/PageFile.ps1", base / "tools/PageFile.ps1"),
        ("scripts/Restore-Pagefile.cmd", base / "tools/Restore-Pagefile.cmd"),
        ("scripts/syzygy-345.sha256", base / "syzygy/3-4-5.sha256"),
    ]:
        shutil.copyfile(ROOT / src, dst)
    for path in sorted((ROOT / "launchers").glob("*.cs")):
        shutil.copyfile(path, base / "source" / path.name)
    with zipfile.ZipFile(archive, "x") as z:
        for path in sorted(base.rglob("*")):
            if path.is_file():
                mode = zipfile.ZIP_STORED if path.suffix in (".gz", ".rtbw", ".rtbz") else zipfile.ZIP_DEFLATED
                z.write(path, path.relative_to(args.output), compress_type=mode,
                        compresslevel=4 if mode == zipfile.ZIP_DEFLATED else None)
    with zipfile.ZipFile(archive) as z:
        if z.testzip() is not None:
            raise ValueError("ZIP check failed")
    print(checksum(archive), archive)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("lc0", "stockfish", "license", "network", "tables", "output"):
        parser.add_argument("--" + key, type=Path, required=True)
    assemble(parser.parse_args())
