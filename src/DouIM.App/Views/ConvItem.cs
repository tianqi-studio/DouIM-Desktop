using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using DouIM.Core.Cards;
using DouIM.Core.Profile;
using DouIM.Core.Protocol;

namespace DouIM.App.Views;

/// <summary>会话列表项（供 ListBox DataTemplate 绑定）。</summary>
public sealed class ConvItem : INotifyPropertyChanged
{
    public Conv Cv { get; private set; }
    private string _preview;
    private int _unread;
    private ImageSource _avatar;

    public ConvItem(Conv cv)
    {
        Cv = cv;
        _unread = cv.Unread;
        _preview = BuildPreview(cv);
    }

    public string Title => Cv.DisplayName();
    public string Initial => string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1).ToUpperInvariant();
    public string TimeText => UidEra.FmtTime(Cv.LastTime);
    public string Preview => _preview;

    public int Unread
    {
        get => _unread;
        set
        {
            if (_unread == value) return;
            _unread = value;
            OnPropertyChanged(nameof(Unread));
            OnPropertyChanged(nameof(UnreadText));
            OnPropertyChanged(nameof(UnreadVisibility));
        }
    }

    public string UnreadText => _unread > 99 ? "99+" : _unread.ToString();
    public Visibility UnreadVisibility => _unread > 0 ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource AvatarImage
    {
        get => _avatar;
        set
        {
            _avatar = value;
            OnPropertyChanged(nameof(AvatarImage));
        }
    }

    /// <summary>已经下载成功/尝试过的头像地址（避免每轮刷新都重复下载同一张）。</summary>
    public string AvatarTriedUrl { get; set; } = "";
    public string AvatarLoadedUrl { get; set; } = "";

    public void UpdateCv(Conv cv)
    {
        Cv = cv;
        _preview = BuildPreview(cv);
        if (cv.Unread != _unread) { _unread = cv.Unread; OnPropertyChanged(nameof(Unread)); OnPropertyChanged(nameof(UnreadText)); OnPropertyChanged(nameof(UnreadVisibility)); }
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Initial));
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(Preview));
    }

    public void SetPreview(string preview)
    {
        _preview = preview ?? "";
        OnPropertyChanged(nameof(Preview));
    }

    public void RefreshTime() => OnPropertyChanged(nameof(TimeText));

    public static string BuildPreview(Conv cv)
    {
        if (string.IsNullOrEmpty(cv.LastText)) return "";
        if (ImClient.IsRecalled(cv.LastText)) return (cv.LastFromMe ? "我: " : "") + "（撤回了一条消息）";
        var t = MsgCard.PlainText(cv.LastText);
        if (string.IsNullOrWhiteSpace(t)) t = MsgCard.DisplayText(cv.LastText, 0);
        if (t == "（空消息）") t = "";
        t = (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (t.Length > 28) t = t[..28] + "…";
        return (cv.LastFromMe ? "我: " : "") + t;
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
