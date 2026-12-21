using System;
using System.IO;
using System.Net;
using System.Text;

internal static class LauncherTests {
    private static void Expect(string want, string actual) {
        if (actual != want) throw new Exception("Expected " + want + ", got " + actual);
    }

    private const string Root = "8/5pk1/6p1/8/4P3/6P1/5PK1/8 w - - 0 1";

    private static void CheckBoard() {
        Expect("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1",
               Board.Parse("position startpos moves e2e4").Fen());
        Expect("2kr3r/8/8/8/8/8/8/R4RK1 w - - 6 25",
               Board.Parse("position fen r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 4 24 moves e1g1 e8c8").Fen());
        Expect("N7/7k/8/8/8/8/8/1K6 b - - 0 12",
               Board.Parse("position fen 8/P6k/8/8/8/8/8/1K6 w - - 2 12 moves a7a8n").Fen());
        var eight = Board.Parse("position fen 8/5pk1/6p1/3pP3/8/6P1/5PK1/8 w - d6 0 41");
        string path;
        var seven = eight.FirstEnding("e5d6 g7f6 d6d7",out path);
        Expect("e5d6",path);
        Expect("8/5pk1/3P2p1/8/8/6P1/5PK1/8 b - - 0 41",seven.Fen());
        if (!seven.Eligible || eight.Eligible || eight.Count != 8 ||
            !Board.Parse("position fen 8/5pk1/6p1/8/8/6P1/5PK1/8 w - - 0 1").Eligible ||
            Board.Parse("position fen r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1").Eligible ||
            Board.Parse("position fen 8/8/8/8/8/8/8/8 w - - 0 1") != null ||
            Board.Parse("position startpos moves e2e4 bad") != null ||
            Board.Parse("position fen " + Root + " extra") != null)
            throw new Exception("Incorrect FEN handling");
    }

    private static void CheckTablebase() {
        string json = @"{""category"":""win"",""dtz"":1,""precise_dtz"":1,""moves"":[
            {""uci"":""f2f3"",""san"":""f3"",""category"":""loss""},
            {""uci"":""g3g4"",""san"":""g4"",""category"":""draw""}]}";
        byte[] reply = Encoding.UTF8.GetBytes(json);
        var table = Tablebase.Decode(reply);
        var board = Board.Parse("position fen " + Root);
        string details;
        var text = table.Describe(board,null,out details);
        if (!text.Contains("White wins") || !text.Contains("(f2f3)") || !details.Contains("Draw"))
            throw new Exception(text);
        text = table.Describe(board,new[] {"g3g4"},out details);
        if (!text.Contains("g3g4") || !text.Contains("Draw") || text.Contains("f2f3"))
            throw new Exception(text);
        board.Clock = 100;
        if (!table.Describe(board,null,out details).Contains("50-move")) throw new Exception("Clock");
        Expect("Black wins",Tablebase.Outcome("loss",true));
        Expect("Black wins",Tablebase.Outcome("win",false));
        Expect("Draw under the 50-move rule",Tablebase.Outcome("blessed-loss",false));
        Expect("Draw under the 50-move rule",Tablebase.Outcome("cursed-win",true));
        try {
            Tablebase.Decode(Encoding.UTF8.GetBytes(json.Replace("f2f3",@"f2f3\nbestmove")));
            throw new Exception("Untrusted UCI text accepted");
        } catch (InvalidDataException) {}

        string folder = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        string report = Path.Combine(folder,"tablebase.txt");
        int calls = 0;
        AnalysisLauncher.OnlineAnalysis monitor = null;
        try {
            var client = new TablebaseClient(folder,fen => {
                calls++;
                Expect(Root,fen);
                monitor.Clear(); // Simulate a GUI position change during the HTTP request.
                return reply;
            });
            monitor = new AnalysisLauncher.OnlineAnalysis(true,false,client,report);
            foreach (string go in new[] {"go nodes 10","go depth 2","go ponder infinite","go movetime 500"}) {
                monitor.Start("position fen " + Root,go);
                monitor.Tick();
            }
            monitor.Start("position fen " + Root,"go infinite");
            monitor.Stop();
            monitor.Tick();
            Expect("0",calls.ToString());
            monitor.Start("position fen " + Root,"go infinite");
            monitor.Tick();
            Expect("1",calls.ToString());
            if (File.Exists(report)) throw new Exception("Stale result published");
            monitor.Start("position fen " + Root,"go infinite");
            monitor.Tick();
            monitor.Tick();
            if (!File.ReadAllText(report).Contains("[cache]") || calls != 1)
                throw new Exception("Cached result not reused");

            var offline = new TablebaseClient(Path.Combine(folder,"offline"),fen => {
                calls++;
                throw new WebException("Test interruption");
            });
            monitor = new AnalysisLauncher.OnlineAnalysis(true,false,offline,report);
            monitor.Start("position fen " + Root,"go infinite");
            monitor.Tick();
            monitor.Tick();
            bool cached;
            int wait;
            board.Clock = 0;
            if (!File.ReadAllText(report).Contains("Local analysis continues") ||
                offline.Lookup(board,out cached,out wait) != null || wait < 60 || calls != 2)
                throw new Exception("Missing offline fallback or backoff");
        } finally {
            if (Directory.Exists(folder)) Directory.Delete(folder,true);
        }
        Console.WriteLine("OK: position replay, tablebase perspective, restrictions, stale results, cache and outages.");
    }

    public static int Main() {
        CheckBoard();
        CheckTablebase();
        Expect("go infinite", AnalysisLauncher.RewriteGo("go wtime 9000 btime 8000 winc 40 binc 60 movestogo 22"));
        Expect("go infinite searchmoves a2a3 g1f3", AnalysisLauncher.RewriteGo("go movetime 150 searchmoves a2a3 g1f3"));
        Expect("go infinite searchmoves a2a3", AnalysisLauncher.RewriteGo("  go  searchmoves a2a3\twtime 2 btime 3 "));
        Expect("go nodes 200 searchmoves e2e4", AnalysisLauncher.RewriteGo("go movetime 5 nodes 200 searchmoves e2e4"));
        Expect("go depth 5", AnalysisLauncher.RewriteGo("go wtime 100 depth 5"));
        Expect("go mate 2", AnalysisLauncher.RewriteGo("go mate 2 movetime 100"));
        Expect("go infinite", AnalysisLauncher.RewriteGo("go infinite movetime 100"));
        foreach (var s in new[] {"position startpos", "go", "go infinite", "go depth 8", "go nodes 55",
            "go infinite searchmoves h2h4", "go ponder wtime 20 btime 20", "go movetime", "go movetime invalid"})
            Expect(s, AnalysisLauncher.RewriteGo(s));
        Expect("49152", AnalysisLauncher.HashSize(49152, 58100, 8192).ToString());
        Expect("40960", AnalysisLauncher.HashSize(49152, 49152, 8192).ToString());
        Expect("128", AnalysisLauncher.HashSize(128, 58100, 8192).ToString());
        Expect("20000", AnalysisLauncher.TreeSize(20000, 58100, 8192, 2000000).ToString());
        int smaller = AnalysisLauncher.TreeSize(20000, 12000, 4096, 2000000);
        if (smaller <= 280 || smaller >= 4000)
            throw new Exception("Unexpected low-memory tree limit " + smaller);
        foreach (string bad in new[] {"go", "go ponder infinite", "go infinite depth 8",
            "go infinite nodes 50", "go infinite mate 2", "go movetime 4", "go infinite searchmoves"}) {
            if (TreeBudget.CanGrow(bad)) throw new Exception("Invalid extension: " + bad);
        }
        if (!TreeBudget.CanGrow("go infinite searchmoves e2e4 a7a8q")) throw new Exception("Missing searchmoves");
        Expect("22000", TreeBudget.Next(20000,120000,2000,16000,true,16000,false).ToString());
        Expect("20000", TreeBudget.Next(20000,120000,2000,16000,false,16000,false).ToString());
        Expect("20000", TreeBudget.Next(20000,120000,2000,16000,true,5000,false).ToString());
        Expect("20000", TreeBudget.Next(20000,120000,8000,2050,true,20000,false).ToString());
        Expect("20000", TreeBudget.Next(20000,120000,900,16000,true,16000,false).ToString());
        Expect("20000", TreeBudget.Next(20000,120000,20000,16000,true,16000,true).ToString());
        Expect("120000", TreeBudget.Next(119999,999999,20000,16000,true,16000,false).ToString());
        Expect("282", TreeBudget.Next(281,282,9000,16000,false,0,false).ToString());
        Console.WriteLine("OK: UCI clock handling, explicit limits, searchmoves and memory sizing.");
        return 0;
    }
}
