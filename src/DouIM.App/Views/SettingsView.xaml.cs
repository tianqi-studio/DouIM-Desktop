using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DouIM.Core;
using DouIM.Core.LocalApi;
using DouIM.Core.Media;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.App.Views;

public partial class SettingsView : UserControl
{
    public ConfigStore Store { get; set; }
    public LocalHttpServer LocalApi { get; set; }
    public event Action SettingsSaved;
    public event Action ArchiveCleared;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void LoadFromConfig()
    {
        if (Store == null) return;
        var c = Store.Config;
        TxtPort.Text = c.LocalPort.ToString();
        TxtKey.Text = c.EnsureLocalKey();
        ChkSlowPoll.IsChecked = c.SlowPoll;
        TxtGap.Text = c.ReqGapMs.ToString();
        TxtActiveMs.Text = c.PollActiveMs.ToString();
        TxtIdleMs.Text = c.PollIdleMs.ToString();
        ChkMediaCache.IsChecked = c.MediaCache;
        TxtCacheMb.Text = c.CacheMaxMb.ToString();
        TxtDataDir.Text = Store.DataDir;
        TxtSaved.Text = "";
        UpdateStats();
    }

    public void UpdateStats()
    {
        if (Store == null) return;
        var (files, bytes) = MediaCache.Stats();
        TxtCacheStats.Text = "当前 " + files + " 个文件，" + (bytes / 1048576.0).ToString("0.0") + " MB；本地存档 "
                             + (Archive.BytesUsed() / 1048576.0).ToString("0.0") + " MB";
        if (TxtApiStatus != null)
        {
            var listening = LocalApi != null && LocalApi.Listening;
            TxtApiStatus.Text = listening
                ? "运行中：http://127.0.0.1:" + LocalApi.BoundPort + "  ·  插件最近请求：" + (LocalApi.LastPluginAt == 0 ? "从未" : (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - LocalApi.LastPluginAt) / 1000 + " 秒前") + (LocalApi.PluginVer.Length > 0 ? "  ·  插件版本 " + LocalApi.PluginVer : "")
                : "未运行（启动失败或尚未启动）";
        }
    }

    private void OnRefreshStats(object sender, RoutedEventArgs e) => UpdateStats();

    private void OnCopyKey(object sender, RoutedEventArgs e)
    {
        if (Store == null) return;
        try { Clipboard.SetText(Store.Config.EnsureLocalKey()); } catch { }
        TxtSaved.Text = "已复制 X-DouIM-Key";
    }

    private void OnCopyHandshake(object sender, RoutedEventArgs e)
    {
        if (Store == null) return;
        int port = LocalApi != null && LocalApi.BoundPort > 0 ? LocalApi.BoundPort : Store.Config.LocalPort;
        var url = "http://127.0.0.1:" + port + "/handshake";
        try { Clipboard.SetText(url); } catch { }
        TxtSaved.Text = "已复制：" + url;
    }

    private void OnOpenDir(object sender, RoutedEventArgs e)
    {
        if (Store == null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Store.DataDir + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { TxtSaved.Text = "打开目录失败：" + ex.Message; }
    }

    private void OnClearCache(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), "清空图片缓存？已下载的图片需要重新下载（不影响聊天记录与防撤回原文）。", "清空缓存", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        MediaCache.Clear();
        UpdateStats();
        TxtSaved.Text = "图片缓存已清空";
    }

    private void OnClearArchive(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(Window.GetWindow(this),
            "确定清空本地存档？\n\n会删除：消息缓存、防撤回原文表、会话快照、昵称表、资料缓存。\n此操作不可恢复（服务器上已撤回的消息也找不回来）。",
            "清空本地存档", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;
        Archive.ClearAll();
        SettingsView_RefreshPathsAfterClear();
        ArchiveCleared?.Invoke();
        UpdateStats();
        TxtSaved.Text = "本地存档已清空";
    }

    private static void SettingsView_RefreshPathsAfterClear()
    {
        // Archive.ClearAll 不会删除目录结构；重新 Init 一次确保内存表与目录就绪
        Archive.Init(Archive.DataDir);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Store == null) return;
        var c = Store.Config;
        if (int.TryParse((TxtPort.Text ?? "").Trim(), out var port) && port >= 1024 && port <= 65535) c.LocalPort = port;
        else TxtSaved.Text = "端口无效（1024–65535），端口保持原值 " + c.LocalPort + "；";

        c.SlowPoll = ChkSlowPoll.IsChecked == true;
        if (long.TryParse((TxtGap.Text ?? "").Trim(), out var gap)) c.ReqGapMs = Math.Clamp(gap, 10, 10000);
        if (int.TryParse((TxtActiveMs.Text ?? "").Trim(), out var act)) c.PollActiveMs = Math.Clamp(act, 500, 60000);
        if (int.TryParse((TxtIdleMs.Text ?? "").Trim(), out var idle)) c.PollIdleMs = Math.Clamp(idle, 500, 120000);
        c.MediaCache = ChkMediaCache.IsChecked == true;
        if (int.TryParse((TxtCacheMb.Text ?? "").Trim(), out var mb)) c.CacheMaxMb = Math.Clamp(mb, 20, 2000);
        TxtGap.Text = c.ReqGapMs.ToString();
        TxtActiveMs.Text = c.PollActiveMs.ToString();
        TxtIdleMs.Text = c.PollIdleMs.ToString();
        TxtCacheMb.Text = c.CacheMaxMb.ToString();

        ImClient.ReqGapMs = c.ReqGapMs;
        ImClient.SlowPoll = c.SlowPoll;
        Store.Save();
        MediaCache.Trim(c.CacheMaxMb);
        UpdateStats();
        TxtSaved.Text = "已保存 " + DateTime.Now.ToString("HH:mm:ss") + "（端口修改重启后生效）";
        SettingsSaved?.Invoke();
    }
}
