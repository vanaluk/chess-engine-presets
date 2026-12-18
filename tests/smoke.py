"""Offline UCI integration tests against the unpacked Windows build (run on a test copy)."""
import argparse
import os
from pathlib import Path
import queue
import re
import subprocess
import threading
import time


class Engine:
    def __init__(self, path, *args):
        env = dict(os.environ, STOCKFISH_THREADS="2", STOCKFISH_HASH_MB="128")
        env.pop("STOCKFISH_SYZYGY", None)
        self.proc = subprocess.Popen([str(path), *args], stdout=subprocess.PIPE,
                                     stderr=subprocess.STDOUT, stdin=subprocess.PIPE,
                                     encoding="utf-8", errors="replace", env=env)
        self.lines = queue.Queue()
        self.log = []
        self.status = path.parent / "analysis-status.txt"
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.proc.stdout:
            self.lines.put(line.strip())
        self.lines.put(None)

    def send(self, command):
        self.proc.stdin.write(command + "\n")
        self.proc.stdin.flush()

    def until(self, pattern, timeout=60):
        end = time.monotonic() + timeout
        group = []
        while time.monotonic() < end:
            try:
                line = self.lines.get(timeout=max(0.01, end-time.monotonic()))
            except queue.Empty:
                break
            if line is None or re.search(r"Unknown command|No such option|CUDA error|^error ", line, re.I):
                raise RuntimeError((line, self.log[-5:]))
            self.log.append(line)
            group.append(line)
            if re.search(pattern, line):
                return "\n".join(group)
        raise TimeoutError((pattern, self.log[-5:]))

    def close(self):
        if self.proc.poll() is None:
            try:
                self.send("quit")
                self.proc.wait(timeout=10)
            finally:
                if self.proc.poll() is None:
                    self.proc.kill()
                    self.proc.wait()
        assert self.proc.returncode == 0, self.proc.returncode


def check(root, name, complete):
    lc = name == "leela"
    exe = root / name / ("lc0.exe" if lc else "stockfish19.exe")
    p = Engine(exe)
    try:
        p.send("uci")
        advertised = p.until("^uciok$")
        assert ("Lc0 v0.33.0-rc0" if lc else "Stockfish 19") in advertised
        if not lc:
            p.send("setoption name Threads value 1\nsetoption name Hash value 16")
        p.send("isready")
        ready = p.until("^readyok$")
        print(name, ready[-650:], flush=True)
        if lc:
            assert "RamLimitMb=" in ready and "Syzygy=off" not in ready
        else:
            sizing = re.search(r"Threads=2 Hash=(\d+) MiB available=(\d+) MiB", ready)
            assert sizing, ready
            actual, available = map(int, sizing.groups())
            # The same 128 MiB request may legitimately be capped on a busy test PC.
            assert actual in {min(128, max(16, available - reserve))
                              for reserve in (6144, 8192)}, (actual, available)
            if complete:
                assert "Found 145 WDL and 145 DTZ" in ready
        p.send("ucinewgame\nisready")
        p.until("^readyok$")
        p.send("position startpos\ngo movetime 150 searchmoves a2a3")
        first = p.until(r"^info depth .* pv a2a3\b", 90)
        assert "bestmove " not in first
        time.sleep(0.7)
        p.send("isready")
        assert "bestmove " not in p.until("^readyok$", 10)
        p.send("stop")
        assert "bestmove a2a3" in p.until("^bestmove ", 15)
        p.send("position startpos\ngo wtime 1000 btime 1000 winc 10 binc 10 movestogo 40 nodes 600 searchmoves h2h3")
        assert "bestmove h2h3" in p.until("^bestmove ", 20)
        p.send("position fen k7/2Q5/K7/8/8/8/8/8 w - - 0 1\ngo nodes 900")
        end = p.until("^bestmove ", 20)
        assert "score mate 1" in end and re.search(r"\btbhits [1-9]\d*", end), end[-400:]
        print(name, "3-man", end.splitlines()[-2:], flush=True)
        if complete:
            p.send("position fen 8/8/8/2k5/8/2K5/2P1R3/6r1 w - - 0 1\ngo nodes 1800")
            end = p.until("^bestmove ", 20)
            print(name, "5-man", end.splitlines()[-2:], flush=True)
            assert re.search(r"\btbhits [1-9]\d*", end)
        print(name, "OK", flush=True)
    finally:
        p.close()


def check_cap(root):
    p = Engine(root / "leela/lc0.exe", "--ramlimit-mb=281")
    try:
        p.send("uci")
        p.until("^uciok$")
        p.send("isready")
        p.until("^readyok$")
        p.send("position startpos\ngo infinite")
        p.until("Lc0 tree limit reached", 90)
        assert "лимит дерева" in p.status.read_text(encoding="utf-8")
        p.send("stop")
        p.until("^bestmove ")
        print("Lc0 memory stopper OK")
    finally:
        p.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--sample-tables", action="store_true")
    args = parser.parse_args()
    for name in ("stockfish19", "leela"):
        check(args.root.resolve(), name, not args.sample_tables)
    check_cap(args.root.resolve())
