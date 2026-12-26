using DouIM.Core.Protocol;

namespace DouIM.App.Services;

/// <summary>
/// 统一的「拿 ticket → 发送 → checkCode=2 换 ticket 重试」流程。
/// 注意：8610 风控时 checkCode 也是 2，但换票重发没有任何意义（只会多打请求），必须识别并直接停手。
/// </summary>
public static class SendHelper
{
    public static async Task<SendResult> SendAsync(ImClient im, Conv conv, string content, int msgType,
        long refId = 0, int refType = 7, string refText = "", string senderName = "")
    {
        var sr = new SendResult();
        if (im == null || conv == null || string.IsNullOrEmpty(conv.ConversationId)) return sr;
        string ticket = im.CachedTicket(conv.ConversationId);
        if (ticket.Length == 0)
        {
            var tr = await im.GetTicketAsync(conv.ConversationId, conv.Type, conv.ShortId);
            if (tr.Ok) ticket = tr.Ticket;
        }
        string hint = null;
        if (refId > 0)
        {
            hint = ImClient.BuildRefHint(refId, refType > 0 ? refType : 7, senderName ?? "", refText ?? "", 0, "");
        }
        sr = await im.SendMessageAsync(conv.ConversationId, conv.Type, conv.ShortId, content, msgType, ticket, refId, hint, refType > 0 ? refType : 7);
        // ticket 过期是常态，换一张再试一次；但 8610 风控换票也没用，直接返回
        if (!sr.Ok && sr.CheckCode == 2 && !sr.IsRiskControlled)
        {
            var tr2 = await im.GetTicketAsync(conv.ConversationId, conv.Type, conv.ShortId);
            if (tr2.Ok)
                sr = await im.SendMessageAsync(conv.ConversationId, conv.Type, conv.ShortId, content, msgType, tr2.Ticket, refId, hint, refType > 0 ? refType : 7);
        }
        return sr;
    }

    /// <summary>给界面/日志用的一行失败摘要（不展开长 JSON）。</summary>
    public static string LogLine(SendResult sr)
    {
        if (sr == null) return "发送失败：无返回";
        return (sr.IsRiskControlled ? "[8610 风控] " : "") + sr.FailureBrief
               + " log=" + (sr.Raw ?? "").Replace("\r", " ").Replace("\n", " | ");
    }

    public static string DescribeFailure(SendResult sr)
    {
        if (sr == null) return "发送失败";
        if (sr.IsRiskControlled)
        {
            return "发送被抖音风控拦截（错误码 8610）\n\n"
                 + "抖音对该账号的私信发送做了临时限制（check_code=2），不是本软件出错，也不是消息内容的问题。\n"
                 + "· 抖音 App / 网页端的其它功能不受影响，防撤回照常工作\n"
                 + "· 建议先关闭 AI 代聊、暂停手动发送，养号 24 小时后再试\n"
                 + "· 反复点发送不会成功，频繁重试可能延长限制时间\n\n"
                 + "原始返回：" + sr.FailureBrief + "\n"
                 + Shorten(sr.Raw, 300);
        }
        return "发送失败：" + sr.FailureBrief + "\n" + Shorten(sr.Raw, 500);
    }

    private static string Shorten(string s, int max)
    {
        s = (s ?? "").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
