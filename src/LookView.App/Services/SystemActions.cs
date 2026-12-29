using System.Diagnostics;
using LookView.Core;

namespace LookView.App.Services;

/// <summary>Small OS shell helpers (Explorer, default apps, URLs). Failures are logged, never thrown.</summary>
public static class SystemActions
{
    /// <summary>Opens a folder in Explorer (created first when <paramref name="create"/> is true).</summary>
    public static void OpenFolder(string dir, bool create = false)
    {
        try
        {
            if (create) Directory.CreateDirectory(dir);
            if (!Directory.Exists(dir)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开目录失败: " + ex.Message);
        }
    }

    /// <summary>Opens Explorer with the given file selected (falls back to opening its folder).</summary>
    public static void RevealInExplorer(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                var d = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(d)) OpenFolder(d);
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + filePath + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("定位文件失败: " + ex.Message);
        }
    }

    /// <summary>Opens a file with the system default program (used for the log file).</summary>
    public static bool OpenPath(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("打开文件失败: " + ex.Message);
            return false;
        }
    }

    /// <summary>Opens a URL in the user's browser (only ever called from an explicit user click).</summary>
    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("打开链接失败: " + ex.Message); }
    }

    /// <summary>Opens Windows Settings → Apps → Default apps.</summary>
    public static void OpenDefaultAppsSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("打开系统设置失败: " + ex.Message); }
    }
}
