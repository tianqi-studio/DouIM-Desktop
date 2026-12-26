using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DouIM.Core.Cards;
using DouIM.Core.Storage;

namespace DouIM.Core.Media;

/// <summary>
/// 图片缓存：把「消息卡片 → 可显示的本地文件」。
/// 解密链：origin(HEIC) → large(WebP) → thumb(WebP)；WPF 不能直接解 HEIC，所以 HEIC 只作最后兜底。
/// 缓存目录：%APPDATA%\DouIMDesktop\cache\，key = sha1(url + "|" + skey) 前 24 位 hex。
/// </summary>
public static class MediaCache
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private static readonly string[] Exts = { ".webp", ".jpg", ".png", ".gif", ".heic", ".avif", ".img" };

    public static event Action Changed;
    public static string Dir => Archive.CacheDir;

    public static string KeyOf(string url, string skey)
    {
        var s = (url ?? "") + "|" + (skey ?? "");
        var h = SHA1.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(h).ToLowerInvariant()[..24];
    }

    private static string FindExisting(string key)
    {
        foreach (var ext in Exts)
        {
            var p = Path.Combine(Dir, key + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static async Task<string> SaveAsync(string key, byte[] bytes, string fmt)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, key + ImgDec.ExtOf(fmt));
            if (!File.Exists(path))
            {
                var tmp = path + ".tmp";
                await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
                File.Move(tmp, path, true);
                Changed?.Invoke();
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>解析一条消息卡片对应的可显示图片文件（自动处理 AES-GCM 解密、data URL、尺寸链）。</summary>
    public static async Task<string> ResolveAsync(MsgCard card, CancellationToken ct = default)
    {
        if (card == null) return null;
        try
        {
            if (!string.IsNullOrEmpty(card.Img) && card.Img.StartsWith("data:image"))
                return await ResolveDataUrlAsync(card.Img, ct).ConfigureAwait(false);

            // 1) 加密原图链
            if (card.CanDecrypt())
            {
                string heicFallback = null;
                foreach (var u in card.EncryptedChain())
                {
                    var key = KeyOf(u, card.Skey);
                    var existing = FindExisting(key);
                    if (existing != null)
                    {
                        if (existing.EndsWith(".heic") || existing.EndsWith(".avif")) { heicFallback ??= existing; continue; }
                        return existing;
                    }
                    var gate = Gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        existing = FindExisting(key);
                        if (existing != null)
                        {
                            if (existing.EndsWith(".heic") || existing.EndsWith(".avif")) { heicFallback ??= existing; continue; }
                            return existing;
                        }
                        var raw = await ImgDec.FetchAsync(u, ct).ConfigureAwait(false);
                        if (raw == null || raw.Length == 0) continue;
                        var plain = ImgDec.Decrypt(raw, card.Skey);
                        if (plain == null || plain.Length == 0) continue;
                        var fmt = ImgDec.Sniff(plain);
                        var saved = await SaveAsync(key, plain, fmt).ConfigureAwait(false);
                        if (saved == null) continue;
                        if (fmt == ImgDec.FmtHeic || fmt == "avif") { heicFallback ??= saved; continue; }
                        return saved;
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                if (heicFallback != null) return heicFallback;
            }

            // 2) 普通 CDN 直链
            if (!string.IsNullOrEmpty(card.Img) && card.Img.StartsWith("http"))
            {
                var key = KeyOf(card.Img, "");
                var existing = FindExisting(key);
                if (existing != null) return existing;
                var gate = Gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    existing = FindExisting(key);
                    if (existing != null) return existing;
                    var raw = await ImgDec.FetchAsync(card.Img, ct).ConfigureAwait(false);
                    if (raw == null || raw.Length == 0) return null;
                    return await SaveAsync(key, raw, ImgDec.Sniff(raw)).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogStore.Add("MediaCache", "resolve failed: " + ex.Message);
        }
        return null;
    }

    public static async Task<string> ResolveDataUrlAsync(string dataUrl, CancellationToken ct = default)
    {
        var bytes = TryDecodeDataUrl(dataUrl);
        if (bytes == null || bytes.Length == 0) return null;
        var key = ImgDec.HashOf(bytes)[..24];
        var existing = FindExisting(key);
        if (existing != null) return existing;
        return await SaveAsync(key, bytes, ImgDec.Sniff(bytes)).ConfigureAwait(false);
    }

    public static byte[] TryDecodeDataUrl(string dataUrl)
    {
        if (string.IsNullOrEmpty(dataUrl)) return null;
        int comma = dataUrl.IndexOf(',');
        if (comma < 0) return null;
        var meta = dataUrl[..comma];
        if (!meta.StartsWith("data:image", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var b64 = dataUrl[(comma + 1)..].Trim();
            return Convert.FromBase64String(b64);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把普通 http 图片下载到缓存（头像等）。</summary>
    public static async Task<string> ResolvePlainAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return null;
        var key = KeyOf(url, "");
        var existing = FindExisting(key);
        if (existing != null) return existing;
        var raw = await ImgDec.FetchAsync(url, ct).ConfigureAwait(false);
        if (raw == null || raw.Length == 0) return null;
        return await SaveAsync(key, raw, ImgDec.Sniff(raw)).ConfigureAwait(false);
    }

    public static (int Files, long Bytes) Stats()
    {
        long total = 0; int files = 0;
        try
        {
            if (Directory.Exists(Dir))
            {
                foreach (var f in Directory.GetFiles(Dir))
                {
                    try { total += new FileInfo(f).Length; files++; } catch { }
                }
            }
        }
        catch { }
        return (files, total);
    }

    public static void Clear()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir)) { try { File.Delete(f); } catch { } }
        }
        catch { }
        Changed?.Invoke();
    }

    /// <summary>超过上限时按最后访问时间删最老的缓存（默认 200MB）。</summary>
    public static void Trim(int maxMb)
    {
        try
        {
            if (maxMb < 20) maxMb = 20;
            long limit = (long)maxMb * 1024 * 1024;
            var files = new DirectoryInfo(Dir).GetFiles().OrderBy(f => f.LastAccessTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= limit) break;
                total -= f.Length;
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }
}
