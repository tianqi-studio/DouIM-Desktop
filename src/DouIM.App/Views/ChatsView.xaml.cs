using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DouIM.App.Services;
using DouIM.Core.Ai;
using DouIM.Core;
using DouIM.Core.Cards;
using DouIM.Core.Media;
using DouIM.Core.Profile;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;
using Microsoft.Win32;
using CardsLib = DouIM.Core.Cards.Cards;

namespace DouIM.App.Views;

public partial class ChatsView : UserControl
{
    public ConfigStore Store { get; set; }
    public ImClient Im { get; set; }
    public AutoReply Engine { get; set; }

    public event Action<string> StatusMessage;
    public event Action<Conv> ConvActivated;

    private readonly ObservableCollection<ConvItem> _filtered = new();
    private readonly List<ConvItem> _all = new();
    private Conv _current;
    private Msg _quote;
    private Msg _selectedMsg;
    private readonly List<Msg> _msgs = new();
    private bool _suppressSelect;
    /// <summary>8610 风控后的本地冷却：冷却期内不再往服务端打发送请求（避免越试越严）。</summary>
    private DateTime _riskCooldownUntil = DateTime.MinValue;

    private bool InRiskCooldown()
    {
        if (DateTime.UtcNow >= _riskCooldownUntil) return false;
        var left = (int)Math.Ceiling((_riskCooldownUntil - DateTime.UtcNow).TotalSeconds);
        StatusMessage?.Invoke("风控冷却中：上次发送被 8610 拦截，请 " + Math.Max(left, 1) + " 秒后再试（频繁重试可能延长限制）");
        return true;
    }

    private Brush BgBrush => (Brush)Application.Current.FindResource("BgBrush");
    private Brush SubBrush => (Brush)Application.Current.FindResource("SubBrush");
    private Brush TextBrush => (Brush)Application.Current.FindResource("TextBrush");
    private Brush AccentBrush => (Brush)Application.Current.FindResource("AccentBrush");
    private Brush LineBrush => (Brush)Application.Current.FindResource("BorderBrush");

    public ChatsView()
    {
        InitializeComponent();
        ConvList.ItemsSource = _filtered;
    }

    // ------------------------------------------------------------ 会话列表

    public void SetConvs(IEnumerable<Conv> convs)
    {
        var cfg = Store?.Config;
        var visible = convs.Where(c => cfg == null || (!cfg.IsHidden(c.ConversationId) && !cfg.IsBlack(c.ConversationId))).ToList();
        var oldMap = _all.Where(i => i.Cv != null).GroupBy(i => i.Cv.ConversationId).ToDictionary(g => g.Key, g => g.First());
        _all.Clear();
        foreach (var cv in visible)
        {
            ConvItem it;
            if (oldMap.TryGetValue(cv.ConversationId, out var ex))
            {
                ex.UpdateCv(cv);
                it = ex;
            }
            else
            {
                it = new ConvItem(cv);
            }
            _all.Add(it);
            // 头像地址可能在后续补全（cmd 901/605/profile）里才拿到：每次 SetConvs 都比一下
            MaybeLoadAvatar(it);
        }
        if (_current != null)
        {
            var cur = _all.FirstOrDefault(i => i.Cv.ConversationId == _current.ConversationId);
            if (cur != null)
            {
                _current = cur.Cv;
                cur.Unread = 0;
            }
            // 补全后昵称/头像可能变了：同步会话标题
            TxtChatTitle.Text = _current.DisplayName() + " · " + _current.TypeLabel() + " · id " + _current.ConversationId;
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = (TxtSearch.Text ?? "").Trim();
        var keepId = _current?.ConversationId;
        _filtered.Clear();
        foreach (var it in _all)
        {
            if (q.Length == 0 || it.Cv.DisplayName().Contains(q) || it.Cv.ConversationId.Contains(q)
                || (it.Cv.DouyinId ?? "").Contains(q) || it.Cv.ToUserId.ToString() == q
                || (it.Cv.LastText ?? "").Contains(q))
            {
                _filtered.Add(it);
            }
        }
        if (keepId != null)
        {
            var sel = _filtered.FirstOrDefault(i => i.Cv.ConversationId == keepId);
            if (sel != null)
            {
                _suppressSelect = true;
                ConvList.SelectedItem = sel;
                _suppressSelect = false;
            }
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void MaybeLoadAvatar(ConvItem item)
    {
        var url = (item.Cv?.Avatar ?? "").Trim();
        if (url.StartsWith("//")) url = "https:" + url;
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return;
        if (item.AvatarLoadedUrl == url || item.AvatarTriedUrl == url) return;
        item.AvatarTriedUrl = url;
        _ = LoadAvatarAsync(item, url);
    }

    private async Task LoadAvatarAsync(ConvItem item, string url)
    {
        try
        {
            var path = await MediaCache.ResolvePlainAsync(url);
            if (string.IsNullOrEmpty(path) || !ImageCanDecode(path)) return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 80;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            Dispatcher.Invoke(() =>
            {
                item.AvatarLoadedUrl = url;
                item.AvatarImage = bmp;
            });
        }
        catch { }
    }

    private static bool ImageCanDecode(string path)
    {
        return !(path.EndsWith(".heic", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".avif", StringComparison.OrdinalIgnoreCase));
    }

    private async void OnConvSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelect) return;
        if (ConvList.SelectedItem is ConvItem item && Im != null && Store != null)
            await OpenConvAsync(item);
    }

    private async Task OpenConvAsync(ConvItem item)
    {
        var cv = item.Cv;
        _current = cv;
        _quote = null;
        _selectedMsg = null;
        UpdateQuoteBar();
        TxtChatTitle.Text = cv.DisplayName() + " · " + cv.TypeLabel() + " · id " + cv.ConversationId;
        ConvActivated?.Invoke(cv);

        item.Unread = 0;
        cv.Unread = 0;
        cv.Badge = 0;

        _msgs.Clear();
        _msgs.AddRange(Archive.LoadMessages(cv.ConversationId));
        RenderAll();
        ScrollBottom();

        await ReloadFromServerAsync(showStatus: false);
    }

    private async Task ReloadFromServerAsync(bool showStatus = true)
    {
        if (_current == null || Im == null) return;
        var cv = _current;
        try
        {
            var list = await Im.FetchMessagesAsync(cv.ConversationId, cv.Type == 0 ? 1 : cv.Type, cv.ShortId, 50);
            if (_current?.ConversationId != cv.ConversationId) return;
            if (list.Count > 0)
            {
                MergeMessages(list);
                Archive.SaveMessages(cv.ConversationId, list);
                RenderAll();
                ScrollBottom();
                if (showStatus) StatusMessage?.Invoke("已刷新最近消息（" + list.Count + " 条）");
            }
            else if (showStatus)
            {
                StatusMessage?.Invoke("服务端没有返回消息（可能会话太新或接口空返回）");
            }
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("拉取消息失败：" + ex.Message);
        }
    }

    // ------------------------------------------------------------ 消息合并 / 渲染

    private void MergeMessages(IEnumerable<Msg> incoming)
    {
        var map = new Dictionary<long, Msg>();
        foreach (var m in _msgs) if (m.ServerMsgId != 0) map[m.ServerMsgId] = m;
        foreach (var src in incoming)
        {
            if (src == null) continue;
            if (src.ServerMsgId != 0 && map.TryGetValue(src.ServerMsgId, out var old))
            {
                old.Content = src.Content;
                old.MessageType = src.MessageType;
                old.Sender = src.Sender;
                old.CreateTime = src.CreateTime;
                old.Status = src.Status;
                old.IndexInConv = src.IndexInConv;
                if (!string.IsNullOrEmpty(src.RawKeep)) old.RawKeep = src.RawKeep;
                if (src.RefMsgId > 0)
                {
                    old.RefMsgId = src.RefMsgId;
                    old.RefStatus = src.RefStatus;
                    old.RefHint = src.RefHint;
                    old.RefMsgType = src.RefMsgType;
                    old.RefIndex = src.RefIndex;
                    if (!string.IsNullOrEmpty(src.RefText)) old.RefText = src.RefText;
                }
                if (!string.IsNullOrEmpty(src.PeerBubble)) old.PeerBubble = src.PeerBubble;
            }
            else
            {
                _msgs.Add(src);
                if (src.ServerMsgId != 0) map[src.ServerMsgId] = src;
            }
        }
        _msgs.Sort((a, b) =>
        {
            int c = a.TimeMs.CompareTo(b.TimeMs);
            if (c != 0) return c;
            return a.ServerMsgId.CompareTo(b.ServerMsgId);
        });
    }

    /// <summary>由主窗口在收到全局流新消息时调用（UI 线程）。</summary>
    public void OnNewMessages(IReadOnlyList<Msg> msgs)
    {
        if (_current == null) return;
        var mine = msgs.Where(m => m.ConversationId == _current.ConversationId).ToList();
        if (mine.Count == 0) return;
        bool hadSelection = _selectedMsg != null;
        var selId = _selectedMsg?.ServerMsgId ?? 0;
        MergeMessages(mine);
        if (hadSelection)
        {
            _selectedMsg = _msgs.FirstOrDefault(m => m.ServerMsgId == selId) ?? _selectedMsg;
        }
        RenderAll();
        ScrollBottom();
    }

    private void RenderAll()
    {
        MsgPanel.Children.Clear();
        if (_current == null || Im == null) return;
        var list = _msgs.OrderBy(m => m.TimeMs).ThenBy(m => m.ServerMsgId).ToList();
        if (list.Count > 400) list = list.GetRange(list.Count - 400, 400);
        long prev = 0;
        foreach (var m in list)
        {
            // 撤回后服务端单独推的空通知条（正文为空、也没有本地原文）：直接不画，
            // 否则被撤回的原消息后面会跟一条「（空消息）」
            if (MsgCard.IsBlankBubble(m)) continue;
            if (prev == 0 || m.TimeMs - prev > 5 * 60 * 1000)
            {
                MsgPanel.Children.Add(new TextBlock
                {
                    Text = UidEra.FmtTime(m.CreateTime),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = SubBrush,
                    FontSize = 11,
                    Margin = new Thickness(0, 8, 0, 4),
                });
            }
            prev = m.TimeMs;
            MsgPanel.Children.Add(BuildMessageElement(m));
        }
    }

    private FrameworkElement BuildMessageElement(Msg m)
    {
        bool mine = m.Sender == Im.SelfUid;
        var outer = new StackPanel
        {
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 570,
            Margin = new Thickness(0, 2, 0, 4),
        };

        if (!mine && _current != null && _current.Type == 2)
        {
            var nm = Archive.NameOf(m.Sender.ToString());
            outer.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(nm) ? m.Sender.ToString() : nm,
                FontSize = 11,
                Foreground = SubBrush,
                Margin = new Thickness(4, 0, 0, 2),
            });
        }

        var fg = mine ? Brushes.White : TextBrush;
        var fgMuted = mine ? new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)) : SubBrush;
        var stack = new StackPanel();

        if (m.Recalled)
        {
            stack.Children.Add(new TextBlock
            {
                // 只有真的存下原文才敢说「保留原文」；否则如实说明撤回前本机没收到
                Text = m.HasKeptOriginal ? "已撤回 · 防撤回保留原文" : "已撤回 · 撤回前本机未收到原文",
                FontSize = 11,
                Foreground = fgMuted,
                Margin = new Thickness(0, 0, 0, 3),
            });
        }

        // 引用
        if (m.RefMsgId > 0)
        {
            var qtext = !string.IsNullOrEmpty(m.RefText) ? m.RefText : (m.RefHint ?? "");
            if (!string.IsNullOrEmpty(qtext) && qtext.StartsWith("{"))
            {
                try { var parsed = MsgCard.PlainText(qtext); if (!string.IsNullOrWhiteSpace(parsed)) qtext = parsed; } catch { }
            }
            if (string.IsNullOrEmpty(qtext)) qtext = m.RefStatus != 0 ? "（" + ImClient.RefWhy(m.RefStatus) + "）" : "（引用原文加载中…）";
            if (qtext.Length > 60) qtext = qtext[..60] + "…";
            var quoteTb = new TextBlock
            {
                Text = "↳ 引用：" + qtext,
                FontSize = 12,
                Foreground = fgMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
                MaxWidth = 380,
            };
            stack.Children.Add(quoteTb);
            if (string.IsNullOrEmpty(m.RefText) && (m.RefHint ?? "").Length == 0 && m.RefStatus == 0 && _current != null)
            {
                _ = LoadQuoteAsync(m, quoteTb, _current);
            }
        }

        var content = m.EffectiveContent ?? "";
        var card = MsgCard.Of(content, m.MessageType);
        bool isImageCard = card.Kind == MsgCard.KindImage || card.Kind == MsgCard.KindEmoji;

        if (isImageCard)
        {
            var placeholder = new TextBlock
            {
                Text = "[" + (card.Tag == "" ? "图片" : card.Tag) + "] " + card.Title + "（加载中…）",
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 280,
                FontSize = 13,
            };
            var img = new System.Windows.Controls.Image
            {
                MaxWidth = 250,
                MaxHeight = 260,
                Stretch = Stretch.Uniform,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = card.Title + "（点击看大图）",
            };
            stack.Children.Add(placeholder);
            stack.Children.Add(img);
            _ = LoadCardImageAsync(card, img, placeholder);
        }
        else if (card.Kind != MsgCard.KindNone)
        {
            var box = new Border
            {
                Background = mine ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)) : new SolidColorBrush(Color.FromRgb(240, 242, 246)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                MaxWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var cs = new StackPanel();
            cs.Children.Add(new TextBlock
            {
                Text = "[" + card.Tag + "] " + card.Title,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = fg,
                FontSize = 13,
            });
            if (!string.IsNullOrEmpty(card.Sub) && card.Sub != card.Title)
            {
                cs.Children.Add(new TextBlock
                {
                    Text = card.Sub,
                    FontSize = 12,
                    Foreground = fgMuted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
            var cimg = new System.Windows.Controls.Image
            {
                MaxHeight = 150,
                MaxWidth = 290,
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = "点击看大图",
            };
            cs.Children.Add(cimg);
            box.Child = cs;
            stack.Children.Add(box);
            _ = LoadPlainThumbAsync(card.Img, cimg);
        }
        else
        {
            var text = m.Recalled && !m.HasKeptOriginal
                ? (mine ? "（你撤回了一条消息，撤回前本机没收到原文）" : "（对方撤回了一条消息，撤回前本机没收到原文）")
                : MsgCard.DisplayText(content, m.MessageType);
            stack.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = fg,
                FontSize = 14,
                LineHeight = 20,
                MaxWidth = 490,
            });
        }

        var bubble = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            Background = mine ? AccentBrush : Brushes.White,
            BorderBrush = mine ? AccentBrush : LineBrush,
            BorderThickness = new Thickness(1),
            Child = stack,
            ToolTip = UidEra.FmtTime(m.CreateTime) + " · msgId=" + m.ServerMsgId + " · type=" + m.MessageType,
            Tag = m,
        };
        bubble.MouseLeftButtonDown += (s, e) => { _selectedMsg = m; };
        bubble.ContextMenu = BuildContextMenu(m);
        outer.Children.Add(bubble);
        return outer;
    }

    private ContextMenu BuildContextMenu(Msg m)
    {
        var cm = new ContextMenu();
        bool mine = m.Sender == Im.SelfUid;

        MenuItem Make(string header, Action act)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (s, e) => act();
            return mi;
        }

        cm.Items.Add(Make("复制文本", () =>
        {
            try { Clipboard.SetText(MsgCard.DisplayText(m.EffectiveContent, m.MessageType)); } catch { }
        }));
        cm.Items.Add(Make("复制 JSON 原文", () =>
        {
            try { Clipboard.SetText(m.EffectiveContent ?? ""); } catch { }
        }));
        cm.Items.Add(Make("引用这条消息", () =>
        {
            _quote = m;
            _selectedMsg = m;
            UpdateQuoteBar();
            TxtInput.Focus();
        }));
        cm.Items.Add(Make("悄悄看（JSON / 解析 / 原图）", () =>
        {
            _selectedMsg = m;
            ShowPeek(m);
        }));
        cm.Items.Add(new Separator());
        cm.Items.Add(Make(mine ? "撤回这条消息" : "复制发送者 uid", () =>
        {
            if (mine) _ = RecallAsync(m);
            else { try { Clipboard.SetText(m.Sender.ToString()); } catch { } StatusMessage?.Invoke("已复制 uid " + m.Sender); }
        }));
        return cm;
    }

    private async Task LoadQuoteAsync(Msg m, TextBlock tb, Conv cv)
    {
        try
        {
            var r = await Im.FetchRefTextAsync(cv.ConversationId, cv.Type == 0 ? 1 : cv.Type, cv.ShortId, m.RefMsgId,
                (int)Math.Min(m.RefIndex, int.MaxValue), m.RefHint);
            Dispatcher.Invoke(() =>
            {
                if (r != null && !string.IsNullOrEmpty(r.Content))
                {
                    m.RefText = MsgCard.DisplayText(r.EffectiveContent, r.MessageType);
                    m.RefUid = r.Sender;
                    var t = m.RefText.Replace("\n", " ");
                    if (t.Length > 60) t = t[..60] + "…";
                    tb.Text = "↳ 引用：" + t;
                }
                else
                {
                    tb.Text = "↳ 引用：" + (string.IsNullOrEmpty(m.RefHint) ? "（原文已不可见）" : m.RefHint);
                }
            });
        }
        catch { }
    }

    private async Task LoadCardImageAsync(MsgCard card, System.Windows.Controls.Image img, TextBlock placeholder)
    {
        var path = await MediaCache.ResolveAsync(card);
        if (string.IsNullOrEmpty(path))
        {
            placeholder.Text = "[" + (card.Tag == "" ? "图片" : card.Tag) + "] " + card.Title + "（加载失败，可右键「悄悄看」查看原文）";
            return;
        }
        if (!ImageCanDecode(path))
        {
            placeholder.Text = "[图片] 解密得到 " + Path.GetExtension(path).TrimStart('.').ToUpperInvariant() + " 原图（WPF 不能直接显示）\n已缓存：" + path + "\n可用系统看图工具打开";
            return;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 480;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            img.Source = bmp;
            img.Tag = path;
            img.Visibility = Visibility.Visible;
            img.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { new ImageViewerWindow(path, card.Title) { Owner = Window.GetWindow(this) }.ShowDialog(); } catch { }
            };
            placeholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            placeholder.Text = "[图片] 解码失败（" + path + "）";
        }
    }

    private async Task LoadPlainThumbAsync(string url, System.Windows.Controls.Image img)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return;
        try
        {
            var path = await MediaCache.ResolvePlainAsync(url);
            if (string.IsNullOrEmpty(path) || !ImageCanDecode(path)) return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 300;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            img.Source = bmp;
            img.Tag = path;
            img.Visibility = Visibility.Visible;
            img.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { new ImageViewerWindow(path, "卡片封面") { Owner = Window.GetWindow(this) }.ShowDialog(); } catch { }
            };
        }
        catch { }
    }

    // ------------------------------------------------------------ 发送

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SendCurrentInputAsync();
        }
    }

    private async void OnSend(object sender, RoutedEventArgs e) => await SendCurrentInputAsync();

    private static string BuildTextContent(string text, Conv cv)
    {
        var m = Regex.Match(text, @"\[\[at:(\d+)\]\]");
        if (m.Success)
        {
            var clean = text.Replace(m.Value, "").Trim();
            return CardsLib.AtCard(clean, m.Groups[1].Value, cv.ConversationId);
        }
        return CardsLib.Text(text);
    }

    private async Task SendCurrentInputAsync()
    {
        if (_current == null || Im == null) { StatusMessage?.Invoke("请先选择会话"); return; }
        var text = (TxtInput.Text ?? "").Trim();
        if (text.Length == 0) return;
        if (InRiskCooldown()) return;
        var cv = _current;
        var content = BuildTextContent(text, cv);
        var quote = _quote;
        long refId = 0;
        int refType = 7;
        string refText = "", senderName = "";
        if (quote != null)
        {
            refId = quote.ServerMsgId;
            refType = quote.MessageType > 0 ? quote.MessageType : 7;
            refText = MsgCard.DisplayText(quote.EffectiveContent, quote.MessageType).Replace("\n", " ");
            if (refText.Length > 60) refText = refText[..60] + "…";
            senderName = Archive.NameOf(quote.Sender.ToString());
            if (senderName.Length == 0) senderName = quote.Sender == Im.SelfUid ? "我" : "";
        }

        TxtInput.IsEnabled = false;
        try
        {
            var sr = await SendHelper.SendAsync(Im, cv, content, CardsLib.MsgText, refId, refType, refText, senderName);
            // 8610 风控时 checkCode 也是 2，但去掉引用重发同样会被拦，只会多打一次请求
            if (!sr.Ok && sr.CheckCode == 2 && refId > 0 && !sr.IsRiskControlled)
            {
                sr = await SendHelper.SendAsync(Im, cv, content, CardsLib.MsgText, 0, 7, "", "");
                if (sr.Ok) StatusMessage?.Invoke("引用被服务端拒绝，已去掉引用重发");
            }
            if (!sr.Ok)
            {
                LogStore.Add("Send", "text failed: " + SendHelper.LogLine(sr));
                if (sr.IsRiskControlled)
                {
                    _riskCooldownUntil = DateTime.UtcNow.AddSeconds(60);
                    Engine?.PauseForRisk(); // 撞到风控时代聊也一起暂停，避免继续触发
                }
                StatusMessage?.Invoke(sr.IsRiskControlled
                    ? "发送被风控拦截（8610）：建议关闭 AI 代聊、暂停发送，养号 24 小时后再试"
                    : "发送失败：" + sr.FailureBrief);
                MessageBox.Show(Window.GetWindow(this), SendHelper.DescribeFailure(sr), "发送失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (sr.ServerMsgId > 0)
            {
                var local = new Msg
                {
                    ServerMsgId = sr.ServerMsgId,
                    Sender = Im.SelfUid,
                    MessageType = CardsLib.MsgText,
                    Content = content,
                    CreateTime = nowSec,
                    ConversationId = cv.ConversationId,
                    ConversationType = cv.Type,
                    ShortId = cv.ShortId,
                };
                if (refId > 0)
                {
                    local.RefMsgId = refId;
                    local.RefMsgType = refType;
                    local.RefText = refText;
                }
                Archive.ApplyKeep(local);
                Archive.SaveMessages(cv.ConversationId, new[] { local });
                MergeMessages(new[] { local });
                RenderAll();
                ScrollBottom();
            }
            cv.LastText = content;
            cv.LastTime = nowSec;
            cv.LastFromMe = true;
            var item = _all.FirstOrDefault(i => i.Cv.ConversationId == cv.ConversationId);
            if (item != null)
            {
                item.SetPreview(ConvItem.BuildPreview(cv));
                item.RefreshTime();
            }
            TxtInput.Clear();
            _quote = null;
            UpdateQuoteBar();
            StatusMessage?.Invoke("已发送 msgId=" + sr.ServerMsgId + (sr.ServerMsgId == 0 ? "（服务端未返回 id，稍后由轮询确认）" : ""));
            _ = RefreshAfterSendAsync();
        }
        finally
        {
            TxtInput.IsEnabled = true;
        }
    }

    private async Task RefreshAfterSendAsync()
    {
        await Task.Delay(1500);
        if (_current != null) await ReloadFromServerAsync(showStatus: false);
    }

    private void UpdateQuoteBar()
    {
        if (_quote == null)
        {
            QuoteBar.Visibility = Visibility.Collapsed;
            return;
        }
        var t = MsgCard.DisplayText(_quote.EffectiveContent, _quote.MessageType).Replace("\n", " ");
        if (t.Length > 40) t = t[..40] + "…";
        var who = _quote.Sender == Im?.SelfUid ? "我" : (Archive.NameOf(_quote.Sender.ToString()) is { Length: > 0 } n ? n : _quote.Sender.ToString());
        TxtQuote.Text = "引用 " + who + "：" + t;
        QuoteBar.Visibility = Visibility.Visible;
    }

    private void OnCancelQuote(object sender, RoutedEventArgs e)
    {
        _quote = null;
        UpdateQuoteBar();
    }

    private void OnInsertAt(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var defaultUid = _current.Type == 1 && _current.ToUserId > 0 ? _current.ToUserId.ToString() : "";
        var uid = PromptWindow.Ask(Window.GetWindow(this), "插入蓝字 @", "要 @ 的人的 uid（数字）", defaultUid,
            "插入后输入框里会出现 [[at:uid]]，发送时会生成 richTextInfos 蓝字卡（infoType=1，con_id=当前会话）。（单聊默认是对方 uid，群聊请填群成员的 uid）");
        if (string.IsNullOrEmpty(uid)) return;
        if (!long.TryParse(uid, out _)) { StatusMessage?.Invoke("uid 必须是数字"); return; }
        var token = "[[at:" + uid + "]] ";
        var pos = TxtInput.CaretIndex;
        if (pos < 0 || pos > TxtInput.Text.Length) pos = TxtInput.Text.Length;
        TxtInput.Text = TxtInput.Text.Insert(pos, token);
        TxtInput.CaretIndex = pos + token.Length;
        TxtInput.Focus();
    }

    private async void OnSendImage(object sender, RoutedEventArgs e)
    {
        if (_current == null || Im == null) { StatusMessage?.Invoke("请先选择会话"); return; }
        if (InRiskCooldown()) return;
        if (Store == null || string.IsNullOrEmpty(Store.Config.Cookie)) { StatusMessage?.Invoke("还没有登录（缺少 cookie）"); return; }
        var dlg = new OpenFileDialog
        {
            Title = "选择要发送的图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|所有文件|*.*",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var cv = _current;
        var name = Path.GetFileName(dlg.FileName);
        try
        {
            StatusMessage?.Invoke("上传图片中（STS → ApplyUploadInner → 上传 → CommitUploadInner）…");
            var bytes = await File.ReadAllBytesAsync(dlg.FileName);
            var up = await Uploader.ImageAsync(Store.Config.Cookie, bytes, name, Store.Config.Uid);
            if (!up.Ok)
            {
                StatusMessage?.Invoke("图片上传失败：" + up.Error);
                MessageBox.Show(Window.GetWindow(this), "图片上传失败：" + up.Error, "上传失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            bool gif = name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
            var content = "{\"aweType\":" + (gif ? 2703 : 2702) + ","
                          + "\"resource_url\":{\"oid\":\"" + CardsLib.Esc(up.Uri) + "\","
                          + "\"skey\":\"" + CardsLib.Esc(up.Skey) + "\","
                          + "\"md5\":\"" + CardsLib.Esc(up.Md5) + "\","
                          + "\"data_size\":" + bytes.Length + "},"
                          + "\"md5\":\"" + CardsLib.Esc(up.Md5) + "\","
                          + "\"from_gallery\":1,\"check_pics\":[]}";
            var sr = await SendHelper.SendAsync(Im, cv, content, 27);
            if (!sr.Ok)
            {
                LogStore.Add("Send", "image failed: " + SendHelper.LogLine(sr));
                if (sr.IsRiskControlled)
                {
                    _riskCooldownUntil = DateTime.UtcNow.AddSeconds(60);
                    Engine?.PauseForRisk();
                }
                StatusMessage?.Invoke(sr.IsRiskControlled ? "图片发送被风控拦截（8610）" : "图片发送失败：" + sr.FailureBrief);
                MessageBox.Show(Window.GetWindow(this), SendHelper.DescribeFailure(sr), "发送图片失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            cv.LastText = content;
            cv.LastTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            cv.LastFromMe = true;
            StatusMessage?.Invoke("图片已发送（" + name + "，msg_type=27，uri=" + up.Uri + "）");
            await Task.Delay(1600);
            if (_current?.ConversationId == cv.ConversationId) await ReloadFromServerAsync(showStatus: false);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("发送图片异常：" + ex.Message);
        }
    }

    // ------------------------------------------------------------ 工具栏动作

    private void OnProfile(object sender, RoutedEventArgs e)
    {
        if (_current == null || Im == null) { StatusMessage?.Invoke("请先选择会话"); return; }
        new ProfileWindow(Store, Im, _current) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void ShowPeek(Msg m)
    {
        if (m == null) return;
        new JsonPeekWindow(m, _current) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void OnPeekSelected(object sender, RoutedEventArgs e)
    {
        if (_current == null) { StatusMessage?.Invoke("请先选择会话"); return; }
        var m = _selectedMsg ?? _msgs.OrderByDescending(x => x.TimeMs).ThenByDescending(x => x.ServerMsgId).FirstOrDefault();
        if (m == null) { StatusMessage?.Invoke("当前会话还没有消息"); return; }
        ShowPeek(m);
    }

    private async void OnLoadOlder(object sender, RoutedEventArgs e)
    {
        if (_current == null || Im == null) return;
        var cv = _current;
        var candidates = _msgs.Where(m => m.IndexInConv > 0).Select(m => m.IndexInConv).ToList();
        if (candidates.Count == 0) { StatusMessage?.Invoke("没有可用的会话内序号（IndexInConv），无法继续往前翻"); return; }
        long minIdx = candidates.Min();
        if (minIdx <= 1) { StatusMessage?.Invoke("已经到最早了"); return; }
        try
        {
            var older = await Im.FetchHistoryAsync(cv.ConversationId, cv.Type == 0 ? 1 : cv.Type, cv.ShortId, minIdx, 50);
            if (older.Count == 0) { StatusMessage?.Invoke("没有更多历史消息了"); return; }
            MergeMessages(older);
            Archive.SaveMessages(cv.ConversationId, older);
            RenderAll();
            StatusMessage?.Invoke("已加载 " + older.Count + " 条更早的消息");
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("加载更早失败：" + ex.Message);
        }
    }

    private async void OnReloadHistory(object sender, RoutedEventArgs e) => await ReloadFromServerAsync(showStatus: true);

    private void OnHideConv(object sender, RoutedEventArgs e)
    {
        if (_current == null || Store == null) return;
        var cv = _current;
        Store.Config.HideConv(cv.ConversationId);
        Store.Save();
        var item = _all.FirstOrDefault(i => i.Cv.ConversationId == cv.ConversationId);
        if (item != null) _all.Remove(item);
        _current = null;
        _msgs.Clear();
        MsgPanel.Children.Clear();
        TxtChatTitle.Text = "请选择左侧会话";
        ApplyFilter();
        StatusMessage?.Invoke("已隐藏会话「" + cv.DisplayName() + "」（仅本地隐藏；设置页可清空隐藏名单）");
    }

    private async Task RecallAsync(Msg m)
    {
        if (_current == null || Im == null) return;
        if (m.ServerMsgId <= 0) return;
        var confirm = MessageBox.Show(Window.GetWindow(this), "撤回这条消息？（仅能撤回自己发送的、且在时限内的消息）", "撤回", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK) return;
        try
        {
            var sr = await Im.RecallMessageAsync(_current.ConversationId, _current.Type == 0 ? 1 : _current.Type, _current.ShortId, m.ServerMsgId);
            StatusMessage?.Invoke(sr.Ok ? "已撤回 msgId=" + m.ServerMsgId : "撤回失败：status=" + sr.Status + " checkCode=" + sr.CheckCode);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("撤回异常：" + ex.Message);
        }
    }

    private void ScrollBottom()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { MsgScroll.ScrollToEnd(); } catch { }
        }), DispatcherPriority.Background);
    }

    /// <summary>主窗口在切换账号/退出登录时调用。</summary>
    public void ResetAll()
    {
        _current = null;
        _quote = null;
        _selectedMsg = null;
        _msgs.Clear();
        _all.Clear();
        _filtered.Clear();
        MsgPanel.Children.Clear();
        TxtChatTitle.Text = "请选择左侧会话";
        TxtInput.Clear();
        UpdateQuoteBar();
    }
}
