using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DouIM.Core.Media;

public sealed class UploadResult
{
    public bool Ok { get; set; }
    public string Uri { get; set; } = "";
    public string Skey { get; set; } = "";
    public string Md5 { get; set; } = "";
    public string Vid { get; set; } = "";
    public long Size { get; set; }
    public string Error { get; set; } = "";
}

/// <summary>
/// 媒体上传（Uploader.java 移植）：
///   ① GET upload/config/v2 → STS 凭证（public_image_config）
///   ② GET vod.bytedanceapi.com?Action=ApplyUploadInner（AWS V4 签名）
///   ③ POST https://UploadHost/upload/v1/StoreUri（Content-CRC32 必须 8 位小写 hex）
///   ④ POST vod.bytedanceapi.com?Action=CommitUploadInner（EncryptionMode/Key 必须放 query）
/// 文件也走 FileType=image + public_image_config 的 space（object 通道拿不到 skey）。
/// </summary>
public static class Uploader
{
    private const string Vod = "vod.bytedanceapi.com";
    private const string CfgUrl = "https://www.douyin.com/aweme/v1/web/im/upload/config/v2/?device_platform=webapp&aid=6383";
    private const string Svc = "vod";
    private const string Region = "cn-north-1";

    public sealed class Sts
    {
        public string AccessKeyId { get; set; } = "";
        public string SecretAccessKey { get; set; } = "";
        public string SessionToken { get; set; } = "";
        public string SpaceName { get; set; } = "zhenzhen";
        public long ExpireAt { get; set; }
    }

    private sealed class ApplyInfo
    {
        public string StoreUri = "", Auth = "", SessionKey = "", Host = "", EncKey = "", Vid = "";
    }

    private static readonly object StsGate = new();
    private static Sts _cached;
    private static string _cachedFor = "";

    // ------------------------------------------------------------ STS

    public static async Task<Sts> CredsAsync(string cookie, string uid = "", CancellationToken ct = default)
    {
        lock (StsGate)
        {
            if (_cached != null && (uid ?? "") == _cachedFor &&
                (_cached.ExpireAt == 0 || _cached.ExpireAt * 1000L > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
                return _cached;
        }
        var (code, body) = await Net.GetStringAsync(CfgUrl, Net.UaDesktop, "https://www.douyin.com/", cookie, 25, ct).ConfigureAwait(false);
        if (code != 200) throw new Exception("upload config HTTP " + code);
        using var doc = JsonDocument.Parse(body);
        var seg = FindProp(doc.RootElement, "public_image_config");
        if (seg == null) throw new Exception("没拿到 public_image_config（cookie 可能失效）");
        var s = new Sts
        {
            AccessKeyId = Str(seg.Value, "access_key_id"),
            SecretAccessKey = Str(seg.Value, "secret_access_key"),
            SessionToken = Str(seg.Value, "session_token"),
            SpaceName = Str(seg.Value, "space_name"),
        };
        long.TryParse(Str(seg.Value, "expire_at"), out var exp);
        s.ExpireAt = exp;
        if (string.IsNullOrEmpty(s.SpaceName)) s.SpaceName = "zhenzhen";
        if (string.IsNullOrEmpty(s.AccessKeyId) || string.IsNullOrEmpty(s.SessionToken))
            throw new Exception("凭证字段不全（可能 cookie 失效）");
        lock (StsGate)
        {
            _cached = s;
            _cachedFor = uid ?? "";
        }
        return s;
    }

    // ------------------------------------------------------------ 主流程

    public static Task<UploadResult> ImageAsync(string cookie, byte[] data, string fileName, string uid = "", CancellationToken ct = default)
        => RunAsync(cookie, data, "image", IsGif(fileName) ? "gif" : "image", uid, ct);

    /// <summary>文件也走 FileType=image + image 的 funcs（object 通道拿不到 skey）。</summary>
    public static Task<UploadResult> FileAsync(string cookie, byte[] data, string fileName, string uid = "", CancellationToken ct = default)
        => RunAsync(cookie, data, "image", "image", uid, ct);

    public static Task<UploadResult> VideoAsync(string cookie, byte[] data, string fileName, string uid = "", CancellationToken ct = default)
        => RunAsync(cookie, data, "video", "video", uid, ct);

    private static async Task<UploadResult> RunAsync(string cookie, byte[] data, string fileType, string funcKey, string uid, CancellationToken ct)
    {
        var u = new UploadResult { Size = data?.Length ?? 0 };
        try
        {
            if (data == null || data.Length == 0) { u.Error = "空文件"; return u; }
            var sts = await CredsAsync(cookie, uid, ct).ConfigureAwait(false);
            var a = await ApplyAsync(sts, fileType, data.Length, ct).ConfigureAwait(false);
            if (a == null) { u.Error = "ApplyUploadInner 失败"; return u; }
            if (!await PutAsync(a, data, ct).ConfigureAwait(false)) { u.Error = "上传本体失败（可能是 CRC32 不匹配）"; return u; }
            var cm = await CommitAsync(sts, a, Funcs(funcKey), ct).ConfigureAwait(false);
            if (cm == null) { u.Error = "CommitUploadInner 失败"; return u; }
            u.Uri = cm.Value.Uri;
            u.Skey = cm.Value.Skey;
            u.Md5 = cm.Value.Md5;
            u.Vid = a.Vid;
            u.Ok = !string.IsNullOrEmpty(u.Uri) && !string.IsNullOrEmpty(u.Skey);
            if (!u.Ok) u.Error = "commit 没返回 Uri/SecretKey";
            return u;
        }
        catch (Exception ex)
        {
            u.Error = ex.Message;
            return u;
        }
    }

    private static async Task<ApplyInfo> ApplyAsync(Sts sts, string fileType, long size, CancellationToken ct)
    {
        var p = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = "ApplyUploadInner",
            ["Version"] = "2020-11-19",
            ["SpaceName"] = sts.SpaceName,
            ["FileType"] = fileType,
            ["IsInner"] = "1",
            ["NeedFallback"] = "true",
            ["FileSize"] = size.ToString(CultureInfo.InvariantCulture),
            ["OpenGcmEnc"] = "true",
        };
        var body = await VodGetAsync(sts, p, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        JsonElement root;
        try { using var doc = JsonDocument.Parse(body); root = doc.RootElement.Clone(); }
        catch { return null; }

        JsonElement src;
        var uploadAddress = FindProp(root, "UploadAddress");
        var inner = FindProp(root, "InnerUploadAddress");
        if (uploadAddress.HasValue)
        {
            src = uploadAddress.Value;
        }
        else if (inner.HasValue)
        {
            var nodes = FindProp(inner.Value, "UploadNodes");
            if (nodes == null || nodes.Value.ValueKind != JsonValueKind.Array || nodes.Value.GetArrayLength() == 0) return null;
            src = nodes.Value[0];
        }
        else return null;

        var a = new ApplyInfo();
        var storeInfos = FindProp(src, "StoreInfos");
        if (storeInfos.HasValue && storeInfos.Value.ValueKind == JsonValueKind.Array && storeInfos.Value.GetArrayLength() > 0)
        {
            var si = storeInfos.Value[0];
            a.StoreUri = Str(si, "StoreUri");
            a.Auth = Str(si, "Auth");
        }
        var hosts = FindProp(src, "UploadHosts");
        if (hosts.HasValue && hosts.Value.ValueKind == JsonValueKind.Array && hosts.Value.GetArrayLength() > 0)
            a.Host = hosts.Value[0].GetString() ?? "";
        if (string.IsNullOrEmpty(a.Host)) a.Host = Str(src, "UploadHost");
        a.SessionKey = Str(src, "SessionKey");
        if (string.IsNullOrEmpty(a.SessionKey) && inner.HasValue) a.SessionKey = Str(inner.Value, "SessionKey");
        a.Vid = Str(src, "Vid");
        var adv = FindProp(root, "AdvanceOption");
        if (adv.HasValue) a.EncKey = Str(adv.Value, "EncryptionKey");
        if (string.IsNullOrEmpty(a.StoreUri) || string.IsNullOrEmpty(a.Host)) return null;
        return a;
    }

    private static async Task<bool> PutAsync(ApplyInfo a, byte[] data, CancellationToken ct)
    {
        try
        {
            var url = "https://" + a.Host + "/upload/v1/" + a.StoreUri;
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            var content = new ByteArrayContent(data);
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
            req.Content = content;
            req.Headers.TryAddWithoutValidation("Authorization", a.Auth);
            req.Headers.TryAddWithoutValidation("Content-CRC32", Crc32Hex(data));
            if (!string.IsNullOrEmpty(a.EncKey))
            {
                req.Headers.TryAddWithoutValidation("X-Upload-Server-Gcm-Encryption-Mode", "aes-256-gcm");
                req.Headers.TryAddWithoutValidation("X-Upload-Server-Gcm-Encryption-Key", a.EncKey);
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(180));
            using var resp = await Net.Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return (int)resp.StatusCode == 200 && text.Contains("2000");
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(string Uri, string Skey, string Md5)?> CommitAsync(Sts sts, ApplyInfo a, string funcsJson, CancellationToken ct)
    {
        var p = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = "CommitUploadInner",
            ["Version"] = "2020-11-19",
            ["SpaceName"] = sts.SpaceName,
        };
        if (!string.IsNullOrEmpty(a.EncKey))
        {
            p["EncryptionMode"] = "3";
            p["EncryptionKey"] = a.EncKey;
        }
        var payload = "{\"SessionKey\":" + JsonQuote(a.SessionKey) + ",\"Functions\":" + funcsJson + "}";
        var body = await VodPostAsync(sts, p, payload, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var enc = FindProp(doc.RootElement, "Encryption");
            if (enc == null) return null;
            var uri = Str(enc.Value, "Uri");
            if (string.IsNullOrEmpty(uri)) return null;
            return (uri, Str(enc.Value, "SecretKey"), Str(enc.Value, "SourceMd5"));
        }
        catch
        {
            return null;
        }
    }

    private static string Funcs(string key)
    {
        if (key == "gif")
        {
            return "[{\"Name\":\"Encryption\",\"Input\":{\"Config\":{\"copies\":\"cipher_v2\"},"
                   + "\"PolicyParams\":{\"policy-set\":\"still\",\"still-width\":\"480\",\"still-height\":\"480\"}}}]";
        }
        if (key == "video")
        {
            return "[{\"Name\":\"Encryption\",\"Input\":{\"Config\":"
                   + "{\"copies\":\"cipher_v2\",\"aes_chunk_size\":\"524288\"},"
                   + "\"PolicyParams\":{\"policy-set\":\"medium\"}}}]";
        }
        return "[{\"Name\":\"Encryption\",\"Input\":{\"Config\":{\"copies\":\"cipher_v2\"},"
               + "\"PolicyParams\":{\"policy-set\":\"check,thumb,medium,large\"}}}]";
    }

    // ------------------------------------------------------------ AWS V4

    private static string[] Sign(string host, string method, string path, IDictionary<string, string> parameters, Sts sts, byte[] body)
    {
        var now = DateTime.UtcNow;
        var amz = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var ds = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Sha256Hex(body ?? Array.Empty<byte>());

        var h = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-amz-date"] = amz,
            ["x-amz-security-token"] = sts.SessionToken,
        };

        var cq = new StringBuilder();
        var keys = parameters.Keys.ToList();
        keys.Sort(StringComparer.Ordinal);
        foreach (var k in keys)
        {
            if (cq.Length > 0) cq.Append('&');
            cq.Append(Rfc3986(k)).Append('=').Append(Rfc3986(parameters[k]));
        }

        var ch = new StringBuilder();
        var sh = new StringBuilder();
        foreach (var kv in h)
        {
            ch.Append(kv.Key).Append(':').Append(kv.Value.Trim()).Append('\n');
            if (sh.Length > 0) sh.Append(';');
            sh.Append(kv.Key);
        }

        var creq = method + "\n" + path + "\n" + cq + "\n" + ch + "\n" + sh + "\n" + payloadHash;
        var scope = ds + "/" + Region + "/" + Svc + "/aws4_request";
        var stsStr = "AWS4-HMAC-SHA256\n" + amz + "\n" + scope + "\n" + Sha256Hex(Encoding.UTF8.GetBytes(creq));

        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + sts.SecretAccessKey), ds);
        kDate = Hmac(kDate, Region);
        kDate = Hmac(kDate, Svc);
        kDate = Hmac(kDate, "aws4_request");
        var sig = Hex(Hmac(kDate, stsStr));
        var auth = "AWS4-HMAC-SHA256 Credential=" + sts.AccessKeyId + "/" + scope + ", SignedHeaders=" + sh + ", Signature=" + sig;
        return new[] { auth, amz, sts.SessionToken };
    }

    private static string QueryOf(IDictionary<string, string> p)
    {
        var sb = new StringBuilder();
        var keys = p.Keys.ToList();
        keys.Sort(StringComparer.Ordinal);
        foreach (var k in keys)
        {
            if (sb.Length > 0) sb.Append('&');
            sb.Append(Rfc3986(k)).Append('=').Append(Rfc3986(p[k]));
        }
        return sb.ToString();
    }

    private static async Task<string> VodGetAsync(Sts sts, IDictionary<string, string> p, CancellationToken ct)
    {
        var sa = Sign(Vod, "GET", "/", p, sts, Array.Empty<byte>());
        var url = "https://" + Vod + "/?" + QueryOf(p);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", sa[0]);
        req.Headers.TryAddWithoutValidation("x-amz-date", sa[1]);
        req.Headers.TryAddWithoutValidation("x-amz-security-token", sa[2]);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await Net.Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    private static async Task<string> VodPostAsync(Sts sts, IDictionary<string, string> p, string payload, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(payload);
        var sa = Sign(Vod, "POST", "/", p, sts, body);
        var url = "https://" + Vod + "/?" + QueryOf(p);
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        req.Content = content;
        req.Headers.TryAddWithoutValidation("Authorization", sa[0]);
        req.Headers.TryAddWithoutValidation("x-amz-date", sa[1]);
        req.Headers.TryAddWithoutValidation("x-amz-security-token", sa[2]);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        using var resp = await Net.Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ 工具

    private static bool IsGif(string name) => name != null && name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

    public static string Crc32Hex(byte[] b)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var x in b)
        {
            crc = CrcTable[(crc ^ x) & 0xFF] ^ (crc >> 8);
        }
        crc ^= 0xFFFFFFFF;
        return crc.ToString("x8");
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static string Sha256Hex(byte[] b) => Hex(SHA256.HashData(b ?? Array.Empty<byte>()));

    public static byte[] Hmac(byte[] key, string msg) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(msg));

    public static string Hex(byte[] b)
    {
        var sb = new StringBuilder(b.Length * 2);
        foreach (var x in b) sb.Append(x.ToString("x2"));
        return sb.ToString();
    }

    public static string Md5Hex(byte[] b) => Hex(MD5.HashData(b ?? Array.Empty<byte>()));

    public static string Rfc3986(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var bytes = Encoding.UTF8.GetBytes(s);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            bool unreserved = (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9')
                              || b == '-' || b == '_' || b == '.' || b == '~';
            if (unreserved) sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    private static string JsonQuote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s ?? "")
        {
            if (c == '"') sb.Append("\\\"");
            else if (c == '\\') sb.Append("\\\\");
            else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string Str(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var p in obj.EnumerateObject())
        {
            if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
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
                if (p.Name.Equals(name, StringComparison.Ordinal)) return p.Value;
                var r = FindProp(p.Value, name);
                if (r.HasValue) return r;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                var r = FindProp(item, name);
                if (r.HasValue) return r;
            }
        }
        return null;
    }
}
