using System.Globalization;
using System.Text;

namespace DouIM.Core.Cards;

/// <summary>
/// 卡片消息 content 模板库（Cards.java 的 C# 移植；msg_type / aweType / 字段名全部照原版）。
/// 客户端靠 message_type + content.aweType 决定渲染成什么；content 是明文 JSON。
/// </summary>
public static class Cards
{
    public const int MsgSystem = 1;
    public const int MsgImage = 2;
    public const int MsgSticker = 5;
    public const int MsgText = 7;
    public const int MsgVideo = 8;
    public const int MsgPicture = 12;
    public const int MsgComment = 16;
    public const int MsgRanking = 18;
    public const int MsgChallenge = 19;
    public const int MsgPoi = 20;
    public const int MsgLive = 21;
    public const int MsgMusic = 22;
    public const int MsgMiniapp = 24;
    public const int MsgUser = 25;
    public const int MsgLink = 26;
    public const int MsgStory = 27;
    public const int MsgCoupon = 28;
    public const int MsgGroupInvite = 58;
    public const int MsgThirdWeb = 60;
    public const int MsgGood = 61;
    public const int MsgGoodWindow = 62;
    public const int MsgPoiRank = 63;
    public const int MsgGoodWindow3 = 64;
    public const int MsgEnterprise = 65;
    public const int MsgLynx66 = 66;
    public const int MsgEplatform = 70;
    public const int MsgCompilation = 71;
    public const int MsgStickerRes = 72;
    public const int MsgRedpacket = 74;
    public const int MsgPhotos = 77;
    public const int MsgPlaylet = 86;
    public const int MsgOnecard88 = 88;
    public const int MsgDynamic = 100;
    public const int MsgCollects = 102;
    public const int MsgCommentShare = 105;
    public const int MsgCloseFriend = 108;
    public const int MsgCustom = 110;
    public const int MsgEmojiRes = 112;
    public const int MsgLongVideo = 117;
    public const int MsgMerge = 136;
    public const int MsgFile = 150;
    public const int MsgLocation = 502;
    public const int MsgOnecard = 9984;

    public const int EnumText = 10001;

    public sealed class Card
    {
        public string Name { get; }
        public int MessageType { get; }
        public string Content { get; }
        public Card(string name, int messageType, string content)
        {
            Name = name; MessageType = messageType; Content = content;
        }
    }

    public sealed class Preset
    {
        public string Name { get; }
        public int MessageType { get; }
        public int AweType { get; }
        public int Kind { get; }
        public string Hint1 { get; }
        public string Hint2 { get; }
        public string Example1 { get; }
        public string Example2 { get; }
        public string ExampleMsg { get; }
        public string Note { get; }

        public Preset(string name, int messageType, int aweType, int kind, string hint1, string hint2,
            string example1, string example2, string exampleMsg, string note)
        {
            Name = name; MessageType = messageType; AweType = aweType; Kind = kind;
            Hint1 = hint1; Hint2 = hint2; Example1 = example1; Example2 = example2;
            ExampleMsg = exampleMsg; Note = note;
        }
    }

    public const string Logo = "https://p3-pc.douyinpic.com/img/aweme-pc/project/douyin-pc-web/douyin-pc-web_logo.png~tplv-obj.image";
    public const string DefUrl = "https://www.douyin.com/";

    private const int KText = 1, KWeb = 3, KUser = 5, KMusic = 6,
        KComment = 7, KCommentShare = 8, KPhotos = 9, KPicture = 10, KStory = 11,
        KLive = 12, KPoi = 13, KPoiRank = 14, KChallenge = 15, KRanking = 16,
        KCoupon = 17, KGood = 18, KGoodWin = 19, KGoodWin3 = 20, KMiniapp = 21,
        KOnecard88 = 22, KOnecard9984 = 23, KBullet = 24, KGroupInvite = 25,
        KPlaylet = 26, KCompilation = 27, KCollects = 28, KStickerRes = 29,
        KEmojiRes = 30, KCloseFriend = 31, KLongVideo = 32, KMerge = 33,
        KThirdWeb = 34, KEplatform = 35, KEnterprise = 36, KDynamic = 37,
        KFile = 38, KLocation = 39, KRedpacket = 40, KCustom = 41, KEmoji = 42,
        KUserAi = 43, KAweme = 44, KAwemeOld = 45, KAt = 47;

    /// <summary>全部类别，顺序即下拉框顺序（与 Cards.PRESETS 一一对应）。</summary>
    public static readonly Preset[] Presets =
    {
        new("文本  msg=7", 7, 700, KText, "参数1 不用填", "参数2 不用填", "", "", "你好，这是通过 IM 接口发的一条文本", "content.text 与 richTextInfos[0].text 要一致"),
        new("蓝字艾特  msg=7", 7, 700, KAt, "参数1 要 @ 的 uid", "参数2 会话 id（可空=当前会话）", "1428992248785912", "", "在下面消息框写要 @ 的那句话", "richTextInfos[0] 是跳转用户（infoType=1，蓝色），info[uid]=要@的人、info[con_id]=会话"),
        new("网页卡  msg=7", 7, 700, KWeb, "参数1 不用填", "参数2 网址", "", "https://www.douyin.com/", "在下面消息框也可以写，留空就用参数2 的网址", "富文本卡 aweType=700，text 里直接放 url，标题封面由抖音自己抓"),
        new("用户名片  msg=25", 25, 2502, KUser, "参数1 uid", "参数2 昵称", "1428992248785912", "一个朋友", "", "字段 uid/secUID/name/avatar/cover_items/cover_url"),
        new("用户ai名片  msg=25", 25, 2502, KUserAi, "参数1 uid（空=用自己）", "参数2 昵称（空=用自己）", "1428992248785912", "AI小助手", "", "aweType=2502，字段 uid/secUID/name/desc/avatar/cover_items/cover_url，机器人 /取信息 回的就是这条"),
        new("直播间卡  msg=21", 21, 2131847415, KLive, "参数1 room_id", "参数2 主播昵称", "7300000000000000000", "主播", "", "字段 room_id/room_owner_id/room_owner_name/cover_url/schema"),
        new("音乐卡  msg=22", 22, 0, KMusic, "参数1 music_id", "参数2 歌名", "7123456789012345678", "一首歌", "", "字段 music_id/title/music_cover/cover_url列表/push_detail/user_count"),
        new("评论卡  msg=16", 16, 200, KComment, "参数1 aweme_id", "参数2 评论内容", "7300000000000000000", "这条评论很赞", "", "字段 aweme_id/comment/comment_id/cover_url/media_type"),
        new("评论分享卡  msg=105", 105, 10501, KCommentShare, "参数1 itemId", "参数2 评论文字", "7300000000000000000", "神评论", "", "字段 itemId/comment/comment_id/comment_url/comment_user_name/cover_url"),
        new("视频卡  msg=8", 8, 800, KAweme, "参数1 作品 itemId 或分享链接", "参数2 标题|作者|封面url（都可省）", "7412345678901234567", "我的视频|小明|" + Logo, "看看这个", "ShareAwemeContent，aweType=800。itemId 必须是真实存在的作品，否则服务端 8501 拒收"),
        new("视频卡旧  msg=168", 168, 800, KAwemeOld, "参数1 作品 itemId 或分享链接", "参数2 标题|作者|封面url", "7412345678901234567", "我的视频|小明|", "看看这个", "老版视频卡 msg_type=168，部分客户端还认"),
        new("图集卡  msg=77", 77, 0, KPhotos, "参数1 itemId", "参数2 张数", "7300000000000000000", "3", "", "aweType=0 awemeType=68，另需 image_count/image_index/cover_url_v2"),
        new("图片卡  msg=12", 12, 800, KPicture, "参数1 图片url", "参数2 宽x高", Logo, "720x1280", "", "SharePictureContent aweType 800"),
        new("故事图片  msg=27", 27, 2700, KStory, "参数1 图片url", "参数2 宽x高", Logo, "720x1280", "", "字段 resource_url/cover_width/cover_height/item_id"),
        new("POI卡  msg=20", 20, 0, KPoi, "参数1 poi_id", "参数2 地点名", "7000000000000000000", "某某餐厅", "", "字段 poi_id/title/subtitle/location/map_url/cover_url"),
        new("POI榜单  msg=63", 63, 0, KPoiRank, "参数1 rank_code", "参数2 城市码", "hot_restaurant", "110000", "", "字段 rank_code/city_code/cover_url/title"),
        new("话题挑战卡  msg=19", 19, 0, KChallenge, "参数1 challenge_id", "参数2 话题名", "1600000000000000000", "我的话题", "", "字段 challenge_id/title/cover_url/user_count"),
        new("榜单卡  msg=18", 18, 0, KRanking, "参数1 榜单标题", "参数2 不用填", "热门榜", "", "", "ShareRankingListContent"),
        new("优惠券卡  msg=28", 28, 0, KCoupon, "参数1 coupon_id", "参数2 券描述", "7200000000000000000", "满100减20", "", "字段 coupon_id/activity_id/coupon_desc/poi_id/share_text"),
        new("商品卡  msg=61", 61, 0, KGood, "参数1 product_id", "参数2 商品标题", "3500000000000000000", "一个商品", "", "字段 product_id/title/price/market_price/cover_url/sales"),
        new("商品橱窗  msg=62", 62, 0, KGoodWin, "参数1 橱窗标题", "参数2 不用填", "我的橱窗", "", "", "ShareGoodWindowContent"),
        new("商品橱窗V3  msg=64", 64, 6400, KGoodWin3, "参数1 橱窗标题", "参数2 不用填", "我的橱窗", "", "", "ShareGoodWindowV3Content aweType 6400"),
        new("小程序卡  msg=24", 24, 2401, KMiniapp, "参数1 app_id", "参数2 标题", "tt0000000000000000", "点我", "", "字段 app_id/title/image_url/query/push_detail"),
        new("OneCard  msg=88", 88, 8800, KOnecard88, "参数1 schema", "参数2 描述", "sslocal://webcast_lynxview?url=https%3A%2F%2Fwww.douyin.com%2F", "动态卡片", "", "渲染取决于服务端下发 MessageMenuConf"),
        new("OneCard  msg=9984 桌面不渲染", 9984, 998401, KOnecard9984, "参数1 schema", "参数2 描述", "sslocal://webcast_lynxview?url=https%3A%2F%2Fwww.douyin.com%2F", "动态卡片", "", "桌面端 msgType>=2000 直接 false，留着对照"),
        new("bullet跳转卡  msg=110", 110, 110, KBullet, "参数1 schema", "参数2 描述", "aweme://webview?url=https%3A%2F%2Fwww.douyin.com%2F", "点开看看", "", "横幅跳转条，渲染同样看门禁"),
        new("群邀请卡  msg=58", 58, 0, KGroupInvite, "参数1 群conversation_id", "参数2 群名", "0:2:123:456", "一个群", "", "结构 aweme_invite_card"),
        new("短剧卡  msg=86", 86, 0, KPlaylet, "参数1 series_id", "参数2 不用填", "7400000000000000000", "", "", "字段只有 series_id"),
        new("合集卡  msg=71", 71, 0, KCompilation, "参数1 mix_id", "参数2 不用填", "7300000000000000000", "", "", "字段只有 mix_id"),
        new("收藏夹卡  msg=102", 102, 0, KCollects, "参数1 collects_id", "参数2 收藏夹名", "7300000000000000000", "我的收藏", "", "字段 collects_id/collects_name/collects_count/author_uid"),
        new("贴纸卡  msg=72", 72, 5101, KStickerRes, "参数1 sticker_id", "参数2 文字", "7300000000000000000", "贴纸", "", "字段 sticker_id/text/cover_url/video_cover_urls"),
        new("表情资源  msg=112", 112, 11200, KEmojiRes, "参数1 emoji_resource_id", "参数2 标题", "7300000000000000000", "表情包", "", "字段 emoji_resource_id/title/desc/cover_url"),
        new("密友卡  msg=108", 108, 10800, KCloseFriend, "参数1 itemId", "参数2 标题", "7300000000000000000", "密友可见", "", "字段 itemId/content_name/cover_url/secUID/uid"),
        new("长视频卡  msg=117", 117, 11700, KLongVideo, "参数1 album_id", "参数2 标题", "7300000000000000000", "长视频", "", "字段 album_id/item_id/episode_id/title/cover_url"),
        new("合并转发  msg=136", 136, 0, KMerge, "参数1 origin_conv_id", "参数2 标题", "0:1:123:456", "聊天记录", "", "字段 origin_conv_id/msg_ids/title/list_content"),
        new("第三方网页  msg=60", 60, 6001, KThirdWeb, "参数1 标题", "参数2 链接", "外部网页", "https://www.douyin.com/", "", "ShareWebFromThirdContent aweType 6001"),
        new("平台卡  msg=70", 70, 0, KEplatform, "参数1 content文本", "参数2 push_detail", "平台内容", "", "", "字段 content/actions/push_detail"),
        new("企业卡  msg=65", 65, 64, KEnterprise, "参数1 template", "参数2 data JSON", "lynx_template_name", "{\"title\":\"活动\"}", "", "EnterpriseCustomizedCardContent"),
        new("企业卡定高  msg=66", 66, 64, KEnterprise, "参数1 template", "参数2 data JSON", "lynx_template_name", "{\"title\":\"活动\"}", "", "EnterpriseCustomizedCardWithFixedHeightContent"),
        new("动态容器  msg=100", 100, 0, KDynamic, "参数1 容器url", "参数2 兜底url", "https://www.douyin.com/", "https://www.douyin.com/", "", "container_type=1 才渲染"),
        new("文件卡  msg=150", 150, 15001, KFile, "参数1 文件名", "参数2 大小字节", "a.pdf", "1024", "", "需先走 2003 上传拿 uri/skey，直接填文件名不显示"),
        new("位置卡  msg=502", 502, 0, KLocation, "参数1 地点名", "参数2 lat,lng", "西湖", "30.25,120.15", "", "字段 lat/lng/address/title/cover_url"),
        new("红包卡  msg=74", 74, 0, KRedpacket, "参数1 标题", "参数2 不用填", "恭喜发财", "", "", "需要真实红包订单，否则只显示占位"),
        new("表情卡  msg=5", 5, 510, KEmoji, "参数1 表情名", "参数2 宽x高", "呲牙", "120x120", "", "aweType 500/501/507/510/511/513 都可"),
    };

    public static readonly string[] PresetNames = Presets.Select(p => p.Name).ToArray();

    // ================================ JSON 工具 ================================

    public static string Esc(string s)
    {
        if (s == null) return "";
        var b = new StringBuilder(s.Length + 16);
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\r': b.Append("\\r"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                    else b.Append(c);
                    break;
            }
        }
        return b.ToString();
    }

    public static string DigitsOnly(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Trim();
        int bestStart = -1, bestLen = 0, curStart = -1, curLen = 0;
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i];
            if (c >= '0' && c <= '9')
            {
                if (curStart < 0) { curStart = i; curLen = 0; }
                curLen++;
                if (curLen > bestLen) { bestLen = curLen; bestStart = curStart; }
            }
            else curStart = -1;
        }
        return bestStart >= 0 && bestLen >= 6 ? t.Substring(bestStart, bestLen) : "";
    }

    private static string[] SplitPipe(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return Array.Empty<string>();
        return s.Split('|');
    }

    /// <summary>抖音 UrlModel：{"uri":"…","url_list":["…"]}</summary>
    public static string UrlObj(string url)
    {
        var u0 = string.IsNullOrWhiteSpace(url) ? Logo : url.Trim();
        return "{\"uri\":\"" + Esc(StripScheme(u0)) + "\",\"url_list\":[\"" + Esc(u0) + "\"]}";
    }

    private static string StripScheme(string u)
    {
        int p = u.IndexOf("://", StringComparison.Ordinal);
        return p > 0 ? u[(p + 3)..] : u;
    }

    private static string Nz(string v, string def) => string.IsNullOrWhiteSpace(v) ? def : v.Trim();

    private static int Num(string v, int def) => int.TryParse((v ?? "").Trim(), out var n) ? n : def;

    public static int[] ParseWH(string s, int dw, int dh)
    {
        if (s != null)
        {
            var t = s.Trim().ToLowerInvariant();
            int p = t.IndexOf('x');
            if (p < 0) p = t.IndexOf('*');
            if (p > 0 && int.TryParse(t[..p].Trim(), out var w) && int.TryParse(t[(p + 1)..].Trim(), out var h))
                return new[] { w, h };
        }
        return new[] { dw, dh };
    }

    private static double[] ParseLatLng(string s)
    {
        if (s != null)
        {
            var p = s.Split(',');
            if (p.Length == 2 && double.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                && double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng))
                return new[] { lat, lng };
        }
        return new[] { 30.25, 120.15 };
    }

    private static string WithIframe(string lk)
    {
        var u = Nz(lk, DefUrl);
        return u + (u.Contains('?') ? "&" : "?") + "pc_iframe_src=" + Uri.EscapeDataString(u);
    }

    private static string NowSec() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
    private static string NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();

    // ================================ 文本 ================================

    public static string Text(string t)
    {
        var x = t ?? "";
        return "{\"type\":0,\"instruction_type\":0,\"item_type_local\":-1,"
               + "\"text\":\"" + Esc(x) + "\","
               + "\"createdAt\":0,\"is_card\":false,\"msgHint\":\"\",\"aweType\":700,"
               + "\"mention_users\":[],"
               + "\"richTextInfos\":[{\"type\":\"text\",\"text\":\"" + Esc(x) + "\"}],"
               + "\"updateConversationTime\":true}";
    }

    /// <summary>蓝字艾特卡：richTextInfos[0] 为跳转用户（infoType=1，蓝色），info[uid]=被@的人、info[con_id]=会话。</summary>
    public static string AtCard(string text, string uid, string conId)
    {
        var t = Nz(text, "");
        var u = (uid ?? "").Trim();
        var c = (conId ?? "").Trim();
        return "{\"type\":0,\"instruction_type\":0,\"item_type_local\":-1,"
               + "\"richTextInfos\":["
               + "{\"info\":{\"uid\":\"" + Esc(u) + "\",\"con_id\":\"" + Esc(c) + "\"},"
               + "\"infoType\":1,\"length\":9999,\"location\":0},"
               + "{\"info\":{\"font_weight\":\"2\"},\"infoType\":2,\"length\":4,\"location\":0}"
               + "],"
               + "\"text\":\"" + Esc(t) + "\","
               + "\"createdAt\":0,\"is_card\":false,\"msgHint\":\"\",\"aweType\":700}";
    }

    public static string UrlCard(string url)
    {
        return "{\"type\":0,\"instruction_type\":0,\"item_type_local\":-1,"
               + "\"text\":\"" + Esc(Nz(url, "")) + "\","
               + "\"createdAt\":0,\"is_card\":false,\"msgHint\":\"\","
               + "\"aweType\":700,\"updateConversationTime\":true}";
    }

    public static string WebCard(string title, string desc, string linkUrl, string cover, string pushDetail = "")
    {
        return "{\"link_url\":\"" + Esc(WithIframe(linkUrl)) + "\","
               + "\"title\":\"" + Esc(title) + "\","
               + "\"desc\":\"" + Esc(desc) + "\","
               + "\"cover_url\":\"" + Esc(Nz(cover, Logo)) + "\"}";
    }

    public static string ThirdWebCard(string title, string url, string cover)
    {
        return "{\"aweType\":6001,\"title\":\"" + Esc(title) + "\","
               + "\"desc\":\"\",\"link_url\":\"" + Esc(Nz(url, DefUrl)) + "\","
               + "\"cover_url\":" + UrlObj(cover) + ",\"source_name\":\"\"}";
    }

    // ================================ 用户 / 音乐 / 评论 ================================

    public static string UserCard(string uid, string name)
    {
        return "{\"aweType\":2502,\"uid\":\"" + Esc((uid ?? "").Trim()) + "\","
               + "\"secUID\":\"\","
               + "\"name\":\"" + Esc(Nz(name, "一个朋友")) + "\","
               + "\"avatar\":" + UrlObj(Logo) + ","
               + "\"cover_items\":[],\"cover_url\":[],\"push_detail\":\"\"}";
    }

    public static string UserAiCard(string uid, string name)
    {
        var u = (uid ?? "").Trim();
        var n = (name ?? "").Trim();
        return "{\"aweType\":2502,\"uid\":\"" + Esc(u) + "\",\"secUID\":\"\","
               + "\"name\":\"" + Esc(n) + "\",\"desc\":\"AI\",\"source\":1,"
               + "\"avatar\":" + UrlObj(Logo) + ",\"cover_items\":[],\"cover_url\":[],"
               + "\"push_detail\":\"" + Esc(n) + "\"}";
    }

    public static string MusicCard(string musicId, string name, string cover)
    {
        var cv = Nz(cover, Logo);
        var nm = Nz(name, "一首歌");
        return "{\"music_id\":\"" + Esc(musicId) + "\","
               + "\"title\":\"" + Esc(nm) + "\","
               + "\"music_cover\":" + UrlObj(cv) + ","
               + "\"cover_url\":[" + UrlObj(cv) + "," + UrlObj(cv) + "," + UrlObj(cv) + "],"
               + "\"push_detail\":\"" + Esc(nm) + "\",\"user_count\":0}";
    }

    public static string CommentCard(string awemeId, string comment)
    {
        return "{\"aweType\":200,\"aweme_id\":\"" + Esc(awemeId) + "\","
               + "\"comment\":\"" + Esc(Nz(comment, "这条评论很赞")) + "\","
               + "\"comment_id\":\"" + Esc(awemeId) + "01\","
               + "\"cover_url\":" + UrlObj(Logo) + ",\"media_type\":1}";
    }

    public static string CommentShareCard(string itemId, string comment)
    {
        return "{\"aweType\":10501,\"itemId\":\"" + Esc(itemId) + "\","
               + "\"comment\":\"" + Esc(Nz(comment, "神评论")) + "\","
               + "\"comment_content_type\":1,"
               + "\"comment_id\":\"" + Esc(itemId) + "01\","
               + "\"comment_secuid\":\"\",\"comment_user_name\":\"\","
               + "\"comment_url\":\"" + Esc(DefUrl) + "\","
               + "\"cover_url\":" + UrlObj(Logo) + ",\"media_type\":1}";
    }

    // ================================ 作品 / 图片 ================================

    public static string AwemeCard(string itemId, string title, string author, string secUid, string cover)
    {
        var o = UrlObj(Nz(cover, Logo));
        return "{\"aweType\":800,\"awemeType\":0,"
               + "\"itemId\":\"" + Esc(itemId) + "\","
               + "\"content_title\":\"" + Esc(title) + "\","
               + "\"content_name\":\"" + Esc(author) + "\","
               + "\"uid\":\"\",\"secUID\":\"" + Esc(secUid) + "\","
               + "\"content_thumb\":" + o + ",\"cover_url\":" + o + ","
               + "\"cover_height\":0,\"cover_width\":0,\"share_with_timestamp\":0,"
               + "\"share_id\":\"" + Esc(itemId) + "\","
               + "\"ai_ext\":\"{}\",\"share_info\":[],\"anchor_info\":{},\"poi_track_params\":{}}";
    }

    public static string PhotosCard(string itemId, int count, string cover)
    {
        var o = UrlObj(Nz(cover, Logo));
        return "{\"aweType\":0,\"awemeType\":68,"
               + "\"itemId\":\"" + Esc(itemId) + "\","
               + "\"content_title\":\"\",\"content_name\":\"\",\"uid\":\"\",\"secUID\":\"\","
               + "\"content_thumb\":" + o + ",\"cover_url\":" + o + ","
               + "\"cover_height\":0,\"cover_width\":0,\"share_with_timestamp\":0,"
               + "\"share_id\":\"" + Esc(itemId) + "\","
               + "\"ai_ext\":\"{}\",\"share_info\":[],\"anchor_info\":{},\"poi_track_params\":{},"
               + "\"image_count\":" + Math.Max(1, count) + ",\"image_index\":0,"
               + "\"cover_url_v2\":" + o + "}";
    }

    public static string PictureCard(string url, int w, int h)
    {
        return "{\"aweType\":800,\"resource_url\":" + UrlObj(url) + ","
               + "\"cover_url\":" + UrlObj(url) + ","
               + "\"cover_width\":" + w + ",\"cover_height\":" + h + "}";
    }

    public static string StoryPicture(string url, int w, int h)
    {
        return "{\"aweType\":2700,\"resource_url\":" + UrlObj(url) + ","
               + "\"item_id\":\"\",\"from_gallery\":false,\"use_origin_image\":false,"
               + "\"cover_width\":" + w + ",\"cover_height\":" + h + ","
               + "\"create_timestamp\":" + NowSec() + "}";
    }

    public static string ImageCard(string url, int w, int h)
    {
        return "{\"aweType\":2,\"resource_url\":\"" + Esc(Nz(url, Logo)) + "\","
               + "\"cover_width\":" + w + ",\"cover_height\":" + h + ","
               + "\"mime\":\"image/jpeg\",\"send_raw\":false}";
    }

    public static string Emoji(int aweType, string name, string imageUrl, int w, int h)
    {
        return "{\"aweType\":" + aweType + ",\"createdAt\":0,"
               + "\"display_name\":\"" + Esc(name) + "\","
               + "\"height\":" + h + ",\"width\":" + w + ","
               + "\"image_id\":\"\",\"image_type\":\"gif\","
               + "\"is_card\":false,\"may_show_special_effect\":false,\"msgHint\":\"\",\"package_id\":0,"
               + "\"updateConversationTime\":true,"
               + "\"url\":{\"height\":" + h + ",\"width\":" + w + ",\"uri\":\"\","
               + "\"url_list\":[\"" + Esc(Nz(imageUrl, Logo)) + "\"]}}";
    }

    // ================================ 直播 / POI / 榜单 ================================

    public static string LiveCard(string roomId, string ownerName, string cover)
    {
        var rid = (roomId ?? "").Trim();
        var ron = (ownerName ?? "").Trim();
        return "{\"aweType\":0,\"camera_id\":\"0\",\"camera_type\":0,\"channel_id\":0,\"createdAt\":0,"
               + "\"from_request_id\":\"\",\"is_card\":false,\"is_sub_camera\":false,\"is_subscribe_room\":false,"
               + "\"live_common_share_params\":\"{\\\"sec_relation_user_id\\\":\\\"\\\",\\\"bcm\\\":\\\"{\\\\\\\"bcm_share_id\\\\\\\":\\\\\\\"\\\\\\\"}\\\"}\","
               + "\"match_id\":\"0\",\"msgHint\":\"\",\"paid_type\":0,\"room_owner_id\":\"\","
               + "\"room_owner_name\":\"" + Esc(ron) + "\",\"room_type\":0,"
               + "\"schema\":\"" + Esc(rid.Length == 0 ? "" : "sslocal://webcast_room?room_id=" + rid) + "\","
               + "\"to_room_id\":0,\"view_right\":2}";
    }

    public static string PoiCard(string poiId, string name, string cover)
    {
        return "{\"aweType\":0,\"poi_id\":\"" + Esc(poiId) + "\","
               + "\"title\":\"" + Esc(Nz(name, "地点")) + "\",\"subtitle\":\"\","
               + "\"location\":\"\",\"map_url\":\"\","
               + "\"cover_url\":" + UrlObj(cover) + ","
               + "\"poi_icon_url\":" + UrlObj(Logo) + ","
               + "\"push_detail\":\"分享了一个地点\",\"share_source\":0,\"user_count\":0,"
               + "\"poi_track_params\":{}}";
    }

    public static string PoiRankCard(string rankCode, string cityCode, string cover)
    {
        return "{\"aweType\":0,\"rank_code\":\"" + Esc(Nz(rankCode, "hot_restaurant")) + "\","
               + "\"city_code\":\"" + Esc(Nz(cityCode, "110000")) + "\","
               + "\"title\":\"\",\"cover_url\":" + UrlObj(cover) + ","
               + "\"update_time\":0,\"can_switch\":false}";
    }

    public static string RankingCard(string title)
    {
        return "{\"aweType\":0,\"rank_type\":1,\"title\":\"" + Esc(Nz(title, "热门榜")) + "\","
               + "\"cover_url\":" + UrlObj(Logo) + ",\"push_detail\":\"\"}";
    }

    public static string ChallengeCard(string challengeId, string title, string cover)
    {
        return "{\"aweType\":0,\"challenge_id\":\"" + Esc(challengeId) + "\","
               + "\"title\":\"" + Esc(Nz(title, "我的话题")) + "\","
               + "\"cover_url\":" + UrlObj(cover) + ","
               + "\"push_detail\":\"分享了一个话题\",\"user_count\":0,\"is_commerce\":false}";
    }

    // ================================ 电商 ================================

    public static string CouponCard(string couponId, string desc)
    {
        return "{\"aweType\":0,\"coupon_id\":\"" + Esc(couponId) + "\","
               + "\"activity_id\":\"\",\"coupon_desc\":\"" + Esc(Nz(desc, "满100减20")) + "\","
               + "\"poi_id\":\"\",\"poi_name\":\"\",\"share_text\":\"\","
               + "\"video_cover\":" + UrlObj(Logo) + "}";
    }

    public static string GoodCard(string productId, string title, string cover)
    {
        return "{\"aweType\":0,\"product_id\":\"" + Esc(productId) + "\","
               + "\"item_id\":\"\",\"title\":\"" + Esc(Nz(title, "一个商品")) + "\","
               + "\"price\":\"0\",\"market_price\":\"0\",\"min_price\":\"0\",\"max_price\":\"0\","
               + "\"discount_price\":\"0\",\"sales\":\"0\",\"user_count\":0,"
               + "\"icon\":" + UrlObj(cover) + ",\"avatar\":" + UrlObj(Logo) + ","
               + "\"user_id\":\"\",\"sec_user_id\":\"\","
               + "\"push_detail\":\"分享了一个商品\",\"shop_guide_id\":\"\","
               + "\"request_additions\":{},\"enter_method\":\"click_message\","
               + "\"ecom_share_track_params\":{}}";
    }

    public static string GoodWindowCard(string title, string cover)
    {
        return "{\"aweType\":0,\"window_id\":\"\",\"title\":\"" + Esc(Nz(title, "我的橱窗")) + "\","
               + "\"cover_url\":" + UrlObj(cover) + ",\"push_detail\":\"分享了一个橱窗\"}";
    }

    public static string GoodWindowV3Card(string title, string cover)
    {
        return "{\"aweType\":6400,\"window_id\":\"\",\"title\":\"" + Esc(Nz(title, "我的橱窗")) + "\","
               + "\"cover_url\":" + UrlObj(cover) + ",\"push_detail\":\"分享了一个橱窗\",\"shop_id\":\"\"}";
    }

    // ================================ OneCard / 动态 / 企业 ================================

    public static string OneCard88(string schema, string desc)
    {
        var sc = Nz(schema, "sslocal://webcast_lynxview?url=https%3A%2F%2Fwww.douyin.com%2F");
        return "{\"aweType\":8800,\"is_card\":true,"
               + "\"id\":\"" + Esc(NowMs()) + "\","
               + "\"schema\":\"" + Esc(sc) + "\","
               + "\"width\":\"300\",\"height\":\"200\","
               + "\"description\":\"" + Esc(Nz(desc, "动态卡片")) + "\",\"push_detail\":\"\"}";
    }

    public static string OneCard9984(string schema, string desc, string pushDetail)
    {
        var sc = Nz(schema, "sslocal://webcast_lynxview?url=https%3A%2F%2Fwww.douyin.com%2F");
        return "{\"aweType\":998401,\"is_card\":true,"
               + "\"id\":\"" + Esc(NowMs()) + "\","
               + "\"schema\":\"" + Esc(sc) + "\","
               + "\"width\":\"300\",\"height\":\"200\","
               + "\"description\":\"" + Esc(Nz(desc, "动态卡片")) + "\","
               + "\"push_detail\":\"" + Esc(pushDetail) + "\",\"app_key\":\"\"}";
    }

    public static string OneCard(string schema, string desc, string pushDetail, int w, int h)
    {
        var sc = Nz(schema, "sslocal://webcast_lynxview?url=https%3A%2F%2Fwww.douyin.com%2F");
        return "{\"aweType\":8800,\"is_card\":true,"
               + "\"id\":\"" + Esc(NowMs()) + "\","
               + "\"schema\":\"" + Esc(sc) + "\","
               + "\"width\":\"" + w + "\",\"height\":\"" + h + "\","
               + "\"description\":\"" + Esc(Nz(desc, "动态卡片")) + "\","
               + "\"push_detail\":\"" + Esc(pushDetail) + "\"}";
    }

    public static string BulletCard(string schema, string desc, string pushDetail, string itemId)
    {
        var sc = Nz(schema, "aweme://webview?url=https%3A%2F%2Fwww.douyin.com%2F");
        return "{\"aweType\":110,\"is_card\":true,"
               + "\"schema\":\"" + Esc(sc) + "\","
               + "\"description\":\"" + Esc(Nz(desc, "点开看看")) + "\","
               + "\"push_detail\":\"" + Esc(Nz(pushDetail, "消息卡片")) + "\","
               + "\"item_id\":\"" + Esc(itemId) + "\",\"cover_url\":" + UrlObj(Logo) + ","
               + "\"is_system_type\":false,\"im_dynamic_patch\":true,"
               + "\"ab_params\":{},\"log_params\":{},\"ui_info\":{\"location_type\":0,\"style_type\":0}}";
    }

    public static string DynamicCard(string url, string fallbackUrl, string desc)
    {
        return "{\"aweType\":0,\"is_card\":true,\"container_type\":1,"
               + "\"container_url\":\"" + Esc(Nz(url, DefUrl)) + "\","
               + "\"fallback_url\":\"" + Esc(Nz(fallbackUrl, DefUrl)) + "\","
               + "\"description\":\"" + Esc(Nz(desc, "动态容器")) + "\","
               + "\"width\":\"300\",\"height\":\"200\",\"push_detail\":\"\"}";
    }

    public static string EnterpriseCard(string template, string data, int height)
    {
        var d = Nz(data, "{}");
        if (!d.StartsWith("{")) d = "{}";
        return "{\"aweType\":64,\"is_card\":true,"
               + "\"template\":\"" + Esc(Nz(template, "lynx_template_name")) + "\","
               + "\"data\":\"" + Esc(d) + "\","
               + "\"height\":" + height + ",\"width\":0,"
               + "\"push_detail\":\"活动\",\"extra\":{}}";
    }

    public static string MiniApp(string appId, string title)
    {
        var t = Nz(title, "点我");
        return "{\"aweType\":2401,\"is_card\":true,"
               + "\"app_id\":\"" + Esc(Nz(appId, "tt0000000000000000")) + "\","
               + "\"title\":\"" + Esc(t) + "\","
               + "\"general_title\":\"" + Esc(t) + "\","
               + "\"general_desc\":\"\","
               + "\"image_url\":\"" + Esc(Logo) + "\",\"app_name\":\"\","
               + "\"query\":\"\",\"token\":\"\",\"is_game\":false,"
               + "\"push_detail\":\"" + Esc(t) + "\","
               + "\"bdp_any_params\":\"\",\"bdp_any_params_str\":\"\","
               + "\"bdp_log_params\":\"\",\"bdp_log_params_str\":\"\",\"channel\":\"\","
               + "\"position\":0,\"content_type\":0,\"extra\":\"\"}";
    }

    // ================================ 其它 ================================

    public static string GroupInviteCard(string convId, string name, string icon)
    {
        var id = Nz(convId, "0:2:0:0");
        var p = id.Split(':');
        var shortId = p.Length >= 3 ? p[2] : "0";
        return "{\"aweType\":0,\"aweme_invite_card\":{"
               + "\"card_type\":0,"
               + "\"conversation_id\":\"" + Esc(id) + "\","
               + "\"conversation_short_id\":\"" + Esc(shortId) + "\","
               + "\"from_uid\":\"\",\"sec_from_uid\":\"\","
               + "\"group_icon\":" + UrlObj(icon) + ","
               + "\"group_member_count\":1,"
               + "\"group_name\":\"" + Esc(Nz(name, "一个群")) + "\","
               + "\"group_owner_nickname\":null,\"group_owner_uid\":\"\",\"group_owner_sec_uid\":\"\"}}";
    }

    public static string PlayletCard(string seriesId) => "{\"aweType\":0,\"series_id\":\"" + Esc(seriesId) + "\"}";

    public static string CompilationCard(string mixId) => "{\"aweType\":0,\"mix_id\":\"" + Esc(mixId) + "\"}";

    public static string CollectsCard(string collectsId, string name)
    {
        return "{\"aweType\":0,\"collects_id\":\"" + Esc(collectsId) + "\","
               + "\"collects_name\":\"" + Esc(Nz(name, "我的收藏")) + "\","
               + "\"collects_count\":0,\"author_uid\":\"\",\"author_sec_uid\":\"\"}";
    }

    public static string StickerResCard(string stickerId, string text, string cover)
    {
        var o = UrlObj(cover);
        return "{\"aweType\":5101,\"sticker_id\":\"" + Esc(stickerId) + "\","
               + "\"text\":\"" + Esc(Nz(text, "贴纸")) + "\","
               + "\"cover_url\":" + o + ",\"video_cover_urls\":[" + o + "],\"user_count\":0}";
    }

    public static string EmojiResCard(string id, string title, string cover)
    {
        return "{\"aweType\":11200,\"emoji_resource_id\":\"" + Esc(id) + "\","
               + "\"title\":\"" + Esc(Nz(title, "表情包")) + "\",\"desc\":\"\","
               + "\"cover_url\":" + UrlObj(cover) + ",\"push_detail\":\"分享了一个表情包\"}";
    }

    public static string CloseFriendCard(string itemId, string title, string cover)
    {
        var o = UrlObj(cover);
        return "{\"aweType\":10800,\"itemId\":\"" + Esc(itemId) + "\","
               + "\"content_name\":\"" + Esc(Nz(title, "密友可见")) + "\","
               + "\"cover_url\":" + o + ",\"secUID\":\"\",\"uid\":\"\","
               + "\"publish_time\":" + NowSec() + ",\"now_post_type\":3,"
               + "\"cover_width\":0,\"cover_height\":0,\"mask_url\":\"\",\"item_mask_status\":0}";
    }

    public static string LongVideoCard(string albumId, string title, string cover)
    {
        return "{\"aweType\":11700,\"album_id\":\"" + Esc(albumId) + "\","
               + "\"item_id\":\"\",\"episode_id\":\"\",\"episode_type\":0,\"group_source\":0,"
               + "\"title\":\"" + Esc(Nz(title, "长视频")) + "\","
               + "\"cover_url\":" + UrlObj(cover) + ","
               + "\"seqs_count\":0,\"pay_type\":0,\"rank\":0,\"score\":\"\",\"label\":\"\","
               + "\"push_detail\":\"分享了一个长视频\",\"reward_list\":[],\"type_list\":[],"
               + "\"category_str_topic\":\"\",\"category_str_type\":\"\",\"log_pb\":{}}";
    }

    public static string MergeCard(string originConvId, string title)
    {
        return "{\"aweType\":0,\"origin_conv_id\":\"" + Esc(originConvId) + "\","
               + "\"msg_ids\":[],\"title\":\"" + Esc(Nz(title, "聊天记录")) + "\",\"list_content\":\"\"}";
    }

    public static string EplatformCard(string content, string pushDetail)
    {
        return "{\"aweType\":0,\"content\":\"" + Esc(content) + "\",\"actions\":[],\"push_detail\":\"" + Esc(pushDetail) + "\"}";
    }

    public static string FileCard(string name, long size, string uri, string skey, string md5)
    {
        var n = Nz(name, "file.bin");
        var fmt = n.Contains('.') ? n[(n.LastIndexOf('.') + 1)..].ToLowerInvariant() : "";
        return "{\"aweType\":15001,\"uri\":\"" + Esc(uri) + "\","
               + "\"skey\":\"" + Esc(skey) + "\",\"md5\":\"" + Esc(md5) + "\","
               + "\"name\":\"" + Esc(n) + "\",\"data_size\":" + Math.Max(1, size) + ","
               + "\"format\":\"" + Esc(fmt) + "\"}";
    }

    public static string LocationCard(string title, double lat, double lng)
    {
        return "{\"aweType\":0,\"lat\":" + lat.ToString("0.######", CultureInfo.InvariantCulture)
               + ",\"lng\":" + lng.ToString("0.######", CultureInfo.InvariantCulture) + ","
               + "\"title\":\"" + Esc(Nz(title, "地点")) + "\",\"address\":\"\","
               + "\"cover_url\":" + UrlObj(Logo) + "}";
    }

    public static string RedPacketCard(string title)
    {
        return "{\"aweType\":0,\"title\":\"" + Esc(Nz(title, "恭喜发财")) + "\","
               + "\"redpacket_id\":\"\",\"order_no\":\"\",\"amount\":0,"
               + "\"cover_url\":" + UrlObj(Logo) + ",\"push_detail\":\"发了一个红包\"}";
    }

    // ================================ 分发 ================================

    public static Card FromPreset(int i, string msg, string a1, string a2)
    {
        if (i < 0 || i >= Presets.Length) i = 0;
        var p = Presets[i];
        var m = msg ?? "";
        var a = (a1 ?? "").Trim();
        var b = (a2 ?? "").Trim();
        switch (p.Kind)
        {
            case KAt: return new Card(p.Name, p.MessageType, AtCard(m, a, b));
            case KText: return new Card(p.Name, p.MessageType, Text(m));
            case KWeb:
            {
                var u = m.Trim().Length > 8 ? m.Trim() : Nz(b, DefUrl);
                return new Card(p.Name, p.MessageType, UrlCard(u));
            }
            case KUser: return new Card(p.Name, p.MessageType, UserCard(a, b));
            case KUserAi: return new Card(p.Name, p.MessageType, UserAiCard(a, b));
            case KMusic: return new Card(p.Name, p.MessageType, MusicCard(a, Nz(b, m), Logo));
            case KComment: return new Card(p.Name, p.MessageType, CommentCard(a, b));
            case KCommentShare: return new Card(p.Name, p.MessageType, CommentShareCard(a, b));
            case KAweme:
            case KAwemeOld:
            {
                var id = DigitsOnly(a);
                if (id.Length == 0) id = "7412345678901234567";
                var parts = SplitPipe(b);
                var title = parts.Length > 0 ? parts[0] : "分享视频";
                var author = parts.Length > 1 ? parts[1] : "";
                var cover = parts.Length > 2 ? parts[2] : "";
                return new Card(p.Name, p.MessageType, AwemeCard(id, Nz(title, "分享视频"), author, "", cover));
            }
            case KPhotos: return new Card(p.Name, p.MessageType, PhotosCard(a, Num(b, 3), Logo));
            case KPicture:
            {
                var wh = ParseWH(b, 720, 1280);
                return new Card(p.Name, p.MessageType, PictureCard(a, wh[0], wh[1]));
            }
            case KStory:
            {
                var wh = ParseWH(b, 720, 1280);
                return new Card(p.Name, p.MessageType, StoryPicture(a, wh[0], wh[1]));
            }
            case KEmoji:
            {
                var wh = ParseWH(b, 120, 120);
                return new Card(p.Name, p.MessageType, Emoji(510, Nz(a, "呲牙"), Logo, wh[0], wh[1]));
            }
            case KLive: return new Card(p.Name, p.MessageType, LiveCard(a, b, Logo));
            case KPoi: return new Card(p.Name, p.MessageType, PoiCard(a, b, Logo));
            case KPoiRank: return new Card(p.Name, p.MessageType, PoiRankCard(a, b, Logo));
            case KChallenge: return new Card(p.Name, p.MessageType, ChallengeCard(a, b, Logo));
            case KRanking: return new Card(p.Name, p.MessageType, RankingCard(a));
            case KCoupon: return new Card(p.Name, p.MessageType, CouponCard(a, b));
            case KGood: return new Card(p.Name, p.MessageType, GoodCard(a, b, Logo));
            case KGoodWin: return new Card(p.Name, p.MessageType, GoodWindowCard(a, Logo));
            case KGoodWin3: return new Card(p.Name, p.MessageType, GoodWindowV3Card(a, Logo));
            case KMiniapp: return new Card(p.Name, p.MessageType, MiniApp(a, b));
            case KOnecard88: return new Card(p.Name, p.MessageType, OneCard88(a, b));
            case KOnecard9984: return new Card(p.Name, p.MessageType, OneCard9984(a, b, "动态卡片"));
            case KBullet: return new Card(p.Name, p.MessageType, BulletCard(a, b, "点开看看", ""));
            case KGroupInvite: return new Card(p.Name, p.MessageType, GroupInviteCard(a, b, Logo));
            case KPlaylet: return new Card(p.Name, p.MessageType, PlayletCard(a));
            case KCompilation: return new Card(p.Name, p.MessageType, CompilationCard(a));
            case KCollects: return new Card(p.Name, p.MessageType, CollectsCard(a, b));
            case KStickerRes: return new Card(p.Name, p.MessageType, StickerResCard(a, b, Logo));
            case KEmojiRes: return new Card(p.Name, p.MessageType, EmojiResCard(a, b, Logo));
            case KCloseFriend: return new Card(p.Name, p.MessageType, CloseFriendCard(a, b, Logo));
            case KLongVideo: return new Card(p.Name, p.MessageType, LongVideoCard(a, b, Logo));
            case KMerge: return new Card(p.Name, p.MessageType, MergeCard(a, b));
            case KThirdWeb: return new Card(p.Name, p.MessageType, ThirdWebCard(a, b, Logo));
            case KEplatform: return new Card(p.Name, p.MessageType, EplatformCard(a, b));
            case KEnterprise: return new Card(p.Name, p.MessageType, EnterpriseCard(a, b, 240));
            case KDynamic: return new Card(p.Name, p.MessageType, DynamicCard(a, b, "动态容器"));
            case KFile: return new Card(p.Name, p.MessageType, FileCard(a, Num(b, 1024), "", "", ""));
            case KLocation:
            {
                var ll = ParseLatLng(b);
                return new Card(p.Name, p.MessageType, LocationCard(a, ll[0], ll[1]));
            }
            case KRedpacket: return new Card(p.Name, p.MessageType, RedPacketCard(a));
            default:
            {
                int custom = MsgText;
                if (a.Length > 0 && int.TryParse(a, out var cv)) custom = cv;
                var content = m.Trim();
                if (content.Length == 0) content = "{}";
                return new Card(p.Name, custom, content);
            }
        }
    }

    public static string CheatSheet()
    {
        var b = new StringBuilder();
        b.Append("== 卡片类别速查 msg_type / aweType ==\n");
        for (int i = 0; i < Presets.Length; i++)
        {
            var p = Presets[i];
            b.Append(i).Append(". ").Append(p.Name)
             .Append("  [msg=").Append(p.MessageType)
             .Append(" awe=").Append(p.AweType).Append("]\n");
            b.Append("   P1: ").Append(p.Hint1).Append('\n');
            b.Append("   P2: ").Append(p.Hint2).Append('\n');
            if (p.Example1.Length > 0 || p.Example2.Length > 0)
                b.Append("   例: 1=").Append(p.Example1).Append("  2=").Append(p.Example2).Append('\n');
            b.Append("   ").Append(p.Note).Append("\n\n");
        }
        return b.ToString();
    }
}
