using System.Text;
using System.Text.Json;
using DouIM.Core.Protocol;

namespace DouIM.Core.Storage;

/// <summary>
/// 本地存档（防撤回 + 消息缓存 + 会话快照）。
/// 与原版 Archive.java 的「按行文本」思路一致，但改用 JSONL（一行一条 JSON），字段语义不变：
///   1) 每条消息第一次读到就落盘；
///   2) 原文表（orig.jsonl）单独存，撤回空壳永远无法覆盖原文；
///   3) 重启后先从磁盘预热原文表，再解析消息。
/// 目录：%APPDATA%\DouIMDesktop\archive\（可用 Init 指定其它目录，测试用）。
/// </summary>
public static class Archive
{
    private static readonly object Gate = new();
    private const int OrigMax = 8000;
    private const int MaxPerConv = 4000;

    private static string _dataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DouIMDesktop");
    private static bool _loaded;

    private static readonly Dictionary<string, string> Orig = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<long>> Seen = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string DataDir => _dataDir;
    public static string ArchiveDir => Path.Combine(_dataDir, "archive");
    public static string MsgDir => Path.Combine(_dataDir, "archive", "messages");
    public static string CacheDir => Path.Combine(_dataDir, "cache");
    public static string LogDir => Path.Combine(_dataDir, "logs");
    public static string OrigFile => Path.Combine(_dataDir, "archive", "orig.jsonl");
    public static string ConvsFile => Path.Combine(_dataDir, "archive", "convs.json");
    public static string NamesFile => Path.Combine(_dataDir, "archive", "names.json");

    public static void Init(string dataDir = null)
    {
        lock (Gate)
        {
            if (!string.IsNullOrWhiteSpace(dataDir))
            {
                var full = Path.GetFullPath(dataDir);
                if (!string.Equals(full, _dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    _dataDir = full;
                    _loaded = false;
                    Orig.Clear();
                    Names.Clear();
                    Seen.Clear();
                }
            }
            if (_loaded) return;
            Directory.CreateDirectory(_dataDir);
            Directory.CreateDirectory(Path.Combine(_dataDir, "archive"));
            Directory.CreateDirectory(Path.Combine(_dataDir, "archive", "messages"));
            Directory.CreateDirectory(Path.Combine(_dataDir, "cache"));
            Directory.CreateDirectory(Path.Combine(_dataDir, "logs"));
            LogStore.SetLogDir(Path.Combine(_dataDir, "logs"));
            Orig.Clear();
            Names.Clear();
            LoadOrigFile();
            LoadNamesFile();
            _loaded = true;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void EnsureInit()
    {
        if (!_loaded) Init(null);
    }

    // ---------------- 原文表（防撤回） ----------------

    private sealed class OrigLine { public string k { get; set; } public string v { get; set; } }

    private static void LoadOrigFile()
    {
        try
        {
            if (!File.Exists(OrigFile)) return;
            foreach (var line in File.ReadLines(OrigFile, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var o = JsonSerializer.Deserialize<OrigLine>(line);
                    if (o != null && !string.IsNullOrEmpty(o.k) && !string.IsNullOrEmpty(o.v)) Orig[o.k] = o.v;
                }
                catch { }
            }
        }
        catch { }
    }

    private static void LoadNamesFile()
    {
        try
        {
            if (!File.Exists(NamesFile)) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(NamesFile, Encoding.UTF8));
            if (dict != null) foreach (var kv in dict) Names[kv.Key] = kv.Value;
        }
        catch { }
    }

    private static void PersistNames()
    {
        try
        {
            var tmp = NamesFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Names, JsonOpts), Encoding.UTF8);
            File.Move(tmp, NamesFile, true);
        }
        catch { }
    }

    public static void SaveName(string uid, string name)
    {
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(name)) return;
        EnsureInit();
        lock (Gate)
        {
            if (Names.TryGetValue(uid, out var old) && old == name) return;
            Names[uid] = name;
            PersistNames();
        }
    }

    public static string NameOf(string uid)
    {
        if (string.IsNullOrEmpty(uid)) return "";
        EnsureInit();
        lock (Gate) return Names.TryGetValue(uid, out var v) ? v : "";
    }

    public static Dictionary<string, string> AllNames()
    {
        EnsureInit();
        lock (Gate) return new Dictionary<string, string>(Names);
    }

    private static string OrigKey(string convId, long msgId) => (convId ?? "") + ":" + msgId;

    private static void SaveOrigOne(string key, string content)
    {
        lock (Gate)
        {
            if (Orig.Count >= OrigMax)
            {
                // 超上限：先把内存刷新到磁盘，再清理一半最老的键（保持文件不无限膨胀）
                RewriteOrigFile();
            }
            Orig[key] = content;
            try
            {
                var line = JsonSerializer.Serialize(new OrigLine { k = key, v = content }, JsonOpts);
                File.AppendAllText(OrigFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    private static void RewriteOrigFile()
    {
        try
        {
            var keys = Orig.Keys.ToList();
            int drop = Math.Max(0, keys.Count - OrigMax / 2);
            for (int i = 0; i < drop; i++) Orig.Remove(keys[i]);
            var sb = new StringBuilder();
            foreach (var kv in Orig)
                sb.Append(JsonSerializer.Serialize(new OrigLine { k = kv.Key, v = kv.Value }, JsonOpts)).Append('\n');
            var tmp = OrigFile + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            File.Move(tmp, OrigFile, true);
        }
        catch { }
    }

    public static string OrigOf(string convId, long msgId)
    {
        EnsureInit();
        lock (Gate) return Orig.TryGetValue(OrigKey(convId, msgId), out var v) ? v : "";
    }

    public static int OrigCount { get { EnsureInit(); lock (Gate) return Orig.Count; } }

    /// <summary>
    /// 每条消息解析后都过一遍（对应原版 ImClient.applyKeep）：
    ///   原文 → 记进原文表（只留第一次，避免撤回空壳覆盖）；
    ///   撤回空壳 → 用原文表里的原文顶回 rawKeep。
    /// </summary>
    public static void ApplyKeep(Msg g)
    {
        if (g == null || g.ServerMsgId == 0) return;
        EnsureInit();
        string k = OrigKey(g.ConversationId, g.ServerMsgId);
        string known;
        lock (Gate) Orig.TryGetValue(k, out known);

        if (ImClient.IsRecalled(g.Content))
        {
            if (!string.IsNullOrEmpty(known)) g.RawKeep = known;
            return;
        }
        var trimmed = (g.Content ?? "").Trim();
        bool blank = trimmed.Length == 0 || trimmed == "{}" || trimmed == "[]";
        if (!blank)
        {
            if (string.IsNullOrEmpty(known)) SaveOrigOne(k, g.Content);
            g.RawKeep = g.Content;
        }
        else if (!string.IsNullOrEmpty(known))
        {
            g.RawKeep = known;
        }
    }

    // ---------------- 消息落盘（JSONL，每会话一个文件） ----------------

    public static string MsgFilePath(string convId)
    {
        EnsureInit();
        var safe = new StringBuilder();
        foreach (var ch in convId ?? "")
            safe.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_');
        if (safe.Length == 0) safe.Append("empty");
        return Path.Combine(MsgDir, safe + ".jsonl");
    }

    private static HashSet<long> SeenOf(string convId)
    {
        lock (Gate)
        {
            if (Seen.TryGetValue(convId, out var set)) return set;
            set = new HashSet<long>();
            var f = MsgFilePath(convId);
            try
            {
                if (File.Exists(f))
                {
                    foreach (var line in File.ReadLines(f, Encoding.UTF8))
                    {
                        int i = line.IndexOf("\"ServerMsgId\":", StringComparison.Ordinal);
                        if (i < 0) continue;
                        int p = i + 15;
                        int e = p;
                        while (e < line.Length && char.IsDigit(line[e])) e++;
                        if (long.TryParse(line.AsSpan(p, e - p), out var id)) set.Add(id);
                    }
                }
            }
            catch { }
            Seen[convId] = set;
            return set;
        }
    }

    /// <summary>把一批消息里「还没落过盘」的追加写入会话文件（多线程安全）。</summary>
    public static int SaveMessages(string convId, IEnumerable<Msg> msgs)
    {
        if (string.IsNullOrEmpty(convId) || msgs == null) return 0;
        EnsureInit();
        lock (Gate)
        {
            var seen = SeenOf(convId);
            var sb = new StringBuilder();
            int added = 0;
            foreach (var m in msgs)
            {
                if (m == null || m.ServerMsgId <= 0) continue;
                if (m.RawKeep == null) m.RawKeep = "";
                if (!seen.Add(m.ServerMsgId)) continue;
                try
                {
                    sb.Append(JsonSerializer.Serialize(m, JsonOpts)).Append('\n');
                    added++;
                }
                catch { }
            }
            if (added == 0) return 0;
            try
            {
                var f = MsgFilePath(convId);
                File.AppendAllText(f, sb.ToString(), Encoding.UTF8);
                if (seen.Count > MaxPerConv + 500)
                {
                    TrimFile(convId, f);
                    // 重新载入 seen（保留最新的 MaxPerConv 条）
                    var kept = File.ReadLines(f, Encoding.UTF8).TakeLast(MaxPerConv).ToList();
                    File.WriteAllLines(f, kept, Encoding.UTF8);
                    var ns = new HashSet<long>();
                    foreach (var line in kept)
                    {
                        int i = line.IndexOf("\"ServerMsgId\":", StringComparison.Ordinal);
                        if (i < 0) continue;
                        int p = i + 15, e = p;
                        while (e < line.Length && char.IsDigit(line[e])) e++;
                        if (long.TryParse(line.AsSpan(p, e - p), out var id)) ns.Add(id);
                    }
                    Seen[convId] = ns;
                }
            }
            catch (Exception ex)
            {
                LogStore.Add("Archive", "写消息失败: " + ex.Message);
            }
            return added;
        }
    }

    private static void TrimFile(string convId, string f)
    {
        // 先把文件裁到最近 MaxPerConv 条（调用方随后会按新文件重建 seen）
        var lines = File.ReadLines(f, Encoding.UTF8).ToList();
        if (lines.Count > MaxPerConv)
        {
            var tmp = f + ".tmp";
            File.WriteAllLines(tmp, lines.TakeLast(MaxPerConv), Encoding.UTF8);
            File.Move(tmp, f, true);
        }
    }

    public static List<Msg> LoadMessages(string convId, int limit = 0)
    {
        EnsureInit();
        var result = new List<Msg>();
        if (string.IsNullOrEmpty(convId)) return result;
        var f = MsgFilePath(convId);
        if (!File.Exists(f)) return result;
        var map = new Dictionary<long, Msg>();
        var order = new List<long>();
        try
        {
            foreach (var line in File.ReadLines(f, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                Msg m = null;
                try { m = JsonSerializer.Deserialize<Msg>(line); } catch { }
                if (m == null || m.ServerMsgId <= 0) continue;
                if (!map.TryGetValue(m.ServerMsgId, out var old))
                {
                    map[m.ServerMsgId] = m;
                    order.Add(m.ServerMsgId);
                }
                else
                {
                    // 旧记录保底：后来的 rawKeep 不丢
                    if (string.IsNullOrEmpty(old.RawKeep) && !string.IsNullOrEmpty(m.RawKeep)) old.RawKeep = m.RawKeep;
                }
            }
        }
        catch (Exception ex)
        {
            LogStore.Add("Archive", "读消息失败: " + ex.Message);
        }
        foreach (var id in order)
        {
            var m = map[id];
            ApplyKeep(m);
            result.Add(m);
        }
        if (limit > 0 && result.Count > limit) result = result.GetRange(result.Count - limit, limit);
        return result;
    }

    public static int CountMessages(string convId)
    {
        EnsureInit();
        var f = MsgFilePath(convId);
        if (!File.Exists(f)) return 0;
        try { return File.ReadLines(f, Encoding.UTF8).Count(l => !string.IsNullOrWhiteSpace(l)); } catch { return 0; }
    }

    public static List<string> ConvIdsWithArchive()
    {
        EnsureInit();
        var result = new List<string>();
        try
        {
            foreach (var f in Directory.GetFiles(MsgDir, "*.jsonl"))
            {
                var first = File.ReadLines(f, Encoding.UTF8).FirstOrDefault();
                if (string.IsNullOrEmpty(first)) continue;
                try
                {
                    var m = JsonSerializer.Deserialize<Msg>(first);
                    if (m != null && !string.IsNullOrEmpty(m.ConversationId)) result.Add(m.ConversationId);
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    // ---------------- 会话快照 ----------------

    public static void SaveConvs(IEnumerable<Conv> convs)
    {
        EnsureInit();
        try
        {
            var list = convs?.ToList() ?? new List<Conv>();
            var tmp = ConvsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = true,
            }), Encoding.UTF8);
            File.Move(tmp, ConvsFile, true);
        }
        catch { }
    }

    public static List<Conv> LoadConvs()
    {
        EnsureInit();
        try
        {
            if (!File.Exists(ConvsFile)) return new List<Conv>();
            return JsonSerializer.Deserialize<List<Conv>>(File.ReadAllText(ConvsFile, Encoding.UTF8)) ?? new List<Conv>();
        }
        catch { return new List<Conv>(); }
    }

    /// <summary>把本地存档里有、但服务端本次没返回的会话补进列表（群解散/被踢后仍可看历史）。</summary>
    public static List<Conv> MergeGhosts(List<Conv> live)
    {
        var result = live ?? new List<Conv>();
        var have = new HashSet<string>(result.Select(c => c.ConversationId));
        foreach (var old in LoadConvs())
        {
            if (string.IsNullOrEmpty(old.ConversationId) || have.Contains(old.ConversationId)) continue;
            int cnt = CountMessages(old.ConversationId);
            if (cnt <= 0) continue;
            old.Archived = true;
            old.ArchivedCount = cnt;
            old.Unread = 0;
            result.Add(old);
        }
        return result;
    }

    public static void ClearAll()
    {
        EnsureInit();
        lock (Gate)
        {
            Orig.Clear();
            Names.Clear();
            Seen.Clear();
            try { if (Directory.Exists(MsgDir)) foreach (var f in Directory.GetFiles(MsgDir)) File.Delete(f); } catch { }
            try { if (File.Exists(OrigFile)) File.Delete(OrigFile); } catch { }
            try { if (File.Exists(ConvsFile)) File.Delete(ConvsFile); } catch { }
            try { if (File.Exists(NamesFile)) File.Delete(NamesFile); } catch { }
        }
    }

    public static long BytesUsed()
    {
        EnsureInit();
        long total = 0;
        try
        {
            foreach (var f in Directory.GetFiles(_dataDir, "*", SearchOption.AllDirectories))
                total += new FileInfo(f).Length;
        }
        catch { }
        return total;
    }
}
