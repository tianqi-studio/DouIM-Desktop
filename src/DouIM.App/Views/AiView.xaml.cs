using System.Windows;
using System.Windows.Controls;
using DouIM.Core.Ai;
using DouIM.Core.LocalApi;
using DouIM.Core.Storage;

namespace DouIM.App.Views;

public partial class AiView : UserControl
{
    public ConfigStore Store { get; set; }
    public AutoReply Engine { get; set; }
    public LocalHttpServer LocalApi { get; set; }

    /// <summary>用户点了「保存并应用」：主窗口据此启动/停止引擎、刷新会话过滤。</summary>
    public event Action StateChanged;

    private bool _loading;

    public AiView()
    {
        InitializeComponent();
    }

    public void LoadFromConfig()
    {
        if (Store == null) return;
        _loading = true;
        var c = Store.Config;
        ChkEnable.IsChecked = c.AiEnabled;
        CmbBackend.SelectedIndex = c.AiBackend == "openai" ? 1 : c.AiBackend == "dsh" ? 2 : 0;
        var wireIdx = 0;
        if (c.AiWire == "anthropic-messages") wireIdx = 1;
        else if (c.AiWire == "openai-responses") wireIdx = 2;
        CmbWire.SelectedIndex = wireIdx;
        CmbThink.SelectedIndex = c.AiThink switch { "low" => 1, "high" => 2, "max" => 3, _ => 0 };
        TxtBase.Text = c.AiBase;
        TxtKey.Text = c.AiKey;
        TxtModel.Text = c.AiModel;
        TxtPersona.Text = string.IsNullOrWhiteSpace(c.AiPersona) ? Prompts.DefaultPersona : c.AiPersona;
        ChkFd.IsChecked = c.FdSplit;
        ChkBlue.IsChecked = c.BlueReply;
        ChkQuote.IsChecked = c.AutoQuote;
        ChkGroupAt.IsChecked = c.GroupAtOnly;
        TxtContext.Text = c.ContextSize.ToString();
        TxtWhitelist.Text = c.Whitelist;
        TxtBlacklist.Text = c.Blacklist;
        TxtAdmins.Text = c.Admins;
        TxtHidden.Text = c.Hidden;
        TxtSaved.Text = "";
        _loading = false;
        UpdatePanels();
        UpdateStatus();
    }

    private int BackendIndex => CmbBackend.SelectedIndex == 1 ? 1 : CmbBackend.SelectedIndex == 2 ? 2 : 0;

    private string BackendKey => BackendIndex == 1 ? "openai" : BackendIndex == 2 ? "dsh" : "douyin";

    private string WireKey => (CmbWire.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "openai-chat";

    /// <summary>思考强度：off / low / high / max（下拉索引 0~3）。</summary>
    private string ThinkKey => CmbThink.SelectedIndex switch
    {
        1 => "low",
        2 => "high",
        3 => "max",
        _ => "off",
    };

    private void OnBackendChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdatePanels();
    }

    private void OnWireChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtThinkHint == null) return;
        UpdateThinkHint();
    }

    private void UpdateThinkHint()
    {
        if (TxtThinkHint == null || CmbWire == null) return;
        string map;
        switch (WireKey)
        {
            case "anthropic-messages":
                map = "anthropic-messages → output_config.effort：low→low · high→high · max→max（max_tokens 相应上调到 8192 / 16384）；off→thinking:{type:\"disabled\"}";
                break;
            case "openai-responses":
                map = "openai-responses → reasoning.effort：off→none · low→low · high→high · max→max";
                break;
            default:
                map = "openai-chat → reasoning_effort：off→none · low→low · high→high · max→xhigh（Chat Completions 没有 max，用 xhigh）";
                break;
        }
        TxtThinkHint.Text = map + "。模型不支持该参数时会自动去掉参数重试一次（按模型默认）；仅外部 API 生效，抖音反代 / 本机 DSH 不使用。";
    }

    private void UpdatePanels()
    {
        if (PnlDouyin == null || PnlOpenAi == null || PnlDsh == null) return;
        int i = BackendIndex;
        PnlDouyin.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PnlOpenAi.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PnlDsh.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        UpdateThinkHint();
    }

    private void OnRefreshStatus(object sender, RoutedEventArgs e) => UpdateStatus();

    public void UpdateStatus()
    {
        if (Engine == null || Store == null) return;
        var c = Store.Config;
        var backend = c.AiBackend == "openai"
            ? "外部 API(" + c.AiWire + " · 思考 " + (string.IsNullOrEmpty(c.AiThink) ? "off" : c.AiThink) + ")"
            : c.AiBackend == "dsh" ? "本机 DSH" : "抖音 AI 反代";
        var run = Engine.IsRunning ? "运行中" : (Engine.RiskPaused ? "已自动暂停（8610 风控，建议养号 24 小时后再手动开启）" : "未启动");
        TxtStatus.Text = "引擎：" + run + " · 后端：" + backend + " · 开关：" + (c.AiEnabled ? "开" : "关")
                         + " · 近 60 秒活跃：" + (Engine.IsHot ? "是（700ms 档）" : "否（2500ms 档）")
                         + "\n统计：收到 " + Engine.StatRecv + " 条 · 发出 " + Engine.StatSent + " 条 · 失败 " + Engine.StatFail + " 条 · 命中指令 " + Engine.StatHits + " 次";
    }

    private void OnResetPersona(object sender, RoutedEventArgs e)
    {
        TxtPersona.Text = Prompts.DefaultPersona;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Store == null) return;
        var c = Store.Config;
        c.AiEnabled = ChkEnable.IsChecked == true;
        c.AiBackend = BackendKey;
        var wireItem = CmbWire.SelectedItem as ComboBoxItem;
        c.AiWire = wireItem?.Content?.ToString() ?? "openai-chat";
        c.AiThink = ThinkKey;
        c.AiBase = (TxtBase.Text ?? "").Trim();
        c.AiKey = (TxtKey.Text ?? "").Trim();
        c.AiModel = (TxtModel.Text ?? "").Trim();
        c.AiPersona = (TxtPersona.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(c.AiPersona)) c.AiPersona = Prompts.DefaultPersona;
        c.FdSplit = ChkFd.IsChecked == true;
        c.BlueReply = ChkBlue.IsChecked == true;
        c.AutoQuote = ChkQuote.IsChecked == true;
        c.GroupAtOnly = ChkGroupAt.IsChecked == true;
        if (int.TryParse((TxtContext.Text ?? "").Trim(), out var cs)) c.ContextSize = Math.Clamp(cs, 2, 100);
        TxtContext.Text = c.ContextSize.ToString();
        c.Whitelist = (TxtWhitelist.Text ?? "").Trim();
        c.Blacklist = (TxtBlacklist.Text ?? "").Trim();
        c.Admins = (TxtAdmins.Text ?? "").Trim();
        c.Hidden = (TxtHidden.Text ?? "").Trim();
        Store.Save();

        string warn = "";
        if (c.AiEnabled && c.AiBackend == "openai" && (c.AiBase.Length == 0 || c.AiModel.Length == 0))
            warn = "（注意：外部 API 后端还缺 Base URL 或模型名，代聊会失败）";
        if (c.AiEnabled && c.AiBackend == "dsh")
            warn = "（本机 DSH 模式：需要外部插件经 LocalApi 取消息并 /send）";
        StateChanged?.Invoke();
        TxtSaved.Text = "已保存 " + DateTime.Now.ToString("HH:mm:ss") + " " + warn;
        UpdateStatus();
    }

    private async void OnTestApi(object sender, RoutedEventArgs e)
    {
        var wireItem = CmbWire.SelectedItem as ComboBoxItem;
        var req = new ApiClient.Req
        {
            Base = (TxtBase.Text ?? "").Trim(),
            Key = (TxtKey.Text ?? "").Trim(),
            Model = (TxtModel.Text ?? "").Trim(),
            Wire = wireItem?.Content?.ToString() ?? "openai-chat",
            System = "你是一个测试助手。",
            User = "只回复两个字：可用",
            TimeoutMs = 30000,
            Think = ThinkKey,
        };
        TxtApiTest.Text = "测试中…";
        var res = await ApiClient.ChatAsync(req);
        if (res.Ok)
        {
            var t = (res.Text ?? "").Replace("\n", " ");
            if (t.Length > 60) t = t[..60] + "…";
            TxtApiTest.Text = "连接成功（" + res.Ms + "ms）：" + t;
        }
        else
        {
            TxtApiTest.Text = "连接失败：" + res.Error;
        }
    }

    private void OnCopyHandshake(object sender, RoutedEventArgs e)
    {
        int port = LocalApi != null && LocalApi.BoundPort > 0 ? LocalApi.BoundPort : (Store?.Config.LocalPort ?? 8791);
        var url = "http://127.0.0.1:" + port + "/handshake";
        try { Clipboard.SetText(url); } catch { }
        TxtSaved.Text = "已复制：" + url + "（插件 GET 它拿 X-DouIM-Key）";
    }
}
