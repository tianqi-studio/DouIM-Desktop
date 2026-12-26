using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DouIM.Core.Cards;
using DouIM.Core.Media;
using DouIM.Core.Protocol;
using DouIM.Core.Profile;

namespace DouIM.App.Views;

/// <summary>
/// 「悄悄看」窗口：消息原始 JSON 原文 + 卡片解析（含撤回原文、位置坐标、问答/仅看一次原文、加密原图入口）。
/// </summary>
public sealed class JsonPeekWindow : Window
{
    private readonly Msg _msg;
    private readonly MsgCard _card;
    private readonly string _raw;

    public JsonPeekWindow(Msg msg, Conv conv)
    {
        _msg = msg;
        var raw = msg.EffectiveContent ?? "";
        _raw = raw;
        try { _card = MsgCard.Of(raw, msg.MessageType); } catch { _card = new MsgCard(); }

        Title = "悄悄看 · 消息原文与解析";
        Width = 720;
        Height = 680;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BgBrush");

        var root = new DockPanel { Margin = new Thickness(14) };
        var top = new StackPanel();
        var head = new TextBlock
        {
            Text = (msg.Recalled ? "【已撤回 · 本地防撤回保留原文】" : "消息原文") + "   msgId=" + msg.ServerMsgId + "   type=" + msg.MessageType
                   + "   时间=" + UidEra.FmtDay(msg.CreateTime) + (conv != null ? "   会话=" + conv.DisplayName() : ""),
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        top.Children.Add(head);

        var parsed = BuildParsedInfo();
        if (parsed.Length > 0)
        {
            top.Children.Add(new TextBlock
            {
                Text = parsed,
                Foreground = (Brush)Application.Current.FindResource("SubBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                LineHeight = 19,
            });
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        var btnCopy = new Button { Content = "复制 JSON 原文", Style = (Style)Application.Current.FindResource("GhostButton") };
        btnCopy.Click += (s, e) => { try { Clipboard.SetText(_raw); } catch { } };
        buttons.Children.Add(btnCopy);

        if (_card.HasImg || !string.IsNullOrEmpty(_card.Img) || _card.CanDecrypt())
        {
            var btnImg = new Button { Content = "打开图片（自动解密）", Style = (Style)Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
            btnImg.Click += async (s, e) =>
            {
                btnImg.IsEnabled = false;
                try
                {
                    var path = await MediaCache.ResolveAsync(_card);
                    if (string.IsNullOrEmpty(path)) { MessageBox.Show(this, "没有拿到可显示的图片（可能链接过期或 skey 不匹配）", "悄悄看"); return; }
                    new ImageViewerWindow(path, "悄悄看 · 原图（已解密）") { Owner = this }.ShowDialog();
                }
                finally { btnImg.IsEnabled = true; }
            };
            buttons.Children.Add(btnImg);
        }
        var btnClose = new Button { Content = "关闭", Style = (Style)Application.Current.FindResource("GhostButton"), Margin = new Thickness(8, 0, 0, 0) };
        btnClose.Click += (s, e) => Close();
        buttons.Children.Add(btnClose);
        top.Children.Add(buttons);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var box = new TextBox
        {
            Text = Pretty(raw),
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            Background = Brushes.White,
            Padding = new Thickness(10),
        };
        root.Children.Add(box);
        Content = root;
    }

    private string BuildParsedInfo()
    {
        var parts = new List<string>();
        if (_card.Kind != MsgCard.KindNone)
            parts.Add("卡片：" + _card.Tag + " · " + _card.Title + (string.IsNullOrEmpty(_card.Sub) ? "" : " · " + _card.Sub));
        if (!string.IsNullOrEmpty(_card.Skey)) parts.Add("skey=" + _card.Skey + "（AES-256-GCM，IV=密文前 12 字节）");
        if (!string.IsNullOrEmpty(_card.Origin)) parts.Add("origin(HEIC)=" + Shorten(_card.Origin, 110));
        if (!string.IsNullOrEmpty(_card.Large)) parts.Add("large(WebP)=" + Shorten(_card.Large, 110));
        if (!string.IsNullOrEmpty(_card.Thumb)) parts.Add("thumb=" + Shorten(_card.Thumb, 110));
        if (!string.IsNullOrEmpty(_card.Img) && !_card.Img.StartsWith("data:")) parts.Add("img=" + Shorten(_card.Img, 110));
        if (!string.IsNullOrEmpty(_card.Img) && _card.Img.StartsWith("data:")) parts.Add("内嵌图：data URL，长度 " + _card.Img.Length);

        var raw = _raw ?? "";
        // 位置卡片坐标
        var lat = Regex.Match(raw, "\"lat\"\\s*:\\s*(-?[0-9]+(?:\\.[0-9]+)?)");
        var lng = Regex.Match(raw, "\"lng\"\\s*:\\s*(-?[0-9]+(?:\\.[0-9]+)?)");
        if (lat.Success && lng.Success)
            parts.Add("位置坐标：lat=" + lat.Groups[1].Value + "  lng=" + lng.Groups[1].Value + "（高德/腾讯地图可直接打开）");
        if (raw.Contains("question") || raw.Contains("quiz") || raw.Contains("answer") || raw.Contains("默契"))
            parts.Add("检测到问答类卡片字段（question/answer/quiz），答案原文见下方 JSON");
        if (raw.Contains("once") || raw.Contains("仅看一次") || raw.Contains("read_once") || raw.Contains("burn"))
            parts.Add("检测到「仅看一次 / 阅后即焚」类字段：本条原文已被本地存档，可随时回看");
        if (_msg.RefMsgId > 0)
            parts.Add("引用：refMsgId=" + _msg.RefMsgId + " status=" + _msg.RefStatus + " " + ImClient.RefWhy(_msg.RefStatus));
        return string.Join("\n", parts);
    }

    private static string Pretty(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "（空）";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch
        {
            return raw;
        }
    }

    private static string Shorten(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "…");
}
