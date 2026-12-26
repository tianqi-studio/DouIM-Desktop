using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DouIM.Core.Ai;
using DouIM.Core.Cards;
using DouIM.Core.Media;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.Core.LocalApi;

/// <summary>
/// 本地 HTTP 接口（LocalApi.java 移植）：只绑 127.0.0.1，默认 8791（被占就往上探 20 个）。
/// 除 /handshake 外，所有请求必须带 X-DouIM-Key 头（首次 /handshake 把随机 key 交给插件）。
/// 端点：/handshake /dsh_ready /port_hint /ping /status /convs /msgs /history /find /net /dshlog /log
///       /inbox /take /release /black_add /black_rm /conv /core /heat /config /send /members /sendmedia
/// 用 TcpListener 手写 HTTP/1.1，避免 HttpListener 的 URL ACL / 管理员权限问题。
/// </summary>
public sealed class LocalHttpServer
{
    public const int DefaultPort = 8791;
    public const string Version = "1.0.0";
    private const long PluginAliveMs = 45000;

    private readonly ConfigStore _store;
    private readonly ImClient _im;
    private readonly AutoReply _engine;

    private TcpListener _listener;
    private CancellationTokenSource _cts;
    private bool _listening;

    public int BoundPort { get; private set; }
    public bool Listening => _listening && BoundPort > 0;
    public string PluginVer { get; private set; } = "";
    public long LastPluginAt { get; private set; }
    public string FocusConvId { get; set; } = "";
    public Func<string, Conv> ConvFinder { get; set; }
    public Func<List<Conv>> ConvsProvider { get; set; }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public LocalHttpServer(ConfigStore store, ImClient im, AutoReply engine)
    {
        _store = store;
        _im = im;
        _engine = engine;
    }

    private bool PluginAlive => LastPluginAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - LastPluginAt < PluginAliveMs;

    // ------------------------------------------------------------ 生命周期

    public int Start()
    {
        if (_listening) return BoundPort;
        int want = Math.Clamp(_store.Config.LocalPort, 1024, 65535);
        int bound = 0;
        for (int k = 0; k < 20; k++)
        {
            int p = want + k;
            if (p > 65535) break;
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p);
                l.Start(50);
                _listener = l;
                bound = p;
                break;
            }
            catch (SocketException)
            {
                // 端口被占用，继续往上探
            }
        }
        if (bound == 0)
        {
            LogStore.Add("LocalApi", "本地接口启动失败：" + want + " 起 20 个端口全被占用");
            return 0;
        }
        BoundPort = bound;
        _listening = true;
        _store.Config.EnsureLocalKey();
        if (bound != want)
        {
            _store.Config.LocalPort = bound;
            _store.Save();
            LogStore.Add("LocalApi", "原端口 " + want + " 被占用，改用 " + bound);
        }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(ct), ct);
        LogStore.Add("LocalApi", "本地接口已开：http://127.0.0.1:" + bound);
        return bound;
    }

    public void Stop()
    {
        _listening = false;
        BoundPort = 0;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            _ = Task.Run(() => HandleConnAsync(client, ct), ct);
        }
    }

    // ------------------------------------------------------------ 连接处理

    private async Task HandleConnAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var head = await ReadHeadAsync(stream, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(head)) return;
                var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                var first = lines[0].Split(' ');
                var method = first.Length > 0 ? first[0] : "GET";
                var target = first.Length > 1 ? first[1] : "/";
                var path = target;
                var query = "";
                int qi = target.IndexOf('?');
                if (qi >= 0) { path = target[..qi]; query = target[(qi + 1)..]; }
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int c = lines[i].IndexOf(':');
                    if (c > 0) headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
                }
                var qs = ParseQuery(query);

                int len = 0;
                if (headers.TryGetValue("content-length", out var cl)) int.TryParse(cl.Trim(), out len);
                var body = "";
                if (len > 0 && len < 1_048_576)
                {
                    var buf = new byte[len];
                    int got = 0;
                    while (got < len)
                    {
                        int r = await stream.ReadAsync(buf.AsMemory(got, len - got), ct).ConfigureAwait(false);
                        if (r <= 0) break;
                        got += r;
                    }
                    body = Encoding.UTF8.GetString(buf, 0, got);
                }

                bool handshake = path == "/handshake";
                if (!handshake)
                {
                    var key = headers.TryGetValue("x-douim-key", out var k) ? k : "";
                    var want = _store.Config.EnsureLocalKey();
                    if (!string.Equals(key, want, StringComparison.Ordinal))
                    {
                        await WriteAsync(stream, 401, "{\"ok\":false,\"error\":\"bad key\"}", ct).ConfigureAwait(false);
                        return;
                    }
                }

                LastPluginAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (qs.TryGetValue("ver", out var pv) && pv.Length > 0) PluginVer = pv;

                string json;
                try
                {
                    json = await RouteAsync(method, path, qs, body, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    json = Err(ex.Message);
                }
                await WriteAsync(stream, 200, json, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // 单个连接出错不影响服务
        }
    }

    private static async Task<string> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new List<byte>(512);
        var one = new byte[1];
        while (buf.Count < 65536)
        {
            int r = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (r <= 0) break;
            buf.Add(one[0]);
            int n = buf.Count;
            if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10) break;
        }
        return buf.Count == 0 ? null : Encoding.UTF8.GetString(buf.ToArray());
    }

    private static async Task WriteAsync(NetworkStream stream, int code, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json ?? "{}");
        var head = "HTTP/1.1 " + code + (code == 200 ? " OK" : " Unauthorized") + "\r\n"
                   + "Content-Type: application/json; charset=utf-8\r\n"
                   + "Content-Length: " + bytes.Length + "\r\n"
                   + "Connection: close\r\n\r\n";
        var hb = Encoding.UTF8.GetBytes(head);
        await stream.WriteAsync(hb, ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ 路由

    private async Task<string> RouteAsync(string method, string path, Dictionary<string, string> qs, string body, CancellationToken ct)
    {
        var cfg = _store.Config;
        switch (path)
        {
            case "/handshake":
            {
                var pa = qs.TryGetValue("pa", out var v) ? v : "";
                var d = new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["key"] = cfg.EnsureLocalKey(),
                    ["port"] = BoundPort,
                    ["name"] = "douim",
                    ["version"] = Version,
                };
                if (pa.Length > 0) d["pa"] = pa;
                LogStore.Add("LocalApi", "插件来握手了，密钥已交给它");
                return ToJson(d);
            }
            case "/dsh_ready":
            {
                var ago = LastPluginAt == 0 ? -1 : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - LastPluginAt;
                return ToJson(new Dictionary<string, object>
                {
                    ["ok"] = PluginAlive,
                    ["ver"] = PluginVer,
                    ["ago"] = ago,
                    ["port"] = BoundPort,
                    ["useDsh"] = cfg.AiBackend == "dsh",
                });
            }
            case "/port_hint":
            {
                qs.TryGetValue("p", out var ps);
                int.TryParse(ps, out var np);
                return ToJson(new Dictionary<string, object> { ["ok"] = np > 0, ["hint"] = np, ["port"] = cfg.LocalPort });
            }
            case "/ping":
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["name"] = "douim", ["version"] = Version });
            case "/status":
                return StatusJson();
            case "/convs":
                return ConvsJson(qs.TryGetValue("n", out var cNs) && int.TryParse(cNs, out var cN) ? cN : 50);
            case "/msgs":
            {
                qs.TryGetValue("n", out var mNs);
                int.TryParse(mNs, out var mN);
                return await MsgsJsonAsync(qs.GetValueOrDefault("conv", ""), mN <= 0 ? 20 : mN, ct).ConfigureAwait(false);
            }
            case "/history":
            {
                qs.TryGetValue("n", out var hNs);
                int.TryParse(hNs, out var hN);
                return await HistoryJsonAsync(qs.GetValueOrDefault("conv", ""), hN <= 0 ? 60 : Math.Min(hN, 200), ct).ConfigureAwait(false);
            }
            case "/find":
                return FindJson(qs.GetValueOrDefault("q", ""));
            case "/net":
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["summary"] = ImClient.NetSummary(), ["detail"] = ImClient.NetDetail() });
            case "/dshlog":
            {
                var t = (qs.GetValueOrDefault("text", "") ?? "").Trim();
                if (t.Length > 0)
                {
                    var ver = (qs.GetValueOrDefault("ver", "") ?? "").Trim();
                    LogStore.Add(ver.Length == 0 ? "DSH: " + t : "DSH(" + ver + "): " + t);
                }
                return ToJson(new Dictionary<string, object> { ["ok"] = true });
            }
            case "/log":
            {
                qs.TryGetValue("n", out var lNs);
                if (!int.TryParse(lNs, out var lN) || lN <= 0) lN = 60;
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["lines"] = LogStore.Tail(lN) });
            }
            case "/inbox":
                return await InboxJsonAsync(qs, ct).ConfigureAwait(false);
            case "/take":
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["last"] = Inbox.LastSeq });
            case "/release":
            {
                qs.TryGetValue("seq", out var ss);
                long.TryParse(ss, out var from);
                Inbox.ReleaseFrom(from);
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["last"] = Inbox.LastSeq });
            }
            case "/black_add":
            {
                var after = cfg.BlackAdd(qs.GetValueOrDefault("conv", ""));
                _store.Save();
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["blacklist"] = after });
            }
            case "/black_rm":
            {
                var after = cfg.BlackRemove(qs.GetValueOrDefault("conv", ""));
                _store.Save();
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["blacklist"] = after });
            }
            case "/conv":
                return ConvDetailJson(qs);
            case "/core":
            {
                Conv cv = null;
                if (qs.TryGetValue("id", out var id) && id.Length > 0) cv = FindConvFor(id);
                if (cv == null) cv = ConvByIndex(qs.GetValueOrDefault("i", ""));
                if (cv == null) return Err("没有这个会话");
                var raw = await _im.RawCoreInfoAsync(cv).ConfigureAwait(false);
                return ToJson(new Dictionary<string, object> { ["ok"] = true, ["id"] = cv.ConversationId, ["raw"] = raw });
            }
            case "/heat":
            {
                if (method == "POST")
                {
                    using var hdoc = TryParse(body);
                    if (hdoc != null)
                    {
                        var note = Field(hdoc, "note");
                        if (note.Length > 0) LogStore.Add("LocalApi", "节律结论已更新：" + (note.Length > 120 ? note[..120] + "…" : note));
                    }
                    return "{\"ok\":true}";
                }
                return HeatJson();
            }
            case "/config":
                return method == "POST" ? ConfigSet(body) : ConfigGet();
            case "/send":
                return method == "POST" ? await SendAsync(body, ct).ConfigureAwait(false) : Err("use POST");
            case "/members":
            {
                qs.TryGetValue("limit", out var ls);
                if (!int.TryParse(ls, out var lim) || lim <= 0) lim = 200;
                return await MembersJsonAsync(qs.GetValueOrDefault("conv", ""), lim).ConfigureAwait(false);
            }
            case "/sendmedia":
                return method == "POST" ? await SendMediaAsync(body, ct).ConfigureAwait(false) : Err("use POST");
            default:
                return "{\"ok\":false,\"error\":\"no such path\"}";
        }
    }

    // ------------------------------------------------------------ 业务：状态 / 会话 / 消息

    private string StatusJson()
    {
        var cfg = _store.Config;
        var d = new Dictionary<string, object>
        {
            ["ok"] = true,
            ["logged"] = cfg.LoggedIn,
            ["uid"] = cfg.Uid,
            ["nick"] = cfg.Nickname,
            ["douyinId"] = cfg.SelfDouyinId,
            ["convs"] = ConvsProvider?.Invoke()?.Count ?? 0,
            ["version"] = Version,
            ["focus"] = FocusConvId,
            ["inbox"] = Inbox.Size,
            ["engine"] = _engine != null && _engine.IsRunning,
            ["aiEnabled"] = cfg.AiEnabled,
            ["backend"] = cfg.AiBackend,
            ["port"] = BoundPort,
            ["pluginAlive"] = PluginAlive,
            ["pluginVer"] = PluginVer,
        };
        return ToJson(d);
    }

    private Conv FindConvFor(string convId)
    {
        if (string.IsNullOrEmpty(convId)) return null;
        try
        {
            var c = ConvFinder?.Invoke(convId);
            if (c != null) return c;
            var list = ConvsProvider?.Invoke();
            c = list?.FirstOrDefault(x => x.ConversationId == convId);
            if (c != null) return c;
        }
        catch { }
        return new Conv
        {
            ConversationId = convId,
            Type = convId.StartsWith("0:1:") ? 1 : 2,
        };
    }

    private Conv ConvByIndex(string idx)
    {
        if (!int.TryParse(idx, out var i)) return null;
        var list = ConvsProvider?.Invoke();
        if (list == null || i < 0 || i >= list.Count) return null;
        return list[i];
    }

    private string ConvsJson(int n)
    {
        var list = ConvsProvider?.Invoke() ?? new List<Conv>();
        if (n <= 0) n = 50;
        var items = new List<Dictionary<string, object>>();
        foreach (var cv in list.Take(n))
        {
            items.Add(new Dictionary<string, object>
            {
                ["id"] = cv.ConversationId,
                ["short"] = cv.ShortId,
                ["type"] = cv.Type,
                ["name"] = cv.Pretty(),
                ["uid"] = cv.ToUserId,
                ["dy"] = cv.DouyinId,
                ["badge"] = cv.Badge,
                ["one"] = cv.OneSided,
                ["sec"] = cv.SecConvId,
                ["peer_sec"] = cv.SecUid,
                ["create"] = cv.CreateTime,
                ["owner"] = cv.OwnerUid,
                ["owner_name"] = cv.OwnerName,
                ["avatar"] = cv.Avatar,
                ["members"] = cv.Members,
            });
        }
        return ToJson(new Dictionary<string, object> { ["ok"] = true, ["items"] = items });
    }

    private string ConvDetailJson(Dictionary<string, string> qs)
    {
        Conv cv = null;
        if (qs.TryGetValue("id", out var id) && id.Length > 0) cv = FindConvFor(id);
        if (cv == null) cv = ConvByIndex(qs.GetValueOrDefault("i", ""));
        if (cv == null) return Err("没有这个会话");
        return ToJson(new Dictionary<string, object>
        {
            ["ok"] = true,
            ["id"] = cv.ConversationId,
            ["short"] = cv.ShortId,
            ["type"] = cv.Type,
            ["typeLabel"] = cv.TypeLabel(),
            ["name"] = cv.DisplayName(),
            ["uid"] = cv.ToUserId,
            ["dy"] = cv.DouyinId,
            ["sec"] = cv.SecConvId,
            ["peer_sec"] = cv.SecUid,
            ["create"] = cv.CreateTime,
            ["createText"] = Profile.UidEra.FmtDay(cv.CreateTime),
            ["owner"] = cv.OwnerUid,
            ["ownerName"] = cv.OwnerName,
            ["members"] = cv.Members,
            ["badge"] = cv.Badge,
            ["inbox"] = cv.InboxType,
            ["archived"] = cv.Archived,
            ["detail"] = cv.Detail(),
        });
    }

    private async Task<string> MsgsJsonAsync(string convArg, int n, CancellationToken ct)
    {
        var cv = FindConvFor(convArg);
        if (cv == null || cv.ConversationId.Length == 0) return Err("no conv");
        try
        {
            var list = await _im.FetchMessagesAsync(cv.ConversationId, cv.Type == 0 ? 1 : cv.Type, cv.ShortId, n).ConfigureAwait(false);
            var items = new List<Dictionary<string, object>>();
            foreach (var m in list.OrderBy(x => x.TimeMs).ThenBy(x => x.ServerMsgId))
            {
                items.Add(new Dictionary<string, object>
                {
                    ["id"] = m.ServerMsgId.ToString(),
                    ["from"] = m.Sender.ToString(),
                    ["mine"] = m.Sender == _im.SelfUid,
                    ["type"] = m.MessageType,
                    ["t"] = m.CreateTime,
                    ["text"] = Clip(MsgCard.DisplayText(m.EffectiveContent, m.MessageType), 400),
                });
            }
            return ToJson(new Dictionary<string, object> { ["ok"] = true, ["items"] = items });
        }
        catch (Exception ex)
        {
            return Err(ex.Message);
        }
    }

    private async Task<string> HistoryJsonAsync(string convArg, int n, CancellationToken ct)
    {
        var cv = FindConvFor(convArg);
        if (cv == null || cv.ConversationId.Length == 0) return Err("no conv");
        var id = cv.ConversationId;
        int type = cv.Type == 0 ? 1 : cv.Type;
        long shortId = cv.ShortId;
        try
        {
            var list = await _im.FetchMessagesAsync(id, type, shortId, n).ConfigureAwait(false);
            var sorted = list.OrderBy(x => x.TimeMs).ThenBy(x => x.ServerMsgId).ToList();
            var byId = new Dictionary<long, Msg>();
            foreach (var mm in sorted) byId[mm.ServerMsgId] = mm;

            var names = new Dictionary<string, string>();
            foreach (var m in sorted)
            {
                var u = m.Sender.ToString();
                if (names.ContainsKey(u)) continue;
                var nm = Archive.NameOf(u);
                if (nm.Length > 0) names[u] = nm;
            }

            int refBudget = 12;
            var items = new List<Dictionary<string, object>>();
            foreach (var m in sorted)
            {
                var jc = (m.EffectiveContent ?? "").Replace("\r", " ").Replace("\n", " ");
                var item = new Dictionary<string, object>
                {
                    ["id"] = m.ServerMsgId.ToString(),
                    ["from"] = m.Sender.ToString(),
                    ["name"] = Archive.NameOf(m.Sender.ToString()),
                    ["mine"] = m.Sender == _im.SelfUid,
                    ["type"] = m.MessageType,
                    ["t"] = m.CreateTime,
                    ["text"] = Clip(MsgCard.DisplayText(m.EffectiveContent, m.MessageType), 600),
                    ["json"] = Clip(jc, 4000),
                    ["img"] = Clip(MsgCard.ImageOf(m.EffectiveContent) ?? "", 6000000),
                    ["revoked"] = ImClient.IsRecalled(m.Content),
                };
                if (m.RefMsgId > 0)
                {
                    var why = ImClient.RefWhy(m.RefStatus);
                    string rt = "", ru = "";
                    if (why.Length == 0)
                    {
                        if (byId.TryGetValue(m.RefMsgId, out var same) && !string.IsNullOrEmpty(same.Content))
                        {
                            rt = MsgCard.DisplayText(same.EffectiveContent, same.MessageType);
                            ru = same.Sender.ToString();
                        }
                        else if (refBudget > 0)
                        {
                            refBudget--;
                            var r = await _im.FetchRefTextAsync(id, type, shortId, m.RefMsgId, (int)Math.Min(m.RefIndex, int.MaxValue)).ConfigureAwait(false);
                            if (r != null && !string.IsNullOrEmpty(r.Content))
                            {
                                rt = MsgCard.DisplayText(r.EffectiveContent, r.MessageType);
                                ru = r.Sender.ToString();
                            }
                        }
                    }
                    if (rt.Length == 0 && !string.IsNullOrEmpty(m.RefHint)) rt = m.RefHint;
                    item["quote"] = new Dictionary<string, object>
                    {
                        ["id"] = m.RefMsgId.ToString(),
                        ["status"] = m.RefStatus,
                        ["why"] = why,
                        ["uid"] = ru,
                        ["name"] = ru.Length > 0 ? Archive.NameOf(ru) : "",
                        ["text"] = Clip(rt, 300),
                    };
                }
                items.Add(item);
            }

            return ToJson(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["conv"] = id,
                ["name"] = cv.DisplayName(),
                ["type"] = type,
                ["group"] = type == 2,
                ["members"] = cv.Members,
                ["names"] = names,
                ["count"] = items.Count,
                ["items"] = items,
            });
        }
        catch (Exception ex)
        {
            return Err(ex.Message);
        }
    }

    private string FindJson(string q)
    {
        var needle = (q ?? "").Trim();
        var items = new List<Dictionary<string, object>>();
        foreach (var cv in ConvsProvider?.Invoke() ?? new List<Conv>())
        {
            if (items.Count >= 20) break;
            bool match = needle.Length == 0 || cv.ConversationId.Contains(needle) || (cv.Name ?? "").Contains(needle)
                         || (cv.GroupName ?? "").Contains(needle) || (cv.DouyinId ?? "").Contains(needle)
                         || cv.ToUserId.ToString() == needle;
            if (!match) continue;
            items.Add(new Dictionary<string, object> { ["id"] = cv.ConversationId, ["name"] = cv.Pretty(), ["type"] = cv.Type });
        }
        return ToJson(new Dictionary<string, object> { ["ok"] = true, ["items"] = items });
    }

    private async Task<string> InboxJsonAsync(Dictionary<string, string> qs, CancellationToken ct)
    {
        var cfg = _store.Config;
        if (!cfg.AiEnabled) return ToJson(new Dictionary<string, object> { ["ok"] = true, ["last"] = Inbox.LastSeq, ["items"] = new List<object>() });
        qs.TryGetValue("since", out var ss);
        long.TryParse(ss, out var since);
        if (qs.GetValueOrDefault("wait", "") == "1")
        {
            qs.TryGetValue("waitMs", out var wms);
            if (!int.TryParse(wms, out var wm) || wm <= 0) wm = 25000;
            if (Inbox.Since(since).Count == 0)
            {
                try { await Inbox.WaitForNewAsync(since, wm, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
        var list = cfg.AiBackend == "dsh" ? Inbox.Take(since) : Inbox.Since(since);
        var items = list.Select(e => new Dictionary<string, object>
        {
            ["seq"] = e.Seq,
            ["conv"] = e.Conv,
            ["type"] = e.Type,
            ["short"] = e.ShortId,
            ["from"] = e.From,
            ["fromName"] = e.FromName,
            ["t"] = e.T,
            ["at"] = e.At,
            ["mine"] = e.Mine,
            ["admin"] = e.Admin,
            ["text"] = e.Text,
            ["img"] = e.Img,
            ["msgId"] = e.MsgId,
            ["msgType"] = e.MsgType,
        }).ToList<Dictionary<string, object>>();
        return ToJson(new Dictionary<string, object> { ["ok"] = true, ["last"] = Inbox.LastSeq, ["items"] = items });
    }

    private string HeatJson()
    {
        // 原版 Heat 是群聊节律统计（24 小时分布 + AI 倍率）；桌面端保留接口形状，统计未移植（见 KNOWN_ISSUES.md）
        return ToJson(new Dictionary<string, object>
        {
            ["ok"] = true,
            ["pending"] = "",
            ["profile"] = "",
            ["rate"] = 1.0,
            ["hours"] = new int[24],
            ["multWorkday"] = Enumerable.Repeat(1.0, 24).ToArray(),
            ["multWeekend"] = Enumerable.Repeat(1.0, 24).ToArray(),
            ["files"] = new List<string>(),
            ["note"] = "",
            ["noteAt"] = 0,
            ["supported"] = false,
        });
    }

    // ------------------------------------------------------------ config

    private string ConfigGet()
    {
        var c = _store.Config;
        return ToJson(new Dictionary<string, object>
        {
            ["ok"] = true,
            ["promptAll"] = c.AiPersona ?? "",
            ["fdSplit"] = c.FdSplit,
            ["useDsh"] = c.AiBackend == "dsh",
            ["appReply"] = c.AiBackend != "dsh",
            ["promptHead"] = "",
            ["promptTail"] = Prompts.ProtocolTail,
            ["whitelist"] = c.Whitelist ?? "",
            ["blacklist"] = c.Blacklist ?? "",
            ["groupAtOnly"] = c.GroupAtOnly,
            ["contextSize"] = c.ContextSize,
            ["apiBase"] = c.AiBase ?? "",
            ["apiKey"] = c.AiKey ?? "",
            ["apiModel"] = c.AiModel ?? "",
            ["apiWire"] = c.AiWire ?? "openai-chat",
            ["apiKeyless"] = false,
            ["fallbackApiBase"] = "",
            ["fallbackApiKey"] = "",
            ["fallbackApiModel"] = "",
            ["brainShouldRun"] = c.AiEnabled,
            ["brainRunning"] = _engine != null && _engine.IsRunning,
            ["defaultHead"] = "",
            ["defaultTail"] = Prompts.ProtocolTail,
            ["port"] = c.LocalPort,
            ["uid"] = c.Uid ?? "",
            ["admins"] = c.Admins ?? "",
            ["blueText"] = c.BlueReply,
            ["slowPoll"] = c.SlowPoll,
            ["heatNote"] = "",
            ["heatNoteAt"] = 0,
            ["heatPending"] = "",
            ["heatProfile"] = "",
            ["heatRate"] = 1.0,
            ["backend"] = c.AiBackend,
            ["aiEnabled"] = c.AiEnabled,
        });
    }

    private string ConfigSet(string body)
    {
        var c = _store.Config;
        using var doc = TryParse(body);
        if (doc != null && doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var root = doc.RootElement;
            bool Has(string k) => root.TryGetProperty(k, out _);
            if (Has("useDsh"))
            {
                bool.TryParse(Field(doc, "useDsh"), out var useDsh);
                c.AiBackend = useDsh ? "dsh" : (c.AiBackend == "dsh" ? "douyin" : c.AiBackend);
            }
            if (Has("promptAll")) c.AiPersona = Field(doc, "promptAll");
            if (Has("port") && int.TryParse(Field(doc, "port"), out var p) && p >= 1024 && p <= 65535) c.LocalPort = p;
            if (Has("admins")) c.Admins = Field(doc, "admins");
            if (Has("whitelist")) c.Whitelist = Field(doc, "whitelist");
            if (Has("blacklist")) c.Blacklist = Field(doc, "blacklist");
            if (Has("groupAtOnly") && bool.TryParse(Field(doc, "groupAtOnly"), out var gao)) c.GroupAtOnly = gao;
            if (Has("contextSize") && int.TryParse(Field(doc, "contextSize"), out var cs)) c.ContextSize = Math.Clamp(cs, 2, 100);
            if (Has("apiBase")) c.AiBase = Field(doc, "apiBase");
            if (Has("apiKey")) c.AiKey = Field(doc, "apiKey");
            if (Has("apiModel")) c.AiModel = Field(doc, "apiModel");
            if (Has("apiWire") && Field(doc, "apiWire").Length > 0) c.AiWire = Field(doc, "apiWire");
            _store.Save();
        }
        return ConfigGet();
    }

    // ------------------------------------------------------------ /send /sendmedia /members

    private async Task<SendResult> SendByEngineAsync(Conv conv, string content, int messageType)
    {
        var eng = _engine ?? new AutoReply(_store, _im);
        return await eng.SendRawAsync(conv, content, messageType, 0, null).ConfigureAwait(false);
    }

    private async Task<string> SendAsync(string body, CancellationToken ct)
    {
        var cfg = _store.Config;
        using var doc = TryParse(body);
        if (doc == null) return Err("body 不是合法 JSON");
        var convArg = Field(doc, "conv");
        if (convArg.Length == 0) convArg = FocusConvId;
        if (convArg.Length == 0) return Err("没有指定会话，先在抖IM里选一个");
        var cv = FindConvFor(convArg);
        if (cv == null || cv.ConversationId.Length == 0) return Err("找不到会话 " + convArg);

        var content = Field(doc, "content");
        int messageType = 0;
        int.TryParse(Field(doc, "type"), out messageType);
        if (content.Length == 0)
        {
            var text = Field(doc, "text");
            if (text.Length == 0) return Err("没有内容");
            content = Cards.Cards.Text(text);
            messageType = Cards.Cards.MsgText;
        }
        if (messageType <= 0)
        {
            messageType = Packet.PickMsgType(content);
            if (messageType <= 0) messageType = Cards.Cards.MsgText;
        }
        // 蓝字卡的最终裁决权在 App：开关关着就把带 richTextInfos 的富文本退回普通文字
        if (!cfg.BlueReply && messageType == Cards.Cards.MsgText && content.Contains("richTextInfos"))
        {
            var plain = MsgCard.PlainText(content);
            if (!string.IsNullOrWhiteSpace(plain))
            {
                content = Cards.Cards.Text(plain);
                LogStore.Add("LocalApi", "蓝字回复开关是关的，这条已改成普通白字发出去");
            }
        }
        // 原版已按用户要求移除自动引用：插件传上来的 ref 一律忽略（见 LocalApi.java 注释 m03698）
        var sr = await SendByEngineAsync(cv, content, messageType).ConfigureAwait(false);
        var r = new Dictionary<string, object>
        {
            ["ok"] = sr.Ok,
            ["msgId"] = sr.ServerMsgId.ToString(),
            ["code"] = sr.CheckCode,
            ["check"] = sr.CheckMessage,
        };
        if (!sr.Ok) r["error"] = sr.Raw;
        return ToJson(r);
    }

    private async Task<string> SendMediaAsync(string body, CancellationToken ct)
    {
        using var doc = TryParse(body);
        if (doc == null) return Err("body 不是合法 JSON");
        var cfg = _store.Config;
        var convArg = Field(doc, "conv");
        if (convArg.Length == 0) convArg = FocusConvId;
        if (convArg.Length == 0) return Err("没有指定会话");
        var cv = FindConvFor(convArg);
        if (cv == null) return Err("找不到会话 " + convArg);

        var kind = Field(doc, "kind");
        if (kind.Length == 0) kind = "image";
        var name = Field(doc, "name");
        if (name.Length == 0) name = "image.png";
        var b64 = Field(doc, "data");
        if (b64.Length == 0) return Err("没有 data");
        byte[] raw;
        try { raw = Convert.FromBase64String(b64); }
        catch { return Err("base64 解码失败"); }
        if (raw.Length == 0) return Err("文件是空的");
        if (string.IsNullOrEmpty(cfg.Cookie)) return Err("还没登录（没有 cookie）");

        UploadResult up;
        int msgType;
        string content;
        try
        {
            if (kind == "file")
            {
                up = await Uploader.FileAsync(cfg.Cookie, raw, name, cfg.Uid, ct).ConfigureAwait(false);
                if (!up.Ok) return Err("上传失败：" + up.Error);
                var ext = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..].ToLowerInvariant() : "bin";
                content = "{\"aweType\":15001,\"name\":\"" + Cards.Cards.Esc(name) + "\","
                          + "\"data_size\":" + raw.Length + ","
                          + "\"md5\":\"" + Cards.Cards.Esc(up.Md5) + "\","
                          + "\"skey\":\"" + Cards.Cards.Esc(up.Skey) + "\","
                          + "\"uri\":\"" + Cards.Cards.Esc(up.Uri) + "\","
                          + "\"format\":\"" + Cards.Cards.Esc(ext) + "\"}";
                msgType = 26;
            }
            else if (kind == "video")
            {
                up = await Uploader.VideoAsync(cfg.Cookie, raw, name, cfg.Uid, ct).ConfigureAwait(false);
                if (!up.Ok) return Err("视频上传失败：" + up.Error);
                var poster = "";
                var p64 = Field(doc, "poster");
                if (p64.Length > 0)
                {
                    try
                    {
                        var pb = Convert.FromBase64String(p64);
                        var pu = await Uploader.ImageAsync(cfg.Cookie, pb, "poster.jpg", cfg.Uid, ct).ConfigureAwait(false);
                        if (pu.Ok)
                        {
                            poster = ",\"poster\":{\"oid\":\"" + Cards.Cards.Esc(pu.Uri) + "\","
                                     + "\"md5\":\"" + Cards.Cards.Esc(pu.Md5) + "\","
                                     + "\"skey\":\"" + Cards.Cards.Esc(pu.Skey) + "\"}";
                        }
                    }
                    catch { }
                }
                content = "{\"aweType\":10900,\"video\":{\"tkey\":\"" + Cards.Cards.Esc(up.Uri) + "\","
                          + "\"md5\":\"" + Cards.Cards.Esc(up.Md5) + "\","
                          + "\"skey\":\"" + Cards.Cards.Esc(up.Skey) + "\","
                          + "\"vid\":\"" + Cards.Cards.Esc(up.Vid) + "\","
                          + "\"is_new_encrypt\":1}"
                          + poster
                          + ",\"width\":0,\"height\":0,\"duration\":0,\"check_pics\":[]}";
                msgType = 15;
            }
            else
            {
                up = await Uploader.ImageAsync(cfg.Cookie, raw, name, cfg.Uid, ct).ConfigureAwait(false);
                if (!up.Ok) return Err("图片上传失败：" + up.Error);
                bool gif = name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
                content = "{\"aweType\":" + (gif ? 2703 : 2702) + ","
                          + "\"resource_url\":{\"oid\":\"" + Cards.Cards.Esc(up.Uri) + "\","
                          + "\"skey\":\"" + Cards.Cards.Esc(up.Skey) + "\","
                          + "\"md5\":\"" + Cards.Cards.Esc(up.Md5) + "\","
                          + "\"data_size\":" + raw.Length + "},"
                          + "\"md5\":\"" + Cards.Cards.Esc(up.Md5) + "\","
                          + "\"from_gallery\":1,\"check_pics\":[]}";
                msgType = 27;
            }
        }
        catch (Exception ex)
        {
            return Err("上传异常：" + ex.Message);
        }

        var sr = await SendByEngineAsync(cv, content, msgType).ConfigureAwait(false);
        LogStore.Add("LocalApi", "发" + (kind == "file" ? "文件" : kind == "video" ? "视频" : "图片") + " → " + (sr.Ok ? "成功" : "失败 " + sr.Status));
        var r = new Dictionary<string, object> { ["ok"] = sr.Ok, ["uri"] = up.Uri, ["type"] = msgType, ["status"] = sr.Status };
        if (!sr.Ok) r["error"] = sr.Raw;
        return ToJson(r);
    }

    private async Task<string> MembersJsonAsync(string convArg, int limit)
    {
        if (string.IsNullOrEmpty(convArg)) convArg = FocusConvId;
        if (convArg.Length == 0) return Err("没有指定会话");
        var cv = FindConvFor(convArg);
        if (cv == null) return Err("找不到会话");
        if (cv.Type != 2) return Err("不是群聊");
        try
        {
            var list = await _im.FetchMembersAsync(cv, limit).ConfigureAwait(false);
            var items = list.Select(m => new Dictionary<string, object>
            {
                ["uid"] = m.Uid.ToString(),
                ["sec"] = m.SecUid,
                ["name"] = m.Name,
                ["role"] = m.Role,
                ["owner"] = m.Owner,
                ["online"] = m.OnlineStatus,
            }).ToList<Dictionary<string, object>>();
            return ToJson(new Dictionary<string, object> { ["ok"] = true, ["conv"] = convArg, ["owner"] = cv.OwnerUid, ["items"] = items });
        }
        catch (Exception ex)
        {
            return Err(ex.Message);
        }
    }

    // ------------------------------------------------------------ 小工具

    private static JsonDocument TryParse(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonDocument.Parse(body); }
        catch { return null; }
    }

    private static string Field(JsonDocument doc, string name)
    {
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return "";
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Name != name) continue;
            return p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString() ?? "",
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => ""
            };
        }
        return "";
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return map;
        foreach (var kv in query.Split('&'))
        {
            int i = kv.IndexOf('=');
            try
            {
                if (i < 0) map[Uri.UnescapeDataString(kv.Replace('+', ' '))] = "";
                else map[Uri.UnescapeDataString(kv[..i].Replace('+', ' '))] = Uri.UnescapeDataString(kv[(i + 1)..].Replace('+', ' '));
            }
            catch { }
        }
        return map;
    }

    private static string ToJson(object o) => JsonSerializer.Serialize(o, JsonOpts);

    private static string Err(string msg) => ToJson(new Dictionary<string, object> { ["ok"] = false, ["error"] = msg ?? "" });

    private static string Clip(string s, int n)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= n ? s : s[..n] + "…";
    }
}
