namespace DouIM.Core.LocalApi;

/// <summary>收件箱的一条消息（对应原版 Inbox.Entry；字段名与 /inbox 的 JSON 对齐）。</summary>
public sealed class InboxEntry
{
    public long Seq { get; set; }
    public string Conv { get; set; } = "";
    public int Type { get; set; }
    public long ShortId { get; set; }
    public string From { get; set; } = "";
    public string FromName { get; set; } = "";
    public long T { get; set; }
    public bool At { get; set; }
    public bool Mine { get; set; }
    public bool Admin { get; set; }
    public string Text { get; set; } = "";
    public string Img { get; set; } = "";
    public string MsgId { get; set; } = "";
    public int MsgType { get; set; }
}

/// <summary>
/// 本地收件箱：AutoReply 把「别人发来的有效消息」推进来，LocalApi 的 /inbox 供外部 DSH 插件拉取。
/// 按 msgId 去重；最多保留 200 条；wait=1 时支持长轮询等待新消息。
/// </summary>
public static class Inbox
{
    private const int MaxItems = 200;
    private static readonly object Gate = new();
    private static readonly List<InboxEntry> Items = new();
    private static readonly HashSet<string> Seen = new();
    private static SemaphoreSlim _signal = new(0);
    private static long _seq;

    public static int Size { get { lock (Gate) return Items.Count; } }
    public static long LastSeq { get { lock (Gate) return _seq; } }

    public static InboxEntry Push(string conv, int type, long shortId, long sender, string senderName, string text,
        long time, bool at, bool mine, bool admin, string img, long msgId, int msgType)
    {
        lock (Gate)
        {
            var idKey = msgId > 0 ? msgId.ToString() : (conv + "|" + text + "|" + time);
            if (msgId > 0 && !Seen.Add(idKey)) return null;
            if (msgId <= 0) Seen.Add(idKey);
            var e = new InboxEntry
            {
                Seq = ++_seq,
                Conv = conv ?? "",
                Type = type,
                ShortId = shortId,
                From = sender.ToString(),
                FromName = senderName ?? "",
                T = time,
                At = at,
                Mine = mine,
                Admin = admin,
                Text = text ?? "",
                Img = img ?? "",
                MsgId = msgId.ToString(),
                MsgType = msgType,
            };
            Items.Add(e);
            while (Items.Count > MaxItems)
            {
                var old = Items[0];
                Items.RemoveAt(0);
                if (old.MsgId.Length > 0) Seen.Remove(old.MsgId);
            }
        }
        try { _signal.Release(); } catch (SemaphoreFullException) { }
        return null;
    }

    public static List<InboxEntry> Since(long sinceSeq)
    {
        lock (Gate)
        {
            return Items.Where(x => x.Seq > sinceSeq).ToList();
        }
    }

    /// <summary>取走（/inbox 是「取了即标记」，插件处理失败用 /release 退回）。这里按 same as Since 语义实现。</summary>
    public static List<InboxEntry> Take(long sinceSeq) => Since(sinceSeq);

    public static void ReleaseFrom(long seq)
    {
        // 条目保留在内存里即可：Since(seq) 会重新返回它们，无需额外状态
        try { _signal.Release(); } catch (SemaphoreFullException) { }
    }

    public static async Task WaitForNewAsync(long sinceSeq, int waitMs, CancellationToken ct = default)
    {
        if (Since(sinceSeq).Count > 0) return;
        var ms = Math.Clamp(waitMs, 100, 30000);
        await _signal.WaitAsync(ms, ct).ConfigureAwait(false);
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Items.Clear();
            Seen.Clear();
            _seq = 0;
            _signal = new SemaphoreSlim(0);
        }
    }
}
