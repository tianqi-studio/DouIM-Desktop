using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace DouIM.Core.Storage;

/// <summary>
/// 全部本地配置（存 %APPDATA%\DouIMDesktop\config.json，对应原版 AppState 的 SharedPreferences 全集里桌面端需要的部分）。
/// 注意：Cookie / Token 只保存在本地配置文件，绝不写日志。
/// </summary>
public sealed class AppConfig
{
    // ---- 登录态 ----
    public string Cookie { get; set; } = "";
    public string Token { get; set; } = "";
    public string Uid { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string SelfDouyinId { get; set; } = "";
    public string SelfAvatar { get; set; } = "";
    public string TokenSource { get; set; } = "sessionid";

    [JsonIgnore] public bool LoggedIn => !string.IsNullOrWhiteSpace(Cookie) && !string.IsNullOrWhiteSpace(Token);

    // ---- LocalApi ----
    public int LocalPort { get; set; } = 8791;
    public string LocalKey { get; set; } = "";

    // ---- 轮询 / 限速（原版：聊天页 2s / 静默 4.5s；AI 引擎 0.7s / 2.5s；默认开智能限速 400ms 闸门）----
    public bool SlowPoll { get; set; } = true;
    public long ReqGapMs { get; set; } = 400;
    public int PollActiveMs { get; set; } = 2000;
    public int PollIdleMs { get; set; } = 4500;

    // ---- AI 代聊 ----
    public bool AiEnabled { get; set; } = false;
    /// <summary>douyin（抖音 AI 反代，免登录） / openai（任意 OpenAI 兼容 API） / dsh（本机 DSH，走 LocalApi 8791）</summary>
    public string AiBackend { get; set; } = "douyin";
    public string AiBase { get; set; } = "";
    public string AiKey { get; set; } = "";
    public string AiModel { get; set; } = "";
    /// <summary>openai-chat / anthropic-messages / openai-responses</summary>
    public string AiWire { get; set; } = "openai-chat";
    /// <summary>
    /// 外部 AI 思考强度：off / low / high / max（仅外部 API 三种 wire 生效；抖音反代与本机 DSH 不适用）。
    /// 映射：openai-chat → reasoning_effort；openai-responses → reasoning.effort；
    /// anthropic-messages → output_config.effort（off 为 thinking.type=disabled）。接口不支持时自动去参数重试。
    /// </summary>
    public string AiThink { get; set; } = "off";
    /// <summary>人设提示词（用户可改）；协议段由引擎自动拼接，见 Prompts.cs</summary>
    public string AiPersona { get; set; } = "";
    public bool FdSplit { get; set; } = false;
    public bool BlueReply { get; set; } = false;
    public string Whitelist { get; set; } = "";
    public string Blacklist { get; set; } = "";
    public string Hidden { get; set; } = "";
    public string Admins { get; set; } = "";
    public int ContextSize { get; set; } = 20;
    public bool GroupAtOnly { get; set; } = true;
    public bool AutoQuote { get; set; } = false;

    // ---- 媒体缓存 ----
    public bool MediaCache { get; set; } = true;
    public int CacheMaxMb { get; set; } = 200;

    // ---- 游标 ----
    public Dictionary<string, long> Cursors { get; set; } = new();

    public long CursorOf(string key) => Cursors.TryGetValue(key, out var v) ? v : 0;

    public void SetCursorOf(string key, long value)
    {
        Cursors[key] = value;
    }

    public string EnsureLocalKey()
    {
        if (string.IsNullOrWhiteSpace(LocalKey) || LocalKey.Length < 16)
        {
            LocalKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }
        return LocalKey;
    }

    // ---- 名单工具 ----
    public static IEnumerable<string> SplitList(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) yield break;
        foreach (var part in raw.Split(new[] { ',', '，', ';', '；', '\n', '\r', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.Trim();
            if (t.Length > 0) yield return t;
        }
    }

    public bool IsBlack(string convId) => MatchesId(Blacklist, convId);
    public bool IsHidden(string convId) => MatchesId(Hidden, convId);
    public bool IsWhitelisted(string convId, long toUid = 0)
    {
        var list = SplitList(Whitelist).ToList();
        if (list.Count == 0) return true;
        return list.Any(x => x == convId || (toUid > 0 && x == toUid.ToString()));
    }

    public bool IsAdmin(long uid) => SplitList(Admins).Any(x => x == uid.ToString());

    private static bool MatchesId(string raw, string convId)
    {
        if (string.IsNullOrEmpty(convId)) return false;
        return SplitList(raw).Any(x => x == convId);
    }

    public string BlackAdd(string convId)
    {
        if (string.IsNullOrWhiteSpace(convId)) return Blacklist;
        var list = SplitList(Blacklist).ToList();
        if (!list.Contains(convId)) list.Add(convId);
        Blacklist = string.Join(",", list);
        return Blacklist;
    }

    public string BlackRemove(string convId)
    {
        var list = SplitList(Blacklist).Where(x => x != convId).ToList();
        Blacklist = string.Join(",", list);
        return Blacklist;
    }

    public int HideConv(string convId)
    {
        var list = SplitList(Hidden).ToList();
        if (!list.Contains(convId)) list.Add(convId);
        Hidden = string.Join(",", list);
        return list.Count;
    }

    public int UnhideConv(string convId)
    {
        var list = SplitList(Hidden).Where(x => x != convId).ToList();
        Hidden = string.Join(",", list);
        return list.Count;
    }
}
