using System;

internal static class LauncherTests {
    private static void Expect(string want, string actual) {
        if (actual != want) throw new Exception("Expected " + want + ", got " + actual);
    }

    public static int Main() {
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
