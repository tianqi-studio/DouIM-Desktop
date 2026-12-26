namespace DouIM.Core.Auth;

/// <summary>Cookie 串解析与登录态判断。sessionid 是 HttpOnly，WebView2 通过 CookieManager 读取。</summary>
public static class CookieStore
{
    public static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var t = raw.Trim();
        if (t.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) t = t.Substring(7).Trim();
        t = t.Replace("\r", " ").Replace("\n", " ").Trim();
        while (t.EndsWith(";")) t = t[..^1].TrimEnd();
        return t;
    }

    public static Dictionary<string, string> Parse(string raw)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var t = Normalize(raw);
        if (t.Length == 0) return map;
        foreach (var part in t.Split(';'))
        {
            var kv = part.Trim();
            if (kv.Length == 0) continue;
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            var k = kv[..eq].Trim();
            var v = kv[(eq + 1)..].Trim();
            if (k.Length == 0) continue;
            map[k] = v;
        }
        return map;
    }

    public static string Get(string cookie, string name)
    {
        var map = Parse(cookie);
        return map.TryGetValue(name, out var v) ? v : "";
    }

    public static string SessionId(string cookie) => Get(cookie, "sessionid");

    public static bool HasSession(string cookie)
    {
        var sid = SessionId(cookie);
        return sid.Length >= 16 && sid.All(c => char.IsLetterOrDigit(c) || c == '%' || c == '-' || c == '_');
    }

    /// <summary>把 cookie 字典拼回请求头（用于 WebView2 场景按域名过滤）。</summary>
    public static string Join(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var kv in pairs)
        {
            if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(kv.Key).Append('=').Append(kv.Value);
        }
        return sb.ToString();
    }
}
