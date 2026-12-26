using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DouIM.App.Views;

/// <summary>全屏看图窗口（鼠标滚轮缩放 / 适应窗口 / 原尺寸）。</summary>
public sealed class ImageViewerWindow : Window
{
    private readonly Image _img = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly ScrollViewer _scroll = new() { Background = Brushes.Transparent, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private double _zoom = 1.0;

    public ImageViewerWindow(string path, string caption = "")
    {
        Title = "全屏看图 · DouIM";
        Width = 1020;
        Height = 760;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(16, 18, 22));

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(Path.GetFullPath(path));
                bmp.EndInit();
                bmp.Freeze();
                _img.Source = bmp;
            }
            catch
            {
                caption = (caption ?? "") + "（图片无法解码）";
            }
        }
        _img.LayoutTransform = _scale;

        var root = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };
        bar.Children.Add(MkButton("适应窗口", (s, e) => FitWindow()));
        bar.Children.Add(MkButton("原尺寸 100%", (s, e) => ActualSize()));
        bar.Children.Add(MkButton("放大 +", (s, e) => ApplyZoom(1.25)));
        bar.Children.Add(MkButton("缩小 −", (s, e) => ApplyZoom(0.8)));
        bar.Children.Add(MkButton("关闭", (s, e) => Close()));

        var cap = new TextBlock
        {
            Text = (caption ?? "") + (string.IsNullOrEmpty(path) ? "" : "   " + Path.GetFileName(path)),
            Foreground = Brushes.LightGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var barWrap = new DockPanel();
        DockPanel.SetDock(bar, Dock.Left);
        barWrap.Children.Add(bar);
        barWrap.Children.Add(cap);
        DockPanel.SetDock(barWrap, Dock.Top);
        root.Children.Add(barWrap);
        _scroll.Content = _img;
        root.Children.Add(_scroll);
        Content = root;

        KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
        MouseWheel += (s, e) => ApplyZoom(e.Delta > 0 ? 1.15 : 1 / 1.15);
    }

    private static Button MkButton(string text, RoutedEventHandler handler)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4), Cursor = Cursors.Hand };
        b.Click += handler;
        return b;
    }

    private void FitWindow()
    {
        _zoom = 1.0;
        _scale.ScaleX = _scale.ScaleY = 1.0;
        _img.Stretch = Stretch.Uniform;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    private void ActualSize()
    {
        _zoom = 1.0;
        _scale.ScaleX = _scale.ScaleY = 1.0;
        _img.Stretch = Stretch.None;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
    }

    private void ApplyZoom(double factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 0.1, 8.0);
        _scale.ScaleX = _scale.ScaleY = _zoom;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
    }
}
