"""Fetch and verify all 290 standard Syzygy WDL and DTZ files for 3-5 men."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
from pathlib import Path
import re
import subprocess
import sys

MANIFEST = Path(__file__).with_name("syzygy-345.sha256")
BASE = "https://tablebase.lichess.ovh/tables/standard/3-4-5-"


def hashes():
    entries = {}
    for line in MANIFEST.read_text(encoding="ascii").splitlines():
        digest, name = line.split()
        if (not re.fullmatch(r"[a-f0-9]{64}", digest)
                or not re.fullmatch(r"K[QRBNP]*vK[QRBNP]*\.rtb[wz]", name)
                or not 9 <= len(name) <= 11):
            raise ValueError(line)
        entries[name] = digest
    if len(entries) != 290 or sum(n.endswith("w") for n in entries) != 145:
        raise ValueError("Incomplete manifest")
    return entries


def checksum(path):
    h = sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1048576), b""):
            h.update(block)
    return h.hexdigest()


def fetch(directory, name, expected):
    path = directory / name
    if path.exists():
        if checksum(path) == expected:
            return
        raise ValueError(f"Checksum mismatch in existing file: {path}")
    url = BASE + ("wdl/" if name.endswith("w") else "dtz/") + name
    tmp = path.with_suffix(path.suffix + ".part")
    subprocess.run(["curl.exe" if sys.platform == "win32" else "curl",
                    "-fsSL", "--proto", "=https", "--retry", "3", "--retry-delay", "3",
                    "--max-time", "180", "--output", str(tmp), url], check=True)
    if checksum(tmp) != expected:
        raise ValueError(f"Unexpected SHA-256: {name}")
    tmp.replace(path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    args.directory.mkdir(parents=True, exist_ok=True)
    files = hashes()
    errors = []
    with ThreadPoolExecutor(max_workers=3) as pool:
        jobs = {n: pool.submit(fetch, args.directory, n, h) for n, h in files.items()}
        for i, (name, job) in enumerate(jobs.items(), 1):
            try:
                job.result()
            except Exception as exc:
                print(exc, flush=True)
                errors.append(name)
            if i % 25 == 0:
                print(f"{i}/{len(files)} checked", flush=True)
    if errors:
        sys.exit(f"Failed files: {errors}")
    print("Verified 145 WDL + 145 DTZ")
