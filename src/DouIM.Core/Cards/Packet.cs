using System.Text.RegularExpressions;

namespace DouIM.Core.Cards;

/// <summary>
/// /发包 {json} 指令解析（Packet.java 移植）：把自己发的 JSON 原样当消息内容发出去。
/// 类型判定顺序：强制类型（t26 / msg=26 / msg_type=26）→ JSON 里的 msg_type/msgType → aweType 查表 → 字段特征 → 当文本。
/// </summary>
public static class Packet
{
    public const string Cmd = "/发包";

    public sealed class Parsed
    {
        public int MessageType { get; set; } = 7;
        public string Content { get; set; } = "";
        public bool Ok { get; set; }
        public string Note { get; set; } = "";
        public bool AsText { get; set; }
    }

    public static bool Matches(string text)
    {
        if (text == null) return false;
        var t = text.Trim();
        return t.StartsWith(Cmd) || t.StartsWith("／发包");
    }

    public static Parsed Parse(string raw)
    {
        var p = new Parsed();
        if (raw == null) { p.Note = "空内容"; return p; }
        var t = raw.Trim().Replace('／', '/');
        int at = t.IndexOf(Cmd, StringComparison.Ordinal);
        if (at < 0) { p.Note = "没找到 " + Cmd; return p; }
        var rest = t[(at + Cmd.Length)..].Trim();

        int forced = -1;
        var m = Regex.Match(rest, @"^(?:t|msg|msg_type|msgType|type)\s*=?\s*(\d{1,6})\b");
        if (m.Success)
        {
            int.TryParse(m.Groups[1].Value, out forced);
            rest = rest[m.Length..].Trim();
        }

        int start = rest.IndexOf('{');
        if (start < 0) { p.Note = "后面没有 JSON。写法：" + Cmd + " {\"aweType\":2502,...}"; return p; }
        int end = MatchBrace(rest, start);
        if (end < 0) { p.Note = "JSON 大括号不配对（可能是复制被截断了）"; return p; }
        var json = rest.Substring(start, end - start + 1);

        int fromJson = JsonInt(json, "msg_type");
        if (fromJson <= 0) fromJson = JsonInt(json, "msgType");
        int type;
        string why;
        if (forced > 0) { type = forced; why = "指令指定"; }
        else if (fromJson > 0) { type = fromJson; why = "JSON 里写的 msg_type"; }
        else
        {
            type = PickMsgType(json);
            why = type > 0 ? "按字段猜的" : "没认出来，当文本发";
        }
        if (type <= 0) type = Cards.MsgText;

        p.MessageType = type;
        p.Content = json;
        p.Ok = true;
        p.AsText = type == Cards.MsgText;
        p.Note = why + " msg_type=" + type + "，长度 " + json.Length;
        return p;
    }

    public static int PickMsgType(string j)
    {
        if (string.IsNullOrEmpty(j)) return 0;
        int awe = JsonInt(j, "aweType");
        if (awe <= 0) awe = JsonInt(j, "awe_type");
        if (awe > 0)
        {
            int t = AweToMsg(awe);
            if (t > 0) return t;
        }
        if (j.Contains("\"im_dynamic_patch\"")) return Cards.MsgCustom;
        if (awe >= 110000 && awe < 111000) return Cards.MsgCustom;
        if (awe == 110204) return Cards.MsgCustom;

        if (j.Contains("\"link_url\"")) return Cards.MsgLink;
        if (j.Contains("\"aweme_invite_card\"")) return Cards.MsgGroupInvite;
        if (j.Contains("\"comment_id\"") || j.Contains("\"comment_secuid\"")) return Cards.MsgCommentShare;
        if (j.Contains("\"music_id\"")) return Cards.MsgMusic;
        if (j.Contains("\"poi_id\"") && !j.Contains("\"poi_rank\"")) return Cards.MsgPoi;
        if (j.Contains("\"rank_code\"")) return Cards.MsgPoiRank;
        if (j.Contains("\"challenge_id\"")) return Cards.MsgChallenge;
        if (j.Contains("\"room_id\"") || j.Contains("\"room_owner_id\"")) return Cards.MsgLive;
        if (j.Contains("\"coupon_id\"")) return Cards.MsgCoupon;
        if (j.Contains("\"product_id\"")) return Cards.MsgGood;
        if (j.Contains("\"app_id\"") && j.Contains("\"app_name\"")) return Cards.MsgMiniapp;
        if (j.Contains("\"series_id\"")) return Cards.MsgPlaylet;
        if (j.Contains("\"mix_id\"")) return Cards.MsgCompilation;
        if (j.Contains("\"collects_id\"")) return Cards.MsgCollects;
        if (j.Contains("\"origin_conv_id\"")) return Cards.MsgMerge;
        if (j.Contains("\"episode_id\"") || j.Contains("\"album_id\"")) return Cards.MsgLongVideo;
        if (j.Contains("\"emoji_resource_id\"")) return Cards.MsgEmojiRes;
        if (j.Contains("\"sticker_id\"")) return Cards.MsgStickerRes;
        if (j.Contains("\"data_size\"") && j.Contains("\"md5\"")) return Cards.MsgFile;
        if (j.Contains("\"image_count\"") || j.Contains("\"cover_url_v2\"")) return Cards.MsgPhotos;
        if (j.Contains("\"story_id\"") || j.Contains("\"from_gallery\"")) return Cards.MsgStory;
        if (j.Contains("\"itemId\"") || j.Contains("\"item_id\"") || j.Contains("\"content_name\"") || j.Contains("\"secUID\""))
            return Cards.MsgVideo;
        if (j.Contains("\"resource_url\"")) return Cards.MsgPicture;
        if (j.Contains("\"actions\"") && j.Contains("\"content\"")) return Cards.MsgEplatform;
        return 0;
    }

    public static int AweToMsg(int awe)
    {
        switch (awe)
        {
            case 700: return Cards.MsgText;
            case 200: return Cards.MsgComment;
            case 26:
            case 2604:
            case 2605:
            case 2606:
            case 2611: return Cards.MsgLink;
            case 800: return Cards.MsgVideo;
            case 2502: return Cards.MsgUser;
            case 2401:
            case 2402: return Cards.MsgMiniapp;
            case 2700: return Cards.MsgStory;
            case 5101: return Cards.MsgSticker;
            case 5201: return Cards.MsgLocation;
            case 6400: return Cards.MsgGoodWindow3;
            case 6001: return Cards.MsgThirdWeb;
            case 8800: return Cards.MsgOnecard88;
            case 998401: return Cards.MsgOnecard;
            case 10501: return Cards.MsgCommentShare;
            case 10800: return Cards.MsgCloseFriend;
            case 11200: return Cards.MsgEmojiRes;
            case 11700: return Cards.MsgLongVideo;
            case 15001: return Cards.MsgFile;
            case 2131847415: return Cards.MsgLive;
            case 110204: return Cards.MsgCustom;
        }
        foreach (var p in Cards.Presets)
        {
            if (p.AweType == awe && p.MessageType > 0) return p.MessageType;
        }
        return 0;
    }

    public static int MatchBrace(string s, int start)
    {
        int depth = 0;
        bool inStr = false, esc = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (inStr)
            {
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') inStr = true;
            else if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    public static int JsonInt(string j, string key)
    {
        if (string.IsNullOrEmpty(j)) return -1;
        var k = "\"" + key + "\"";
        int i = j.IndexOf(k, StringComparison.Ordinal);
        if (i < 0) return -1;
        int p = i + k.Length;
        while (p < j.Length && (j[p] == ' ' || j[p] == ':')) p++;
        int st = p;
        if (p < j.Length && (j[p] == '-' || j[p] == '+')) p++;
        while (p < j.Length && char.IsDigit(j[p])) p++;
        if (p == st) return -1;
        return int.TryParse(j.AsSpan(st, p - st), out var v) ? v : -1;
    }

    public static string Help()
    {
        return Cmd + " 用法：\n"
               + "  " + Cmd + " {\"aweType\":2502,\"uid\":\"...\",\"name\":\"...\"}   ← 自动认类型\n"
               + "  " + Cmd + " t26 {\"link_url\":\"https://...\"}                ← 强制 msg_type=26\n"
               + "  " + Cmd + " msg=8 {\"itemId\":\"...\"}                       ← 同上，另一种写法\n"
               + "  认不出类型就当文本发（msg_type=7），正文是这串 JSON";
    }
}
