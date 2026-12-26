using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DouIM.App.Services;
using DouIM.App.Views;
using DouIM.Core;
using DouIM.Core.Ai;
using DouIM.Core.Cards;
using DouIM.Core.LocalApi;
using DouIM.Core.Profile;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace DouIM.App;

public partial class MainWindow : Window
{
    private ConfigStore _store;
    private ImClient _im;
    private AutoReply _engine;
    private ConvEnricher _enricher;
    private int _enrichBusy;
    private long _lastConvSave;
    private LocalHttpServer _localApi;
    private PollService _poll;
    private readonly List<Conv> _convs = new();
    private readonly Dictionary<string, Conv> _convMap = new();
    private string _dataDir = "";
    private WinForms.NotifyIcon _tray;
    private DispatcherTimer _uiTimer;
    private string _view = "login";
    private string _activeConvId = "";
    private bool _closingDone;
    private bool _navLock;
    private bool _notifyMuted;
    private volatile bool _isActive;
    private long _lastNotifyMs;
    private DateTime _lastCursorSave = DateTime.MinValue;
    private string _topStatus = "";
    private DateTime _topStatusAt = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();
        _dataDir = Environment.GetEnvironmentVariable("DOUIM_DATA_DIR");
        if (string.IsNullOrWhiteSpace(_dataDir))
            _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DouIMDesktop");
        try
        {
            InitServices();
        }
        catch (Exception ex)
        {
            LogStore.Add("App", "初始化失败: " + ex);
            MessageBox.Show("初始化失败：" + ex.Message, "DouIM Desktop", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ------------------------------------------------------------ 初始化

    private void InitServices()
    {
        _store = new ConfigStore(_dataDir);
        Archive.Init(_dataDir);
        var cfg = _store.Config;
        ImClient.ReqGapMs = cfg.ReqGapMs;
        ImClient.SlowPoll = cfg.SlowPoll;

        _im = BuildClient();
        _enricher = new ConvEnricher(_im);
        _enricher.Updated += OnConvEnriched;
        _engine = new AutoReply(_store, _im) { ConvFinder = id => _convMap.TryGetValue(id, out var c) ? c : null };
        _localApi = new LocalHttpServer(_store, _im, _engine)
        {
            ConvFinder = id => _convMap.TryGetValue(id, out var c) ? c : null,
            ConvsProvider = () => VisibleConvs().ToList(),
        };

        LoginView.SetDataDir(_dataDir);
        LoginView.LoggedIn += OnLoggedIn;

        ChatsView.Store = _store;
        ChatsView.Im = _im;
        ChatsView.Engine = _engine;
        ChatsView.StatusMessage += SetTopStatus;
        ChatsView.ConvActivated += cv =>
        {
            _activeConvId = cv.ConversationId;
            _localApi.FocusConvId = cv.ConversationId;
            PacketView.SelectConv(cv.ConversationId);
        };

        PacketView.Store = _store;
        PacketView.Im = _im;
        PacketView.Engine = _engine;

        AiView.Store = _store;
        AiView.Engine = _engine;
        AiView.LocalApi = _localApi;
        AiView.StateChanged += ApplyAiState;

        SettingsView.Store = _store;
        SettingsView.LocalApi = _localApi;
        SettingsView.SettingsSaved += OnSettingsSaved;
        SettingsView.ArchiveCleared += OnArchiveCleared;
    }

    private ImClient BuildClient()
    {
        var cfg = _store.Config;
        var im = new ImClient(cfg.Token, cfg.Uid, cfg.Cookie)
        {
            SelfName = cfg.Nickname,
            SelfAvatar = cfg.SelfAvatar,
            SyncVersion = cfg.CursorOf("syncVersion"),
            ReadVersion = cfg.CursorOf("readVersion"),
        };
        im.FirstScreenDone = im.SyncVersion > 0;
        im.CursorChanged = (k, v) =>
        {
            _store.Config.SetCursorOf(k, v);
            if ((DateTime.UtcNow - _lastCursorSave).TotalSeconds > 10)
            {
                _lastCursorSave = DateTime.UtcNow;
                try { _store.Save(); } catch { }
            }
        };
        return im;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetupTray();
        try
        {
            _localApi.Start();
        }
        catch (Exception ex)
        {
            LogStore.Add("App", "LocalApi 启动失败: " + ex.Message);
        }
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += (s, args) => OnUiTick();
        _uiTimer.Start();

        UpdateSidebar();
        if (_store.Config.LoggedIn)
        {
            _im.ApplySession(_store.Config.Token, _store.Config.Uid, _store.Config.Cookie);
            LoadCachedConvs();
            ShowMain();
            StartPoll();
            AiView.LoadFromConfig();
            if (_store.Config.AiEnabled) _engine.Start();
            _ = RefreshConvsNowAsync();
        }
        else
        {
            ShowLogin();
        }
    }

    private void LoadCachedConvs()
    {
        try
        {
            var cached = Archive.LoadConvs();
            if (cached.Count == 0) return;
            OnConvs(cached, false);
        }
        catch { }
    }

    // ------------------------------------------------------------ 登录 / 会话切换

    private void OnLoggedIn(LoginResult r)
    {
        try
        {
            var cfg = _store.Config;
            bool accountChanged = cfg.Uid != r.Uid;
            cfg.Cookie = r.Cookie;
            cfg.Token = r.Token;
            cfg.Uid = r.Uid;
            cfg.TokenSource = r.TokenSource;
            if (!string.IsNullOrEmpty(r.Nickname)) cfg.Nickname = r.Nickname;
            if (!string.IsNullOrEmpty(r.DouyinId)) cfg.SelfDouyinId = r.DouyinId;
            if (!string.IsNullOrEmpty(r.Avatar)) cfg.SelfAvatar = r.Avatar;
            if (accountChanged)
            {
                // 换账号：清游标，重新全量同步
                cfg.Cursors.Clear();
                _convs.Clear();
                _convMap.Clear();
                ChatsView.ResetAll();
                _activeConvId = "";
                _localApi.FocusConvId = "";
            }
            _store.Save();

            _poll?.Stop();
            _im.ApplySession(cfg.Token, cfg.Uid, cfg.Cookie);
            if (accountChanged || _im.SyncVersion == 0)
            {
                _im.SyncVersion = cfg.CursorOf("syncVersion");
                _im.ReadVersion = cfg.CursorOf("readVersion");
                _im.FirstScreenDone = _im.SyncVersion > 0;
                _im.SyncMore = false;
            }
            _im.SelfName = cfg.Nickname;
            _im.SelfAvatar = cfg.SelfAvatar;

            LogStore.Add("Auth", "登录成功 uid=" + cfg.Uid + " token来源=" + cfg.TokenSource);
            ShowMain();
            StartPoll();
            AiView.LoadFromConfig();
            AiView.UpdateStatus();
            if (cfg.AiEnabled) _engine.Start(); else _engine.Stop();
            UpdateSidebar();
            SetTopStatus("登录成功：uid=" + cfg.Uid + (cfg.Nickname.Length > 0 ? "（" + cfg.Nickname + "）" : "") + "，正在同步会话…");
            _ = RefreshConvsNowAsync();
        }
        catch (Exception ex)
        {
            LogStore.Add("Auth", "保存登录态失败: " + ex.Message);
            MessageBox.Show("保存登录态失败：" + ex.Message, "DouIM Desktop", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnShowLogin(object sender, RoutedEventArgs e)
    {
        ShowLogin();
    }

    private void OnRefreshConvs(object sender, RoutedEventArgs e)
    {
        if (!_store.Config.LoggedIn) return;
        _poll?.RequestConvRefresh();
        _ = RefreshConvsNowAsync();
    }

    private void OnToggleMute(object sender, RoutedEventArgs e)
    {
        _notifyMuted = !_notifyMuted;
        if (sender is Button b) b.Content = _notifyMuted ? "已静音（点击恢复）" : "静音通知";
    }

    // ------------------------------------------------------------ 轮询

    private void StartPoll()
    {
        _poll?.Stop();
        _poll = new PollService(_store, _im, _engine, OnMessages, list => OnConvs(list, true), () => _isActive);
        _poll.OnStatus += s => SetTopStatus(s);
        _poll.Start();
    }

    private List<Conv> VisibleConvs()
    {
        var cfg = _store.Config;
        return _convs.Where(c => !cfg.IsHidden(c.ConversationId) && !cfg.IsBlack(c.ConversationId)).ToList();
    }

    /// <summary>PollService 回调（后台线程）：新消息先落盘，再回 UI 线程刷新。</summary>
    private void OnMessages(List<Msg> msgs)
    {
        try
        {
            foreach (var g in msgs.Where(m => !string.IsNullOrEmpty(m.ConversationId)).GroupBy(m => m.ConversationId))
            {
                Archive.SaveMessages(g.Key, g);
            }
        }
        catch (Exception ex)
        {
            LogStore.Add("App", "保存消息存档失败: " + ex.Message);
        }
        Dispatcher.BeginInvoke(new Action(() => OnMessagesUi(msgs)));
    }

    private void OnMessagesUi(List<Msg> msgs)
    {
        if (_store == null) return;
        long me = _im.SelfUid;
        bool needConvRefresh = false;
        foreach (var m in msgs.OrderBy(x => x.TimeMs).ThenBy(x => x.ServerMsgId))
        {
            if (m == null || string.IsNullOrEmpty(m.ConversationId)) continue;
            // 撤回后单独推送的空白通知条 / 空白系统条：不更新预览、不计未读、不弹通知
            if (MsgCard.IsBlankBubble(m)) continue;
            bool fromMe = m.Sender == me;
            if (!_convMap.TryGetValue(m.ConversationId, out var cv))
            {
                if (!fromMe) needConvRefresh = true;
                continue;
            }
            long ctSec = m.TimeMs / 1000;
            if (ctSec >= cv.LastTime)
            {
                cv.LastTime = ctSec;
                cv.LastText = m.EffectiveContent ?? "";
                cv.LastFromMe = fromMe;
            }
            if (!fromMe && m.ServerMsgId != 0 && m.ConversationId != _activeConvId)
            {
                // 首次全量同步回放的历史消息只入库、不计未读也不弹通知
                long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (Math.Abs(nowSec - ctSec) <= 600)
                {
                    cv.Unread = cv.Unread + 1;
                    cv.Badge = cv.Unread;
                    NotifyNewMessage(cv, m);
                }
            }
        }
        _convs.Sort((a, b) => b.SortTime.CompareTo(a.SortTime));
        ChatsView.SetConvs(VisibleConvs());
        ChatsView.OnNewMessages(msgs);
        if (needConvRefresh) _ = RefreshConvsNowAsync();
        UpdateSidebar();
    }

    private void NotifyNewMessage(Conv cv, Msg m)
    {
        if (_notifyMuted || _isActive) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - _lastNotifyMs < 4000) return;
        _lastNotifyMs = now;
        var text = MsgCard.DisplayText(m.EffectiveContent, m.MessageType).Replace("\n", " ");
        GetOrCreateTray()?.ShowBalloonTip(3000, "新消息 · " + cv.DisplayName(), text.Length > 110 ? text[..110] : text, WinForms.ToolTipIcon.Info);
    }

    private void OnConvs(List<Conv> list, bool fromServer)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnConvs(list, fromServer)));
            return;
        }
        try
        {
            var merged = new List<Conv>();
            var seen = new HashSet<string>();
            foreach (var cv in list)
            {
                if (string.IsNullOrEmpty(cv.ConversationId) || !seen.Add(cv.ConversationId)) continue;
                if (cv.Type == 2 && string.IsNullOrEmpty(cv.GroupName)) cv.GroupName = cv.Name;
                cv.ResolvePeer(_im.SelfUid);
                if (_convMap.TryGetValue(cv.ConversationId, out var old))
                {
                    if (string.IsNullOrEmpty(cv.Alias) && !string.IsNullOrEmpty(old.Alias)) cv.Alias = old.Alias;
                    if (cv.ConversationId == _activeConvId) { cv.Unread = 0; cv.Badge = 0; }
                    if (cv.CreateTime == 0) cv.CreateTime = old.CreateTime;
                    if (cv.OwnerUid == 0) cv.OwnerUid = old.OwnerUid;
                    // 单聊的 2006 会话列表经常不给名字：把上一轮（服务端或补全拿到的）真名带回来，
                    // 否则每次刷新都会把名字洗回空值
                    if (cv.Type != 2 && Conv.IsPlaceholderName(cv.Name, cv.ToUserId) && !Conv.IsPlaceholderName(old.Name, cv.ToUserId))
                        cv.Name = old.Name;
                    if (string.IsNullOrEmpty(cv.SecUid)) cv.SecUid = old.SecUid;
                    if (string.IsNullOrEmpty(cv.Avatar)) cv.Avatar = old.Avatar;
                    if (cv.LastTime == 0 && old.LastTime > 0)
                    {
                        cv.LastTime = old.LastTime;
                        cv.LastText = old.LastText;
                        cv.LastFromMe = old.LastFromMe;
                        cv.Unread = cv.ConversationId == _activeConvId ? 0 : old.Unread;
                    }
                    if (cv.Type == 1 && cv.ToUserId == 0) cv.ToUserId = old.ToUserId;
                }
                merged.Add(cv);
            }
            if (fromServer)
            {
                foreach (var g in Archive.MergeGhosts(new List<Conv>()))
                {
                    if (seen.Contains(g.ConversationId)) continue;
                    if (_convMap.TryGetValue(g.ConversationId, out var old))
                    {
                        g.LastTime = old.LastTime;
                        g.LastText = old.LastText;
                        g.Unread = 0;
                    }
                    merged.Add(g);
                    seen.Add(g.ConversationId);
                }
                Archive.SaveConvs(merged);
            }
            merged.Sort((a, b) => b.SortTime.CompareTo(a.SortTime));
            _convs.Clear();
            _convs.AddRange(merged);
            _convMap.Clear();
            foreach (var c in _convs) _convMap[c.ConversationId] = c;
            var visible = VisibleConvs();
            ChatsView.SetConvs(visible);
            PacketView.SetConvs(visible);
            if (!string.IsNullOrEmpty(_activeConvId)) PacketView.SelectConv(_activeConvId);
            UpdateSidebar();
            // 私聊昵称/头像补全（原版 fillAllNames + hydrateConvAvatars）：只对还缺资料的发请求
            _ = RunEnrichAsync(visible);
        }
        catch (Exception ex)
        {
            LogStore.Add("App", "合并会话失败: " + ex.Message);
        }
    }

    // ------------------------------------------------------------ 私聊昵称 / 头像补全

    private async Task RunEnrichAsync(IReadOnlyList<Conv> list)
    {
        if (_enricher == null || list == null || list.Count == 0) return;
        if (Interlocked.Exchange(ref _enrichBusy, 1) == 1) return;
        try
        {
            var todo = list.Where(ConvEnricher.Needs).ToList();
            if (todo.Count == 0) return;
            await _enricher.EnrichAsync(todo).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogStore.Add("Enrich", "补全异常: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _enrichBusy, 0);
        }
    }

    /// <summary>补全拿到新昵称/头像（后台线程回调）：刷新列表与标题，并择机落盘。</summary>
    private void OnConvEnriched(Conv cv)
    {
        if (!Dispatcher.CheckAccess())
        {
            try { Dispatcher.BeginInvoke(new Action<Conv>(OnConvEnriched), cv); } catch { }
            return;
        }
        try
        {
            var visible = VisibleConvs();
            ChatsView.SetConvs(visible);
            PacketView.SetConvs(visible);
            if (!string.IsNullOrEmpty(_activeConvId)) PacketView.SelectConv(_activeConvId);
            UpdateSidebar();
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now - _lastConvSave > 5000)
            {
                _lastConvSave = now;
                try { Archive.SaveConvs(_convs); } catch { }
            }
        }
        catch { }
    }

    private async Task RefreshConvsNowAsync()
    {
        if (_im == null || _im.Token.Length == 0) return;
        try
        {
            var list = await _im.ListConversationsAsync();
            if (list.Count > 0)
            {
                OnConvs(list, true);
                SetTopStatus("会话已刷新：" + list.Count + " 个");
            }
            else
            {
                SetTopStatus("会话列表为空（token 可能失效 / 风控）：" + (_im.LastDiag ?? "").Replace("\n", " | "));
            }
        }
        catch (Exception ex)
        {
            SetTopStatus("刷新会话失败：" + ex.Message);
        }
    }

    // ------------------------------------------------------------ 视图切换 / 状态

    private void ShowView(string key)
    {
        LoginView.Visibility = Visibility.Collapsed;
        ChatsView.Visibility = key == "chats" ? Visibility.Visible : Visibility.Collapsed;
        PacketView.Visibility = key == "packet" ? Visibility.Visible : Visibility.Collapsed;
        AiView.Visibility = key == "ai" ? Visibility.Visible : Visibility.Collapsed;
        LogsView.Visibility = key == "logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
        _view = key;
        if (key == "chats") ChatsView.SetConvs(VisibleConvs());
        else if (key == "packet") PacketView.SetConvs(VisibleConvs());
        else if (key == "ai") { AiView.UpdateStatus(); }
        else if (key == "settings") { SettingsView.LoadFromConfig(); SettingsView.UpdateStats(); }
    }

    private void ShowLogin()
    {
        LoginView.Visibility = Visibility.Visible;
        ChatsView.Visibility = Visibility.Collapsed;
        PacketView.Visibility = Visibility.Collapsed;
        AiView.Visibility = Visibility.Collapsed;
        LogsView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        _view = "login";
        _navLock = true;
        NavList.SelectedIndex = -1;
        _navLock = false;
    }

    private void ShowMain()
    {
        _navLock = true;
        NavList.SelectedIndex = 0;
        _navLock = false;
        ShowView("chats");
    }

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_navLock || NavList.SelectedIndex < 0 || _store == null) return;
        if (!_store.Config.LoggedIn)
        {
            _navLock = true;
            NavList.SelectedIndex = -1;
            _navLock = false;
            ShowLogin();
            return;
        }
        var key = NavList.SelectedIndex switch
        {
            0 => "chats",
            1 => "packet",
            2 => "ai",
            3 => "logs",
            4 => "settings",
            _ => "chats",
        };
        ShowView(key);
    }

    private void ApplyAiState()
    {
        var cfg = _store.Config;
        ImClient.ReqGapMs = cfg.ReqGapMs;
        ImClient.SlowPoll = cfg.SlowPoll;
        if (cfg.AiEnabled && cfg.LoggedIn)
        {
            if (!_engine.IsRunning) _engine.Start();
        }
        else
        {
            _engine.Stop();
        }
        ChatsView.SetConvs(VisibleConvs());
        PacketView.SetConvs(VisibleConvs());
        AiView.UpdateStatus();
        UpdateSidebar();
    }

    private void OnSettingsSaved()
    {
        ImClient.ReqGapMs = _store.Config.ReqGapMs;
        ImClient.SlowPoll = _store.Config.SlowPoll;
        UpdateSidebar();
    }

    private void OnArchiveCleared()
    {
        ChatsView.ResetAll();
        _ = RefreshConvsNowAsync();
    }

    private void SetTopStatus(string s)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetTopStatus(s)));
            return;
        }
        _topStatus = s ?? "";
        _topStatusAt = DateTime.UtcNow;
        TxtTop.Text = _topStatus;
    }

    private string DefaultStatus()
    {
        var cfg = _store.Config;
        if (!cfg.LoggedIn) return "未登录 · 请扫码或粘贴 Cookie 登录";
        var port = _localApi != null && _localApi.Listening ? _localApi.BoundPort.ToString() : "未启动";
        return "已登录 uid=" + cfg.Uid + (cfg.Nickname.Length > 0 ? "（" + cfg.Nickname + "）" : "")
               + " · 本地接口 127.0.0.1:" + port + " · 流量 " + ImClient.NetSummary()
               + (_poll != null && _poll.Running ? " · 轮询中" : "");
    }

    private void UpdateSidebar()
    {
        if (_store == null) return;
        var cfg = _store.Config;
        TxtSelf.Text = cfg.LoggedIn
            ? "已登录\n" + (cfg.Nickname.Length > 0 ? cfg.Nickname : "uid " + cfg.Uid) + "\nuid " + cfg.Uid
            : "未登录";
        var ai = cfg.AiEnabled
            ? (_engine != null && _engine.IsRunning ? "运行中"
                : _engine != null && _engine.RiskPaused ? "风控已暂停（8610）" : "已开/未启动")
            : "关闭";
        TxtEngine.Text = "AI 代聊：" + ai + " · 本地接口 " + (_localApi != null && _localApi.Listening ? ":" + _localApi.BoundPort : "未启动");
    }

    private void OnUiTick()
    {
        _isActive = IsActive && WindowState != WindowState.Minimized;
        if ((DateTime.UtcNow - _topStatusAt).TotalSeconds > 5)
        {
            TxtTop.Text = DefaultStatus();
        }
        UpdateSidebar();
        if (_view == "ai") AiView.UpdateStatus();
        else if (_view == "settings") SettingsView.UpdateStats();
    }

    // ------------------------------------------------------------ 托盘

    private WinForms.NotifyIcon GetOrCreateTray()
    {
        if (_tray != null || _closingDone) return _tray;
        try
        {
            _tray = new WinForms.NotifyIcon
            {
                Icon = Drawing.SystemIcons.Application,
                Text = "DouIM Desktop",
                Visible = true,
            };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("打开主窗口", null, (s, e) => Dispatcher.BeginInvoke(new Action(ShowAndActivate)));
            menu.Items.Add("退出", null, (s, e) => Dispatcher.BeginInvoke(new Action(Close)));
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => Dispatcher.BeginInvoke(new Action(ShowAndActivate));
        }
        catch (Exception ex)
        {
            LogStore.Add("App", "托盘初始化失败: " + ex.Message);
            _tray = null;
        }
        return _tray;
    }

    private void SetupTray()
    {
        GetOrCreateTray();
    }

    private void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    // ------------------------------------------------------------ 退出

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_closingDone) return;
        _closingDone = true;
        try { _poll?.Stop(); } catch { }
        try { _engine?.Stop(); } catch { }
        try { _localApi?.Stop(); } catch { }
        try { _uiTimer?.Stop(); } catch { }
        try
        {
            if (_store != null)
            {
                var cfg = _store.Config;
                if (_im != null)
                {
                    if (_im.SyncVersion > 0) cfg.SetCursorOf("syncVersion", _im.SyncVersion);
                    if (_im.ReadVersion > 0) cfg.SetCursorOf("readVersion", _im.ReadVersion);
                }
                _store.Save();
            }
            if (_convs.Count > 0) Archive.SaveConvs(_convs);
        }
        catch { }
        try
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
        }
        catch { }
    }
}
