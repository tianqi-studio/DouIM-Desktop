using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.Core.Profile;

/// <summary>
/// 资料查询（ProfileApi.java 移植）：
///   - 注册时间（仅本人）：aweme.snssdk.com/privacy/info/query?catalog_id=101&amp;catalog_type=REGISTER_TIME&amp;aid=1128
///   - 账号归属地（他人）：api3-core-c.amemv.com/aweme/v1/user/profile/other/（store_region / ip_location）
///   - 被限流（8~10 次后空 body）→ 必须缓存结果（12 小时），并落盘 peer_cache.json
/// 这些接口必须用 Android App UA，桌面 Chrome UA 会被 403。
/// </summary>
public static class ProfileApi
{
    private static readonly object CacheGate = new();
    private static Dictionary<string, PeerInfo> _cache;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    private static string CacheFile => Path.Combine(Archive.ArchiveDir, "peer_cache.json");

    private static Dictionary<string, PeerInfo> Cache()
    {
        lock (CacheGate)
        {
            if (_cache != null) return _cache;
            try
            {
                if (File.Exists(CacheFile))
                    _cache = JsonSerializer.Deserialize<Dictionary<string, PeerInfo>>(File.ReadAllText(CacheFile, Encoding.UTF8)) ?? new();
                else _cache = new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    private static void SaveCache()
    {
        lock (CacheGate)
        {
            try
            {
                var tmp = CacheFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_cache ?? new(), JsonOpts), Encoding.UTF8);
                File.Move(tmp, CacheFile, true);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------ 本人信息清单

    private const string PrivacyBase = "https://aweme.snssdk.com/privacy/info/query";

    public static async Task<string> PrivacyAsync(string cookie, int catalogId, string catalogType)
    {
        var url = PrivacyBase + "?catalog_id=" + catalogId + "&catalog_type=" + catalogType + "&aid=1128";
        try
        {
            var (code, body) = await Net.GetStringAsync(url, Net.UaAndroid, "https://www.douyin.com/", cookie, 15).ConfigureAwait(false);
            if (code != 200 || string.IsNullOrEmpty(body)) return "";
            using var doc = JsonDocument.Parse(body);
            if (catalogId == 101) return Str(doc.RootElement, "register_time");
            if (catalogId == 201)
            {
                var name = Str(doc.RootElement, "identity_name");
                var idc = Str(doc.RootElement, "identity_code");
                if (name.Length == 0 && idc.Length == 0) return "";
                return name + "\n" + idc;
            }
            if (catalogId == 100) return Str(doc.RootElement, "mobile");
            return "";
        }
        catch { return ""; }
    }

    public static Task<string> RegisterTimeTextAsync(string cookie) => PrivacyAsync(cookie, 101, "REGISTER_TIME");

    public static Task<string> MobileAsync(string cookie) => PrivacyAsync(cookie, 100, "ACCOUNT_MOBILE");

    public static async Task<(string Name, string Id)> RealNameAsync(string cookie)
    {
        var s = await PrivacyAsync(cookie, 201, "AUTH_INFO").ConfigureAwait(false);
        var parts = s.Split('\n');
        return parts.Length >= 2 ? (parts[0], parts[1]) : (parts.Length > 0 ? parts[0] : "", "");
    }

    // ------------------------------------------------------------ 他人资料 / 归属地

    private static string ProfileQuery() =>
        "aid=1128&app_name=aweme&version_code=300904&version_name=30.9.4"
        + "&device_platform=android&os=android&channel=googleplay"
        + "&device_type=Pixel7&os_version=14"
        + "&_rticket=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string CleanLoc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Trim();
        int p = s.IndexOf('：');
        if (p < 0) p = s.IndexOf(':');
        if (p >= 0) s = s.Substring(p + 1).Trim();
        return s;
    }

    public static async Task<PeerInfo> PeerInfoAsync(long uid, string secUid, string cookie, bool forceRefresh = false)
    {
        var outInfo = new PeerInfo();
        if (uid <= 0 && string.IsNullOrEmpty(secUid)) return outInfo;

        // ⓪ 12 小时内缓存直出
        PeerInfo cached = null;
        lock (CacheGate)
        {
            if (uid > 0 && Cache().TryGetValue(uid.ToString(), out var c)) cached = c;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!forceRefresh && cached != null && now - cached.SavedAt < 12L * 3600 * 1000
            && (!string.IsNullOrEmpty(cached.IpLocation) || !string.IsNullOrEmpty(cached.IpLocationV2) || !string.IsNullOrEmpty(cached.Region)))
        {
            return Clone(cached);
        }

        // ① App 端 profile/other
        try
        {
            var url = new StringBuilder("https://api3-core-c.amemv.com/aweme/v1/user/profile/other/?")
                .Append(ProfileQuery());
            if (uid > 0) url.Append("&user_id=").Append(uid);
            if (!string.IsNullOrEmpty(secUid)) url.Append("&sec_user_id=").Append(Uri.EscapeDataString(secUid));
            var (code, body) = await Net.GetStringAsync(url.ToString(), Net.UaAndroid, "https://www.douyin.com/", cookie, 15).ConfigureAwait(false);
            if (code == 200 && !string.IsNullOrWhiteSpace(body))
            {
                outInfo.Raw = body;
                FillPeer(outInfo, body, false);
            }
        }
        catch { }

        // ② App 端拿不到 → Web 端（字段名 ip_location，带「IP属地：」前缀）
        if (string.IsNullOrEmpty(outInfo.IpLocation) && string.IsNullOrEmpty(outInfo.IpLocationV2) && string.IsNullOrEmpty(outInfo.Region))
        {
            try
            {
                var web = await GetProfileWebAsync(uid, secUid, cookie).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(web))
                {
                    FillPeer(outInfo, web, true);
                    if (string.IsNullOrEmpty(outInfo.Raw)) outInfo.Raw = web;
                }
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(outInfo.IpLocation) || !string.IsNullOrEmpty(outInfo.IpLocationV2) || !string.IsNullOrEmpty(outInfo.Region))
        {
            if (uid > 0)
            {
                outInfo.SavedAt = now;
                lock (CacheGate)
                {
                    Cache()[uid.ToString()] = Clone(outInfo);
                    SaveCache();
                }
            }
        }
        else if (cached != null)
        {
            // 被限流 / 空回包 → 用缓存补空字段，不覆盖本次拿到的真值
            MergeFromCache(outInfo, cached);
        }
        return outInfo;
    }

    private static PeerInfo Clone(PeerInfo p) => new()
    {
        Nickname = p.Nickname, UniqueId = p.UniqueId, RegisterTime = p.RegisterTime, Region = p.Region,
        IpLocation = p.IpLocation, IpLocationV2 = p.IpLocationV2, SecUid = p.SecUid, Avatar = p.Avatar,
        SavedAt = p.SavedAt, Raw = p.Raw,
    };

    private static void MergeFromCache(PeerInfo o, PeerInfo c)
    {
        if (string.IsNullOrEmpty(o.Nickname)) o.Nickname = c.Nickname;
        if (string.IsNullOrEmpty(o.UniqueId)) o.UniqueId = c.UniqueId;
        if (o.RegisterTime == 0) o.RegisterTime = c.RegisterTime;
        if (string.IsNullOrEmpty(o.Region)) o.Region = c.Region;
        if (string.IsNullOrEmpty(o.IpLocation)) o.IpLocation = c.IpLocation;
        if (string.IsNullOrEmpty(o.IpLocationV2)) o.IpLocationV2 = c.IpLocationV2;
        if (string.IsNullOrEmpty(o.SecUid)) o.SecUid = c.SecUid;
        if (string.IsNullOrEmpty(o.Avatar)) o.Avatar = c.Avatar;
    }

    /// <summary>从 profile/other（App 或 Web）原始 JSON 解析昵称 / 头像 / sec_uid 等（给会话补全用）。</summary>
    public static PeerInfo ParsePeerJson(string json, bool web = true)
    {
        var p = new PeerInfo();
        if (string.IsNullOrWhiteSpace(json)) return p;
        p.Raw = json;
        FillPeer(p, json, web);
        return p;
    }

    private static void FillPeer(PeerInfo o, string json, bool web)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // Web 端 profile/other 把资料包在 user 节点里；App 端直接在根上
            var userNode = FindProp(root, "user");
            var u = userNode ?? root;
            var nick = Str(u, "nickname");
            if (nick.Length == 0) nick = Str(u, "nick_name");
            if (nick.Length == 0) nick = Str(root, "nickname");
            if (nick.Length > 0 && o.Nickname.Length == 0) o.Nickname = nick;
            if (o.UniqueId.Length == 0)
            {
                var uid = Str(u, "unique_id");
                if (uid.Length == 0) uid = Str(root, "unique_id");
                o.UniqueId = uid;
            }
            var region = Str(u, "store_region");
            if (region.Length == 0) region = Str(root, "store_region");
            if (region.Length > 0 && o.Region.Length == 0) o.Region = region;

            var loc = Str(root, "ip_location");
            if (loc.Length > 0 && o.IpLocation.Length == 0) o.IpLocation = CleanLoc(loc);

            var pi = FindProp(root, "profile_info");
            if (pi != null && o.IpLocationV2.Length == 0)
            {
                var v2 = Str(pi.Value, "ip_location_v2");
                if (v2.Length > 0) o.IpLocationV2 = CleanLoc(v2);
            }
            if (o.SecUid.Length == 0)
            {
                var su = Str(u, "sec_uid");
                if (su.Length == 0) su = Str(root, "sec_uid");
                o.SecUid = su;
            }
            if (o.Avatar.Length == 0) o.Avatar = AvatarOf(u);
            if (o.Avatar.Length == 0) o.Avatar = AvatarOf(root);
            if (o.RegisterTime == 0)
            {
                var rt = Str(root, "register_time");
                if (long.TryParse(rt, out var v)) o.RegisterTime = v;
            }
        }
        catch { }
    }

    private static string AvatarOf(JsonElement root)
    {
        foreach (var key in new[] { "avatar_larger", "avatar_thumb", "avatar_medium" })
        {
            var av = FindProp(root, key);
            if (av == null) continue;
            var list = FindProp(av.Value, "url_list");
            if (list == null || list.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var u in list.Value.EnumerateArray())
            {
                var s = u.GetString() ?? "";
                if (s.StartsWith("http")) return s;
            }
        }
        return "";
    }

    public static async Task<string> GetProfileWebAsync(long uid, string secUid, string cookie)
    {
        var sb = new StringBuilder("https://www.douyin.com/aweme/v1/web/user/profile/other/?")
            .Append("device_platform=webapp&aid=6383&channel=channel_pc_web")
            .Append("&publish_video_strategy_type=2&version_code=170400&version_name=17.4.0")
            .Append("&cookie_enabled=true&platform=PC");
        if (!string.IsNullOrEmpty(secUid)) sb.Append("&sec_user_id=").Append(Uri.EscapeDataString(secUid));
        if (uid > 0) sb.Append("&user_id=").Append(uid);
        var (code, body) = await Net.GetStringAsync(sb.ToString(), "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36",
            "https://www.douyin.com/", cookie, 15).ConfigureAwait(false);
        return code == 200 ? body : "";
    }

    public static async Task<string> UserRegionAsync(long uid, string secUid, string cookie)
    {
        if (uid <= 0) return "";
        var url = new StringBuilder("https://api3-core-c.amemv.com/aweme/v1/user/profile/other/?")
            .Append(ProfileQuery()).Append("&user_id=").Append(uid);
        if (!string.IsNullOrEmpty(secUid)) url.Append("&sec_user_id=").Append(Uri.EscapeDataString(secUid));
        try
        {
            var (code, body) = await Net.GetStringAsync(url.ToString(), Net.UaAndroid, "https://www.douyin.com/", cookie, 15).ConfigureAwait(false);
            if (code == 200)
            {
                using var doc = JsonDocument.Parse(body);
                var sr = Str(doc.RootElement, "store_region");
                if (sr.Length > 0) return sr;
            }
        }
        catch { }
        try
        {
            var web = await GetProfileWebAsync(uid, secUid, cookie).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(web))
            {
                using var doc = JsonDocument.Parse(web);
                var loc = Str(doc.RootElement, "ip_location");
                if (loc.Length > 0) return CleanLoc(loc);
            }
        }
        catch { }
        return "";
    }

    // ------------------------------------------------------------ 本人资料（粘贴 Cookie 登录用）

    public static async Task<SelfProfile> FetchSelfAsync(string cookie, CancellationToken ct = default)
    {
        var result = new SelfProfile();
        // Web 端 profile/self
        try
        {
            var url = "https://www.douyin.com/aweme/v1/web/user/profile/self/?device_platform=webapp&aid=6383&channel=channel_pc_web";
            var (code, body) = await Net.GetStringAsync(url, Net.UaDesktop, "https://www.douyin.com/", cookie, 15, ct).ConfigureAwait(false);
            if (code == 200 && !string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                FillSelf(result, doc.RootElement, body);
            }
        }
        catch { }
        if (result.Uid <= 0)
        {
            // App 端 profile/self
            try
            {
                var url = "https://api3-core-c.amemv.com/aweme/v1/user/profile/self/?" + ProfileQuery();
                var (code, body) = await Net.GetStringAsync(url, Net.UaAndroid, "https://www.douyin.com/", cookie, 15, ct).ConfigureAwait(false);
                if (code == 200 && !string.IsNullOrWhiteSpace(body))
                {
                    using var doc = JsonDocument.Parse(body);
                    FillSelf(result, doc.RootElement, body);
                }
            }
            catch { }
        }
        return result;
    }

    private static void FillSelf(SelfProfile p, JsonElement root, string raw)
    {
        var user = FindProp(root, "user");
        JsonElement u = user ?? root;
        var uid = Str(u, "uid");
        if (long.TryParse(uid, out var id) && id > 0) p.Uid = id;
        if (p.Uid > 0)
        {
            p.Nickname = Str(u, "nickname");
            p.UniqueId = Str(u, "unique_id");
            p.SecUid = Str(u, "sec_uid");
            p.Avatar = AvatarOf(u);
            p.Raw = raw;
        }
    }

    // ------------------------------------------------------------ 归属地代码 → 中文

    private static readonly Dictionary<string, string> Regions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cn-bj"] = "北京", ["cn-tj"] = "天津", ["cn-he"] = "河北", ["cn-sx"] = "山西", ["cn-nm"] = "内蒙古",
        ["cn-ln"] = "辽宁", ["cn-jl"] = "吉林", ["cn-hl"] = "黑龙江", ["cn-sh"] = "上海", ["cn-js"] = "江苏",
        ["cn-zj"] = "浙江", ["cn-ah"] = "安徽", ["cn-fj"] = "福建", ["cn-jx"] = "江西", ["cn-sd"] = "山东",
        ["cn-ha"] = "河南", ["cn-hb"] = "湖北", ["cn-hn"] = "湖南", ["cn-gd"] = "广东", ["cn-gx"] = "广西",
        ["cn-hi"] = "海南", ["cn-cq"] = "重庆", ["cn-sc"] = "四川", ["cn-gz"] = "贵州", ["cn-yn"] = "云南",
        ["cn-xz"] = "西藏", ["cn-sn"] = "陕西", ["cn-gs"] = "甘肃", ["cn-qh"] = "青海", ["cn-nx"] = "宁夏",
        ["cn-xj"] = "新疆", ["cn-tw"] = "台湾", ["cn-hk"] = "香港", ["cn-mo"] = "澳门",
        ["11"] = "北京", ["12"] = "天津", ["13"] = "河北", ["14"] = "山西", ["15"] = "内蒙古",
        ["21"] = "辽宁", ["22"] = "吉林", ["23"] = "黑龙江", ["31"] = "上海", ["32"] = "江苏",
        ["33"] = "浙江", ["34"] = "安徽", ["35"] = "福建", ["36"] = "江西", ["37"] = "山东",
        ["41"] = "河南", ["42"] = "湖北", ["43"] = "湖南", ["44"] = "广东", ["45"] = "广西",
        ["46"] = "海南", ["50"] = "重庆", ["51"] = "四川", ["52"] = "贵州", ["53"] = "云南",
        ["54"] = "西藏", ["61"] = "陕西", ["62"] = "甘肃", ["63"] = "青海", ["64"] = "宁夏",
        ["65"] = "新疆", ["71"] = "台湾", ["81"] = "香港", ["82"] = "澳门",
    };

    public static string RegionName(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "";
        var c = code.Trim().ToLowerInvariant();
        if (Regions.TryGetValue(c, out var name)) return name;
        // "cn-yn" / "中国-云南" 之类：取横杠后半段再查一次
        int dash = c.LastIndexOf('-');
        if (dash >= 0)
        {
            var tail = c[(dash + 1)..];
            if (Regions.TryGetValue(tail, out name)) return name;
            if (Regions.TryGetValue("cn-" + tail, out name)) return name;
        }
        return code;
    }

    // ------------------------------------------------------------ JSON 小工具

    private static string Str(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name != name) continue;
            return p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString() ?? "",
                JsonValueKind.Number => p.Value.GetRawText(),
                _ => ""
            };
        }
        return "";
    }

    private static JsonElement? FindProp(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == name) return p.Value;
                var r = FindProp(p.Value, name);
                if (r != null) return r;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                var r = FindProp(item, name);
                if (r != null) return r;
            }
        }
        return null;
    }
}
