namespace DouIM.Core.Profile;

/// <summary>
/// 用 uid（+ short_id）反推账号注册时间（UidEra.java 移植）。
///   1) 19 位 uid：regSec = uid >> 32（精确到秒，2024-08-29 后启用）；
///   2) 号段表：只能给年代区间（±3 年）；
///   3) short_id 桶：给注册年份上界。
/// 别人的精确注册时间拿不到，只能估；服务端 register_time 只在本人 cookie 下可信。
/// </summary>
public static class UidEra
{
    public sealed class Info
    {
        public bool Exact { get; set; }
        public long RegSec { get; set; }
        public int LoYear { get; set; }
        public int HiYear { get; set; }
        public string Note { get; set; } = "";

        public string Text()
        {
            if (Exact && RegSec > 0)
            {
                var d = FmtDay(RegSec);
                return d.Length >= 10 ? d : RegSec.ToString();
            }
            if (LoYear <= 0) return "（推算不出）";
            if (HiYear <= 0 || HiYear <= LoYear) return LoYear + " 年前后注册";
            return LoYear + "~" + HiYear + " 年注册";
        }
    }

    private static readonly (int Digits, long Lo, long Hi, int Y1, int Y2)[] Bands =
    {
        (10, 3045890661L, 9999999999L, 2017, 2020),
        (11, 11974680533L, 99716559273L, 2016, 2019),
        (12, 100036960611L, 111288602429L, 2018, 2019),
        (14, 21617530639355L, 97231888722780L, 2019, 2021),
        (15, 108196356437687L, 997966431655021L, 2019, 2021),
        (16, 1012019528207101L, 4498821058143928L, 2019, 2022),
    };

    private static readonly long[] ShortEdge = { 10_000_000L, 100_000_000L, 1_000_000_000L, 10_000_000_000L, 100_000_000_000L };
    private static readonly int[] ShortYear = { 2022, 2018, 2018, 2019, 2021 };

    private const long SecLo = 1580000000L; // 2020-05
    private const long SecHi = 1900000000L; // 2030-03

    public static Info Of(long uid, long shortId = 0)
    {
        var o = new Info();
        if (uid <= 0) return o;
        int digits = uid.ToString().Length;

        // 尺子 1：19 位，秒级精确
        if (digits == 19)
        {
            long reg = uid >> 32;
            if (reg > SecLo && reg < SecHi)
            {
                o.Exact = true;
                o.RegSec = reg;
                o.Note = "19 位 uid 自带时间戳，误差 0";
                return o;
            }
            o.LoYear = 2024;
            o.Note = "19 位但时间戳解出来不合理，按号段估";
            return o;
        }

        // 尺子 2：号段
        foreach (var b in Bands)
        {
            if (uid >= b.Lo && uid <= b.Hi)
            {
                o.LoYear = b.Y1;
                o.HiYear = b.Y2;
                o.Note = "按 " + b.Digits + " 位号段估，误差 ±3 年";
                break;
            }
        }
        if (o.LoYear == 0)
        {
            if (digits <= 10) { o.LoYear = 2016; o.HiYear = 2020; o.Note = "位数极小，样本少，只能粗判"; }
            else if (digits == 13) { o.LoYear = 2013; o.HiYear = 2016; o.Note = "13 位号段样本为空，纯按位数递推"; }
            else if (digits == 17 || digits == 18) { o.LoYear = 2022; o.HiYear = 2024; o.Note = "17/18 位不在实测号段内，按前后递推"; }
            else if (digits >= 19) { o.LoYear = 2024; o.Note = "超出实测号段"; }
            else { o.Note = digits + " 位，不在已知号段"; return o; }
        }

        // 尺子 3：short_id 交叉验证（只收右端）
        if (shortId > 0 && o.HiYear > 0)
        {
            int boundYear = 0;
            for (int i = 0; i < ShortEdge.Length; i++)
            {
                if (shortId < ShortEdge[i]) { boundYear = ShortYear[i]; break; }
            }
            if (boundYear > 0 && boundYear >= o.LoYear && boundYear < o.HiYear)
            {
                o.HiYear = boundYear;
                o.Note = o.Note + "；short_id 交叉验证收到 " + boundYear;
            }
        }
        return o;
    }

    public static Info Best(long uid, long shortId, long serverRegSec)
    {
        if (serverRegSec > 0)
        {
            return new Info { Exact = true, RegSec = serverRegSec, Note = "服务端返回" };
        }
        return Of(uid, shortId);
    }

    /// <summary>秒级时间戳（也兼容毫秒）→ "yyyy-MM-dd HH:mm"（本地时区）。</summary>
    public static string FmtDay(long t)
    {
        if (t <= 0) return "";
        try
        {
            long sec = t > 100000000000L ? t / 1000 : t;
            if (sec < 1000000000L) return "";
            var dt = DateTimeOffset.FromUnixTimeSeconds(sec).ToLocalTime();
            return dt.ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            return "";
        }
    }

    public static string FmtTime(long secOrMs)
    {
        if (secOrMs <= 0) return "";
        try
        {
            long sec = secOrMs > 100000000000L ? secOrMs / 1000 : secOrMs;
            var dt = DateTimeOffset.FromUnixTimeSeconds(sec).ToLocalTime();
            var now = DateTimeOffset.Now;
            if (dt.Date == now.Date) return dt.ToString("HH:mm");
            if (dt.Year == now.Year) return dt.ToString("MM-dd HH:mm");
            return dt.ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            return "";
        }
    }
}
