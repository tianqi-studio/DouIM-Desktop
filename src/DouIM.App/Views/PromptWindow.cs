using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DouIM.App.Views;

/// <summary>极简输入对话框（用于输入 @ 的 uid 等）。</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _box = new() { Height = 32, Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
    public string Value { get; private set; } = "";

    public PromptWindow(string title, string label, string initial = "", string hint = "")
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _box.Text = initial ?? "";

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_box);
        if (!string.IsNullOrEmpty(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                Margin = new Thickness(0, 6, 0, 0),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(122, 130, 145)),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "确定", Padding = new Thickness(16, 5, 16, 5) };
        var cancel = new Button { Content = "取消", Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (s, e) => { Value = _box.Text.Trim(); DialogResult = true; };
        cancel.Click += (s, e) => { DialogResult = false; };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);
        panel.Children.Add(bar);
        Content = panel;
        Loaded += (s, e) => { _box.Focus(); _box.SelectAll(); };
        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { Value = _box.Text.Trim(); DialogResult = true; }
            else if (e.Key == Key.Escape) DialogResult = false;
        };
    }

    public static string Ask(Window owner, string title, string label, string initial = "", string hint = "")
    {
        var w = new PromptWindow(title, label, initial, hint) { Owner = owner };
        return w.ShowDialog() == true ? w.Value : null;
    }
}
