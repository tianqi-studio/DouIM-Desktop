using System.Text;

namespace DouIM.Core.Protocol;

/// <summary>
/// 手写 protobuf wire-format 写入器（照 Pb.java 逐行移植，不依赖 protoc）。
/// </summary>
public sealed class PbWriter
{
    private readonly MemoryStream _o = new(256);

    public PbWriter Raw(byte[] b)
    {
        if (b != null && b.Length > 0) _o.Write(b, 0, b.Length);
        return this;
    }

    public PbWriter Varint(ulong v)
    {
        while ((v & ~0x7FUL) != 0)
        {
            _o.WriteByte((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        _o.WriteByte((byte)v);
        return this;
    }

    public PbWriter Tag(int field, int wt) => Varint(((ulong)field << 3) | (uint)wt);

    /// <summary>与 Java Pb.W.vint 一致：值为 0 时不写。</summary>
    public PbWriter Vint(int field, long v)
    {
        if (v == 0) return this;
        Tag(field, Pb.WtVarint);
        return Varint((ulong)v);
    }

    public PbWriter VintForce(int field, long v)
    {
        Tag(field, Pb.WtVarint);
        return Varint((ulong)v);
    }

    public PbWriter Str(int field, string s)
    {
        if (string.IsNullOrEmpty(s)) return this;
        var b = Encoding.UTF8.GetBytes(s);
        Tag(field, Pb.WtLen);
        Varint((ulong)b.Length);
        return Raw(b);
    }

    public PbWriter Bytes(int field, byte[] b)
    {
        if (b == null) return this;
        Tag(field, Pb.WtLen);
        Varint((ulong)b.Length);
        return Raw(b);
    }

    public PbWriter Sub(int field, PbWriter inner) => Bytes(field, inner.ToByteArray());

    /// <summary>map&lt;string,string&gt; entry：entry 本身是一个子消息（1=key，2=value）。</summary>
    public PbWriter MapStr(int field, string k, string v)
    {
        var e = new PbWriter();
        e.Str(1, k);
        e.Str(2, v);
        return Sub(field, e);
    }

    public byte[] ToByteArray() => _o.ToArray();
}

/// <summary>解析出来的一个字段。</summary>
public sealed class PbField
{
    public int Field;
    public int WireType;
    public ulong V;
    public byte[] B;

    public string S() => B == null ? "" : Encoding.UTF8.GetString(B);
    public long I() => (long)V;
    public List<PbField> Msg() => Pb.Parse(B);

    public string AsMapKey()
    {
        foreach (var f in Msg()) if (f.Field == 1) return f.S();
        return "";
    }

    public string AsMapValue()
    {
        foreach (var f in Msg()) if (f.Field == 2) return f.S();
        return "";
    }
}

/// <summary>手写 protobuf 解析（照 Pb.java 移植）。</summary>
public static class Pb
{
    public const int WtVarint = 0, Wt64 = 1, WtLen = 2, Wt32 = 5;

    public static List<PbField> Parse(byte[] d)
    {
        var result = new List<PbField>();
        if (d == null) return result;
        int p = 0, n = d.Length;
        while (p < n)
        {
            ulong tv = 0; int shift = 0;
            while (p < n)
            {
                int b = d[p++] & 0xFF;
                tv |= ((ulong)(b & 0x7F)) << shift;
                shift += 7;
                if (shift > 63) break;
                if ((b & 0x80) == 0) break;
            }
            var f = new PbField { Field = (int)(tv >> 3), WireType = (int)(tv & 7) };
            if (f.WireType == WtVarint)
            {
                ulong v = 0; int s2 = 0;
                while (p < n)
                {
                    int b = d[p++] & 0xFF;
                    v |= ((ulong)(b & 0x7F)) << s2;
                    s2 += 7;
                    if (s2 > 63) break;
                    if ((b & 0x80) == 0) break;
                }
                f.V = v;
            }
            else if (f.WireType == WtLen)
            {
                ulong len = 0; int s3 = 0;
                while (p < n)
                {
                    int b = d[p++] & 0xFF;
                    len |= ((ulong)(b & 0x7F)) << s3;
                    s3 += 7;
                    if (s3 > 63) break;
                    if ((b & 0x80) == 0) break;
                }
                int L = (int)Math.Min(len, (ulong)Math.Max(0, n - p));
                var buf = new byte[L];
                if (L > 0) Array.Copy(d, p, buf, 0, L);
                p += L;
                f.B = buf;
            }
            else if (f.WireType == Wt64)
            {
                p += 8;
            }
            else if (f.WireType == Wt32)
            {
                p += 4;
            }
            else
            {
                break; // 未知 wiretype，停止（与 Java 一致）
            }
            result.Add(f);
        }
        return result;
    }

    public static PbField First(List<PbField> fs, int field)
    {
        if (fs == null) return null;
        foreach (var f in fs) if (f.Field == field) return f;
        return null;
    }

    public static string Str(List<PbField> fs, int field)
    {
        var f = First(fs, field);
        return f == null ? "" : f.S();
    }

    public static long Num(List<PbField> fs, int field)
    {
        var f = First(fs, field);
        return f == null ? 0 : f.I();
    }

    public static List<PbField> All(List<PbField> fs, int field)
    {
        var result = new List<PbField>();
        if (fs == null) return result;
        foreach (var f in fs) if (f.Field == field) result.Add(f);
        return result;
    }

    public static List<PbField> MsgOf(PbField f) => f == null ? new List<PbField>() : f.Msg();
}
