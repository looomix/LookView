namespace LookView.Core;

/// <summary>Product metadata shown in the title bar, about dialog and CLI.</summary>
public static class AppInfo
{
    public const string Name = "LookView";
    public const string Version = "0.3.1";
    public const string DisplayName = "专业看图";
    public const string Tagline = "专业、轻快、开源无广告的看图器";
    public const string ProjectUrl = "https://github.com/looomix/LookView";
    public const string ReleasesUrl = "https://github.com/looomix/LookView/releases";
    public const string ContactEmail = "wu011111@gmail.com";

    /// <summary>Full "关于" text shared by the about dialog and the settings About page (single source of truth).</summary>
    public static string BuildAboutText(AppPaths paths)
    {
        string mode = paths.IsPortable ? Loc.T("settings.portable.on") : Loc.T("settings.portable.off");
        return Loc.F("about.body", Version, mode, paths.DataDir, paths.ExtensionsDir,
            Path.Combine(paths.LogDir, "lookview.log"), ContactEmail);
    }
}