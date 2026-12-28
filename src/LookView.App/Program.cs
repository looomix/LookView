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
        if (args.Length > 0 && args[0] == "--render")
            return Cli.RunRender(args);

        if (args.Length > 0 && (args[0] == "--help" || args[0] == "-h"))
        {
            Cli.PrintHelp();
            return 0;
        }

        StartupArgs = args;
        var paths = AppPaths.Create();
        paths.EnsureDataDirectories();
        Log.Attach(paths);
        Log.Info($"LookView 启动：base={paths.BaseDir} portable={paths.IsPortable} version={AppInfo.Version}");

        using var instance = SingleInstance.Acquire(args, path =>
        {
            Dispatcher.UIThread.Post(() => App.NotifyExternalOpen(path));
        });
        if (!instance.IsPrimary)
        {
            Log.Info("已有实例在运行，已转发打开请求");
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
