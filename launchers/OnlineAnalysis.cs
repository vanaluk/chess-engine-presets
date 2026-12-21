using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static partial class AnalysisLauncher {
    private static OnlineAnalysis online;

    private static void SetupOnline() {
        if (checking) return;
        try {
            var config = Load(Path.Combine("..","online-tablebase.config"));
            if (Get(config,"enabled","no") != "yes") return;
            string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                        "ChessEnginePresets","tablebase");
            online = new OnlineAnalysis(Get(config,"variations","no") == "yes",
                Get(config,"window","no") == "yes",new TablebaseClient(cache,TablebaseClient.Download),
                Path.Combine(Dir,"tablebase.txt"));
            new Thread(online.Run) { IsBackground = true, Name = "Endgame lookup" }.Start();
        } catch (Exception) { online = null; } // Missing configuration means offline.
    }

    // GUI and engine events enter under WriteLock. Only the background worker
    // reconstructs lines and performs disk or network operations.
    internal sealed class OnlineAnalysis {
        private sealed class Search {
            internal Board Root;
            internal string[] Allowed;
            internal readonly string[] Pv = new string[3];
            internal readonly string[] Stable = new string[3];
            internal readonly DateTime[] Since = new DateTime[3];
            internal readonly Queue<string> Seen = new Queue<string>();
            internal readonly Queue<DateTime> Probes = new Queue<DateTime>();
            internal readonly List<string> Reports = new List<string>();
            internal DateTime Retry;
            internal int Cursor;
        }
        private readonly TablebaseClient client;
        private readonly bool variations;
        private readonly ResultWindow window;
        private volatile Search active;
        private readonly string reportFile;
        private static readonly Regex Number = new Regex(@"\bmultipv\s+(\d+)\b");

        internal OnlineAnalysis(bool variations, bool showWindow, TablebaseClient client, string report) {
            this.client = client;
            this.variations = variations;
            reportFile = report;
            if (showWindow && Environment.UserInteractive) window = new ResultWindow();
        }

        internal void Clear() {
            active = null;
            if (window != null) window.Update(null);
        }

        internal void Stop() { active = null; }

        internal void Start(string position, string go) {
            Clear();
            if (!TreeBudget.CanGrow(go)) return;
            var board = Board.Parse(position);
            if (board == null || board.Count < 6 || (!board.Eligible && !variations)) return;
            var words = Regex.Split(go,@"\s+");
            active = new Search { Root = board, Allowed = words.Length > 2 ? words.Skip(3).ToArray() : null };
        }

        internal void Observe(string info) {
            var s = active;
            if (s == null || s.Root.Eligible) return;
            int slot = 1;
            var match = Number.Match(info);
            if (match.Success && !int.TryParse(match.Groups[1].Value,out slot)) return;
            int i = info.IndexOf(" pv ",StringComparison.Ordinal);
            if (slot >= 1 && slot <= 3 && i >= 0) {
                string pv = info.Substring(i+4).Trim();
                Volatile.Write(ref s.Pv[slot-1],pv);
            }
        }

        private static bool Current(Search s, int slot, string path) {
            if (path == "") return true;
            string pv = Volatile.Read(ref s.Pv[slot]);
            return pv == path || (pv != null && pv.StartsWith(path + " ",StringComparison.Ordinal));
        }

        // Require the prefix through the first eligible ending to stay unchanged
        // for two seconds. Deeper changes after that position do not invalidate it.
        private static Board Pick(Search s, out int slot, out string path) {
            path = "";
            slot = 0;
            if (s.Root.Eligible) return s.Root;
            for (int n=0; n<3; n++) {
                slot = (s.Cursor+n)%3;
                var b = s.Root.FirstEnding(Volatile.Read(ref s.Pv[slot]),out path);
                if (b == null || path != s.Stable[slot]) {
                    s.Since[slot] = DateTime.UtcNow;
                    s.Stable[slot] = path;
                    continue;
                }
                if ((DateTime.UtcNow-s.Since[slot]).TotalSeconds < 2 || s.Seen.Contains(b.Fen())) continue;
                s.Cursor = (slot+1)%3;
                return b;
            }
            return null;
        }

        internal void Tick() {
            var s = active;
            if (s == null || s.Retry > DateTime.UtcNow) return;
            // Leave room for new lines that emerge hours into a long search.
            while (s.Probes.Count > 0 && s.Probes.Peek() <= DateTime.UtcNow.AddHours(-1))
                s.Probes.Dequeue();
            if (s.Probes.Count >= 12) return;
            int slot, wait;
            string path;
            var board = Pick(s,out slot,out path);
            if (board == null || s != active || !Current(s,slot,path)) return;
            bool cached = false;
            Tablebase tb;
            try {
                tb = client.Lookup(board,out cached,out wait);
                if (tb == null) {
                    s.Retry = DateTime.UtcNow.AddSeconds(wait);
                    return;
                }
            } catch (Exception) {
                tb = null;
                s.Retry = DateTime.UtcNow.AddSeconds(65);
            }

            string details = "";
            string summary = tb == null ? "Tablebase unavailable. Local analysis continues." :
                tb.Describe(board,path == "" ? s.Allowed : null,out details);
            string scope = path == "" ? "[TB] " : "[TB-PV] ";
            string source = cached ? " [cache]" : " [Lichess]";
            string headline = path == "" ? "Current position" : "Only after these moves";
            string nl = Environment.NewLine;
            string card = headline + source + nl + (path == "" ? "" : path + nl) + summary +
                (details == "" ? "" : nl + nl + details) + nl + nl + "FEN  " + board.Fen();
            string report;
            lock (WriteLock) {
                if (s != active || !Current(s,slot,path) || exiting) return;
                Notice(scope + (path == "" ? "" : path + " => ") + summary + source);
                if (tb != null) {
                    if (path == "") active = null;
                    if (!cached) s.Probes.Enqueue(DateTime.UtcNow);
                    s.Seen.Enqueue(board.Fen());
                    if (s.Seen.Count > 128) s.Seen.Dequeue();
                    s.Reports.Insert(0,card);
                    if (s.Reports.Count > 12) s.Reports.RemoveAt(12);
                }
                if (window != null && (tb != null || s.Reports.Count == 0)) window.Update(card);
                report = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + nl +
                    "Root FEN  " + s.Root.Fen() + nl + nl + (tb == null ? card + nl + nl : "") +
                    string.Join(nl+nl,s.Reports);
            }
            try { File.WriteAllText(reportFile,report + nl,Encoding.UTF8); }
            catch (IOException) {} catch (UnauthorizedAccessException) {}
        }

        internal void Run() {
            while (!exiting) {
                Thread.Sleep(300);
                try { Tick(); }
                catch (Exception) { Thread.Sleep(1000); } // Optional feature, keep the engine alive.
            }
        }
    }
}
