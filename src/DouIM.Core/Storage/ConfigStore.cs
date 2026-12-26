using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DouIM.Core.Storage;

/// <summary>config.json 读写（原子替换：先写 .tmp 再 Move，避免半截文件）。</summary>
public sealed class ConfigStore
{
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public string DataDir { get; }
    public string FilePath => Path.Combine(DataDir, "config.json");
    public AppConfig Config { get; private set; }
    public event Action Changed;

    public ConfigStore(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDir);
        Archive.Init(DataDir);
        Config = Load();
    }

    private AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOpts);
                if (cfg != null)
                {
                    cfg.EnsureLocalKey();
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            LogStore.Add("Config", "读取 config.json 失败（使用默认配置）: " + ex.Message);
        }
        var fresh = new AppConfig();
        fresh.EnsureLocalKey();
        return fresh;
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var json = JsonSerializer.Serialize(Config, JsonOpts);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex)
            {
                LogStore.Add("Config", "保存 config.json 失败: " + ex.Message);
            }
        }
        try { Changed?.Invoke(); } catch { }
    }

    public AppConfig Reload()
    {
        Config = Load();
        try { Changed?.Invoke(); } catch { }
        return Config;
    }
}
