using System.Security.Cryptography;
using System.Text;

namespace DouIM.Core.Protocol;

/// <summary>
/// 抖音网页端读接口签名（douyin-web-reverse 式 1）：
///   tail = q + "&amp;uifid=" + UIFID + "&amp;timestamp=" + ts
///   sig  = hex(md5(UIFID + "_" + ts + "_" + C + "_" + tail))
/// 只用于 www.douyin.com/aweme/v1/web/* 读接口；搜索接口不能带（会回 2483）。
/// 原版 Java 读接口不签名也能通，本类作为「被拒时的补签」备用。
/// </summary>
public static class WebSign
{
    private const string C = "A96D855A08C0A9707F8BEF0D9A527E4E";

    public static (string Tail, string Sig) Sign(string query, string uifid, long unixSeconds)
    {
        var tail = query + "&uifid=" + uifid + "&timestamp=" + unixSeconds;
        var raw = uifid + "_" + unixSeconds + "_" + C + "_" + tail;
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(raw));
        return (tail, Convert.ToHexString(hash).ToLowerInvariant());
    }

    /// <summary>把已带查询串的 URL 补上 uifid / timestamp / x-secsdk-web-signature。</summary>
    public static string SignUrl(string urlWithoutQueryTail, string query, string uifid)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (tail, sig) = Sign(query, uifid, ts);
        return urlWithoutQueryTail + "?" + tail + "&x-secsdk-web-signature=" + sig;
    }
}
