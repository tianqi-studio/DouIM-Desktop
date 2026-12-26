using System.Text;

namespace DouIM.Core;

/// <summary>
/// 进程内日志环形缓冲 + 按天落盘（logs/douim-yyyyMMdd.log）。
/// 绝不写入 cookie / token / 完整请求体（与原版隐私约定一致）。
/// </summary>
public static class LogStore
{
    private static readonly object Gate = new();
    private static readonly List<string> Lines = new();
    private const int MaxLines = 6000;
    private static string _logDir = "";

    public static event Action<string> OnLine;

    public static void SetLogDir(string dir)
    {
        _logDir = dir ?? "";
        try { if (_logDir.Length > 0) Directory.CreateDirectory(_logDir); } catch { }
    }

    public static void Add(string line)
    {
        if (line == null) return;
        var stamped = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line;
        lock (Gate)
        {
            Lines.Add(stamped);
            if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
        }
        try
        {
            if (_logDir.Length > 0)
            {
                var f = Path.Combine(_logDir, "douim-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd ") + stamped + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { /* 日志落盘失败不影响主流程 */ }
        try { OnLine?.Invoke(stamped); } catch { }
    }

    public static void Add(string tag, string message) => Add("[" + tag + "] " + message);

    public static List<string> All()
    {
        lock (Gate) return new List<string>(Lines);
    }

    public static List<string> Tail(int n)
    {
        lock (Gate)
        {
            if (n <= 0 || n > Lines.Count) n = Lines.Count;
            return Lines.GetRange(Lines.Count - n, n);
        }
    }

    public static void Clear()
    {
        lock (Gate) Lines.Clear();
    }
}
