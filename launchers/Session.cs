using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

internal static partial class AnalysisLauncher {
    // All search transitions and engine writes share WriteLock. An internal stop
    // has exactly one outstanding bestmove. A GUI stop cancels the pending restart.
    private static string[] volumes = new string[0];
    private static bool adaptive, allowPaging, paging, growing;
    private static int initialLimit, treeLimit, ceiling, pendingLimit;
    private static long issued, observed;
    private static string position = "position startpos", activeGo = "";
    private static int latency = -1, slowSamples;
    private static long nps, peakNps;
    private static readonly SortedDictionary<int,string> lines = new SortedDictionary<int,string>();
    private static readonly Stopwatch elapsed = new Stopwatch();
    private static long lastSave, lastSample;
    private static bool historyError;
    private static string historyPath;
    private static long Commit(Memory m) { return (long)(m.freePage / 1048576); }
    private static long Physical(Memory m) { return (long)(m.available / 1048576); }

    private static string StorageInfo() {
        var drives = TreeBudget.PagingVolumes();
        long free = TreeBudget.DiskFree(drives);
        return "mode=" + (free >= TreeBudget.DiskReserve ? "ssd" : "ram") +
            " volumes=" + string.Join(",",drives) + " diskFreeMiB=" + free +
            " commitFreeMiB=" + Commit(Snapshot()) + TreeBudget.PageStats();
    }

    private static void ConfigureGrowth(Dictionary<string,string> tuned, Dictionary<string,string> cfg,
                                        int initial, bool custom) {
        initialLimit = treeLimit = initial;
        ceiling = Math.Min(TreeBudget.Maximum, Positive(Get(cfg,"tree-max-mb","120000"),120000));
        adaptive = !custom && tuned != null && Get(tuned,"lc-growth","off") == "auto";
        if (!adaptive) return;
        allowPaging = Get(tuned,"lc-paging","ram") == "ssd";
        if (allowPaging) volumes = TreeBudget.PagingVolumes();
        paging = allowPaging && TreeBudget.DiskFree(volumes) >= TreeBudget.DiskReserve;
        if (checking) {
            // Exercise a real live restart before activating a new profile.
            initialLimit = treeLimit = 281;
            ceiling = 282;
        }
    }

    private static void SaveEvent(string message) {
        if (checking) return;
        var m = Snapshot();
        string details = message + Environment.NewLine + position + Environment.NewLine +
            "RamLimitMb=" + treeLimit + " NPS=" + nps + " RAM_free_MiB=" + Physical(m) +
            " commit_free_MiB=" + Commit(m) + " SSD_paging=" + (paging ? "on" : "off") +
            " disk_free_MiB=" + TreeBudget.DiskFree(volumes) + " latency_ms=" + latency + TreeBudget.PageStats();
        Status(details);
        if (historyPath == null) return;
        try {
            var record = new List<string> { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), details, activeGo };
            record.AddRange(lines.Values);
            record.Add("");
            File.AppendAllLines(historyPath,record,Utf8);
        } catch (Exception e) {
            if (!(e is IOException || e is UnauthorizedAccessException)) throw;
            if (!historyError) Notice("Analysis history unavailable. Check folder permissions and disk space.");
            historyError = true;
        }
        lastSave = elapsed.ElapsedMilliseconds;
    }

    private static void RecordInfo(string line) {
        lastInfo = line;
        if (online != null) online.Observe(line);
        if (!growing) return;
        var speed = Regex.Match(line,@"\bnps (\d+)");
        if (speed.Success) long.TryParse(speed.Groups[1].Value,out nps);
        var pv = Regex.Match(line,@"\bmultipv (\d+)");
        int index;
        if (!int.TryParse(pv.Groups[1].Value,out index)) index = 1;
        if (index <= 10) lines[index] = line;
    }

    private static void BeginSearch(Process p, string command, string preset) {
        pendingLimit = 0;
        activeGo = command;
        if (online != null) online.Start(position,command);
        watchVisits = TreeBudget.CanGrow(command);
        growing = adaptive && watchVisits;
        if (adaptive && treeLimit != initialLimit && !growing) ResetLimit(p);
        searching = true;
        lastInfo = "";
        issued++;
        lines.Clear();
        historyPath = null;
        if (growing) {
            elapsed.Restart();
            lastSave = lastSample = nps = peakNps = slowSamples = 0;
            historyError = false;
            if (!checking) historyPath = Path.Combine(Dir, "analysis-" +
                DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + p.Id + ".log");
            SaveEvent("Analysis started.");
        } else Status("Analysis started. " + preset);
    }

    private static void ResetLimit(Process p) {
        if (treeLimit != initialLimit) {
            treeLimit = initialLimit;
            Send(p,"setoption name RamLimitMb value " + treeLimit);
        }
    }

    private static void ReachedLimit(Process p) {
        if (!searching || !watchVisits || pendingLimit != 0 || exiting || observed != issued) return;
        int next = treeLimit;
        if (growing) {
            var m = Snapshot();
            next = TreeBudget.Next(treeLimit,ceiling,Physical(m),Commit(m),
                                   paging,TreeBudget.DiskFree(volumes),slowSamples >= 3);
        }
        watchVisits = false;
        if (next > treeLimit) {
            pendingLimit = next;
            Send(p,"stop");
        } else {
            if (online != null) online.Stop();
            searching = false;
            const string message = "Lc0 tree limit reached. Save the line and check a reply.";
            if (growing) SaveEvent(message); else Status(message);
            Notice("Lc0 tree limit reached. RamLimitMb=" + treeLimit);
        }
    }

    private static bool Resume(Process p) {
        if (pendingLimit == 0 || !searching || exiting) return false;
        // The previous search has acknowledged stop. No ucinewgame or ClearTree.
        int next = pendingLimit;
        pendingLimit = 0;
        var m = Snapshot();
        next = TreeBudget.Next(treeLimit,next,Physical(m),Commit(m),paging,
                               TreeBudget.DiskFree(volumes),slowSamples >= 3);
        if (next <= treeLimit) {
            EndSearch("Memory headroom lost during restart.");
            return false;
        }
        treeLimit = next;
        Send(p,"setoption name RamLimitMb value " + treeLimit);
        Send(p,position);
        watchVisits = true;
        issued++;
        Send(p,activeGo);
        SaveEvent("Tree limit increased. Continuing the same position.");
        Notice("Lc0 tree extended. RamLimitMb=" + treeLimit + " paging=" + (paging ? "ssd" : "ram"));
        return true;
    }

    private static void EndSearch(string message) {
        if (online != null) online.Stop();
        pendingLimit = 0;
        if (searching) {
            if (growing) SaveEvent(message);
            else Status(message);
        }
        searching = watchVisits = growing = false;
    }

    private static void Output(Process p) {
        string line;
        while ((line = p.StandardOutput.ReadLine()) != null) {
            lock (WriteLock) {
                if (line.StartsWith("info depth ") && line.Contains(" pv ")) RecordInfo(line);
                if (line.StartsWith("bestmove ")) {
                    if (Resume(p)) continue;
                    EndSearch("Analysis complete. " + line);
                }
                Console.WriteLine(line);
                Console.Out.Flush();
            }
        }
    }

    private static void Diagnostics(Process p) {
        string line;
        while ((line = p.StandardError.ReadLine()) != null) {
            // Both markers are from the same ordered trace. A delayed marker from
            // a previous search must never restart a newer position.
            if (line.Contains("] >> go") && Regex.IsMatch(line,@"\] >> go(?:\s|$)")) {
                lock (WriteLock) observed++;
            } else if (line.Contains("Reached visits limit")) {
                lock (WriteLock) ReachedLimit(p);
            }
            if (line.Contains("RAM limit ") || line.Contains("Found ") && line.Contains("WDL")
                || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                || line.Contains("Unknown command") || line.Contains("Exception"))
                Console.Error.WriteLine(line);
        }
    }

    private static void Guard(Process p) {
        int low = 0;
        using (var disks = new DiskLatency(volumes)) {
            while (!exiting && !p.HasExited) {
                Thread.Sleep(1500);
                lock (WriteLock) {
                    if (exiting || p.HasExited) return;
                    if (!searching) { low = 0; continue; }
                    var m = Snapshot();
                    bool swap = growing && paging && !checking;
                    string reason = null;
                    if (Physical(m) < (swap ? 1024 : 4096)) low++; else low = 0;
                    if (low >= 3 || Physical(m) < 512) reason = "Low physical memory.";
                    if (Commit(m) < 2048) reason = "Low Windows commit headroom.";
                    if (swap && elapsed.ElapsedMilliseconds - lastSample >= 10000) {
                        lastSample = elapsed.ElapsedMilliseconds;
                        latency = disks.Milliseconds();
                        if (TreeBudget.DiskFree(volumes) < TreeBudget.DiskReserve)
                            reason = "Insufficient free space on the paging volume.";
                        peakNps = Math.Max(peakNps,nps);
                        bool slow = latency >= 100 && peakNps > 0 && nps < peakNps / 5;
                        slowSamples = slow ? slowSamples + 1 : 0;
                        if (slowSamples >= 6) reason = "Sustained high disk latency and low search speed.";
                    }
                    if (reason != null) {
                        bool sent = pendingLimit != 0;
                        EndSearch(reason);
                        Notice("Analysis stopped. " + reason);
                        if (!sent) Send(p,"stop");
                    } else if (growing && elapsed.ElapsedMilliseconds - lastSave >= 60000)
                        SaveEvent("Analysis in progress.");
                }
            }
        }
    }
}
