using System.Text.Json.Serialization;
using DouIM.Core.Profile;
using DouIM.Core.Storage;

namespace DouIM.Core.Protocol;

/// <summary>会话（对应原版 ImClient.Conv）。</summary>
public sealed class Conv
{
    public string ConversationId { get; set; } = "";
    public long ShortId { get; set; }
    public int Type { get; set; } = 1;
    public string Ticket { get; set; } = "";
    public int InboxType { get; set; }
    public long ToUserId { get; set; }
    public string SecUid { get; set; } = "";
    public string Name { get; set; } = "";
    public int Badge { get; set; }
    public int Members { get; set; }
    public string GroupName { get; set; } = "";
    public string DouyinId { get; set; } = "";
    public string Alias { get; set; } = "";
    public string LastText { get; set; } = "";
    public long LastTime { get; set; }
    public bool LastFromMe { get; set; }
    public bool StickTop { get; set; }
    public bool OneSided { get; set; }
    public string Avatar { get; set; } = "";
    public int Unread { get; set; }
    /// <summary>会话创建时间（ConversationCoreInfo field 18）：群聊=建群时间，私聊=加好友/首次私信时间。</summary>
    public long CreateTime { get; set; }
    public long OwnerUid { get; set; }
    public string OwnerName { get; set; } = "";
    public string SecConvId { get; set; } = "";
    /// <summary>本地存档挂回来的会话（服务端本次未返回）。</summary>
    public bool Archived { get; set; }
    public int ArchivedCount { get; set; }

    [JsonIgnore]
    public long SortTime => LastTime + (StickTop ? 10000000000000L : 0L);

    public string TypeLabel() => Type switch
    {
        1 => "单聊",
        2 => "群聊",
        3 => "直播",
        4 => "广播",
        17 => "AI",
        _ => "type" + Type
    };

    /// <summary>
    /// 名字是不是「占位值」：空串、纯数字（服务端对单聊常把 name 下发成对方 uid，
    /// 客户端回退也容易写成 uid）、或 "uid 123" 这种原版占位。
    /// 对应原版 AppState.nameOf 里的 `!nm.equals("uid " + want)` 过滤。
    /// </summary>
    public static bool IsPlaceholderName(string name, long uid = 0)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var t = name.Trim();
        if (uid > 0 && t == uid.ToString()) return true;
        if (t.StartsWith("uid ", StringComparison.OrdinalIgnoreCase))
        {
            var rest = t.Substring(4).Trim();
            if (rest.Length == 0) return true;
            if (long.TryParse(rest, out var v)) return uid == 0 || v == uid;
        }
        bool allDigits = true;
        foreach (var ch in t)
        {
            if (ch < '0' || ch > '9') { allDigits = false; break; }
        }
        return allDigits;
    }

    /// <summary>列表上显示的干净名字（不带未读数）。</summary>
    public string DisplayName()
    {
        if (!string.IsNullOrEmpty(Alias)) return Alias;
        if (Type == 2 && !string.IsNullOrEmpty(GroupName)) return GroupName;
        if (!string.IsNullOrEmpty(Name) && !IsPlaceholderName(Name, ToUserId)) return Name;
        if (ToUserId > 0)
        {
            // 原版：cv.name 被接口空值洗掉时退回持久化昵称表（AppState.nameOf），不再直接甩 uid
            var saved = Archive.NameOf(ToUserId.ToString());
            if (!string.IsNullOrEmpty(saved) && !IsPlaceholderName(saved, ToUserId)) return saved;
            return "uid " + ToUserId;
        }
        if (Type == 2) return "群" + (Members > 0 ? Members + "人" : "");
        if (!string.IsNullOrEmpty(Name)) return Name;
        return "未知会话";
    }

    /// <summary>带类型标签的完整描述（日志 / LocalApi 用）。</summary>
    public string Pretty()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append('[').Append(TypeLabel()).Append("] ");
        if (!string.IsNullOrEmpty(Alias)) sb.Append(Alias);
        else if (Type == 2 && !string.IsNullOrEmpty(GroupName)) sb.Append(GroupName);
        else if (!string.IsNullOrEmpty(Name)) sb.Append(Name);
        else if (Type == 2)
        {
            sb.Append('群');
            if (Members > 0) sb.Append(Members).Append('人');
            if (ShortId != 0)
            {
                var sid = ShortId.ToString();
                sb.Append(" #").Append(sid[..Math.Min(6, sid.Length)]);
            }
        }
        else
        {
            var saved = ToUserId > 0 ? Archive.NameOf(ToUserId.ToString()) : "";
            if (!string.IsNullOrEmpty(saved) && !IsPlaceholderName(saved, ToUserId)) sb.Append(saved);
            else sb.Append(ToUserId == 0 ? "?" : "uid " + ToUserId);
        }
        if (Type == 1 && !string.IsNullOrEmpty(LastText))
        {
            var t = LastText;
            int i = t.IndexOf("\"text\":\"", StringComparison.Ordinal);
            if (i >= 0)
            {
                int j = t.IndexOf('"', i + 8);
                if (j > i) t = t.Substring(i + 8, j - i - 8);
            }
            if (t.Length > 16) t = t[..16] + "…";
            sb.Append(LastFromMe ? " «我: " : " »").Append(t);
        }
        if (Badge > 0) sb.Append("  (").Append(Badge).Append(')');
        return sb.ToString();
    }

    public string Detail()
    {
        var sb = new System.Text.StringBuilder(Pretty());
        sb.Append("\n类型 = ").Append(TypeLabel()).Append(" (type=").Append(Type).Append(')');
        sb.Append("\nconversation_id = ").Append(ConversationId);
        sb.Append("\nshort_id = ").Append(ShortId);
        if (!string.IsNullOrEmpty(Ticket)) sb.Append("   ticket = ✓");
        if (Type == 1) sb.Append("\n对方 uid = ").Append(ToUserId == 0 ? "?" : ToUserId.ToString());
        if (Type == 2) sb.Append("\n成员数 = ").Append(Members);
        if (!string.IsNullOrEmpty(GroupName)) sb.Append("\n群名 = ").Append(GroupName);
        if (!string.IsNullOrEmpty(Name)) sb.Append("\n会话名 = ").Append(Name);
        if (!string.IsNullOrEmpty(SecUid)) sb.Append("\nsec_uid = ").Append(SecUid);
        if (CreateTime > 0) sb.Append("\n创建时间 = ").Append(UidEra.FmtDay(CreateTime));
        return sb.ToString();
    }

    /// <summary>从 conversation_id 解出对方 uid（0:1:uidA:uidB）。</summary>
    public void ResolvePeer(long selfUid)
    {
        if (string.IsNullOrEmpty(ConversationId)) return;
        var p = ConversationId.Split(':');
        long a = 0, b = 0;
        if (p.Length >= 4)
        {
            a = ParseLong(p[2]);
            b = ParseLong(p[3]);
        }
        else if (p.Length == 2)
        {
            a = ParseLong(p[0]);
            b = ParseLong(p[1]);
        }
        if (a == selfUid) ToUserId = b;
        else if (b == selfUid) ToUserId = a;
        else if (ToUserId == 0) ToUserId = b != 0 ? b : a;
    }

    private static long ParseLong(string s) => long.TryParse(s.Trim(), out var v) ? v : 0;
}

/// <summary>一条消息（对应原版 ImClient.Msg + MessageBody）。</summary>
public sealed class Msg
{
    public long ServerMsgId { get; set; }
    public long Sender { get; set; }
    public int MessageType { get; set; }
    public string Content { get; set; } = "";
    public long CreateTime { get; set; }
    public int Status { get; set; }
    public string ConversationId { get; set; } = "";
    public int ConversationType { get; set; }
    public long ShortId { get; set; }
    public long IndexInConv { get; set; }
    /// <summary>防撤回原文：服务端下发撤回空壳时用它顶回原文。</summary>
    public string RawKeep { get; set; } = "";
    public long RefMsgId { get; set; }
    public int RefMsgType { get; set; }
    public int RefStatus { get; set; }
    public string RefHint { get; set; } = "";
    public string RefText { get; set; } = "";
    public long RefUid { get; set; }
    public long RefRootId { get; set; }
    public long RefIndex { get; set; }
    public string PeerBubble { get; set; } = "";
    public string Mentions { get; set; } = "";
    public int ExtCount { get; set; }

    /// <summary>content 是否为空壳：空串 / 空白 / {} / [] / null。</summary>
    public static bool IsBlankText(string s)
    {
        if (s == null) return true;
        var t = s.Trim();
        return t.Length == 0 || t == "{}" || t == "[]" || t == "null";
    }

    /// <summary>
    /// 是否已撤回：服务端把 content 改成带撤回标记的空壳，或者直接把 content 清空。
    /// 后一种情况（content 变空但本地留过原文）以前判不出来，会被当成「空消息」。
    /// </summary>
    [JsonIgnore]
    public bool Recalled => ImClient.IsRecalled(Content)
                            || (IsBlankText(Content) && !IsBlankText(RawKeep));

    /// <summary>展示 / 解析用正文：撤回时优先本地原文。</summary>
    [JsonIgnore]
    public string EffectiveContent
    {
        get
        {
            if (Recalled && !string.IsNullOrEmpty(RawKeep)) return RawKeep;
            return Content ?? "";
        }
    }

    /// <summary>
    /// 撤回消息是否真的留到了原文。false 表示撤回前本机从未收到过这条消息
    /// （例如当时软件没开），服务端只给了空壳，任何客户端都无法恢复。
    /// </summary>
    [JsonIgnore]
    public bool HasKeptOriginal => Recalled && !IsBlankText(RawKeep);

    /// <summary>本地发出的乐观消息（未拿到 serverMsgId 前）。</summary>
    [JsonIgnore] public bool Pending { get; set; }

    [JsonIgnore]
    public long TimeMs => CreateTime > 0 && CreateTime < 100000000000L ? CreateTime * 1000L : CreateTime;
}

public sealed class SendResult
{
    public bool Ok { get; set; }
    public long ServerMsgId { get; set; }
    public int Status { get; set; }
    public long CheckCode { get; set; }
    public string CheckMessage { get; set; } = "";
    public string ClientMsgId { get; set; } = "";
    public int HttpStatus { get; set; }
    public string Raw { get; set; } = "";

    /// <summary>风控状态码 8610：抖音对账号的私信发送做了临时限制。</summary>
    public const int RiskControlStatusCode = 8610;

    /// <summary>从 response 文本里抠出 "status_code":N（check_message 里可能是嵌套 JSON 字符串）。</summary>
    public static int ExtractStatusCode(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        int i = s.IndexOf("\"status_code\"", StringComparison.Ordinal);
        if (i < 0) i = s.IndexOf("status_code", StringComparison.Ordinal);
        if (i < 0) return 0;
        int p = s.IndexOf(':', i);
        if (p < 0) return 0;
        p++;
        while (p < s.Length && (s[p] == ' ' || s[p] == '"')) p++;
        int q = p;
        while (q < s.Length && char.IsDigit(s[q])) q++;
        return q > p && int.TryParse(s.AsSpan(p, q - p), out var v) ? v : 0;
    }

    /// <summary>
    /// 是否被 8610 风控拦下。注意 8610 JSON 通常在 check_message（字段 6）里，
    /// 不在 Raw（cmd/status/logid 那一行）里，两处都要看。
    /// </summary>
    [JsonIgnore]
    public bool IsRiskControlled
    {
        get
        {
            if (Ok) return false;
            return ExtractStatusCode(CheckMessage) == RiskControlStatusCode
                   || ExtractStatusCode(Raw) == RiskControlStatusCode;
        }
    }

    /// <summary>没有风控时的一般失败原因（给弹窗/日志用）。</summary>
    [JsonIgnore]
    public string FailureBrief
    {
        get
        {
            var msg = (CheckMessage ?? "").Trim();
            if (msg.Length > 300) msg = msg[..300] + "…";
            return "status=" + Status + " checkCode=" + CheckCode
                   + (msg.Length > 0 ? " " + msg : "");
        }
    }

    public string Pretty()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(Ok ? "✅ 发送成功" : "⚠️ 发送未确认").Append('\n');
        sb.Append("http_status=").Append(HttpStatus).Append('\n');
        if (ServerMsgId != 0) sb.Append("server_message_id=").Append(ServerMsgId).Append('\n');
        sb.Append("send_status=").Append(Status).Append('\n');
        if (CheckCode != 0) sb.Append("check_code=").Append(CheckCode).Append(" (").Append(CheckMessage).Append(")\n");
        sb.Append("log: ").Append(Raw);
        return sb.ToString();
    }
}

public sealed class TicketResult
{
    public bool Ok { get; set; }
    public string Ticket { get; set; } = "";
    public string Raw { get; set; } = "";
}

public sealed class Member
{
    public long Uid { get; set; }
    public string SecUid { get; set; } = "";
    public string Name { get; set; } = "";
    public int Role { get; set; }
    public bool Owner { get; set; }
    public int OnlineStatus { get; set; }
    public string Avatar { get; set; } = "";
}

public sealed class PeerInfo
{
    public string Nickname { get; set; } = "";
    public string UniqueId { get; set; } = "";
    public long RegisterTime { get; set; }
    public string Region { get; set; } = "";
    public string IpLocation { get; set; } = "";
    public string IpLocationV2 { get; set; } = "";
    public string SecUid { get; set; } = "";
    public string Avatar { get; set; } = "";
    public long SavedAt { get; set; }
    public string Raw { get; set; } = "";
}

/// <summary>cmd 901 v1/conversation/get_core_info 的解析结果（ConversationCoreInfo）。</summary>
public sealed class CoreInfo
{
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Icon { get; set; } = "";
    public long CreateTime { get; set; }
    public long OwnerUid { get; set; }
    public string SecConvId { get; set; } = "";
}

public sealed class SelfProfile
{
    public long Uid { get; set; }
    public string Nickname { get; set; } = "";
    public string UniqueId { get; set; } = "";
    public string SecUid { get; set; } = "";
    public string Avatar { get; set; } = "";
    public string Raw { get; set; } = "";
}
