using System.Security.Cryptography;

namespace DouIM.Core.Media;

/// <summary>
/// 抖音私信图片解密（ImgDec.java 的 C# 移植）。
/// 算法：AES-256-GCM，key = hex(skey)（64 位 hex = 32 字节），IV = 密文前 12 字节，tag = 末尾 16 字节。
/// skey 不是 hex（或为空）→ 原样返回；GCM 标签校验失败 → 返回 null。
/// 四个尺寸（origin/large/medium/thumb）各自独立加密；origin 解密后是 HEIC，其余是 WebP。
/// </summary>
public static class ImgDec
{
    private const int IvLen = 12;
    private const int TagLen = 16;
    private const long MaxBytes = 24L * 1024 * 1024;

    public const string FmtHeic = "heic";
    public const string FmtWebp = "webp";
    public const string FmtJpeg = "jpg";
    public const string FmtPng = "png";

    public static bool IsHex(string s)
    {
        if (string.IsNullOrEmpty(s) || (s.Length & 1) != 0) return false;
        foreach (var ch in s)
        {
            bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    public static byte[] FromHex(string s)
    {
        var n = s.Length / 2;
        var result = new byte[n];
        for (int i = 0; i < n; i++) result[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
        return result;
    }

    public static byte[] ToHex(byte[] b)
    {
        var sb = new System.Text.StringBuilder(b.Length * 2);
        foreach (var x in b) sb.Append(x.ToString("x2"));
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>
    /// 解密一段密文。非 hex skey / 长度不足 → 原样返回；标签校验失败 → null。
    /// </summary>
    public static byte[] Decrypt(byte[] cipher, string skey)
    {
        if (cipher == null || cipher.Length == 0) return cipher;
        if (!IsHex(skey)) return cipher;
        var key = FromHex(skey);
        if (key.Length != 32) return cipher;
        if (cipher.Length < IvLen + TagLen) return cipher;
        try
        {
            var iv = new byte[IvLen];
            Array.Copy(cipher, 0, iv, 0, IvLen);
            int ctLen = cipher.Length - IvLen - TagLen;
            var ct = new byte[ctLen];
            var tag = new byte[TagLen];
            Array.Copy(cipher, IvLen, ct, 0, ctLen);
            Array.Copy(cipher, IvLen + ctLen, tag, 0, TagLen);
            var plain = new byte[ctLen];
            using var aes = new AesGcm(key, TagLen);
            aes.Decrypt(iv, ct, tag, plain);
            return plain;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载密文 / 图片字节（CDN 裸链，不需要 cookie，但 UA 必须是桌面 Chrome）。</summary>
    public static async Task<byte[]> FetchAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return null;
        try
        {
            var (code, data) = await Net.GetBytesAsync(url, Net.UaDesktop, "https://www.douyin.com/", null, 25, ct).ConfigureAwait(false);
            if (code != 200 || data == null || data.Length == 0) return null;
            if (data.Length > MaxBytes) return null;
            return data;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]> PullAsync(string url, string skey, CancellationToken ct = default)
    {
        var raw = await FetchAsync(url, ct).ConfigureAwait(false);
        if (raw == null || raw.Length == 0) return null;
        var plain = Decrypt(raw, skey);
        return plain == null || plain.Length == 0 ? null : plain;
    }

    /// <summary>按文件头认真实格式（解密后才知道是不是 HEIC）。</summary>
    public static string Sniff(byte[] b)
    {
        if (b == null || b.Length < 12) return "";
        if ((b[0] & 0xff) == 0xff && (b[1] & 0xff) == 0xd8) return FmtJpeg;
        if ((b[0] & 0xff) == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return FmtPng;
        if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return "gif";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
            return FmtWebp;
        if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(b, 8, 4);
            if (brand is "heic" or "heix" or "hevc" or "heim" or "heis" or "mif1" or "msf1") return FmtHeic;
            if (brand is "avif" or "avis") return "avif";
        }
        return "";
    }

    public static string ExtOf(string fmt)
    {
        if (string.IsNullOrEmpty(fmt)) return ".img";
        return fmt == FmtJpeg ? ".jpg" : "." + fmt;
    }

    public static string HashOf(byte[] b)
    {
        var d = SHA1.HashData(b ?? Array.Empty<byte>());
        return Convert.ToHexString(d).ToLowerInvariant();
    }
}
