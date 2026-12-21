"""Run after Start-Test.cmd on a test copy. Never change the original profiles."""
from pathlib import Path
import argparse
import os
import re
import shutil
import tempfile
from smoke import Engine


def check(source, root, ram_only):
    profile = (source / "auto-settings.ini").read_text(encoding="utf-8-sig")
    assert "lc-growth=auto" in profile
    if ram_only:
        profile = profile.replace("lc-paging=ssd", "lc-paging=ram")
    (root / "auto-settings.ini").write_text(profile, encoding="utf-8")
    folder = root / "leela"
    folder.mkdir()
    src = source / "leela"
    for f in src.iterdir():
        if f.is_file() and f.name.endswith((".exe", ".dll", ".gz")):
            try:
                os.link(f, folder / f.name)
            except OSError:
                shutil.copyfile(f, folder / f.name)
    config = (src / "lc0.config").read_text(encoding="utf-8")
    config, n = re.subn(r"(?m)^ramlimit-mb=\d+", "ramlimit-mb=281", config)
    assert n == 1
    (folder / "lc0.config").write_text(config, encoding="utf-8")
    (folder / "launcher.config").write_text("infinite=yes\ntree-max-mb=282\n")
    p = Engine(folder / "lc0.exe")
    try:
        p.send("uci")
        p.until("^uciok$")
        p.send("isready")
        ready = p.until("^readyok$")
        assert "Growth=auto" in ready and "RamLimitMb=281" in ready, ready
        if ram_only:
            assert "Paging=ram" in ready
        print(ready[-400:], flush=True)
        p.send("setoption name RamLimitMb value 9999")
        p.send("position startpos\ngo movetime 50 searchmoves e2e4")
        before = p.until("Lc0 tree extended", 90)
        after = p.until("Lc0 tree limit reached", 30)
        assert "bestmove " not in before + after
        assert "RamLimitMb=282" in before
        p.send("stop")
        tail = p.until("^bestmove ", 15)
        assert "bestmove e2e4" in tail
        after += "\n" + tail
        counts = [int(s) for s in re.findall(r"(?m)^info depth .*? nodes (\d+) ", after)]
        assert counts and min(counts) >= 5400 and max(counts) >= 10000, counts
        history, = folder.glob("analysis-*.log")
        records = history.read_text(encoding="utf-8")
        for value in ("position startpos", "RamLimitMb=281", "RamLimitMb=282", " pv e2e4"):
            assert value in records
        print("Reused live tree, visits", counts[0], "->", counts[-1], flush=True)
        p.send("ucinewgame\nisready")
        p.until("^readyok$")
        p.send("position startpos moves e2e4\ngo nodes 600 searchmoves c7c5")
        bounded = p.until("^bestmove ", 30)
        assert "bestmove c7c5" in bounded and "extended" not in bounded
        p.send("position startpos\ngo infinite searchmoves d2d4")
        p.until("Lc0 tree extended", 60)
        p.send("stop")
        assert "bestmove d2d4" in p.until("^bestmove ", 15)
        p.send("isready")
        assert "bestmove " not in p.until("^readyok$")
        print("Stop, move filters, node limits and history OK")
    finally:
        p.close()


def check_history(source):
    """Use a normal launch with the real budget and a separate test position."""
    folder = source / "leela"
    p = Engine(folder / "lc0.exe")
    try:
        p.send("uci")
        p.until("^uciok$")
        p.send("isready")
        assert "Growth=auto" in p.until("^readyok$")
        old = set(folder.glob("analysis-*.log"))
        p.send("setoption name MultiPV value 3")
        p.send("position startpos moves e2e4 e7e5 g1f3 b8c6 f1b5 a7a6\ngo infinite")
        p.until(r"^info depth .* multipv 3\b.*\bpv ", 90)
        import time
        deadline = time.monotonic() + 80
        history, = set(folder.glob("analysis-*.log")) - old
        while time.monotonic() < deadline:
            content = history.read_text(encoding="utf-8")
            if "multipv 3 pv" in content:
                break
            time.sleep(1)
        else:
            raise AssertionError("No periodic history snapshot")
        assert all(key in content for key in ("pageUsedMiB=", "latency_ms=", "multipv 1 pv", "multipv 2 pv"))
        assert not any(line.startswith("bestmove ") for line in p.log)
        p.send("stop")
        final = p.until("^bestmove ", 30)
        assert final.count("bestmove ") == 1
        assert history.stat().st_size > len(content.encode("utf-8"))
        print("Periodic MultiPV history, page file statistics and final save OK")
    finally:
        p.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--history", action="store_true", help="also exercise the one-minute snapshot")
    args = parser.parse_args()
    for ram_only in (False, True):
        with tempfile.TemporaryDirectory(dir=args.root.resolve()) as tmp:
            check(args.root.resolve(), Path(tmp), ram_only)

    if args.history:
        check_history(args.root.resolve())
