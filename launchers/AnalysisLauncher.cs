// Compile with /define:STOCKFISH for Stockfish 19, otherwise for Lc0.
// Targets the .NET Framework compiler included with Windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal static class AnalysisLauncher {
#if STOCKFISH
    private const string Binary = "stockfish19-engine.exe";
    private const string Settings = "stockfish19.config";
#else
    private const string Binary = "lc0-engine.exe";
    private const string Settings = "launcher.config";
#endif
    private static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly object WriteLock = new object();
    private static volatile bool searching;
    private static bool checking;
    private static volatile bool watchVisits;
    private static volatile bool exiting;
    private static string lastInfo = "";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private static Dictionary<string,string> Load(string name) {
        var config = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in File.ReadAllLines(Path.Combine(Dir, name), Utf8)) {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int eq = line.IndexOf('=');
            if (eq > 0) config[line.Substring(0,eq).Trim()] = line.Substring(eq+1).Trim();
        }
        return config;
    }

    private static string Get(Dictionary<string,string> cfg, string key, string fallback) {
        string s;
        return cfg.TryGetValue(key, out s) ? s : fallback;
    }

    private static int Positive(string text, int fallback) {
        int n;
        return int.TryParse(text, out n) && n > 0 ? n : fallback;
    }

    // Remove only UCI clock fields. Never discard an explicit search restriction.
    internal static string RewriteGo(string line) {
        var tokens = Regex.Split(line.Trim(), @"\s+");
        if (tokens[0] != "go" || Array.IndexOf(tokens,"ponder") >= 0) return line;
        var result = new List<string> { "go" };
        bool timed = false, bounded = false;
        for (int i = 1; i < tokens.Length; i++) {
            switch (tokens[i]) {
                case "wtime": case "btime": case "winc": case "binc":
                case "movestogo": case "movetime":
                    long number;
                    if (i+1 >= tokens.Length || !long.TryParse(tokens[i+1],out number)) return line;
                    i++;
                    timed = true;
                    continue;
                case "depth": case "mate": case "nodes": case "infinite":
                    bounded = true;
                    break;
            }
            result.Add(tokens[i]);
        }
        if (!timed) return line;
        if (!bounded) result.Insert(1, "infinite");
        return string.Join(" ",result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory {
        public uint length, load;
        public ulong total, available, page, freePage, address, freeAddress, ext;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref Memory status);
    private static Memory Snapshot() {
        Memory mem = new Memory();
        mem.length = (uint)Marshal.SizeOf(typeof(Memory));
        if (!GlobalMemoryStatusEx(ref mem)) throw new IOException("Cannot read available RAM.");
        return mem;
    }
    internal static int HashSize(int requested, int available, int reserve) {
        return Math.Min(requested, Math.Max(16, available - reserve));
    }
    internal static int TreeSize(int requested, int available, int reserve, int cache) {
        // The classic stopper estimates 184 bytes/visit plus 140 bytes/cache entry.
        // Reserve a further 2 GiB for startup. The live low-memory check is independent.
        long budget = Math.Max(0, available - reserve - 2048) * 1048576L;
        int cacheMB = (int)(cache * 140L / 1000000L);
        int limit = cacheMB + Math.Max(64, (int)(budget * 184 / 450 / 1000000));
        return Math.Min(requested, limit);
    }

    // One file switches both engines together. Invalid and foreign profiles are ignored.
    // Only the internal preflight command is allowed to read the uncommitted candidate.
    private static Dictionary<string,string> Tuning(bool check, Memory mem) {
        string path = Path.Combine("..", check ? "auto-settings.pending" : "auto-settings.ini");
        if (!check && !File.Exists(Path.Combine(Dir, path))) return null;
        try {
            var t = Load(path);
            if (t["version"] != "1" ||
                !String.Equals(t["host"],Environment.MachineName,StringComparison.OrdinalIgnoreCase) ||
                t["logical"] != Environment.ProcessorCount.ToString() ||
                t["ram-gib"] != ((mem.total + (1UL << 29)) >> 30).ToString() ||
                !Regex.IsMatch(t["lc-profile"], @"^[A-Za-z0-9]+$") ||
                !Regex.IsMatch(t["lc-stream"], @"^(true|false)$") ||
                !Regex.IsMatch(t["lc-threads"], @"^(2|4)$") ||
                !Regex.IsMatch(t["lc-workers"], @"^(0|1|4)$") ||
                !Regex.IsMatch(t["lc-gather"], @"^(1|2)$") ||
                !Regex.IsMatch(t["lc-prefetch"], @"^(32|256)$") ||
                !Regex.IsMatch(t["lc-batch"], @"^(0|64|192)$") ||
                Positive(t["sf-threads"],0) == 0 ||
                Positive(t["sf-threads"],0) > Environment.ProcessorCount)
                throw new InvalidDataException("Tuning file is invalid or belongs to another PC.");
            return t;
        } catch (Exception error) {
            if (check) throw;
            Console.Error.WriteLine("Ignored auto-settings.ini: " + error.Message);
            return null;
        }
    }

    private static void AddTunedOptions(Dictionary<string,string> t, List<string> args) {
        args.Add("--backend-opts=multi_stream=" + t["lc-stream"] + ",max_batch=512");
        args.Add("--threads=" + t["lc-threads"]);
        args.Add("--task-workers=" + t["lc-workers"]);
        args.Add("--max-concurrent-searchers=" + t["lc-gather"]);
        args.Add("--minibatch-size=" + t["lc-batch"]);
        args.Add("--max-prefetch=" + t["lc-prefetch"]);
    }

    private static string Tables(string configured) {
        var candidates = new List<string>(configured.Split(';'));
        string extra = Path.Combine(Dir, "..", "syzygy-extra.txt");
        if (File.Exists(extra)) {
            foreach (string raw in File.ReadAllLines(extra, Utf8)) {
                string value = raw.Trim();
                if (value.Length > 0 && !value.StartsWith("#")) candidates.Add(value);
            }
        }
        foreach (string size in new[] {"6-WDL", "6-DTZ", "7-WDL", "7-DTZ"})
            candidates.Add(@"..\syzygy\" + size);
        var valid = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in candidates) {
            string value = path.Trim();
            if (value.Length == 0) continue;
            string full = Path.GetFullPath(Path.Combine(Dir,value));
            if (!Directory.Exists(full) || !seen.Add(full)) continue;
            if (Directory.GetFiles(full,"*.rtbw").Length > 0 ||
                Directory.GetFiles(full,"*.rtbz").Length > 0) valid.Add(value);
        }
        return string.Join(";",valid);
    }

    private static string Quote(string value) {
        if (value.Length > 0 && value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;
        var b = new StringBuilder("\"");
        int count = 0;
        foreach (char c in value) {
            if (c == '\\') { count++; continue; }
            b.Append('\\', c == '"' ? count*2+1 : count).Append(c);
            count = 0;
        }
        return b.Append('\\',count*2).Append('"').ToString();
    }

    private static void Send(Process p, string line) {
        lock (WriteLock) {
            p.StandardInput.WriteLine(line);
            p.StandardInput.Flush();
        }
    }

    private static void Notice(string text) {
        Console.WriteLine("info string " + text);
        Console.Out.Flush();
    }

    private static void Status(string message) {
        if (checking) return;  // Keep the user's last analysis intact during calibration.
        try {
            File.WriteAllText(Path.Combine(Dir, "analysis-status.txt"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine +
                message + Environment.NewLine + lastInfo + Environment.NewLine, Utf8);
        } catch (IOException) {} catch (UnauthorizedAccessException) {}
    }

    private static void Output(Process p) {
        string line;
        while ((line = p.StandardOutput.ReadLine()) != null) {
            if (line.StartsWith("info depth ") && line.Contains(" pv ")) lastInfo = line;
            if (line.StartsWith("bestmove ") && searching) {
                searching = watchVisits = false;
                Status("Расчёт завершён. " + line);
            }
            Console.WriteLine(line);
            Console.Out.Flush();
        }
    }

    private static void Diagnostics(Process p) {
        string line;
        while ((line = p.StandardError.ReadLine()) != null) {
            if (watchVisits && line.Contains("Reached visits limit")) {
                watchVisits = searching = false;
                Status("Достигнут лимит дерева Lc0. Сохраните вариант и проверьте ответ соперника.");
                Notice("Lc0 tree limit reached. Save the line and analyse a reply.");
            }
            // Never forward the full Lc0 trace into a GUI's unread stderr pipe.
            if (line.Contains("RAM limit ") || line.Contains("Found ") && line.Contains("WDL")
                || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                || line.Contains("Unknown command") || line.Contains("Exception"))
                Console.Error.WriteLine(line);
        }
    }

    private static void Guard(Process p) {
        int low = 0;
        while (!exiting && !p.HasExited) {
            Thread.Sleep(1500);
            if (!searching || Snapshot().available >= 4096UL*1048576) { low = 0; continue; }
            if (++low < 3) continue;
            lock (WriteLock) {
                if (exiting || p.HasExited) return;
                if (!searching) continue;
                searching = false;
                watchVisits = false;
                Status("Мало свободной памяти. Поиск остановлен. Освободите память и перезапустите движок.");
                Notice("Analysis stopped: less than 4 GiB of physical memory available.");
                Send(p, "stop");
            }
        }
    }

    private static int Run(string[] args) {
        var cfg = Load(Settings);
        bool infinite = !Get(cfg, "infinite", "yes").Equals("no", StringComparison.OrdinalIgnoreCase);
        var mem = Snapshot();
        checking = args.Length == 1 && args[0] == "--check-tuning";
        var tuned = Tuning(checking,mem);
        int available = (int)(mem.available / 1048576);
        bool small = mem.total < 48UL * 1024 * 1048576;
        int reserve = small ? 4096 : 8192;
        string tables, preset;
        var options = new List<string>();
        var arguments = new List<string>();
#if STOCKFISH
        int threads = Positive(Environment.GetEnvironmentVariable("STOCKFISH_THREADS"),
            Positive(Get(cfg,"threads","auto"),Math.Max(1,Environment.ProcessorCount-1)));
        if (tuned != null) threads = Positive(tuned["sf-threads"],threads);
        threads = Math.Min(Environment.ProcessorCount,threads);
        int requested = Positive(Environment.GetEnvironmentVariable("STOCKFISH_HASH_MB"),
            Positive(Get(cfg,"hash-mb","49152"),49152));
        // Preflight validates the chosen thread count without reserving a multi-hour hash.
        if (checking) requested = Math.Min(requested,512);
        int hash = HashSize(requested,available,Math.Max(6144,reserve));
        tables = Tables(Environment.GetEnvironmentVariable("STOCKFISH_SYZYGY") ??
                        Get(cfg,"syzygy-paths",""));
        // Keep the engine's default NumaPolicy=auto. Changing it reallocates the hash.
        options.Add("Threads value " + threads);
        options.Add("UCI_ShowWDL value true");
        options.Add("Hash value " + hash);
        preset = "Stockfish Threads=" + threads + " Hash=" + hash + " MiB";
#else
        var lc = Load("lc0.config");
        tables = Tables(Get(lc,"syzygy-paths",""));
        int tree = TreeSize(Positive(Get(lc,"ramlimit-mb","20000"),20000),available,
                           reserve,Positive(Get(lc,"nncache","2000000"),2000000));
        if (tuned != null) {
            AddTunedOptions(tuned, arguments);
        } else if (small) {
            arguments.Add("--backend-opts=multi_stream=false,max_batch=512");
            arguments.Add("--threads=2");
            arguments.Add("--task-workers=0");
            arguments.Add("--max-concurrent-searchers=1");
            arguments.Add("--minibatch-size=64");
            arguments.Add("--max-prefetch=32");
        }
        arguments.Add("--ramlimit-mb=" + tree);
        arguments.Add("--logfile=<stderr>");
        if (!checking) arguments.AddRange(args);
        preset = "Lc0 RamLimitMb=" + tree;
        if (tuned == null) preset += small ? " laptop fallback" : " desktop";
#endif
        if (tuned != null) preset += " Auto=" + tuned["lc-profile"] + "/SF" + tuned["sf-threads"];
        if (tables.Length > 0) options.Add("SyzygyPath value " + tables);
        var start = new ProcessStartInfo {
            FileName = Path.Combine(Dir, Binary),
            WorkingDirectory = Dir,
            Arguments = string.Join(" ", arguments.ConvertAll(Quote)),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };
        using (var p = Process.Start(start)) {
            var stdout = Task.Run(() => Output(p));
            var stderr = Task.Run(() => Diagnostics(p));
            var guard = Task.Run(() => Guard(p));
            var input = Task.Run(() => {
                bool applied = false;
                string raw;
                while ((raw = Console.ReadLine()) != null) {
                    string line = raw.Trim();
                    if (line == "quit") break;
                    if (infinite && line.StartsWith("go")) line = RewriteGo(line);
                    bool go = Regex.IsMatch(line, @"^go(\s|$)");
                    lock (WriteLock) {
                        if (!applied && (line == "isready" || line == "ucinewgame" ||
                                        line.StartsWith("position ") || go)) {
                            foreach (string option in options) Send(p,"setoption name " + option);
                            applied = true;
                            Notice(preset + " available=" + available + " MiB; Syzygy=" +
                                   (tables.Length == 0 ? "off" : tables));
                        }
#if STOCKFISH
                        // Ignore the GUI's cached start-up defaults. Later edits are allowed,
                        // with the same memory ceiling even if an old GUI requests 48 GiB.
                        var setting = Regex.Match(line, @"^setoption\s+name\s+(Hash|Threads)\s+value\s+(\d+)$",
                                                  RegexOptions.IgnoreCase);
                        if (setting.Success) {
                            if (!applied || tuned != null) continue;
                            if (setting.Groups[1].Value.Equals("Hash",StringComparison.OrdinalIgnoreCase))
                                line = "setoption name Hash value " +
                                       Math.Min(hash,Positive(setting.Groups[2].Value,hash));
                        }
#else
                        // A GUI may replay cached defaults after the first isready as well.
                        if (tuned != null && Regex.IsMatch(line,
                            @"^setoption\s+name\s+(Threads|TaskWorkers|MaxConcurrentSearchers|MaxPrefetch|MinibatchSize|BackendOptions|Backend|RamLimitMb)\s+value\b",
                            RegexOptions.IgnoreCase)) continue;
#endif
                        if (go) {
                            lastInfo = "";
                            searching = true;
                            watchVisits = Regex.IsMatch(line, @"\binfinite\b") &&
                                !Regex.IsMatch(line, @"\b(nodes|depth|mate)\b");
                            Status("Идёт анализ. " + preset);
                        } else if (line == "stop" && searching) {
                            searching = watchVisits = false;
                            Status("Анализ остановлен пользователем. " + preset);
                        }
                        Send(p,line);
                    }
                }
                exiting = true;
                if (!p.HasExited) { Send(p,"quit"); p.StandardInput.Close(); }
            });
            try {
                while (!p.WaitForExit(100)) {
                    if (input.IsCompleted || guard.IsFaulted || stdout.IsFaulted || stderr.IsFaulted) {
                        if (!p.WaitForExit(10000)) p.Kill();
                        break;
                    }
                }
                exiting = true;
                p.WaitForExit();
                Task.WaitAll(new[] {stdout,stderr}, 3000);
                if (input.IsFaulted) input.Wait();
                if (guard.IsFaulted) guard.Wait();
                return p.ExitCode;
            } finally {
                exiting = true;
                if (!p.HasExited) p.Kill();
            }
        }
    }

    private static int Main(string[] args) {
        Console.InputEncoding = Utf8;
        Console.OutputEncoding = Utf8;
        try { return Run(args); }
        catch (Exception error) {
            Console.Error.WriteLine(error.GetBaseException().Message);
            return 1;
        }
    }
}
