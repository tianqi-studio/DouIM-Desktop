using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DouIM.Core.Cards;
using DouIM.Core.LocalApi;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.Core.Ai;

/// <summary>
/// AI 代聊引擎（AutoReply.java 的精简桌面移植）。
///   - 轮询 cmd 12048 增量（busy 700ms / idle 2500ms，安静 60s 回慢档）；
///   - 触发规则：私聊一律；群聊仅 @我（可关 groupAtOnly）；白名单 / 黑名单 / 管理员；
///   - 指令（仅自己或管理员）：/id、/发包、/blackadd、/rmblack、/取信息 [n]；
///   - 后端：douyin（免登录反代）/ openai（三条 wire）/ dsh（推进 Inbox，由外部 DSH 插件经 LocalApi 取走并 /send）。
///   - 回复支持 [fd] 分段（默认关）、[[card:xxx]]{json} 卡片行、蓝字回复、自动引用。
/// </summary>
public sealed class AutoReply
{
    private readonly ConfigStore _store;
    private readonly ImClient _im;
    private volatile bool _active;


    private long _startedAtSec;
    private long _lastLiveMs;
    private int _tick;
    private readonly object _seenGate = new();
    private readonly HashSet<long> _seen = new();

    private long _statRecv, _statSent, _statFail, _statHits;

    public AutoReply(ConfigStore store, ImClient im)
    {
        _store = store;
        _im = im;
    }

    public bool IsRunning => _active;
    /// <summary>因 8610 风控自动暂停过（UI 可据此提示；重新 Start 时清零）。</summary>
    public bool RiskPaused { get; private set; }
    /// <summary>最近 60 秒内有人说话（busy 档）。由 PollService 读取以决定轮询节拍。</summary>
    public bool IsHot => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Interlocked.Read(ref _lastLiveMs) < 60000;
    public long StatRecv => Interlocked.Read(ref _statRecv);
    public long StatSent => Interlocked.Read(ref _statSent);
    public long StatFail => Interlocked.Read(ref _statFail);
    public long StatHits => Interlocked.Read(ref _statHits);
    public int TickCount => _tick;
    public DateTime? StartedAt { get; private set; }

    /// <summary>按会话 id 找 Conv（App 注入；找不到时用合成的 Conv 兜底）。</summary>
    public Func<string, Conv> ConvFinder { get; set; }

    public void Start()
    {
        if (_active) return;
        _active = true;
        RiskPaused = false;
        _startedAtSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Interlocked.Exchange(ref _lastLiveMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        lock (_seenGate) _seen.Clear();
        StartedAt = DateTime.Now;
        LogStore.Add("AI", "引擎已启动（backend=" + _store.Config.AiBackend + "）");
    }

    public void Stop()
    {
        if (!_active) return;
        _active = false;
        LogStore.Add("AI", "引擎已停止");
    }

    /// <summary>
    /// 遇到 8610 风控：自动暂停引擎（不论是自己代聊发送失败，还是手动发送撞到风控）。
    /// 风控期继续发送只会持续撞限制，等用户手动重新开启。
    /// </summary>
    public void PauseForRisk()
    {
        if (!_active) return;
        RiskPaused = true;
        _active = false;
        LogStore.Add("AI", "检测到 8610 风控：已自动暂停 AI 代聊（建议养号 24 小时后再手动开启）");
    }

    /// <summary>
    /// 由 PollService 每轮把 cmd 12048 拉到的新消息交进来（单轮询：全局流只在一个循环里消费，避免双游标互抢）。
    /// 引擎未启动时直接忽略。
    /// </summary>
    public async Task HandleBatchAsync(IEnumerable<Msg> msgs, CancellationToken ct = default)
    {
        if (!_active || msgs == null) return;
        foreach (var m in msgs.OrderBy(x => x.TimeMs).ThenBy(x => x.ServerMsgId))
        {
            if (ct.IsCancellationRequested || !_active) break;
            try { await HandleAsync(m, ct).ConfigureAwait(false); }
            catch (Exception ex) { LogStore.Add("AI", "处理消息异常: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------ 单条消息处理

    private async Task HandleAsync(Msg msg, CancellationToken ct)
    {
        if (msg == null || msg.ServerMsgId == 0) return;
        lock (_seenGate)
        {
            if (_seen.Contains(msg.ServerMsgId)) return;
            _seen.Add(msg.ServerMsgId);
            if (_seen.Count > 5000) _seen.Clear();
        }

        long selfUid = _im.SelfUid;
        if (selfUid == 0) return;
        var cfg = _store.Config;
        if (ImClient.IsRecalled(msg.Content)) return; // 撤回空壳不代聊
        if (MsgCard.IsBlankBubble(msg)) return;       // 撤回后单独推的空白通知条 / 空白系统条不代聊

        var content = msg.EffectiveContent ?? "";
        var plain = MsgCard.PlainText(content);
        bool mine = msg.Sender == selfUid;
        bool admin = !mine && cfg.IsAdmin(msg.Sender);
        bool z = mine || admin;
        if (!mine) Interlocked.Increment(ref _statRecv);

        // 只处理「引擎启动之后」的新消息：历史回放（12048 首轮全量）不触发指令也不回复
        long tSec = msg.TimeMs / 1000;
        if (tSec > 0 && tSec < _startedAtSec - 300) return;

        string convId = !string.IsNullOrEmpty(msg.ConversationId) ? msg.ConversationId : "";
        if (convId.Length == 0) return;
        var conv = ResolveConv(convId, msg);

        // 指令：只有自己或管理员能用
        if (z && !string.IsNullOrWhiteSpace(plain))
        {
            if (await TryCommandAsync(plain.Trim(), msg, conv, cfg, ct).ConfigureAwait(false)) return;
        }
        if (mine) return;

        if (cfg.IsBlack(convId)) return;
        if (!cfg.IsWhitelisted(convId, conv.ToUserId)) return;

        int ctype = conv.Type == 0 ? (msg.ConversationType == 0 ? (convId.StartsWith("0:1:") ? 1 : 2) : msg.ConversationType) : conv.Type;
        bool isPrivate = convId.StartsWith("0:1:") || ctype == 1;
        bool at = MsgCard.AtMe(content, selfUid) || MsgCard.MentionsMe(msg, selfUid);

        string text = null;
        if (!string.IsNullOrWhiteSpace(plain)) text = plain.Trim();
        if (string.IsNullOrWhiteSpace(text)) text = MsgCard.CardDigest(content, msg.MessageType);
        if (string.IsNullOrWhiteSpace(text))
        {
            if (msg.MessageType == 5 && isPrivate) text = "（发了一个表情）";
            else return;
        }
        if (msg.MessageType == 5 && isPrivate && text.Length <= 16 && text.StartsWith("[") && text.EndsWith("]"))
            text = "（发了一个表情）";
        if (msg.MessageType == 1) return; // 系统通知不代聊
        if (at && plain != null)
        {
            var t0 = plain.Replace("@", " ").Trim();
            if (t0.Length > 0) text = t0;
        }

        _lastLiveMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 群聊：只回 @ 我的（关掉 groupAtOnly 才回所有）
        if (!isPrivate && !at && cfg.GroupAtOnly) return;

        // 推收件箱（LocalApi /inbox 供 DSH 插件，或仅供调试查看）
        string imgUrl = "";
        if (msg.MessageType == 2 || msg.MessageType == 3 || msg.MessageType == 12 || msg.MessageType == 14 || msg.MessageType == 27 || msg.MessageType == 77)
        {
            var mc = MsgCard.Of(content, msg.MessageType);
            imgUrl = mc.Img.Length > 0 ? mc.Img : mc.Origin;
        }
        Inbox.Push(convId, isPrivate ? 1 : ctype, msg.ShortId != 0 ? msg.ShortId : conv.ShortId, msg.Sender,
            SenderLabel(conv, msg.Sender), text, msg.CreateTime, at, false, admin, imgUrl, msg.ServerMsgId, msg.MessageType);

        if (cfg.AiBackend == "dsh") return; // 本机 DSH：插件经 /inbox 取走、用 /send 回复

        await GenerateAndReplyAsync(msg, conv, text, cfg, ct).ConfigureAwait(false);
    }

    private Conv ResolveConv(string convId, Msg msg)
    {
        Conv conv = null;
        try { conv = ConvFinder?.Invoke(convId); } catch { }
        if (conv == null)
        {
            conv = new Conv
            {
                ConversationId = convId,
                Type = convId.StartsWith("0:1:") ? 1 : 2,
                ShortId = msg.ShortId,
            };
        }
        if (conv.ShortId == 0 && msg.ShortId != 0) conv.ShortId = msg.ShortId;
        if (conv.ConversationId.Length == 0) conv.ConversationId = convId;
        if (conv.Type == 0) conv.Type = convId.StartsWith("0:1:") ? 1 : 2;
        conv.ResolvePeer(_im.SelfUid);
        return conv;
    }

    // ------------------------------------------------------------ 指令

    private async Task<bool> TryCommandAsync(string trim, Msg msg, Conv conv, AppConfig cfg, CancellationToken ct)
    {
        var norm = trim.Replace('／', '/');
        var low = Regex.Replace(norm, @"\s+", "").ToLowerInvariant();

        if (low.StartsWith("/blackadd"))
        {
            Interlocked.Increment(ref _statHits);
            var after = cfg.BlackAdd(conv.ConversationId);
            _store.Save();
            LogStore.Add("AI", "命中 /blackadd → 拉黑 " + conv.ConversationId);
            await SendTextAsync(conv, "好，这个会话我以后不回了。\n（黑名单共 " + ConfigCount(after) + " 条）").ConfigureAwait(false);
            return true;
        }
        if (low.StartsWith("/rmblack"))
        {
            Interlocked.Increment(ref _statHits);
            var after = cfg.BlackRemove(conv.ConversationId);
            _store.Save();
            LogStore.Add("AI", "命中 /rmblack → 解除 " + conv.ConversationId);
            await SendTextAsync(conv, "好，这个会话我重新说话了。\n（黑名单还剩 " + ConfigCount(after) + " 条）").ConfigureAwait(false);
            return true;
        }
        if (low == "/id")
        {
            Interlocked.Increment(ref _statHits);
            LogStore.Add("AI", "命中 /id → " + conv.ConversationId);
            await SendTextAsync(conv, "conversation_id = " + conv.ConversationId + "\ntype = " + conv.Type + "\nshort_id = " + conv.ShortId).ConfigureAwait(false);
            return true;
        }
        if (Packet.Matches(norm))
        {
            Interlocked.Increment(ref _statHits);
            var p = Packet.Parse(norm);
            if (p.Ok)
            {
                var content = p.Content;
                if (p.MessageType == Cards.Cards.MsgText && !content.Contains("richTextInfos"))
                    content = Cards.Cards.Text(p.Content);
                LogStore.Add("AI", "命中 /发包 → msg_type=" + p.MessageType + "（" + p.Note + "）");
                await SendRawAsync(conv, content, p.MessageType, 0, null).ConfigureAwait(false);
            }
            else
            {
                LogStore.Add("AI", "命中 /发包 但解析失败：" + p.Note);
                await SendTextAsync(conv, "包没解析成功：" + p.Note + "\n" + Packet.Help()).ConfigureAwait(false);
            }
            return true;
        }
        if (norm.StartsWith("/取信息"))
        {
            Interlocked.Increment(ref _statHits);
            await TakeInfoAsync(norm, msg, conv).ConfigureAwait(false);
            return true;
        }
        return false;
    }

    private static int ConfigCount(string raw) => AppConfig.SplitList(raw).Count();

    private static int ParseTriggerBack(string norm)
    {
        var rest = norm.Length > "/取信息".Length ? norm["/取信息".Length..].Trim() : "";
        if (rest.Length == 0) return 1;
        var m = Regex.Match(rest, @"^\d{1,3}");
        if (!m.Success) return 1;
        return Math.Clamp(int.Parse(m.Value), 1, 30);
    }

    private async Task TakeInfoAsync(string norm, Msg trigger, Conv conv)
    {
        int back = ParseTriggerBack(norm);
        LogStore.Add("AI", "命中 /取信息（往上第 " + back + " 条）conv=" + conv.ConversationId);
        List<Msg> list;
        try
        {
            list = await _im.FetchMessagesAsync(conv.ConversationId, conv.Type, conv.ShortId, 50).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogStore.Add("AI", "/取信息 拉消息异常: " + ex.Message);
            await SendTextAsync(conv, "这个会话没拉到消息：" + ex.Message).ConfigureAwait(false);
            return;
        }
        if (list == null || list.Count == 0)
        {
            await SendTextAsync(conv, "这个会话没拉到消息（可能太新或接口空返回）").ConfigureAwait(false);
            return;
        }
        var ordered = list.OrderBy(m => m.TimeMs).ThenBy(m => m.ServerMsgId).ToList();
        int idx = ordered.FindIndex(m => m.ServerMsgId == trigger.ServerMsgId);
        int targetIdx = (idx >= 0 ? idx : ordered.Count) - back;
        if (targetIdx < 0 || targetIdx >= ordered.Count)
        {
            await SendTextAsync(conv, "上面不足 " + back + " 条消息，取不到").ConfigureAwait(false);
            return;
        }
        var target = ordered[targetIdx];
        var c = target.Content ?? "";
        LogStore.Add("AI", "/取信息 取到 msgId=" + target.ServerMsgId + " type=" + target.MessageType + " len=" + c.Length);
        await SendTextAsync(conv, c.Length > 0 ? c : "（这条消息 content 为空）").ConfigureAwait(false);
    }

    // ------------------------------------------------------------ AI 生成 + 发送

    private async Task GenerateAndReplyAsync(Msg msg, Conv conv, string targetText, AppConfig cfg, CancellationToken ct)
    {
        var system = cfg.AiBackend == "douyin"
            ? (string.IsNullOrWhiteSpace(cfg.AiPersona) ? Prompts.DefaultPersona : cfg.AiPersona.Trim())
            : Prompts.BuildSystem(cfg);

        string userPrompt;
        try { userPrompt = BuildUserPrompt(conv, msg, targetText, cfg); }
        catch (Exception ex)
        {
            LogStore.Add("AI", "构建上下文失败: " + ex.Message);
            return;
        }

        var req = new ApiClient.Req
        {
            Base = cfg.AiBase,
            Key = cfg.AiKey,
            Model = cfg.AiModel,
            Wire = cfg.AiBackend == "douyin" ? "douyin-search" : (string.IsNullOrWhiteSpace(cfg.AiWire) ? "openai-chat" : cfg.AiWire),
            System = system,
            User = userPrompt,
            TimeoutMs = 120000,
            Think = cfg.AiThink,
        };
        var res = await ApiClient.ChatAsync(req, ct).ConfigureAwait(false);
        if (!res.Ok)
        {
            LogStore.Add("AI", "AI 生成失败(" + cfg.AiBackend + "): " + res.Error);
            return;
        }
        var reply = (res.Text ?? "").Trim();
        if (reply.Length == 0) return;
        LogStore.Add("AI", "← " + conv.DisplayName() + " 生成回复(" + res.Ms + "ms): " + Clip(reply.Replace("\n", " "), 120));
        await SendReplyAsync(conv, msg, reply, cfg).ConfigureAwait(false);
    }

    private string BuildUserPrompt(Conv conv, Msg trigger, string targetText, AppConfig cfg)
    {
        var stored = Archive.LoadMessages(conv.ConversationId);
        var map = new Dictionary<long, Msg>();
        var order = new List<long>();
        foreach (var m in stored)
        {
            if (m.ServerMsgId <= 0) continue;
            if (!map.ContainsKey(m.ServerMsgId)) order.Add(m.ServerMsgId);
            map[m.ServerMsgId] = m;
        }
        if (!map.ContainsKey(trigger.ServerMsgId)) { map[trigger.ServerMsgId] = trigger; order.Add(trigger.ServerMsgId); }

        var sorted = order.Select(id => map[id]).OrderBy(m => m.TimeMs).ThenBy(m => m.ServerMsgId).ToList();
        int ctxCount = Math.Clamp(cfg.ContextSize, 2, 100);
        var last = sorted.TakeLast(ctxCount).ToList();

        var sb = new StringBuilder();
        foreach (var m in last)
        {
            var t = m.EffectiveContent;
            var txt = MsgCard.PlainText(t);
            if (string.IsNullOrWhiteSpace(txt)) txt = MsgCard.CardDigest(t, m.MessageType);
            if (string.IsNullOrWhiteSpace(txt)) txt = "（空消息）";
            txt = txt.Replace("\r", " ").Replace("\n", " ").Trim();
            if (txt.Length > 300) txt = txt[..300] + "…";
            sb.Append(SenderLabel(conv, m.Sender)).Append('(').Append(m.Sender).Append(") ")
              .Append(TimeHm(m)).Append(": ").Append(txt).Append('\n');
        }
        return "最近的聊天记录：\n" + sb + "\n对方说：\n" + targetText;
    }

    private async Task SendReplyAsync(Conv conv, Msg trigger, string reply, AppConfig cfg)
    {
        List<string> parts;
        if (cfg.FdSplit)
        {
            parts = Regex.Split(reply, @"\[fd\]", RegexOptions.IgnoreCase).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }
        else
        {
            parts = new List<string> { reply.Replace("[fd]", " ").Trim() };
        }
        if (parts.Count == 0) return;

        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            await SendOnePartAsync(conv, trigger, part, cfg).ConfigureAwait(false);
            if (parts.Count > 1) await Task.Delay(350).ConfigureAwait(false);
        }
    }

    private static readonly Regex CardLineRx = new(@"^\[\[card:([A-Za-z0-9_]+)\]\]\s*(\{.*\})\s*$", RegexOptions.Compiled);

    private async Task SendOnePartAsync(Conv conv, Msg trigger, string part, AppConfig cfg)
    {
        var lines = part.Replace("\r\n", "\n").Split('\n');
        var textBuf = new StringBuilder();
        // 先把连续的普通文本行合并成段，遇到卡片行就结算
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var m = CardLineRx.Match(line);
            if (m.Success)
            {
                if (textBuf.Length > 0)
                {
                    await SendTextBlockAsync(conv, trigger, textBuf.ToString().Trim(), cfg).ConfigureAwait(false);
                    textBuf.Clear();
                }
                await SendCardLineAsync(conv, trigger, m.Groups[1].Value, m.Groups[2].Value, cfg).ConfigureAwait(false);
            }
            else
            {
                if (line.Length == 0)
                {
                    if (textBuf.Length > 0) textBuf.Append('\n');
                }
                else
                {
                    if (textBuf.Length > 0) textBuf.Append('\n');
                    textBuf.Append(line);
                }
            }
        }
        if (textBuf.Length > 0)
        {
            await SendTextBlockAsync(conv, trigger, textBuf.ToString().Trim(), cfg).ConfigureAwait(false);
        }
    }

    private async Task SendCardLineAsync(Conv conv, Msg trigger, string kind, string json, AppConfig cfg)
    {
        var k = kind.ToLowerInvariant();
        try
        {
            if (k == "web")
            {
                var content = json.Contains("aweType") ? json : Cards.Cards.UrlCard(json);
                await SendRawAsync(conv, content, Cards.Cards.MsgText, 0, null).ConfigureAwait(false);
                return;
            }
            if (k == "at")
            {
                using var doc = JsonDocument.Parse(json);
                var uid = "";
                var text = "";
                if (doc.RootElement.TryGetProperty("uid", out var u)) uid = u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : u.GetRawText();
                if (doc.RootElement.TryGetProperty("text", out var t)) text = t.GetString() ?? "";
                if (uid.Length > 0 && text.Length > 0)
                {
                    var content = Cards.Cards.AtCard(text, uid, conv.ConversationId);
                    await SendRawAsync(conv, content, Cards.Cards.MsgText, 0, null).ConfigureAwait(false);
                    return;
                }
            }
            else if (int.TryParse(k, out var msgType) && msgType > 0)
            {
                await SendRawAsync(conv, json, msgType, 0, null).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex)
        {
            LogStore.Add("AI", "卡片行解析失败(" + kind + "): " + ex.Message);
        }
        // 解析失败就当普通文本发
        await SendTextBlockAsync(conv, trigger, "[[card:" + kind + "]]" + json, cfg).ConfigureAwait(false);
    }

    private async Task SendTextBlockAsync(Conv conv, Msg trigger, string text, AppConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        text = text.Trim();
        bool blue = cfg.BlueReply;
        long refId = cfg.AutoQuote ? trigger.ServerMsgId : 0;
        string hint = null;
        if (refId > 0)
        {
            hint = ImClient.BuildRefHint(refId, trigger.MessageType > 0 ? trigger.MessageType : 7,
                SenderLabel(conv, trigger.Sender), text, trigger.Sender, "");
        }
        var content = blue ? Cards.Cards.AtCard(text, trigger.Sender.ToString(), conv.ConversationId) : Cards.Cards.Text(text);
        var sr = await SendRawAsync(conv, content, Cards.Cards.MsgText, refId, hint).ConfigureAwait(false);
        if (sr.Ok) return;
        // 8610 风控：降级重发（普通文字 / 去引用）一样会被拦，直接停手，不再多打请求
        if (sr.IsRiskControlled) return;
        // 降级：蓝字卡配引用被拒时先降成朴素文字保引用，再不行去掉引用
        if (blue && sr.CheckCode == 2)
        {
            var plain = Cards.Cards.Text(text);
            sr = await SendRawAsync(conv, plain, Cards.Cards.MsgText, refId, hint).ConfigureAwait(false);
            if (sr.Ok) { LogStore.Add("AI", "蓝字卡被拒，已降级为普通文字"); return; }
        }
        if (refId > 0)
        {
            sr = await SendRawAsync(conv, content, Cards.Cards.MsgText, 0, null).ConfigureAwait(false);
            if (sr.Ok) { LogStore.Add("AI", "引用被拒，已去掉引用重发"); return; }
            if (blue)
            {
                sr = await SendRawAsync(conv, Cards.Cards.Text(text), Cards.Cards.MsgText, 0, null).ConfigureAwait(false);
                if (sr.Ok) { LogStore.Add("AI", "蓝字+引用均被拒，已改为普通文字"); return; }
            }
        }
    }

    public Task<SendResult> SendTextAsync(Conv conv, string text)
    {
        return SendRawAsync(conv, Cards.Cards.Text(text ?? ""), Cards.Cards.MsgText, 0, null);
    }

    public async Task<SendResult> SendRawAsync(Conv conv, string content, int messageType, long refMsgId, string refHint)
    {
        var sr = new SendResult();
        if (conv == null || string.IsNullOrEmpty(conv.ConversationId)) return sr;
        try
        {
            string ticket = _im.CachedTicket(conv.ConversationId);
            if (ticket.Length == 0)
            {
                var tr = await _im.GetTicketAsync(conv.ConversationId, conv.Type, conv.ShortId).ConfigureAwait(false);
                if (tr.Ok) ticket = tr.Ticket;
            }
            sr = await _im.SendMessageAsync(conv.ConversationId, conv.Type, conv.ShortId, content, messageType, ticket, refMsgId, refHint, 7).ConfigureAwait(false);
            // 8610 风控时 checkCode 也是 2，换票重发没有意义
            if (!sr.Ok && sr.CheckCode == 2 && !sr.IsRiskControlled)
            {
                var tr2 = await _im.GetTicketAsync(conv.ConversationId, conv.Type, conv.ShortId).ConfigureAwait(false);
                if (tr2.Ok)
                    sr = await _im.SendMessageAsync(conv.ConversationId, conv.Type, conv.ShortId, content, messageType, tr2.Ticket, refMsgId, refHint, 7).ConfigureAwait(false);
            }
            if (sr.Ok)
            {
                Interlocked.Increment(ref _statSent);
                _lastLiveMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                LogStore.Add("AI", "→ " + conv.DisplayName() + " 发送成功 msgId=" + sr.ServerMsgId + " type=" + messageType);
            }
            else
            {
                Interlocked.Increment(ref _statFail);
                var extra = sr.IsRiskControlled ? " [8610 风控：建议关闭代聊养号一天]" : "";
                LogStore.Add("AI", "发送失败 " + conv.DisplayName() + " checkCode=" + sr.CheckCode + " status=" + sr.Status + " " + Clip(sr.CheckMessage, 200) + extra + " raw=" + Clip(sr.Raw, 200));
                if (sr.IsRiskControlled)
                {
                    // 风控期继续代聊只会持续撞限制，自动暂停引擎，等用户手动再开
                    PauseForRisk();
                }
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _statFail);
            LogStore.Add("AI", "发送异常: " + ex.Message);
        }
        return sr;
    }

    // ------------------------------------------------------------ 工具

    public string SenderLabel(Conv conv, long uid)
    {
        if (uid == 0) return "?";
        if (uid == _im.SelfUid) return "我";
        var nm = Archive.NameOf(uid.ToString());
        if (!string.IsNullOrEmpty(nm)) return nm;
        if (conv != null && conv.Type != 2 && conv.ToUserId == uid && !string.IsNullOrEmpty(conv.Name)) return conv.Name;
        if (conv != null && conv.Type == 2 && conv.OwnerUid == uid && !string.IsNullOrEmpty(conv.OwnerName)) return conv.OwnerName;
        return uid.ToString();
    }

    private static string TimeHm(Msg m)
    {
        try
        {
            var ms = m.TimeMs;
            if (ms <= 0) return "--:--";
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("HH:mm");
        }
        catch { return "--:--"; }
    }

    private static string Clip(string s, int n)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length <= n ? s : s[..n] + "…";
    }
}
