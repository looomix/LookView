namespace LookView.Core;

/// <summary>Resolves application data locations. Portable mode is enabled by placing portable.flag next to the exe.</summary>
public sealed class AppPaths
{
    public string BaseDir { get; }
    public bool IsPortable { get; }
    public string DataDir { get; }
    public string SettingsFile { get; }
    public string CacheDir { get; }
    public string ExtensionsDir { get; }
    public string LogDir { get; }

    private AppPaths(string baseDir, bool portable)
    {
        BaseDir = baseDir;
        IsPortable = portable;
        DataDir = portable
            ? Path.Combine(baseDir, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LookView");
        SettingsFile = Path.Combine(DataDir, "settings.json");
        CacheDir = Path.Combine(DataDir, "cache");
        ExtensionsDir = Path.Combine(baseDir, "extensions");
        LogDir = Path.Combine(DataDir, "logs");
    }

    public static AppPaths Create()
    {
        var baseDir = NormalizeBaseDir(AppContext.BaseDirectory);
        var portable = File.Exists(Path.Combine(baseDir, "portable.flag"));
        return new AppPaths(baseDir, portable);
    }

    /// <summary>Creates a portable layout rooted at an arbitrary directory (used by tests and tooling).</summary>
    public static AppPaths CreatePortable(string baseDir) => new(NormalizeBaseDir(baseDir), portable: true);

    /// <summary>Creates paths for an installed directory (portable if portable.flag is present).</summary>
    public static AppPaths CreateAt(string baseDir)
    {
        var full = NormalizeBaseDir(baseDir);
        return new AppPaths(full, File.Exists(Path.Combine(full, "portable.flag")));
    }

    /// <summary>Strips trailing separators but keeps a drive/share root such as <c>C:\</c> intact.</summary>
    private static string NormalizeBaseDir(string baseDir)
    {
        string full = Path.GetFullPath(baseDir);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length <= root.Length ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public string? FindExtensionHost(string pack)
    {
        var exe = pack switch
        {
            Packs.Raster => "LookView.Ext.Raster.exe",
            Packs.Cad => "LookView.Ext.Cad.exe",
            _ => null,
        };
        if (exe is null) return null;
        var path = Path.Combine(ExtensionsDir, pack, exe);
        return File.Exists(path) ? path : null;
    }

    public bool IsPackInstalled(string pack)
    {
        if (pack == Packs.Core) return true;
        return FindExtensionHost(pack) is not null;
    }

    public void EnsureDataDirectories()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogDir);
    }
}
