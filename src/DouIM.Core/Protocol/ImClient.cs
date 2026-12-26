using System.Collections.Concurrent;
using System.Text;
using DouIM.Core.Storage;

namespace DouIM.Core.Protocol;

/// <summary>
/// 抖音 Web IM 直连通道（imapi.douyin.com，protobuf over HTTP）。
/// 字段号 / cmd 号 / 封装层全部照原版 ImClient.java 移植，注释中标出与源码对应的行号范围。
/// </summary>
public sealed class ImClient
{
    public const string ApiUrl = "https://imapi.douyin.com";
    public const string UaDesktop = Net.UaDesktop;
    public const string UaAndroid = Net.UaAndroid;

    public const int CmdSendMessage = 100;
    public const int CmdRecall = 702;
    public const int CmdGetByUser = 200;
    public const int CmdGetByConversation = 301;
    public const int CmdGetFromConversationByTime = 310;
    public const int CmdGetConversationList = 2006;
    public const int CmdGetCoreInfo = 901;
    public const int CmdGetProfileInfo = 2015;
    public const int CmdGetUserMessage = 12048;
    public const int CmdUnreadCount = 2030;
    public const int CmdGetTicket = 2005;
    public const int CmdCreateConversation = 609;
    public const int CmdParticipants = 605;
    public const int CmdLeaveConversation = 652;
    public const int CmdGetMessageByServerId = 211;

    /// <summary>请求闸门基准间隔（毫秒）。原版默认 400ms；关掉「智能限速」后不再限速。</summary>
    public static long ReqGapMs = 400;
    /// <summary>智能限速开关（关掉 = 不做全局节流）。</summary>
    public static bool SlowPoll = true;

    private static readonly SemaphoreSlim PaceGate = new(1, 1);
    private static long _lastReqAt;

    private static readonly HttpClient Http = Net.Http;

    private long _seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 100000;

    public string Token { get; set; }
    public string DeviceId { get; set; }
    public string Cookie { get; set; }
    public string SelfName { get; set; } = "";
    public string SelfSecUid { get; set; } = "";
    public string SelfAvatar { get; set; } = "";
    public int InboxType { get; set; } = 1;
    public int MsgInbox { get; set; } = 0;
    public string LastDiag { get; private set; } = "";

    /// <summary>游标变化回调（App 用来写回 config.json）。</summary>
    public Action<string, long> CursorChanged { get; set; }

    public long SyncVersion { get; set; }
    public long ReadVersion { get; set; }
    public bool SyncMore { get; set; }
    public bool FirstScreenDone { get; set; }
    public int EmptyRounds { get; set; }

    public long SelfUid => long.TryParse(DeviceId, out var u) ? u : 0;

    private readonly Dictionary<int, int[]> _convHint = new();
    private readonly Dictionary<string, (string Ticket, long At)> _ticketCache = new();
    private const long TicketTtlMs = 120000;

    private static readonly object MsgGate = new();
    private static readonly Dictionary<string, Msg> MsgById = new();

    // ---------------- 流量统计 ----------------
    public static long NetIn;
    public static long NetOut;
    public static long NetReq;
    private static readonly ConcurrentDictionary<string, long[]> NetByPath = new();

    public sealed class Resp
    {
        public int Cmd;
        public int StatusCode;
        public string ErrorDesc = "";
        public string LogId = "";
        public byte[] Body;
        public byte[] RawBody;
        public string Raw = "";
        public int HttpCode;
        public bool Ok => StatusCode == 0 && Body != null;
    }

    public ImClient(string token, string deviceId, string cookie = "")
    {
        Token = token ?? "";
        DeviceId = deviceId ?? "";
        Cookie = cookie ?? "";
    }

    public void ApplySession(string token, string uid, string cookie)
    {
        Token = token ?? "";
        DeviceId = uid ?? "";
        Cookie = cookie ?? "";
    }

    // ---------------- 信封 ----------------

    public byte[] BuildRequest(int cmd, PbWriter body) => BuildRequest(cmd, body, InboxType);

    public byte[] BuildRequest(int cmd, PbWriter body, int inbox)
    {
        var w = new PbWriter();
        w.VintForce(1, cmd);
        w.VintForce(2, Interlocked.Increment(ref _seq));
        w.Str(3, "1.0.0");
        w.Str(4, Token);
        w.VintForce(5, 3);          // Refer.PC
        w.VintForce(6, inbox);      // inbox_type
        w.Str(7, "douyin_pc");
        if (body != null) w.Sub(8, body);
        w.Str(9, DeviceId);         // 原版把 uid 当 deviceId
        w.Str(10, "channel_pc_web");
        w.Str(11, "douyin_pc");
        w.Str(12, "web");
        w.Str(13, "Windows 10");
        w.Str(14, "1.0.0");
        w.VintForce(18, 1);         // AuthType.SESSION_AUTH
        w.Str(21, "douyin_web");
        w.Str(22, "web_sdk");
        return w.ToByteArray();
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async Task PaceAsync()
    {
        if (!SlowPoll)
        {
            Interlocked.Exchange(ref _lastReqAt, NowMs());
            return;
        }
        long gap = Math.Max(ReqGapMs, 10);
        await PaceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            long wait = Interlocked.Read(ref _lastReqAt) + gap - NowMs();
            if (wait > 0 && wait < 5000) await Task.Delay((int)wait).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastReqAt, NowMs());
        }
        finally
        {
            PaceGate.Release();
        }
    }

    private async Task<Resp> PostAsync(string path, byte[] payload)
    {
        await PaceAsync().ConfigureAwait(false);
        var full = ApiUrl + "/" + path;
        using var req = new HttpRequestMessage(HttpMethod.Post, full);
        var content = new ByteArrayContent(payload ?? Array.Empty<byte>());
        content.Headers.Remove("Content-Type");
        content.Headers.TryAddWithoutValidation("Content-Type", "application/x-protobuf;");
        req.Content = content;
        req.Headers.TryAddWithoutValidation("Accept", "application/x-protobuf");
        req.Headers.TryAddWithoutValidation("User-Agent", UaDesktop);
        req.Headers.TryAddWithoutValidation("Referer", "https://www.douyin.com/");
        req.Headers.TryAddWithoutValidation("Origin", "https://www.douyin.com");
        if (!string.IsNullOrEmpty(Cookie)) req.Headers.TryAddWithoutValidation("Cookie", Cookie);

        byte[] all = Array.Empty<byte>();
        int httpCode = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            httpCode = (int)resp.StatusCode;
            all = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var fail = new Resp { HttpCode = httpCode, ErrorDesc = "network: " + ex.Message, Raw = "network error: " + ex.Message };
            LastDiag = fail.Raw;
            return fail;
        }

        CountNet(path, all.Length, payload?.Length ?? 0);
        var r = ParseEnvelope(all, httpCode);
        LastDiag = r.Raw;
        return r;
    }

    private static Resp ParseEnvelope(byte[] all, int httpCode)
    {
        var r = new Resp { HttpCode = httpCode, RawBody = all };
        if (all == null || all.Length == 0)
        {
            r.ErrorDesc = "empty response http=" + httpCode;
            r.Raw = r.ErrorDesc;
            return r;
        }
        var fs = Pb.Parse(all);
        r.Cmd = (int)Pb.Num(fs, 1);
        r.StatusCode = (int)Pb.Num(fs, 3);
        r.ErrorDesc = Pb.Str(fs, 4);
        r.LogId = Pb.Str(fs, 7);
        var b = Pb.First(fs, 6);
        r.Body = b?.B;
        r.Raw = "cmd=" + r.Cmd + " status=" + r.StatusCode + " desc=" + r.ErrorDesc + " logid=" + r.LogId + " http=" + httpCode + " bytes=" + all.Length;
        return r;
    }

    public static void CountNet(string path, int inBytes, int outBytes)
    {
        Interlocked.Add(ref NetIn, inBytes);
        Interlocked.Add(ref NetOut, outBytes);
        Interlocked.Increment(ref NetReq);
        var k = string.IsNullOrEmpty(path) ? "?" : path;
        var v = NetByPath.GetOrAdd(k, _ => new long[3]);
        lock (v)
        {
            v[0] += 1; v[1] += inBytes; v[2] += outBytes;
        }
        if (v[0] == 1 || v[0] % 20 == 0)
        {
            var p2 = k.StartsWith("v1/") || k.StartsWith("v2/") || k.StartsWith("v3/") ? k.Substring(3) : k;
            LogStore.Add("NET: " + p2 + " ↓" + FmtBytes(v[1]) + " ↑" + FmtBytes(v[2]));
        }
    }

    public static string NetSummary() => "↓" + FmtBytes(Interlocked.Read(ref NetIn)) + " ↑" + FmtBytes(Interlocked.Read(ref NetOut));

    public static string NetDetail()
    {
        var sb = new StringBuilder();
        sb.Append("累计 ").Append(Interlocked.Read(ref NetReq)).Append(" 次请求");
        var es = NetByPath.ToList();
        es.Sort((a, b) => (b.Value[1] + b.Value[2]).CompareTo(a.Value[1] + a.Value[2]));
        foreach (var e in es)
        {
            sb.Append('\n').Append(e.Key.PadRight(32)).Append(" ×").Append(e.Value[0])
              .Append("  ↓").Append(FmtBytes(e.Value[1])).Append(" ↑").Append(FmtBytes(e.Value[2]));
        }
        return sb.ToString();
    }

    public static string FmtBytes(long b)
    {
        if (b < 1024) return b + "B";
        if (b < 1024 * 1024) return (b / 1024.0).ToString("0.0") + "K";
        return (b / 1048576.0).ToString("0.0") + "M";
    }

    // ---------------- 会话列表（cmd 2006） ----------------

    public async Task<List<Conv>> ListConversationsAsync()
    {
        int[] conTypes = { 1, 2 };
        int[] inboxes = { 1, 0 };
        int[] sorts = { 4, 1 };
        var merged = new Dictionary<string, Conv>();
        var order = new List<string>();
        var diag = new StringBuilder();

        foreach (var conType in conTypes)
        {
            int goodInbox = -1, goodSort = -1;
            bool hasHint = _convHint.TryGetValue(conType, out var hint);
            foreach (var inbox in inboxes)
            {
                foreach (var sort in sorts)
                {
                    if (hasHint && (inbox != hint[0] || sort != hint[1])) continue;
                    var req = new PbWriter();
                    req.VintForce(1, sort);
                    req.VintForce(2, 0);
                    req.VintForce(3, conType);
                    req.VintForce(4, 50);      // 必须 ≤ 50，超了静默 0 条
                    req.VintForce(8, 1);       // with_cold
                    var body = new PbWriter();
                    body.Sub(CmdGetConversationList, req);
                    var r = await PostAsync("v1/conversation/list", BuildRequest(CmdGetConversationList, body, inbox)).ConfigureAwait(false);
                    string tag = "inbox=" + inbox + " con=" + conType + " sort=" + sort;
                    int n = 0;
                    if (r.Body != null)
                    {
                        var lb = Pb.First(Pb.Parse(r.Body), CmdGetConversationList);
                        if (lb != null)
                        {
                            foreach (var item in Pb.All(lb.Msg(), 1))
                            {
                                var cv = ParseConv(item.Msg(), inbox);
                                if (cv.ConversationId.Length == 0) continue;
                                if (!merged.ContainsKey(cv.ConversationId))
                                {
                                    merged[cv.ConversationId] = cv;
                                    order.Add(cv.ConversationId);
                                }
                                n++;
                            }
                        }
                    }
                    if (r.StatusCode != 0) diag.Append(tag).Append(" → ").Append(r.Raw).Append('\n');
                    diag.Append(tag).Append(" 累计=").Append(n).Append(" 条\n");
                    if (n > 0)
                    {
                        goodInbox = inbox;
                        goodSort = sort;
                        if (InboxType == 1 && inbox == 0) InboxType = 0;
                        break;
                    }
                }
                if (goodInbox >= 0) break;
            }
            if (goodInbox >= 0) _convHint[conType] = new[] { goodInbox, goodSort };
        }

        var list = new List<Conv>(order.Count);
        foreach (var id in order) list.Add(merged[id]);
        list.Sort((a, b) =>
        {
            int c = b.SortTime.CompareTo(a.SortTime);
            return c != 0 ? c : string.CompareOrdinal(a.ConversationId, b.ConversationId);
        });
        diag.Append("合并后共 ").Append(list.Count).Append(" 个会话\n");
        LastDiag = diag.ToString();
        return list;
    }

    private Conv ParseConv(List<PbField> c, int inboxFallback)
    {
        var cv = new Conv
        {
            ConversationId = Pb.Str(c, 1),
            ShortId = Pb.Num(c, 2),
            Type = (int)Pb.Num(c, 3),
            Ticket = Pb.Str(c, 4),
            Badge = (int)Pb.Num(c, 10),
            Members = (int)Pb.Num(c, 7),
            InboxType = (int)Pb.Num(c, 9),
        };
        if (cv.Type == 0) cv.Type = 1;
        if (cv.InboxType == 0) cv.InboxType = inboxFallback;

        var ci = Pb.First(c, 50);
        List<PbField> ciMsg = null;
        if (ci != null)
        {
            ciMsg = ci.Msg();
            var freshName = Pb.Str(ciMsg, 5);
            if (freshName.Length > 0) cv.Name = freshName;
            long ct = Pb.Num(ciMsg, 18);
            if (ct > 0) cv.CreateTime = ct;
            long own = Pb.Num(ciMsg, 12);
            if (own > 0) cv.OwnerUid = own;
        }

        foreach (var mm in Pb.All(c, 80))
        {
            var mb = mm.Msg();
            long ct = Pb.Num(mb, 10);
            if (ct > cv.LastTime)
            {
                cv.LastTime = ct;
                var tx = Pb.Str(mb, 8);
                if (tx.Length > 0) cv.LastText = tx;
                long snd = Pb.Num(mb, 7);
                if (snd != 0) cv.LastFromMe = snd == SelfUid;
            }
        }
        if (cv.LastTime == 0 && ciMsg != null) cv.LastTime = Pb.Num(ciMsg, 18);

        var ui = Pb.First(c, 20);
        if (ui != null)
        {
            cv.ToUserId = Pb.Num(ui.Msg(), 1);
            cv.SecUid = Pb.Str(ui.Msg(), 5);
        }

        if (cv.SecUid.Length == 0)
        {
            var pp = Pb.First(c, 6);
            if (pp != null)
            {
                foreach (var part in Pb.All(pp.Msg(), 1))
                {
                    var pm = part.Msg();
                    long uidOf = Pb.Num(pm, 1);
                    var su = Pb.Str(pm, 5);
                    if (su.Length == 0) continue;
                    if (uidOf != 0 && uidOf == SelfUid)
                    {
                        SelfSecUid = su;
                        continue;
                    }
                    if (cv.SecUid.Length == 0)
                    {
                        cv.SecUid = su;
                        if (cv.ToUserId == 0) cv.ToUserId = uidOf;
                    }
                }
            }
        }

        cv.ResolvePeer(SelfUid);
        if (cv.Type == 2 && ciMsg != null)
        {
            var icon = Pb.Str(ciMsg, 7);
            if (icon.Length > 0) cv.Avatar = icon;
        }
        cv.SecConvId = Pb.Str(c, 54);
        cv.Unread = cv.Badge;
        if (cv.Type == 2)
        {
            cv.GroupName = cv.Name;
        }
        else if (cv.ToUserId != 0 && cv.Name.Length > 0)
        {
            var savedName = CleanName(cv.Name);
            if (!Conv.IsPlaceholderName(savedName, cv.ToUserId))
                Archive.SaveName(cv.ToUserId.ToString(), savedName);
        }
        return cv;
    }

    public static string CleanName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var s = name.Trim();
        if (s.StartsWith("[单聊]")) s = s.Substring(4).Trim();
        else if (s.StartsWith("[群聊]")) s = s.Substring(4).Trim();
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s*\(\d+\)\s*$", "").Trim();
    }

    // ---------------- 历史 / 最近消息（cmd 301） ----------------

    public Task<List<Msg>> FetchMessagesAsync(string convId, int convType, long shortId, int limit = 50)
        => FetchByConversationAsync(convId, convType, shortId, 3, 0, limit);

    public Task<List<Msg>> FetchHistoryAsync(string convId, int convType, long shortId, long anchorIndex, int limit = 50)
        => FetchByConversationAsync(convId, convType, shortId, 1, anchorIndex, limit);

    private async Task<List<Msg>> FetchByConversationAsync(string convId, int convType, long shortId, int direction, long anchor, int limit)
    {
        var outList = new List<Msg>();
        var mb = new PbWriter();
        mb.Str(1, convId);
        mb.VintForce(2, convType == 0 ? 1 : convType);
        if (shortId != 0) mb.VintForce(3, shortId);
        mb.VintForce(4, direction);   // 1=OLDER, 3=FROM_LATEST
        if (anchor > 0) mb.VintForce(5, anchor);
        mb.VintForce(6, limit);
        var body = new PbWriter();
        body.Sub(CmdGetByConversation, mb);
        var r = await PostAsync("v1/message/get_by_conversation", BuildRequest(CmdGetByConversation, body)).ConfigureAwait(false);
        if (r.Body == null) return outList;
        var hb = Pb.First(Pb.Parse(r.Body), CmdGetByConversation);
        if (hb == null) return outList;
        foreach (var item in Pb.All(hb.Msg(), 1))
        {
            outList.Add(MsgFromFields(item.Msg(), true));
        }
        if (direction == 3) outList.Reverse(); // 服务端最新在前，统一成时间正序
        return outList;
    }

    private static Msg MsgFromFields(List<PbField> m, bool applyKeep)
    {
        var g = new Msg
        {
            ConversationId = Pb.Str(m, 1),
            ConversationType = (int)Pb.Num(m, 2),
            ServerMsgId = Pb.Num(m, 3),
            IndexInConv = Pb.Num(m, 4),
            ShortId = Pb.Num(m, 5),
            MessageType = (int)Pb.Num(m, 6),
            Sender = Pb.Num(m, 7),
            Content = Pb.Str(m, 8),
            CreateTime = Pb.Num(m, 10),
            Status = (int)Pb.Num(m, 12),
        };
        ApplyExt(g, m);
        ReadRef(g, m);
        if (applyKeep) Archive.ApplyKeep(g);
        RememberLocalMessage(g);
        return g;
    }

    // ---------------- 增量同步（cmd 12048） ----------------

    public async Task<List<Msg>> FetchAllMessagesAsync(int inbox, bool probe = false)
    {
        var outList = new List<Msg>();
        int maxBatch = probe ? 1 : 3;
        for (int batch = 0; batch < maxBatch; batch++)
        {
            var pb = new PbWriter();
            pb.VintForce(1, SyncVersion > 0 ? SyncVersion : 1L);
            if (ReadVersion > 0) pb.VintForce(4, ReadVersion);
            var body = new PbWriter();
            body.Sub(CmdGetUserMessage, pb);

            var r = await PostAsync("v3/message/get_user_message", BuildRequest(CmdGetUserMessage, body, inbox)).ConfigureAwait(false);
            if (r.Body == null) break;
            var hb = Pb.First(Pb.Parse(r.Body), CmdGetUserMessage);
            if (hb == null) break;
            var h = hb.Msg();

            var rm = Pb.First(h, 1); // GetUserMessageResponseBody.field 1 = GetRecentMessageRespBody
            if (rm == null) { SyncMore = false; break; }
            var rml = rm.Msg();
            long nextVer = Pb.Num(rml, 1);
            bool more = Pb.Num(rml, 3) != 0;
            foreach (var conv in Pb.All(rml, 2))
            {
                var cvl = conv.Msg();
                string cid = Pb.Str(cvl, 5);
                int ctype = (int)Pb.Num(cvl, 11);
                foreach (var item in Pb.All(cvl, 2))
                {
                    var g = MsgFromFields(item.Msg(), true);
                    if (string.IsNullOrEmpty(g.ConversationId)) g.ConversationId = cid;
                    if (g.ConversationType <= 0) g.ConversationType = ctype;
                    outList.Add(g);
                }
            }
            if (nextVer != 0 && !probe)
            {
                SyncVersion = nextVer;
                CursorChanged?.Invoke("syncVersion", nextVer);
            }
            SyncMore = more;
            FirstScreenDone = true;
            if (!more) break;

            var ri = Pb.First(h, 4); // ConversationReadInfoRespBody
            if (ri != null)
            {
                long nv = Pb.Num(ri.Msg(), 3);
                if (nv != 0 && !probe)
                {
                    ReadVersion = nv;
                    CursorChanged?.Invoke("readVersion", nv);
                }
            }
            if (outList.Count == 0) break;
        }
        EmptyRounds = outList.Count == 0 ? EmptyRounds + 1 : 0;
        return outList;
    }

    // ---------------- 发送 / 撤回 ----------------

    public static string NewClientMsgId() => Guid.NewGuid().ToString("N");

    private static PbWriter BuildSendBody(string convId, int convType, long shortId, string content,
        int messageType, string ticket, string clientMsgId, long refMsgId, string refHint, int refType)
    {
        var sm = new PbWriter();
        sm.Str(1, convId);
        sm.VintForce(2, convType);
        if (shortId != 0) sm.VintForce(3, shortId);
        sm.Str(4, content);
        long now = NowMs();
        // ext 五件套 + 气泡（无气泡时不写）
        sm.MapStr(5, "s:client_message_id", clientMsgId);
        sm.MapStr(5, "s:stime", now.ToString());
        sm.MapStr(5, "s:mentioned_users", "");
        sm.MapStr(5, "a:enter_method", "click_message");
        sm.MapStr(5, "a:im_client_send_msg_time", now.ToString());
        sm.VintForce(6, messageType);
        sm.Str(7, ticket ?? "");
        sm.Str(8, clientMsgId);
        if (refMsgId > 0)
        {
            var rf = new PbWriter();
            rf.VintForce(1, refMsgId);
            rf.Str(2, string.IsNullOrEmpty(refHint) ? DefaultRefHint(refMsgId, refType) : refHint);
            sm.Sub(11, rf);
        }
        var body = new PbWriter();
        body.Sub(CmdSendMessage, sm);
        return body;
    }

    public async Task<SendResult> SendMessageAsync(string convId, int convType, long shortId, string content,
        int messageType, string ticket, long refMsgId = 0, string refHint = null, int refType = 7)
    {
        string cid = NewClientMsgId();
        var body = BuildSendBody(convId, convType, shortId, content, messageType, ticket, cid, refMsgId, refHint, refType);
        var r = await PostAsync("v1/message/send", BuildRequest(CmdSendMessage, body)).ConfigureAwait(false);
        var sr = new SendResult { Raw = r.Raw, HttpStatus = r.HttpCode, ClientMsgId = cid };
        if (r.Body != null)
        {
            var sb = Pb.First(Pb.Parse(r.Body), CmdSendMessage);
            if (sb != null)
            {
                var s = sb.Msg();
                sr.ServerMsgId = Pb.Num(s, 1);
                sr.Status = (int)Pb.Num(s, 3);
                sr.ClientMsgId = Pb.Str(s, 4) ?? cid;
                if (sr.ClientMsgId.Length == 0) sr.ClientMsgId = cid;
                sr.CheckCode = Pb.Num(s, 5);
                sr.CheckMessage = Pb.Str(s, 6);
            }
        }
        sr.Ok = r.HttpCode >= 200 && r.HttpCode < 300 && r.StatusCode == 0 && sr.Status == 0 && r.Body != null;
        return sr;
    }

    public async Task<SendResult> RecallMessageAsync(string convId, int convType, long shortId, long serverMsgId)
    {
        var req = new PbWriter();
        req.Str(1, convId);
        if (shortId != 0) req.VintForce(2, shortId);
        req.VintForce(3, convType);
        req.VintForce(4, serverMsgId);
        var body = new PbWriter();
        body.Sub(CmdRecall, req);
        var r = await PostAsync("v1/message/recall", BuildRequest(CmdRecall, body)).ConfigureAwait(false);
        var sr = new SendResult { Raw = r.Raw, HttpStatus = r.HttpCode };
        if (r.Body != null)
        {
            var sb = Pb.First(Pb.Parse(r.Body), CmdRecall);
            if (sb != null)
            {
                var s = sb.Msg();
                sr.ServerMsgId = Pb.Num(s, 1);
                sr.Status = (int)Pb.Num(s, 3);
                sr.CheckCode = Pb.Num(s, 5);
                sr.CheckMessage = Pb.Str(s, 6);
            }
        }
        sr.Ok = r.HttpCode >= 200 && r.HttpCode < 300 && r.StatusCode == 0 && sr.Status == 0 && r.Body != null;
        return sr;
    }

    public static string BuildRefHint(long refMsgId, int refType, string nickname, string content, long refUid, string refSecUid)
    {
        var sb = new StringBuilder("{");
        sb.Append("\"version\":1");
        sb.Append(",\"refmsg_type\":").Append(refType <= 0 ? 7 : refType);
        if (!string.IsNullOrEmpty(nickname)) sb.Append(",\"nickname\":\"").Append(EscJson(nickname)).Append('"');
        if (!string.IsNullOrEmpty(content))
        {
            var one = content.Length > 60 ? content.Substring(0, 60) + "…" : content;
            sb.Append(",\"content\":\"").Append(EscJson(one)).Append('"');
        }
        if (refUid > 0) sb.Append(",\"refmsg_uid\":\"").Append(refUid).Append('"');
        if (!string.IsNullOrEmpty(refSecUid)) sb.Append(",\"refmsg_sec_uid\":\"").Append(EscJson(refSecUid)).Append('"');
        sb.Append('}');
        return sb.ToString();
    }

    private static string DefaultRefHint(long refMsgId, int refType) => BuildRefHint(refMsgId, refType, "", "", 0L, "");

    private static string EscJson(string s)
    {
        if (s == null) return "";
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append(' ');
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    // ---------------- ticket（cmd 2005） ----------------

    public string CachedTicket(string convId)
    {
        if (_ticketCache.TryGetValue(convId, out var v) && v.Ticket.Length > 0 && NowMs() - v.At <= TicketTtlMs)
            return v.Ticket;
        return "";
    }

    public async Task<TicketResult> GetTicketAsync(string convId, int convType, long shortId)
    {
        var gt = new PbWriter();
        gt.VintForce(1, 1);
        gt.VintForce(2, convType);
        gt.Str(3, convId);
        if (shortId != 0) gt.VintForce(5, shortId);
        var body = new PbWriter();
        body.Sub(CmdGetTicket, gt);
        var r = await PostAsync("v1/conversation/get_ticket", BuildRequest(CmdGetTicket, body)).ConfigureAwait(false);
        var t = new TicketResult { Raw = r.Raw };
        if (r.Body != null)
        {
            var tb = Pb.First(Pb.Parse(r.Body), CmdGetTicket);
            if (tb != null) t.Ticket = Pb.Str(tb.Msg(), 1);
        }
        t.Ok = t.Ticket.Length > 0;
        if (t.Ok) _ticketCache[convId] = (t.Ticket, NowMs());
        return t;
    }

    // ---------------- 引用原文（cmd 211） ----------------

    public async Task<Msg> FetchRefTextAsync(string convId, int convType, long shortId, long serverMessageId, int refIndex = 0, string refHint = "")
    {
        if (serverMessageId <= 0) return null;
        var local = FindLocalMessage(convId, serverMessageId);
        if (local != null && !string.IsNullOrEmpty(local.Content)) return local;

        // 用引用里带的会话内序号反查一页
        if (refIndex > 0)
        {
            try
            {
                var near = await FetchHistoryAsync(convId, convType, shortId, refIndex + 1, 20).ConfigureAwait(false);
                foreach (var one in near)
                {
                    if (one.ServerMsgId == serverMessageId) return one;
                }
            }
            catch { }
        }

        try
        {
            var b = new PbWriter();
            b.VintForce(2, convType);
            if (shortId != 0) b.VintForce(3, shortId);
            b.Str(4, convId);
            b.VintForce(5, serverMessageId);
            var body = new PbWriter();
            body.Sub(CmdGetMessageByServerId, b);
            var r = await PostAsync("v1/message/get_message_by_server_id", BuildRequest(CmdGetMessageByServerId, body)).ConfigureAwait(false);
            if (r.Body == null) return null;
            var root = Pb.Parse(r.Body);

            Msg got = null;
            var hb = Pb.First(root, CmdGetMessageByServerId);
            if (hb != null)
            {
                var hv = hb.Msg();
                var info = Pb.First(hv, 1);
                if (info != null)
                {
                    var mb2 = Pb.First(info.Msg(), 2);
                    if (mb2 != null) got = MsgFromFields(mb2.Msg(), false);
                    if (got == null || string.IsNullOrEmpty(got.Content))
                    {
                        var alt = MsgFromFields(info.Msg(), false);
                        if (!string.IsNullOrEmpty(alt.Content)) got = alt;
                    }
                }
                if (got == null || string.IsNullOrEmpty(got.Content))
                {
                    foreach (var one in Pb.All(hb.Msg(), 2))
                    {
                        var alt = MsgFromFields(one.Msg(), false);
                        if (!string.IsNullOrEmpty(alt.Content)) { got = alt; break; }
                    }
                }
            }
            if (got == null || string.IsNullOrEmpty(got.Content))
            {
                var alt = MsgFromFields(root, false);
                if (!string.IsNullOrEmpty(alt.Content)) got = alt;
            }
            if (got != null && !string.IsNullOrEmpty(got.Content)) RememberLocalMessage(got);
            return got;
        }
        catch
        {
            return null;
        }
    }

    // ---------------- 群成员（cmd 605） / 未读（cmd 2030） / 头像（cmd 2015） ----------------

    public async Task<List<Member>> FetchMembersAsync(Conv cv, int limit = 200)
    {
        var result = new List<Member>();
        if (cv == null || string.IsNullOrEmpty(cv.ConversationId)) return result;
        try
        {
            var req = new PbWriter();
            req.Str(1, cv.ConversationId);
            if (cv.ShortId != 0) req.VintForce(2, cv.ShortId);
            req.VintForce(3, cv.Type);
            req.VintForce(4, 0);
            req.VintForce(5, limit);
            var body = new PbWriter();
            body.Sub(CmdParticipants, req);
            var r = await PostAsync("v1/conversation/participants_list", BuildRequest(CmdParticipants, body, cv.InboxType == 0 ? 1 : cv.InboxType)).ConfigureAwait(false);
            if (r.Body == null) return result;
            var hb = Pb.First(Pb.Parse(r.Body), CmdParticipants);
            if (hb == null) return result;
            var page = Pb.First(hb.Msg(), 1);
            if (page == null) return result;
            foreach (var part in Pb.All(page.Msg(), 1))
            {
                var pm = part.Msg();
                long uid = Pb.Num(pm, 1);
                if (uid == 0) continue;
                if (SelfUid > 0 && uid == SelfUid) continue;
                var m = new Member
                {
                    Uid = uid,
                    SecUid = Pb.Str(pm, 5),
                    Role = (int)Pb.Num(pm, 3),
                    Owner = cv.OwnerUid > 0 && uid == cv.OwnerUid,
                    OnlineStatus = (int)Pb.Num(pm, 30),
                    Avatar = Pb.Str(pm, 40),
                };
                if (m.SecUid.Length == 0) m.SecUid = Pb.Str(pm, 4);
                var saved = Archive.NameOf(uid.ToString());
                m.Name = string.IsNullOrEmpty(saved) ? uid.ToString() : saved;
                result.Add(m);
                if (result.Count >= limit) break;
            }
        }
        catch { }
        return result;
    }

    public async Task<int> FetchUnreadAsync(Conv cv)
    {
        if (cv == null || string.IsNullOrEmpty(cv.ConversationId)) return 0;
        try
        {
            var req = new PbWriter();
            req.VintForce(2, cv.Type);
            if (cv.ShortId != 0) req.VintForce(3, cv.ShortId);
            req.Str(5, cv.ConversationId);
            var body = new PbWriter();
            body.Sub(CmdUnreadCount, req);
            var r = await PostAsync("v1/client/unread_count", BuildRequest(CmdUnreadCount, body, cv.InboxType == 0 ? 1 : cv.InboxType)).ConfigureAwait(false);
            if (r.Body == null) return 0;
            var hb = Pb.First(Pb.Parse(r.Body), CmdUnreadCount);
            if (hb == null) return 0;
            var un = Pb.First(hb.Msg(), 1);
            var u = un == null ? hb.Msg() : un.Msg();
            int badge = (int)Pb.Num(u, 1);
            return badge < 0 ? 0 : badge;
        }
        catch { return 0; }
    }

    public async Task<string> FetchAvatarUrlAsync(long uid)
        => (await FetchProfileInfoAsync(uid).ConfigureAwait(false)).Avatar;

    /// <summary>
    /// cmd 2015 v1/profile/get_info（原版 ImClient.fetchAvatarUrl / fillCoreInfo 对应）：
    /// 响应 Profile：1 nick_name / 2 protrait（头像）/ 3 备用头像字段 / 5 uid。
    /// </summary>
    public async Task<(string Nickname, string Avatar)> FetchProfileInfoAsync(long uid)
    {
        if (uid <= 0) return ("", "");
        try
        {
            var req = new PbWriter();
            req.VintForce(1, uid);
            req.VintForce(2, 1);
            var body = new PbWriter();
            body.Sub(CmdGetProfileInfo, req);
            var r = await PostAsync("v1/profile/get_info", BuildRequest(CmdGetProfileInfo, body, 1)).ConfigureAwait(false);
            if (r.Body == null) return ("", "");
            var hb = Pb.First(Pb.Parse(r.Body), CmdGetProfileInfo);
            if (hb == null) return ("", "");
            var pf = Pb.First(hb.Msg(), 1);
            var p = pf == null ? hb.Msg() : pf.Msg();
            var nick = Pb.Str(p, 1);
            var url = Pb.Str(p, 2);
            if (url.Length == 0) url = Pb.Str(p, 3);
            return (nick, url);
        }
        catch { return ("", ""); }
    }

    /// <summary>
    /// cmd 901 v1/conversation/get_core_info（原版 ImClient.fillCoreInfo 移植）：
    /// 请求 1 conversation_id / 2 short_id / 3 conversation_type；
    /// 响应 901 → 1 ConversationCoreInfo：5 name / 6 desc / 7 icon / 12 owner /
    /// 17 creator_uid / 18 create_time / 30 security_conversation_id。
    /// 单聊的 core_info.name 常常为空，群聊才有名字/图标。
    /// </summary>
    public async Task<CoreInfo> FetchCoreInfoAsync(Conv cv, CancellationToken ct = default)
    {
        var info = new CoreInfo();
        if (cv == null || string.IsNullOrEmpty(cv.ConversationId)) return info;
        try
        {
            var req = new PbWriter();
            req.Str(1, cv.ConversationId);
            if (cv.ShortId != 0) req.VintForce(2, cv.ShortId);
            req.VintForce(3, cv.Type == 0 ? 1 : cv.Type);
            var body = new PbWriter();
            body.Sub(CmdGetCoreInfo, req);
            var r = await PostAsync("v1/conversation/get_core_info",
                BuildRequest(CmdGetCoreInfo, body, cv.InboxType == 0 ? 1 : cv.InboxType)).ConfigureAwait(false);
            if (r.Body == null) return info;
            var top = Pb.Parse(r.Body);
            var hb = Pb.First(top, CmdGetCoreInfo);
            var inner = hb == null ? top : hb.Msg();
            List<PbField> c = null;
            var core = Pb.First(inner, 1);
            if (core != null)
            {
                var t = core.Msg();
                if (Pb.Str(t, 5).Length > 0 || Pb.Num(t, 18) > 0) c = t;
            }
            if (c == null)
            {
                // 兜底：有的服务端把 core_info 直接放在 901 外层（原版同款兜底）
                var flat = Pb.First(top, 1);
                if (flat != null) c = flat.Msg();
            }
            if (c == null) return info;
            info.Name = Pb.Str(c, 5);
            info.Desc = Pb.Str(c, 6);
            info.Icon = Pb.Str(c, 7);
            info.CreateTime = Pb.Num(c, 18);
            info.OwnerUid = Pb.Num(c, 12);
            if (info.OwnerUid == 0) info.OwnerUid = Pb.Num(c, 17);
            info.SecConvId = Pb.Str(c, 30);
        }
        catch { }
        return info;
    }

    /// <summary>
    /// 网页端批量查昵称：GET /aweme/v1/web/im/user/info/?sec_user_ids=[...]（原版 ImClient.fetchNicknames）。
    /// 返回 sec_uid → 昵称。单聊的 core_info / 2015 都拿不到名字时用它兜底。
    /// </summary>
    public async Task<Dictionary<string, string>> FetchNicknamesWebAsync(IReadOnlyList<string> secUids, CancellationToken ct = default)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = secUids == null
            ? new List<string>()
            : secUids.Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        if (list.Count == 0) return result;
        try
        {
            var arr = "[" + string.Join(",", list.Select(s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")) + "]";
            var url = "https://www.douyin.com/aweme/v1/web/im/user/info/?sec_user_ids=" + Uri.EscapeDataString(arr)
                + "&device_platform=webapp&aid=6383&channel=channel_pc_web";
            var (code, body) = await Net.GetStringAsync(url, Net.UaDesktop, "https://www.douyin.com/chat", Cookie, 12, ct).ConfigureAwait(false);
            if (code != 200 || string.IsNullOrWhiteSpace(body)) return result;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                WalkNicknames(doc.RootElement, result);
            }
            catch { }
            if (result.Count == 0)
            {
                // 兜底：只抓昵称，按顺序配回（原版 fetchNicknames 的兜底分支）
                var ms = System.Text.RegularExpressions.Regex.Matches(body, "\"nickname\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                for (int i = 0; i < ms.Count && i < list.Count; i++)
                {
                    var nm = SafeJsonString(ms[i].Groups[1].Value);
                    if (!string.IsNullOrEmpty(nm)) result[list[i]] = nm;
                }
            }
        }
        catch { }
        return result;
    }

    private static void WalkNicknames(System.Text.Json.JsonElement e, Dictionary<string, string> map)
    {
        if (e.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            string su = null, nick = null;
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                if (p.Name == "sec_uid") su = p.Value.GetString();
                else if (p.Name == "nickname" || p.Name == "nick_name") nick = p.Value.GetString();
            }
            if (!string.IsNullOrEmpty(su) && !string.IsNullOrEmpty(nick) && !map.ContainsKey(su)) map[su] = nick;
            foreach (var p in e.EnumerateObject()) WalkNicknames(p.Value, map);
        }
        else if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var it in e.EnumerateArray()) WalkNicknames(it, map);
        }
    }

    private static string SafeJsonString(string escapedBody)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<string>("\"" + escapedBody + "\"") ?? ""; }
        catch { return escapedBody; }
    }

    // ---------------- 退群（cmd 652） / 建会话（cmd 609） ----------------

    public async Task<bool> LeaveConversationAsync(Conv cv)
    {
        if (cv == null || string.IsNullOrEmpty(cv.ConversationId)) return false;
        try
        {
            var req = new PbWriter();
            req.Str(1, cv.ConversationId);
            if (cv.ShortId != 0) req.VintForce(2, cv.ShortId);
            req.VintForce(3, cv.Type);
            var body = new PbWriter();
            body.Sub(CmdLeaveConversation, req);
            var r = await PostAsync("v1/conversation/leave", BuildRequest(CmdLeaveConversation, body, cv.InboxType)).ConfigureAwait(false);
            return r.Ok;
        }
        catch { return false; }
    }

    public async Task<Conv> CreateConversationAsync(long toUserId)
    {
        var cb = new PbWriter();
        cb.VintForce(1, 1);
        cb.VintForce(2, toUserId);
        cb.VintForce(3, 1);
        cb.Str(4, NewClientMsgId());
        var body = new PbWriter();
        body.Sub(CmdCreateConversation, cb);
        var cv = new Conv { ToUserId = toUserId };
        try
        {
            var r = await PostAsync("v2/conversation/create", BuildRequest(CmdCreateConversation, body)).ConfigureAwait(false);
            if (r.Body == null) return cv;
            var cb2 = Pb.First(Pb.Parse(r.Body), CmdCreateConversation);
            if (cb2 == null) return cv;
            var conv = Pb.First(cb2.Msg(), 1);
            if (conv == null) return cv;
            var ci = conv.Msg();
            cv.ConversationId = Pb.Str(ci, 1);
            cv.ShortId = Pb.Num(ci, 2);
            cv.Type = (int)Pb.Num(ci, 3);
            cv.Ticket = Pb.Str(ci, 4);
            var core = Pb.First(ci, 50);
            if (core != null)
            {
                var fresh = Pb.Str(core.Msg(), 5);
                if (fresh.Length > 0) cv.Name = fresh;
            }
            return cv;
        }
        catch { return cv; }
    }

    // ---------------- ext / 引用 / 防撤回 ----------------

    private static void ApplyExt(Msg g, List<PbField> m)
    {
        try
        {
            var ext = Pb.All(m, 9);
            ext.AddRange(Pb.All(m, 15));
            if (ext.Count == 0) return;
            g.ExtCount = ext.Count;
            foreach (var f in ext)
            {
                var k = f.AsMapKey();
                if (k == "a:chat_bubble") g.PeerBubble = f.AsMapValue();
                else if (k == "s:mentioned_users" || k == "a:mentioned_users" || k == "s:mention_users")
                {
                    var v = f.AsMapValue();
                    if (!string.IsNullOrEmpty(v)) g.Mentions = v;
                }
            }
        }
        catch { }
    }

    private static void ReadRef(Msg g, List<PbField> m)
    {
        var rf = Pb.First(m, 18);
        if (rf == null) return;
        var r = rf.Msg();
        long id = Pb.Num(r, 1);
        if (id <= 0) return;
        g.RefMsgId = id;
        g.RefHint = Pb.Str(r, 2);
        g.RefMsgType = (int)Pb.Num(r, 3);
        g.RefStatus = (int)Pb.Num(r, 4);
        g.RefRootId = Pb.Num(r, 5);
        long i1 = Pb.Num(r, 8);
        long i2 = Pb.Num(r, 9);
        g.RefIndex = i2 > 0 ? i2 : i1;
    }

    public static string RefWhy(int status) => status switch
    {
        1 => "已不存在",
        2 => "不可见",
        3 => "已被撤回",
        4 => "已删除",
        _ => ""
    };

    public static bool IsRecalled(string content)
    {
        if (string.IsNullOrEmpty(content)) return false;
        var c = content.Trim();
        if (c.Length == 0) return false;
        return c.Contains("\"recalled\"") || c.Contains("recall_content")
               || c.Contains("Recall Content Hided") || c.Contains("recall_msg")
               || c.Contains("\"is_recall\":true") || c.Contains("\"is_recall\": true");
    }

    private static string MsgKey(string convId, long msgId) => (convId ?? "") + "#" + msgId;

    private static void RememberLocalMessage(Msg g)
    {
        if (g == null || g.ServerMsgId <= 0) return;
        if (string.IsNullOrEmpty(g.Content)) return;
        lock (MsgGate)
        {
            if (MsgById.Count > 3000) MsgById.Clear();
            MsgById[MsgKey(g.ConversationId, g.ServerMsgId)] = g;
        }
    }

    private static Msg FindLocalMessage(string convId, long serverMsgId)
    {
        lock (MsgGate)
        {
            if (MsgById.TryGetValue(MsgKey(convId, serverMsgId), out var hit) && !string.IsNullOrEmpty(hit.Content))
                return hit;
        }
        return null;
    }

    /// <summary>cmd 901 get_core_info 的原始响应（排查用；业务字段请用 2006 的 field 50）。</summary>
    public async Task<string> RawCoreInfoAsync(Conv cv)
    {
        if (cv == null || string.IsNullOrEmpty(cv.ConversationId)) return "";
        try
        {
            var req = new PbWriter();
            req.Str(1, cv.ConversationId);
            if (cv.ShortId != 0) req.VintForce(2, cv.ShortId);
            req.VintForce(3, cv.Type);
            var body = new PbWriter();
            body.Sub(CmdGetCoreInfo, req);
            var r = await PostAsync("v1/conversation/get_core_info", BuildRequest(CmdGetCoreInfo, body)).ConfigureAwait(false);
            if (r.Body == null) return r.Raw;
            return Convert.ToHexString(r.Body).ToLowerInvariant() + "\n" + r.Raw;
        }
        catch (Exception ex)
        {
            return "error: " + ex.Message;
        }
    }
}
