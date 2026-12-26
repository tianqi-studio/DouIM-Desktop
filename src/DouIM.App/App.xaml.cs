using System.Windows;
using System.Windows.Threading;
using DouIM.Core;

namespace DouIM.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        try
        {
            var win = new MainWindow();
            MainWindow = win;
            win.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败：" + ex.Message + "\n\n" + ex.StackTrace, "DouIM Desktop", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogStore.Add("App", "未处理异常: " + e.Exception.Message);
        MessageBox.Show("发生错误：" + e.Exception.Message, "DouIM Desktop", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
