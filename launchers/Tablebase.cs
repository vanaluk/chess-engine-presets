using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Only fields used for display. No server-supplied text is a UCI command.
[DataContract]
internal class Tablebase {
    [DataMember(IsRequired=true)] internal string category { get; set; }
    [DataMember] internal int? dtz { get; set; }
    [DataMember] internal int? precise_dtz { get; set; }
    [DataMember] internal bool checkmate { get; set; }
    [DataMember] internal bool stalemate { get; set; }
    [DataMember(IsRequired=true)] internal Move[] moves { get; set; }
    [DataContract]
    internal sealed class Move {
        [DataMember(IsRequired=true)] internal string uci { get; set; }
        [DataMember(IsRequired=true)] internal string san { get; set; }
        [DataMember(IsRequired=true)] internal string category { get; set; }
        internal string Name { get { return san + " (" + uci + ")"; } }
    }
    internal static Tablebase Decode(byte[] bytes) {
        var serializer = new DataContractJsonSerializer(typeof(Tablebase));
        using (var stream = new MemoryStream(bytes)) {
            var tb = (Tablebase)serializer.ReadObject(stream);
            if (tb == null || tb.category == null || tb.moves == null || tb.moves.Length > 256 ||
                (tb.moves.Length == 0 && !tb.stalemate && !tb.checkmate) ||
                tb.moves.Any(m => m == null || m.category == null ||
                    !Regex.IsMatch(m.uci ?? "",@"^[a-h][1-8][a-h][1-8][qrbn]?\z") ||
                    !Regex.IsMatch(m.san ?? "",@"^[a-h1-8KQRBNx=+#-]{1,12}\z")))
                throw new InvalidDataException();
            return tb;
        }
    }

    // A move's category describes the opponent's turn AFTER playing the move.
    internal static string Outcome(string value, bool white) {
        switch (value) {
            case "win": return white ? "White wins" : "Black wins";
            case "loss": return white ? "Black wins" : "White wins";
            case "draw": return "Draw";
            case "cursed-win": case "blessed-loss": return "Draw under the 50-move rule";
            case "maybe-win": case "maybe-loss": case "syzygy-win": case "syzygy-loss":
                return "Check the 50-move rule";
            default: return "Result unknown";
        }
    }

    internal string Describe(Board b, string[] allowed, out string details) {
        var choices = moves.Where(m => allowed == null || allowed.Contains(m.uci)).ToArray();
        string side = b.White ? "White to move" : "Black to move";
        bool uncertain = !checkmate && !stalemate && (b.Clock >= 100 ||
            ((category == "win" || category == "loss") && dtz.HasValue &&
             Math.Abs((long)dtz.Value) + b.Clock + (precise_dtz.HasValue ? 0 : 1) > 100));
        string result = checkmate ? "Checkmate" : stalemate ? "Stalemate" :
            uncertain ? "Check the 50-move rule" : Outcome(category,b.White);
        string score = dtz.HasValue && dtz.Value != 0 ?
            "  DTZ " + (precise_dtz.HasValue ? "" : "~") + dtz.Value : "";
        string summary = side + "  |  " + result + score;
        details = "";
        if (allowed != null && choices.Length > 0) {
            summary += "  |  Restricted move " + choices[0].Name;
            if (!uncertain) summary += "  " + Outcome(choices[0].category,!b.White);
        } else if (allowed != null) summary += "  |  No matching move";
        else if (choices.Length > 0 && category != "unknown") summary += "  |  " + choices[0].Name;
        if (choices.Length > 1 && !uncertain)
            details = "Other moves" + Environment.NewLine + string.Join(Environment.NewLine, choices.Skip(1).Take(4).Select(
                m => m.Name + "   " + Outcome(m.category,!b.White)));
        return summary;
    }
}

internal sealed class TablebaseClient {
    private const int MaxBytes = 131072;
    private readonly string folder;
    private readonly Func<string,byte[]> fetch;

    internal TablebaseClient(string folder, Func<string,byte[]> fetch) {
        this.folder = folder;
        this.fetch = fetch;
    }

    internal static byte[] Download(string fen) {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create("https://tablebase.lichess.ovh/standard?fen=" +
            Uri.EscapeDataString(fen.Replace(' ','_')));
        req.UserAgent = "ChessEnginePresets/1.0 (+https://github.com/vanaluk/chess-engine-presets)";
        req.AllowAutoRedirect = false;
        req.Timeout = req.ReadWriteTimeout = 7000;
        using (var response = (HttpWebResponse)req.GetResponse()) {
            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaxBytes)
                throw new InvalidDataException();
            using (var input = response.GetResponseStream())
            using (var buffer = new MemoryStream()) {
                var chunk = new byte[4096];
                int n;
                while ((n = input.Read(chunk,0,chunk.Length)) > 0) {
                    if (buffer.Length + n > MaxBytes) throw new InvalidDataException();
                    buffer.Write(chunk,0,n);
                }
                return buffer.ToArray();
            }
        }
    }

    private string CachePath(string fen) {
        using (var sha = SHA256.Create()) {
            var digest = sha.ComputeHash(Encoding.ASCII.GetBytes(fen));
            return Path.Combine(folder,BitConverter.ToString(digest).Replace("-","") + ".json");
        }
    }

    private void Save(string file, byte[] data) {
        try {
            File.WriteAllBytes(file,data);
            var entries = new DirectoryInfo(folder).GetFiles("*.json")
                .Where(f => Regex.IsMatch(f.Name,@"^[0-9A-F]{64}\.json$"))
                .OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var old in entries.Skip(128)) old.Delete();
        } catch (IOException) {} catch (UnauthorizedAccessException) {}
    }

    // Serialize both launchers, including the quiet period after an HTTP 429.
    // Return null while another client owns the slot. The worker always checks
    // for a position change before retrying, never queues a list of old PVs.
    internal Tablebase Lookup(Board board, out bool cached, out int wait) {
        cached = false;
        wait = 1;
        if (!board.Eligible) return null;
        string fen = board.Fen(), file = CachePath(fen);
        var info = new FileInfo(file);
        if (info.Exists && info.Length <= MaxBytes && info.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-30)) {
            try {
                var result = Tablebase.Decode(File.ReadAllBytes(file));
                cached = true;
                return result;
            } catch (Exception) { /* Incomplete or outdated reply. */ }
        }
        Directory.CreateDirectory(folder);
        string gate = Path.Combine(folder,"next-request");
        FileStream handle;
        try { handle = File.Open(gate,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch (IOException e) {
            if ((e.HResult & 0xffff) != 32) throw;
            return null;
        }
        using (handle) {
            long ticks = handle.Length == 8 ? new BinaryReader(handle).ReadInt64() : 0;
            double left = (ticks - DateTime.UtcNow.Ticks) / (double)TimeSpan.TicksPerSecond;
            if (left > 0 && left <= 3600) {
                wait = (int)Math.Ceiling(left);
                return null;
            }
            int delay = 65;
            try {
                var raw = fetch(fen);
                var value = Tablebase.Decode(raw);
                if (value.category == "unknown") throw new InvalidDataException();
                Save(file,raw);
                delay = 10;
                return value;
            } catch (WebException ex) {
                using (var response = ex.Response as HttpWebResponse) {
                    int backoff;
                    if (response != null && int.TryParse(response.Headers["Retry-After"],out backoff))
                        delay = Math.Max(delay,Math.Min(backoff,3600));
                }
                throw;
            } finally {
                handle.Position = 0;
                handle.SetLength(0);
                new BinaryWriter(handle).Write(DateTime.UtcNow.AddSeconds(delay).Ticks);
            }
        }
    }
}
