using System.Text;

namespace LookView.Core;

public static class Log
{
    private static readonly object Gate = new();
    private static AppPaths? _paths;

    public static void Attach(AppPaths paths) => _paths = paths;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            if (_paths is null) return;
            lock (Gate)
            {
                Directory.CreateDirectory(_paths.LogDir);
                var file = Path.Combine(_paths.LogDir, "lookview.log");
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1_000_000)
                {
                    var old = Path.Combine(_paths.LogDir, "lookview.old.log");
                    File.Move(file, old, overwrite: true);
                }
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(file, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
