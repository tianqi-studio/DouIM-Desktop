using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DouIM.Core.Profile;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.App.Views;

/// <summary>资料卡：加好友时间 / 注册时间（uid 推算 + 服务端真值）/ 群创建时间 / 归属地 / 在线状态 / 未读数 等。</summary>
public sealed class ProfileWindow : Window
{
    private readonly ConfigStore _store;
    private readonly ImClient _im;
    private readonly Conv _cv;
    private readonly StackPanel _panel = new() { Margin = new Thickness(18, 14, 18, 14) };
    private readonly List<(string Label, TextBlock Tb)> _rows = new();

    public ProfileWindow(ConfigStore store, ImClient im, Conv cv)
    {
        _store = store;
        _im = im;
        _cv = cv;
        Title = "资料 · " + cv.DisplayName();
        Width = 540;
        Height = 640;
        MinWidth = 460;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BgBrush");

        var scroll = new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 8, 14, 12) };
        var btnCopy = new Button { Content = "复制全部", Style = (Style)Application.Current.FindResource("GhostButton") };
        btnCopy.Click += (s, e) =>
        {
            var all = string.Join("\n", _rows.Select(r => r.Label + "：" + r.Tb.Text));
            try { Clipboard.SetText(all); } catch { }
            btnCopy.Content = "已复制";
        };
        var btnClose = new Button { Content = "关闭", Style = (Style)Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        btnClose.Click += (s, e) => Close();
        bar.Children.Add(btnCopy);
        bar.Children.Add(btnClose);

        var root = new DockPanel();
        var title = new TextBlock
        {
            Text = (cv.Type == 2 ? "群聊资料" : "对话资料") + " · " + cv.DisplayName(),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(18, 14, 18, 0),
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
        };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(scroll);
        Content = root;
        Loaded += async (s, e) => await FillAsync();
    }

    private TextBlock AddRow(string label, string value)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock
        {
            Text = label,
            Foreground = (Brush)Application.Current.FindResource("SubBrush"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var v = new TextBlock
        {
            Text = value ?? "",
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
        _panel.Children.Add(grid);
        _rows.Add((label, v));
        return v;
    }

    private void SetRow(string label, string value)
    {
        foreach (var r in _rows)
        {
            if (r.Label == label) { r.Tb.Text = value ?? ""; return; }
        }
    }

    private async Task FillAsync()
    {
        var cv = _cv;
        var cookie = _store.Config.Cookie ?? "";
        try
        {
            if (cv.Type == 2)
            {
                AddRow("群昵称", string.IsNullOrEmpty(cv.GroupName) ? cv.DisplayName() : cv.GroupName);
                AddRow("conversation_id", cv.ConversationId);
                AddRow("short_id", cv.ShortId != 0 ? cv.ShortId.ToString() : "（拿不到）");
                AddRow("sec_uid", string.IsNullOrEmpty(cv.SecUid) ? (string.IsNullOrEmpty(cv.SecConvId) ? "（这个群没有）" : cv.SecConvId) : cv.SecUid);
                var owner = cv.OwnerName;
                if (string.IsNullOrEmpty(owner) && cv.OwnerUid > 0) owner = Archive.NameOf(cv.OwnerUid.ToString());
                if (string.IsNullOrEmpty(owner)) owner = cv.OwnerUid > 0 ? "uid " + cv.OwnerUid : "（拿不到）";
                AddRow("群主", owner + (cv.OwnerUid > 0 ? "（" + cv.OwnerUid + "）" : ""));
                AddRow("群创建时间", cv.CreateTime > 0 ? UidEra.FmtDay(cv.CreateTime) : "（拿不到）");
                AddRow("成员数", cv.Members > 0 ? cv.Members.ToString() : "（拿不到）");
                var unreadTb = AddRow("未读数", "查询中…");
                var onlineTb = AddRow("在线状态", "查询中…");
                var membersTb = AddRow("成员列表", "拉取中…");
                AddRow("本地消息数", Archive.CountMessages(cv.ConversationId).ToString());
                AddRow("本地存档", cv.Archived ? "已解散/服务端未返回 · 本地存档 " + cv.ArchivedCount + " 条" : "正常");

                try
                {
                    int unread = await _im.FetchUnreadAsync(cv);
                    unreadTb.Text = unread.ToString();
                }
                catch { unreadTb.Text = "（查询失败）"; }

                try
                {
                    var members = await _im.FetchMembersAsync(cv, 200);
                    if (members.Count == 0)
                    {
                        onlineTb.Text = "（接口未返回成员，在线状态拿不到）";
                        membersTb.Text = "（空）";
                    }
                    else
                    {
                        int online = members.Count(m => m.OnlineStatus > 0);
                        onlineTb.Text = "在线 " + online + " / " + members.Count + "（cmd 605 Participant.field 30）";
                        membersTb.Text = string.Join("\n", members.Select(m =>
                            (m.Owner ? "★ " : "") + m.Name + "  (uid " + m.Uid + ")" +
                            (m.OnlineStatus > 0 ? "  [在线]" : "  [离线/未知]") + "  role=" + m.Role));
                    }
                }
                catch (Exception ex)
                {
                    onlineTb.Text = "（查询失败：" + ex.Message + "）";
                    membersTb.Text = "";
                }
                return;
            }

            // ---- 单聊 ----
            AddRow("昵称", string.IsNullOrEmpty(cv.Name) ? "（拿不到）" : cv.Name);
            AddRow("uid", cv.ToUserId > 0 ? cv.ToUserId.ToString() : "（拿不到）");
            var regionTb = AddRow("IP 归属地", "查询中…");
            var dyTb = AddRow("抖音号", string.IsNullOrEmpty(cv.DouyinId) ? "（查询中…）" : cv.DouyinId);
            AddRow("注册时间", UidEra.Of(cv.ToUserId, cv.ShortId).Text());
            AddRow("加好友时间", cv.CreateTime > 0 ? UidEra.FmtDay(cv.CreateTime) : "（拿不到）");
            var unreadTb2 = AddRow("未读数", "查询中…");
            AddRow("在线状态", "（单聊接口不下发，群聊用 605 的 Participant.field 30）");
            AddRow("sec_uid", string.IsNullOrEmpty(cv.SecUid) ? "（拿不到）" : cv.SecUid);
            AddRow("conversation_id", cv.ConversationId);
            AddRow("本地消息数", Archive.CountMessages(cv.ConversationId).ToString());

            try
            {
                int unread = await _im.FetchUnreadAsync(cv);
                unreadTb2.Text = unread.ToString();
            }
            catch { unreadTb2.Text = "（查询失败）"; }

            PeerInfo peer = null;
            try { peer = await ProfileApi.PeerInfoAsync(cv.ToUserId, cv.SecUid, cookie); }
            catch (Exception ex) { DouIM.Core.LogStore.Add("Profile", "peerInfo 失败: " + ex.Message); }

            if (peer == null)
            {
                regionTb.Text = "（拿不到）";
                return;
            }
            var region = peer.IpLocationV2;
            if (string.IsNullOrEmpty(region)) region = peer.IpLocation;
            if (string.IsNullOrEmpty(region)) region = ProfileApi.RegionName(peer.Region);
            regionTb.Text = string.IsNullOrEmpty(region) ? "（拿不到）" : region;
            if (!string.IsNullOrEmpty(peer.UniqueId)) dyTb.Text = peer.UniqueId;
            if (string.IsNullOrEmpty(cv.Name) && !string.IsNullOrEmpty(peer.Nickname)) SetRow("昵称", peer.Nickname);
            SetRow("注册时间", UidEra.Best(cv.ToUserId, cv.ShortId, peer.RegisterTime).Text());
        }
        catch (Exception ex)
        {
            AddRow("错误", ex.Message);
        }
    }
}
