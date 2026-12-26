using System.Windows;
using System.Windows.Controls;
using DouIM.Core;

namespace DouIM.App.Views;

public partial class LogsView : UserControl
{
    private bool _hooked;
    private readonly List<string> _lines = new();
    private const int MaxView = 900;

    public LogsView()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_hooked)
        {
            LogStore.OnLine += OnLine;
            _hooked = true;
        }
        LoadTail();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_hooked)
        {
            LogStore.OnLine -= OnLine;
            _hooked = false;
        }
    }

    private void OnLine(string line)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _lines.Add(line);
            if (_lines.Count > MaxView) _lines.RemoveRange(0, _lines.Count - MaxView);
            TxtLog.AppendText(line + "\n");
            if (TxtLog.Text.Length > 420000) TxtLog.Text = string.Join("\n", _lines) + "\n";
            if (ChkAuto.IsChecked == true) TxtLog.ScrollToEnd();
        }));
    }

    private void LoadTail()
    {
        _lines.Clear();
        _lines.AddRange(LogStore.Tail(600));
        TxtLog.Text = _lines.Count > 0 ? string.Join("\n", _lines) + "\n" : "";
        TxtLog.ScrollToEnd();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => LoadTail();

    private void OnClearView(object sender, RoutedEventArgs e)
    {
        _lines.Clear();
        TxtLog.Clear();
    }
}
