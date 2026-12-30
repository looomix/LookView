using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LookView.App.Views;
using LookView.Core;

namespace LookView.App;

public partial class App : Application
{
    public static MainWindow? Main { get; private set; }

    public static void NotifyExternalOpen(string path) => Main?.OpenFromExternal(path);

    public static void NotifyExternalActivate() => Main?.BringToFront();

    public static void NotifyExternalLanguage(string code) => Main?.ApplyExternalLanguage(code);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // UI-thread exceptions are logged and surfaced as a toast instead of terminating the app mid-browse.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Log.Error("UI 线程未处理异常", e.Exception);
                // 主窗口尚未成功创建时不要吞掉异常，否则会留下没有界面的僵尸进程。
                e.Handled = Main is not null;
                try { Main?.HandleUnexpectedException(e.Exception); } catch { /* ignore */ }
            };

            var window = new MainWindow();
            Main = window;
            desktop.MainWindow = window;
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
