using System.Text;
using DouIM.Core.Media;
using DouIM.Core.Protocol;

namespace DouIM.Core.Cards;

/// <summary>
/// 消息卡片解析（MsgCard.java 移植）：把 content + message_type 归类成 视频/图片/表情/直播/音乐/链接/商品/其它，
/// 并抠出图片直链、加密原图（skey + origin/large/thumb）与展示标题。
/// </summary>
public sealed class MsgCard
{
    public const int KindNone = 0;
    public const int KindVideo = 1;
    public const int KindImage = 2;
    public const int KindEmoji = 3;
    public const int KindLive = 4;
    public const int KindMusic = 5;
    public const int KindWeb = 6;
    public const int KindGood = 7;
    public const int KindOther = 8;

    public int Kind = KindNone;
    public string Title = "";
    public string Sub = "";
    public string Img = "";
    public string Tag = "";
    public string Origin = "";
    public string Skey = "";
    public string Large = "";
    public string Thumb = "";

    public bool IsCard => Kind != KindNone;

    public bool HasImg
    {
        get
        {
            if (!string.IsNullOrEmpty(Img) && (Img.StartsWith("http") || Img.StartsWith("data:image"))) return true;
            return CanDecrypt();
        }
    }

    public static MsgCard Of(Msg m)
    {
        if (m == null) return new MsgCard();
        return Of(m.EffectiveContent, m.MessageType);
    }

    public static MsgCard Of(string content, int messageType)
    {
        var c = new MsgCard();
        if (content == null) return c;
        var s = content.Trim();
        if (s.Length == 0 || s == "{}" || s == "[]") return c;
        // 撤回的空壳不当卡片，交给调用方走「撤回」分支
        if (s.Contains("Recall Content Hided") || s.Contains("recall_content") || s.Contains("\"recalled\"")) return c;

        bool isJson = s[0] == '{' || s[0] == '[';
        if (!isJson) return c;

        string awe = Str(s, "aweType");
        int aweType = Num(awe, -1);

        // ---- 表情包 ----
        bool emojiMsg = messageType == 5 || messageType == 72 || messageType == 112;
        if (emojiMsg || aweType == 5101 || aweType == 11200)
        {
            c.Kind = KindEmoji;
            c.Tag = "表情";
            c.Title = FirstNonEmpty(Str(s, "display_name"), Str(s, "name"));
            if (c.Title.Length == 0) c.Title = "表情包";
            c.Img = ImageOf(s);
            if (c.Img.Length == 0) c.Img = UrlOfAny(s, "static_url", "animate_url", "url", "image_url");
            return c;
        }

        // ---- 聊天图片 ----
        bool imgMsg = messageType == 2 || messageType == 3 || messageType == 12 || messageType == 14 || messageType == 27 || messageType == 77;
        bool hasAwemeId = s.Contains("\"itemId\"") || s.Contains("\"item_id\"");
        bool hasResUrl = s.Contains("\"resource_url\"") && !hasAwemeId;
        bool plainPicture = (aweType == 2 || aweType == 2700 || aweType == 800) && !hasAwemeId;
        if (imgMsg || plainPicture || hasResUrl)
        {
            c.Kind = KindImage;
            c.Tag = messageType == 77 ? "图集" : "图片";
            c.Title = c.Tag;
            int w = Num(Str(s, "cover_width"), 0);
            int h = Num(Str(s, "cover_height"), 0);
            if (w > 0 && h > 0) c.Title = c.Tag + " " + w + " × " + h;
            int cnt = Num(Str(s, "image_count"), 0);
            if (cnt > 1) c.Title += "（" + cnt + " 张）";
            c.Img = ImageOf(s);
            if (c.Img.Length == 0) c.Img = UrlOfAny(s, "resource_url", "url", "image_url", "origin_url");
            FillEncrypted(c, s);
            return c;
        }

        // ---- 抖音作品（视频 / 图文）----
        bool looksAweme = s.Contains("\"awemeType\"") || s.Contains("\"itemId\"") || s.Contains("\"item_id\"")
                          || s.Contains("\"content_title\"") || s.Contains("\"content_name\"");
        if (looksAweme)
        {
            int awemeType = Num(Str(s, "awemeType"), 0);
            int imgCount = Num(Str(s, "image_count"), 0);
            c.Kind = KindVideo;
            c.Tag = awemeType == 68 || imgCount > 0 ? "图文" : "视频";
            c.Title = FirstNonEmpty(Str(s, "content_title"), Str(s, "title"), Str(s, "desc"), Str(s, "content_name"));
            c.Sub = FirstNonEmpty(Str(s, "content_name"), Str(s, "author"), Str(s, "nickname"));
            if (c.Title.Length == 0 && c.Sub.Length == 0) c.Title = c.Tag;
            if (c.Title == c.Sub) c.Sub = "";
            c.Img = CoverOf(s);
            return c;
        }

        // ---- 图床兜底 ----
        bool looksPicture = s.Contains("douyinpic.com") || s.Contains("douyinstatic.com") || s.Contains("tos-cn-")
                            || s.Contains("inline_pic") || s.Contains("data:image");
        if (looksPicture)
        {
            var u = ImageOf(s);
            if (u.Length == 0)
                u = UrlOfAny(s, "resource_url", "url", "image_url", "origin_url", "static_url", "url_list", "cover_url");
            c.Kind = KindImage;
            c.Tag = "图片";
            c.Title = c.Tag;
            int w = Num(Str(s, "cover_width"), 0);
            int h = Num(Str(s, "cover_height"), 0);
            if (w > 0 && h > 0) c.Title = c.Tag + " " + w + " × " + h;
            int cnt = Num(Str(s, "image_count"), 0);
            if (cnt > 1) c.Title += "（" + cnt + " 张）";
            if (u.Length == 0) c.Title += "（直链还没拿到）";
            c.Img = u;
            FillEncrypted(c, s);
            return c;
        }

        // ---- 直播间 ----
        if (aweType == 21 || s.Contains("\"room_id\""))
        {
            c.Kind = KindLive;
            c.Tag = "直播";
            c.Title = FirstNonEmpty(Str(s, "title"), Str(s, "owner_name"), Str(s, "nickname"));
            if (c.Title.Length == 0) c.Title = "直播间";
            c.Sub = FirstNonEmpty(Str(s, "owner_name"), Str(s, "nickname"));
            c.Img = CoverOf(s);
            return c;
        }

        // ---- 音乐 ----
        if (aweType == 22 || s.Contains("\"music\":{") || s.Contains("\"music_title\""))
        {
            c.Kind = KindMusic;
            c.Tag = "音乐";
            c.Title = FirstNonEmpty(Str(s, "name"), Str(s, "title"), Str(s, "music_title"));
            if (c.Title.Length == 0) c.Title = "音乐";
            c.Sub = Str(s, "author");
            c.Img = CoverOf(s);
            return c;
        }

        // ---- 商品 ----
        if (aweType == 92 || aweType == 41 || s.Contains("\"product_id\""))
        {
            c.Kind = KindGood;
            c.Tag = "商品";
            c.Title = FirstNonEmpty(Str(s, "title"), Str(s, "name"), Str(s, "desc"));
            if (c.Title.Length == 0) c.Title = "商品";
            c.Img = CoverOf(s);
            return c;
        }

        // ---- 网页 / 小程序 / 其它链接卡 ----
        if (s.Contains("\"link_url\"") || s.Contains("\"schema\"") || s.Contains("\"web_url\""))
        {
            c.Kind = KindWeb;
            c.Tag = "链接";
            c.Title = FirstNonEmpty(Str(s, "title"), Str(s, "desc"), Str(s, "name"));
            if (c.Title.Length == 0) c.Title = "链接卡片";
            c.Sub = FirstNonEmpty(Str(s, "desc"), Str(s, "sub_title"));
            if (c.Title == c.Sub) c.Sub = "";
            c.Img = CoverOf(s);
            return c;
        }

        // ---- 认不出来的卡片 ----
        if (messageType != 7 && messageType != 0)
        {
            c.Kind = KindOther;
            c.Tag = "卡片";
            c.Title = "卡片（类型 " + messageType + "）";
            return c;
        }
        return c;
    }

    private static void FillEncrypted(MsgCard c, string s)
    {
        if (c == null || s == null) return;
        var sk = Str(s, "skey");
        if (sk.Length == 0) return;
        var o = FirstOf(s, "origin_url_list");
        var lg = FirstOf(s, "large_url_list");
        if (lg.Length == 0) lg = FirstOf(s, "medium_url_list");
        var th = FirstOf(s, "thumb_url_list");
        if (o.Length == 0 && lg.Length == 0 && th.Length == 0) return;
        c.Skey = sk.Trim();
        c.Origin = o;
        c.Large = lg;
        c.Thumb = th;
        if (!string.IsNullOrEmpty(c.Img) && IsEncryptedUrlOf(c.Img, s)) c.Img = "";
    }

    private static string FirstOf(string s, string key)
    {
        var list = UrlsOfAny(s, key);
        return list.Count == 0 ? "" : list[0];
    }

    public bool CanDecrypt()
    {
        bool hasUrl = (!string.IsNullOrEmpty(Origin) && Origin.StartsWith("http"))
                      || (!string.IsNullOrEmpty(Large) && Large.StartsWith("http"));
        return hasUrl && ImgDec.IsHex(Skey);
    }

    public string[] EncryptedChain()
    {
        var list = new List<string>();
        foreach (var u in new[] { Origin, Large, Thumb })
        {
            if (!string.IsNullOrEmpty(u) && u.StartsWith("http") && !list.Contains(u)) list.Add(u);
        }
        return list.ToArray();
    }

    public string BestEncrypted()
    {
        if (!string.IsNullOrEmpty(Origin) && Origin.StartsWith("http")) return Origin;
        return Large ?? "";
    }

    private static bool IsEncryptedUrlOf(string url, string content)
    {
        if (string.IsNullOrEmpty(url)) return false;
        var oid = Str(content, "oid");
        if (oid.Length > 0)
        {
            int slash = oid.LastIndexOf('/');
            var tail = slash >= 0 ? oid[(slash + 1)..] : oid;
            if (tail.Length > 0 && url.Contains(tail)) return true;
        }
        return url.Contains("~tplv-x-get:");
    }

    // ------------------------------------------------------------ 抠字段

    /// <summary>取第一个 key 的字符串值（只认同一层的，够用——与原版语义一致）。</summary>
    public static string Str(string s, string key)
    {
        if (string.IsNullOrEmpty(s) || key == null) return "";
        var pat = "\"" + key + "\"";
        int i = s.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return "";
        int c = s.IndexOf(':', i + pat.Length);
        if (c < 0) return "";
        int p = c + 1;
        while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
        if (p >= s.Length) return "";
        char q = s[p];
        if (q == '"')
        {
            int e = p + 1;
            var sb = new StringBuilder();
            while (e < s.Length)
            {
                char ch = s[e];
                if (ch == '\\' && e + 1 < s.Length)
                {
                    char nx = s[e + 1];
                    if (nx == 'n') sb.Append('\n');
                    else if (nx == 't') sb.Append('\t');
                    else if (nx == 'r') sb.Append('\r');
                    else if (nx == '"') sb.Append('"');
                    else if (nx == '\\') sb.Append('\\');
                    else if (nx == '/') sb.Append('/');
                    else if (nx == 'u' && e + 5 < s.Length && int.TryParse(s.AsSpan(e + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                    {
                        sb.Append((char)code);
                        e += 6;
                        continue;
                    }
                    else sb.Append(nx);
                    e += 2;
                    continue;
                }
                if (ch == '"') break;
                sb.Append(ch);
                e++;
            }
            return sb.ToString().Trim();
        }
        if (q == '{' || q == '[') return "";
        int end = p;
        while (end < s.Length && ",}]".IndexOf(s[end]) < 0) end++;
        return s.Substring(p, end - p).Trim();
    }

    public static int Num(string v, int def)
    {
        if (string.IsNullOrEmpty(v)) return def;
        return int.TryParse(v.Trim(), out var n) ? n : def;
    }

    private static string FirstNonEmpty(params string[] vs)
    {
        foreach (var v in vs)
        {
            if (!string.IsNullOrWhiteSpace(v) && v != "null") return v.Trim();
        }
        return "";
    }

    /// <summary>图片直链：inline_pic（明文 base64）优先，CDN 直链兜底。</summary>
    public static string ImageOf(string s)
    {
        var inline = ImageOfInline(s);
        if (inline.StartsWith("data:image")) return inline;
        var hit = ScanHttpImage(s);
        return hit;
    }

    public static string ImageOfInline(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        int i0 = s.IndexOf("\"inline_pic\"", StringComparison.Ordinal);
        if (i0 < 0) return "";
        int colon = s.IndexOf(':', i0);
        if (colon < 0) return "";
        int q1 = s.IndexOf('"', colon + 1);
        if (q1 < 0) return "";
        int q2 = s.IndexOf('"', q1 + 1);
        if (q2 <= q1) return "";
        var b0 = s.Substring(q1 + 1, q2 - q1 - 1).Replace("\\n", "").Replace("\\r", "").Replace("\\/", "/").Trim();
        return b0.Length >= 64 ? "data:image/webp;base64," + b0 : "";
    }

    private static string ScanHttpImage(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = Unescape(s);
        int p = 0;
        while (true)
        {
            int i = t.IndexOf("http", p, StringComparison.Ordinal);
            if (i < 0) return "";
            int j = i;
            while (j < t.Length)
            {
                char ch = t[j];
                if (ch == ' ' || ch == '"' || ch == '\'' || ch == ',' || ch == ']' || ch == '}' || ch == ')'
                    || ch == '\\' || ch == '\n' || ch == '\r' || ch == '\t') break;
                j++;
            }
            var u = t.Substring(i, j - i).Trim();
            p = j > i ? j : i + 4;
            if (!u.StartsWith("http")) continue;
            if (u.Contains("avatar")) continue;
            if (u.Contains("douyinpic.com") || u.Contains("douyinstatic.com") || u.Contains("tos-cn-")
                || u.Contains("amemv.com") || u.Contains("snssdk.com"))
                return u;
        }
    }

    private static string Unescape(string s)
    {
        if (s == null) return "";
        return s.Replace("\\u0026", "&").Replace("\\u003d", "=").Replace("\\u002F", "/").Replace("\\u002f", "/").Replace("\\/", "/");
    }

    /// <summary>封面直链（绝不用 content_thumb —— 那是作者头像）。</summary>
    public static string CoverOf(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var covers = UrlsOfAny(s, "cover_url");
        foreach (var u in covers)
        {
            if (u.Contains("/obj/") && !u.Contains("~tplv")) return u;
        }
        if (covers.Count > 0) return covers[0];
        foreach (var k in new[] { "mask_url", "poster", "cover_url_v2", "dynamic_cover", "origin_cover", "cover", "thumb_url", "static_url" })
        {
            var u = UrlOfAny(s, k);
            if (u.Length > 0) return u;
        }
        return "";
    }

    /// <summary>取某个 key 下的一批直链（兼容裸数组 / 对象里的 url_list / 单字符串三种形状）。</summary>
    public static List<string> UrlsOfAny(string s, string key)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(s) || key == null) return list;
        var pat = "\"" + key + "\"";
        int i = s.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return list;
        int c = s.IndexOf(':', i + pat.Length);
        if (c < 0) return list;
        int p = c + 1;
        while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
        if (p >= s.Length) return list;

        int arrStart = -1;
        if (s[p] == '[')
        {
            arrStart = p;
        }
        else if (s[p] == '{')
        {
            int objEnd = MatchBracket(s, p, '{', '}');
            if (objEnd < 0) return list;
            int j = s.IndexOf("\"url_list\"", p, StringComparison.Ordinal);
            if (j < 0 || j > objEnd) return list;
            int q = s.IndexOf(':', j);
            if (q < 0) return list;
            int a = q + 1;
            while (a < s.Length && char.IsWhiteSpace(s[a])) a++;
            if (a >= s.Length || s[a] != '[') return list;
            arrStart = a;
        }
        else if (s[p] == '"')
        {
            int q2 = s.IndexOf('"', p + 1);
            if (q2 > p)
            {
                var u = Clean(s.Substring(p + 1, q2 - p - 1));
                if (u.StartsWith("http") || u.StartsWith("data:image")) list.Add(u);
            }
            return list;
        }
        if (arrStart < 0) return list;

        int arrEnd = MatchBracket(s, arrStart, '[', ']');
        if (arrEnd < 0) arrEnd = Math.Min(s.Length, arrStart + 4000);
        var arr = s.Substring(arrStart + 1, arrEnd - arrStart - 1);
        int k = 0;
        while (true)
        {
            int q1 = arr.IndexOf('"', k);
            if (q1 < 0) break;
            int q2 = arr.IndexOf('"', q1 + 1);
            if (q2 < 0) break;
            var u = Clean(arr.Substring(q1 + 1, q2 - q1 - 1));
            if (u.StartsWith("http") || u.StartsWith("data:image")) list.Add(u);
            k = q2 + 1;
        }
        return list;
    }

    private static int MatchBracket(string s, int open, char l, char r)
    {
        int depth = 0;
        bool inStr = false;
        for (int i = open; i < s.Length; i++)
        {
            char ch = s[i];
            if (inStr)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inStr = false;
                continue;
            }
            if (ch == '"') { inStr = true; continue; }
            if (ch == l) depth++;
            else if (ch == r)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static string UrlOfAny(string s, params string[] keys)
    {
        if (string.IsNullOrEmpty(s)) return "";
        foreach (var k in keys)
        {
            foreach (var u in UrlsOfAny(s, k))
            {
                if (u.StartsWith("http") || u.StartsWith("data:image")) return u;
            }
        }
        return "";
    }

    private static string Clean(string u)
    {
        if (u == null) return "";
        return u.Replace("\\/", "/").Replace("\\u0026", "&").Replace("\\u003d", "=").Replace("\\u002F", "/")
            .Replace("\\u002f", "/").Trim();
    }

    // ------------------------------------------------------------ 文本 / 摘要 / @ 判定（原版 AutoReply 里的静态工具）

    public static bool IsBlankContent(string content)
    {
        if (content == null) return true;
        var t = content.Trim();
        if (t.Length == 0) return true;
        return t == "{}" || t == "[]" || t == "null";
    }

    /// <summary>
    /// 是不是「不该画出来的空白条」：正文为空（且没有本地留到的原文）。
    /// 典型来源：别人撤回消息后，服务端除了改写/原消息外还会单独推一条空通知消息；
    /// 它没有可展示内容，画出来就是一条「（空消息）」，应当直接忽略。
    /// 有原文的撤回消息（RawKeep 非空）EffectiveContent 会返回原文，不算空白条。
    /// </summary>
    public static bool IsBlankBubble(Msg m)
    {
        if (m == null) return false;
        return IsBlankContent(m.EffectiveContent);
    }

    /// <summary>从 content JSON 里抠所有 "text":"..." 并拼接；非 JSON 直接当纯文本返回。没有文本节点返回 null。</summary>
    public static string PlainText(string content)
    {
        if (content == null) return null;
        var trimmed = content.TrimStart();
        if (trimmed.Length > 0 && trimmed[0] != '{' && trimmed[0] != '[')
            return content.Trim().Length == 0 ? null : content.Trim();

        var sb = new StringBuilder();
        bool any = false;
        string lastPiece = null;
        int search = 0;
        while (true)
        {
            int idx = content.IndexOf("\"text\":\"", search, StringComparison.Ordinal);
            if (idx < 0) break;
            int p = idx + 8;
            var piece = new StringBuilder();
            bool closed = false;
            while (p < content.Length)
            {
                char c = content[p];
                if (c == '\\' && p + 1 < content.Length)
                {
                    char n = content[p + 1];
                    if (n == 'n') { piece.Append('\n'); p += 2; continue; }
                    if (n == 't') { piece.Append('\t'); p += 2; continue; }
                    if (n == 'r') { piece.Append('\r'); p += 2; continue; }
                    if (n == '"') { piece.Append('"'); p += 2; continue; }
                    if (n == '\\') { piece.Append('\\'); p += 2; continue; }
                    if (n == '/') { piece.Append('/'); p += 2; continue; }
                    if (n == 'u' && p + 5 < content.Length &&
                        int.TryParse(content.AsSpan(p + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                    {
                        piece.Append((char)code);
                        p += 6;
                        continue;
                    }
                    piece.Append(n);
                    p += 2;
                    continue;
                }
                if (c == '"') { closed = true; break; }
                piece.Append(c);
                p++;
            }
            if (closed || piece.Length > 0)
            {
                var text = piece.ToString();
                // 文本卡同时带顶层 text 与 richTextInfos[0].text，内容相同：相邻重复去重
                if (!(any && text == lastPiece))
                {
                    sb.Append(text);
                    lastPiece = text;
                }
                any = true;
            }
            search = idx + 8;
        }
        return any ? sb.ToString() : null;
    }

    /// <summary>卡片摘要（给模型 / 列表预览用）。</summary>
    public static string CardDigest(string content, int msgType)
    {
        if (IsBlankContent(content)) return "";
        if (ImClient.IsRecalled(content)) return "（撤回的消息）";
        var c = Of(content, msgType);
        if (c.Kind != KindNone)
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(c.Tag).Append("] ").Append(c.Title);
            if (!string.IsNullOrEmpty(c.Sub) && c.Sub != c.Title) sb.Append(" · ").Append(c.Sub);
            return sb.ToString();
        }
        return "";
    }

    /// <summary>界面上显示这条消息的文字内容（撤回的由调用方优先使用 RawKeep）。</summary>
    public static string DisplayText(string content, int msgType)
    {
        if (ImClient.IsRecalled(content)) return "（已撤回的消息）";
        if (IsBlankContent(content)) return "（空消息）";
        var plain = PlainText(content);
        if (!string.IsNullOrWhiteSpace(plain)) return plain.Trim();
        var digest = CardDigest(content, msgType);
        if (digest.Length > 0) return digest;
        foreach (var k in new[] { "title", "desc", "content_title", "content_name", "name", "push_detail" })
        {
            var v = Str(content, k);
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        }
        return "（一条暂时读不懂的消息）";
    }

    /// <summary>content 里是否 @ 了我（richTextInfos infoType=1/4 且对象里出现我的 uid；或 mention_users 数组）。</summary>
    public static bool AtMe(string content, long selfUid)
    {
        if (string.IsNullOrEmpty(content) || selfUid == 0) return false;
        var id = selfUid.ToString();
        int q = 0;
        while (true)
        {
            int i = content.IndexOf("\"infoType\":", q, StringComparison.Ordinal);
            if (i < 0) break;
            int j = i + 11;
            int k = j;
            while (k < content.Length && (content[k] == ' ' || content[k] == '"')) k++;
            int k2 = k;
            while (k2 < content.Length && char.IsDigit(content[k2])) k2++;
            var typ = content.Substring(k, k2 - k);
            if (typ == "1" || typ == "4")
            {
                int from = content.LastIndexOf('{', i);
                if (from < 0) from = 0;
                int depth = 0, to = from, p2 = from;
                bool inStr = false, esc = false;
                while (p2 < content.Length)
                {
                    char ch = content[p2];
                    if (esc) esc = false;
                    else if (ch == '\\') esc = true;
                    else if (ch == '"') inStr = !inStr;
                    else if (!inStr && ch == '{') depth++;
                    else if (!inStr && ch == '}')
                    {
                        depth--;
                        if (depth == 0) { to = p2 + 1; break; }
                    }
                    p2++;
                }
                if (to > from && content.Substring(from, to - from).Contains(id)) return true;
            }
            q = Math.Max(k2, j);
        }
        int p = content.IndexOf("\"mention_users\"", StringComparison.Ordinal);
        if (p >= 0)
        {
            int end = content.IndexOf(']', p);
            if (end > p && content.Substring(p, end - p).Contains(id)) return true;
        }
        return false;
    }

    public static bool MentionsMe(Msg msg, long selfUid)
    {
        if (msg == null || selfUid == 0) return false;
        if (string.IsNullOrEmpty(msg.Mentions)) return false;
        var id = selfUid.ToString();
        foreach (var part in msg.Mentions.Split(new[] { ',', ';', ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Trim() == id) return true;
        }
        return msg.Mentions.Contains(id);
    }

    /// <summary>只把消息里出现的第一个 URL 抠出来（网页卡预览用）。</summary>
    public static string FirstUrlOf(string content)
    {
        if (string.IsNullOrEmpty(content)) return "";
        int i = content.IndexOf("http", StringComparison.Ordinal);
        if (i < 0) return "";
        int j = i;
        while (j < content.Length)
        {
            char ch = content[j];
            if (ch == ' ' || ch == '"' || ch == '\'' || ch == ',' || ch == ']' || ch == '}' || ch == ')' || ch == '\\'
                || ch == '\n' || ch == '\r' || ch == '\t') break;
            j++;
        }
        return content.Substring(i, j - i).Trim();
    }
}
