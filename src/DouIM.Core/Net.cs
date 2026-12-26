using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace DouIM.Core;

/// <summary>共享 HttpClient（不使用 CookieContainer，自己拼 Cookie 头）。</summary>
public static class Net
{
    public const string UaDesktop =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    /// <summary>aweme.snssdk.com / profile 接口必须用 Android App UA，否则 403。</summary>
    public const string UaAndroid =
        "com.ss.android.ugc.aweme/300904 (Linux; U; Android 14; zh_CN; Pixel 7; Build/UQ1A.240105.004; Cronet/TTNetVersion:1c8c5c4b 2024-01-01)";

    public static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(12),
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public static async Task<(int Code, byte[] Data)> GetBytesAsync(string url, string ua = null,
        string referer = "https://www.douyin.com/", string cookie = null, int timeoutSec = 30,
        CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(ua)) req.Headers.TryAddWithoutValidation("User-Agent", ua);
        if (!string.IsNullOrEmpty(referer)) req.Headers.TryAddWithoutValidation("Referer", referer);
        if (!string.IsNullOrEmpty(cookie)) req.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        var data = await resp.Content.ReadAsByteArrayAsync(cts.Token);
        return ((int)resp.StatusCode, data);
    }

    public static async Task<(int Code, string Body)> GetStringAsync(string url, string ua = null,
        string referer = "https://www.douyin.com/", string cookie = null, int timeoutSec = 30,
        CancellationToken ct = default)
    {
        var (code, data) = await GetBytesAsync(url, ua, referer, cookie, timeoutSec, ct);
        return (code, Encoding.UTF8.GetString(data ?? Array.Empty<byte>()));
    }

    public static async Task<(int Code, string Body)> PostJsonAsync(string url, string json,
        IDictionary<string, string> headers = null, int timeoutSec = 60, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        var content = new StringContent(json ?? "", Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        req.Content = content;
        if (headers != null)
        {
            foreach (var kv in headers)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                if (kv.Key.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                    content.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
        }
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        var text = await resp.Content.ReadAsStringAsync(cts.Token);
        return ((int)resp.StatusCode, text);
    }
}
