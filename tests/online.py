"""Live integration test. Sends only the synthetic endings below to Lichess."""
import argparse
from pathlib import Path
import time

from smoke import Engine

ROOT = "8/5pk1/6p1/8/4P3/6P1/5PK1/8 w - - 0 1"
SIX = "8/5pk1/6p1/8/8/6P1/5PK1/8 w - - 0 1"
LINE = "8/5pk1/6p1/3p4/4P3/6P1/5PK1/8 w - - 0 1"
ENDING = "8/5pk1/6p1/3P4/8/6P1/5PK1/8 b - - 0 1"


def check(exe):
    p = Engine(exe)
    try:
        p.send("uci")
        p.until("^uciok$")
        p.send("isready")
        print(exe.name, p.until("^readyok$")[-320:], flush=True)
        for fen, go, pattern, expected in [
            (ROOT, "go infinite", r"^info string \[TB\] .*f2f3", ROOT),
            (SIX, "go infinite", r"^info string \[TB\] .* \(", SIX),
            (LINE, "go infinite searchmoves e4d5", r"^info string \[TB-PV\] e4d5 => .* \(", ENDING),
            (ROOT, "go infinite searchmoves g3g4", r"^info string \[TB\] .*g3g4", ROOT),
        ]:
            p.send(f"position fen {fen}\n{go}")
            answer = p.until(pattern, 35).splitlines()[-1]
            print(answer, flush=True)
            time.sleep(0.65)
            report = (exe.parent / "tablebase.txt").read_text(encoding="utf-8-sig")
            assert "FEN  " + fen in report and "\nFEN  " + expected in report, report
            if "searchmoves g3g4" in go:
                assert "f2f3" not in answer and "[Lichess]" not in answer, answer
            p.send("isready")
            p.until("^readyok$", 10)
            p.send("stop")
            last = p.until("^bestmove ", 15).splitlines()[-1]
            if "searchmoves" in go:
                assert last.split()[1] == go.split()[-1], last
        p.send(f"position fen {ROOT}\ngo nodes 1800")
        assert "[TB" not in p.until("^bestmove ", 20)
        print(exe.name, "OK", flush=True)
    finally:
        p.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    args = parser.parse_args()
    for file in ("stockfish19/stockfish19.exe", "leela/lc0.exe"):
        check(args.root.resolve() / file)
