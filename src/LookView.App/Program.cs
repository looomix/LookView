using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using LookView.App.Services;
using LookView.Core;

namespace LookView.App;

internal static class Program
{
    public static string[] StartupArgs { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--render" or "--help" or "-h")
        {
            Cli.AttachParentConsole();
            if (args[0] == "--render") return Cli.RunRender(args);
            Cli.PrintHelp();
            return 0;
        }

        StartupArgs = args;
        var paths = AppPaths.Create();
        paths.EnsureDataDirectories();
        Log.Attach(paths);
        Log.Info($"LookView 启动：base={paths.BaseDir} portable={paths.IsPortable} version={AppInfo.Version}");

        // Language: --lang=<code> wins and is persisted; otherwise saved setting; otherwise system locale.
        try
        {
            var store = new SettingsStore(paths);
            var settings = store.Load();
            string? langArg = args.FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))?[7..];
            if (!string.IsNullOrWhiteSpace(langArg))
            {
                settings.Language = Loc.Normalize(langArg);
                store.Save(settings);
                Loc.SetLanguage(settings.Language);
            }
            else
            {
                Loc.SetLanguage(string.IsNullOrWhiteSpace(settings.Language) ? Loc.DetectFromSystem() : settings.Language);
            }
        }
        catch
        {
            Loc.SetLanguage(Loc.DetectFromSystem());
        }

        // Last-resort crash guards: log everything instead of dying silently.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("未处理的异常", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Warn("后台任务异常: " + e.Exception.GetBaseException().Message);
            e.SetObserved();
        };

        using var instance = SingleInstance.Acquire(args,
            path => Dispatcher.UIThread.Post(() => App.NotifyExternalOpen(path)),
            () => Dispatcher.UIThread.Post(() => App.NotifyExternalActivate()),
            code => Dispatcher.UIThread.Post(() => App.NotifyExternalLanguage(code)));
        if (!instance.IsPrimary)
        {
            if (instance.Forwarded)
            {
                Log.Info("已有实例在运行，已转发打开请求");
            }
            else
            {
                Log.Warn("已有实例在运行，但无法连接到它的窗口");
                try
                {
                    MessageBoxW(IntPtr.Zero, "LookView 已经在运行，但暂时无法连接它的窗口。\n请稍等片刻后再试一次。", "LookView", 0x40);
                }
                catch { /* ignore */ }
            }
            return 0;
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Error("启动失败", ex);
            try
            {
                MessageBoxW(IntPtr.Zero, "LookView 启动失败：\n" + ex.Message + "\n\n日志：" + Path.Combine(paths.LogDir, "lookview.log"), "LookView", 0x10);
            }
            catch
            {
                // ignore
            }
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
