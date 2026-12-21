using System;
using System.Text;
using System.Text.RegularExpressions;

// Replay standard UCI moves from the GUI and engine. The engine is responsible
// for legality. Never forward arbitrary input text as part of an HTTP request.
internal sealed class Board {
    private const string Start = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    private static readonly Regex Coordinate = new Regex(@"^[a-h][1-8][a-h][1-8][qrbn]?\z");
    private char[] squares = new char[64];
    private string rights;
    private int ep, fullmove;
    internal int Count, Clock;
    internal bool White;
    internal bool Eligible { get { return Count >= 6 && Count <= 7 && rights == ""; } }

    private static int Index(string name, int i) {
        return name[i] - 'a' + 8 * (name[i+1] - '1');
    }

    internal static Board Parse(string command) {
        if (command == null || command.Length > 65536) return null;
        var tokens = Regex.Split(command.Trim(), @"\s+");
        if (tokens.Length < 2 || tokens[0] != "position") return null;
        bool start = tokens[1] == "startpos";
        int i = start ? 2 : 8;
        if (!start && (tokens[1] != "fen" || tokens.Length < 8)) return null;
        var fen = start ? Start.Split(' ') : new string[6];
        if (!start) Array.Copy(tokens,2,fen,0,6);
        var b = new Board();
        var ranks = fen[0].Split('/');
        if (ranks.Length != 8 || (fen[1] != "w" && fen[1] != "b") ||
            !Regex.IsMatch(fen[2],@"^(-|K?Q?k?q?)$") || !Regex.IsMatch(fen[3],@"^(-|[a-h][36])$") ||
            !int.TryParse(fen[4],out b.Clock) || b.Clock < 0 || b.Clock > 1000000 ||
            !int.TryParse(fen[5],out b.fullmove) || b.fullmove < 1 || b.fullmove > 1000000) return null;
        b.White = fen[1] == "w";
        b.rights = fen[2].Replace("-","");
        b.ep = fen[3] == "-" ? -1 : Index(fen[3],0);
        int wk = 0, bk = 0;
        for (int r=0; r<8; r++) {
            int file = 0;
            foreach (char c in ranks[r]) {
                if (c >= '1' && c <= '8') { file += c - '0'; continue; }
                if (file >= 8 || "prnbqkPRNBQK".IndexOf(c) < 0) return null;
                if (c == 'K') wk++;
                if (c == 'k') bk++;
                b.squares[(7-r)*8 + file++] = c;
                b.Count++;
            }
            if (file != 8) return null;
        }
        if (wk != 1 || bk != 1 || b.Count > 32) return null;
        if (i < tokens.Length && tokens[i++] != "moves") return null;
        for (; i<tokens.Length; i++) if (!b.Play(tokens[i])) return null;
        return b;
    }

    private void Revoke(int square) {
        switch (square) {
            case 0: rights = rights.Replace("Q",""); break;
            case 7: rights = rights.Replace("K",""); break;
            case 56: rights = rights.Replace("q",""); break;
            case 63: rights = rights.Replace("k",""); break;
        }
    }

    internal bool Play(string move) {
        if (move == null || !Coordinate.IsMatch(move)) return false;
        int from = Index(move,0), to = Index(move,2), step = White ? 8 : -8;
        char piece = squares[from], target = squares[to];
        if (piece == 0 || char.IsUpper(piece) != White ||
            (target != 0 && (char.IsUpper(target) == White || char.ToUpperInvariant(target) == 'K'))) return false;
        bool pawn = char.ToUpperInvariant(piece) == 'P';
        bool capture = target != 0;
        if ((move.Length == 5) != (pawn && (to/8 == 0 || to/8 == 7))) return false;
        if (pawn && !capture && from%8 != to%8) {
            if (to != ep || squares[to-step] != (White ? 'p' : 'P')) return false;
            squares[to-step] = '\0';
            capture = true;
        }
        if (char.ToUpperInvariant(piece) == 'K') {
            if (Math.Abs(to-from) == 2) {
                int dir = to > from ? 1 : -1;
                int rook = from + (dir == 1 ? 3 : -4);
                string flag = White ? (dir == 1 ? "K" : "Q") : (dir == 1 ? "k" : "q");
                if (from != (White ? 4 : 60) || !rights.Contains(flag) || capture ||
                    squares[rook] != (White ? 'R' : 'r') || squares[from+dir] != 0) return false;
                squares[from+dir] = squares[rook];
                squares[rook] = '\0';
            }
            rights = White ? rights.Replace("K","").Replace("Q","") : rights.Replace("k","").Replace("q","");
        }
        Revoke(from);
        Revoke(to);
        if (capture) Count--;
        ep = pawn && to-from == 2*step ? from+step : -1;
        Clock = pawn || capture ? 0 : Clock+1;
        if (!White) fullmove++;
        squares[from] = '\0';
        squares[to] = move.Length == 5 ? (White ? char.ToUpperInvariant(move[4]) : move[4]) : piece;
        White = !White;
        return true;
    }

    internal string Fen() {
        var s = new StringBuilder();
        for (int rank=7; rank>=0; rank--) {
            int empty = 0;
            for (int f=0; f<8; f++) {
                char c = squares[rank*8+f];
                if (c == 0) { empty++; continue; }
                if (empty != 0) s.Append(empty);
                empty = 0;
                s.Append(c);
            }
            if (empty != 0) s.Append(empty);
            if (rank != 0) s.Append('/');
        }
        s.Append(White ? " w " : " b ").Append(rights == "" ? "-" : rights).Append(' ');
        if (ep < 0) s.Append('-');
        else s.Append((char)('a'+ep%8)).Append(1+ep/8);
        return s.Append(' ').Append(Clock).Append(' ').Append(fullmove).ToString();
    }

    internal Board FirstEnding(string pv, out string path) {
        path = "";
        if (pv == null || pv.Length > 8192) return null;
        var b = (Board)MemberwiseClone();
        b.squares = (char[])squares.Clone();
        var moves = pv.Split(new[] {' '},StringSplitOptions.RemoveEmptyEntries);
        for (int i=0; i<moves.Length && b.Count>=6; i++) {
            if (!b.Play(moves[i])) return null;
            if (b.Eligible) {
                path = string.Join(" ",moves,0,i+1);
                return b;
            }
        }
        return null;
    }
}
