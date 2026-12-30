using System.Text.Json;

namespace LookView.Core;

public sealed class AppSettings
{
    public SortMode SortMode { get; set; } = SortMode.Name;
    public bool LoopNavigation { get; set; } = true;
    public bool ShowInfoPanel { get; set; } = true;
    /// <summary>Ask before moving a file to the recycle bin.</summary>
    public bool ConfirmDelete { get; set; } = true;
    /// <summary>Show small key-cap badges on toolbar buttons.</summary>
    public bool ShowShortcutBadges { get; set; } = true;
    public string BackgroundMode { get; set; } = "checker"; // checker | dark | black | light
    /// <summary>UI language code (zh-Hans, zh-Hant, en, ko, ja, ru, de, fr, es, ar); empty = auto/system.</summary>
    public string Language { get; set; } = "";
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    /// <summary>Last window position in pixels; null when never saved (first run or corrupt).</summary>
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool Maximized { get; set; }
    public bool AlwaysOnTop { get; set; }
    public string? LastFolder { get; set; }
    public List<string> RecentFiles { get; set; } = new();

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 8) RecentFiles.RemoveRange(8, RecentFiles.Count - 8);
    }

    /// <summary>Drops entries whose files no longer exist. Returns true when the list changed (caller should save).</summary>
    public bool PruneRecent()
    {
        return RecentFiles.RemoveAll(p => !File.Exists(p)) > 0;
    }

    public bool RemoveRecent(string path)
    {
        return RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public bool ClearRecent()
    {
        if (RecentFiles.Count == 0) return false;
        RecentFiles.Clear();
        return true;
    }
}

/// <summary>Small hand-written JSON store so it stays safe under NativeAOT trimming (no reflection serializers).</summary>
public sealed class SettingsStore
{
    private readonly AppPaths _paths;

    public SettingsStore(AppPaths paths) => _paths = paths;

    public AppSettings Load()
    {
        var settings = new AppSettings();
        try
        {
            if (!File.Exists(_paths.SettingsFile)) return settings;
            using var doc = JsonDocument.Parse(File.ReadAllText(_paths.SettingsFile));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return settings;

            settings.SortMode = ReadEnum(root, "sortMode", SortMode.Name);
            settings.LoopNavigation = ReadBool(root, "loopNavigation", true);
            settings.ShowInfoPanel = ReadBool(root, "showInfoPanel", true);
            settings.ConfirmDelete = ReadBool(root, "confirmDelete", true);
            settings.ShowShortcutBadges = ReadBool(root, "showShortcutBadges", true);
            settings.BackgroundMode = ReadString(root, "backgroundMode", "checker") ?? "checker";
            settings.Language = ReadString(root, "language", "") ?? "";
            settings.WindowWidth = ReadDouble(root, "windowWidth", 1280);
            settings.WindowHeight = ReadDouble(root, "windowHeight", 820);
            settings.WindowX = ReadInt(root, "windowX");
            settings.WindowY = ReadInt(root, "windowY");
            settings.Maximized = ReadBool(root, "maximized", false);
            settings.AlwaysOnTop = ReadBool(root, "alwaysOnTop", false);
            settings.LastFolder = ReadString(root, "lastFolder", null);
            if (root.TryGetProperty("recentFiles", out var recent) && recent.ValueKind == JsonValueKind.Array)
            {
                settings.RecentFiles = recent.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Take(8)
                    .ToList();
            }
            // Guard values against corrupt files.
            settings.WindowWidth = Math.Clamp(settings.WindowWidth, 720, 10000);
            settings.WindowHeight = Math.Clamp(settings.WindowHeight, 480, 10000);
            if (settings.WindowX is < -32000 or > 32000) settings.WindowX = null;
            if (settings.WindowY is < -32000 or > 32000) settings.WindowY = null;
            if (settings.WindowX is null || settings.WindowY is null) { settings.WindowX = null; settings.WindowY = null; }
            if (settings.BackgroundMode is not ("checker" or "dark" or "black" or "light"))
                settings.BackgroundMode = "checker";
            if (!string.IsNullOrWhiteSpace(settings.Language))
                settings.Language = Loc.Normalize(settings.Language);
        }
        catch (Exception ex)
        {
            Log.Warn("读取设置失败，使用默认值: " + ex.Message);
            return new AppSettings();
        }
        return settings;
    }

    public void Save(AppSettings s)
    {
        try
        {
            _paths.EnsureDataDirectories();
            var tmp = _paths.SettingsFile + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("sortMode", s.SortMode.ToString());
                w.WriteBoolean("loopNavigation", s.LoopNavigation);
                w.WriteBoolean("showInfoPanel", s.ShowInfoPanel);
                w.WriteBoolean("confirmDelete", s.ConfirmDelete);
                w.WriteBoolean("showShortcutBadges", s.ShowShortcutBadges);
                w.WriteString("backgroundMode", s.BackgroundMode);
                w.WriteString("language", s.Language ?? "");
                w.WriteNumber("windowWidth", Math.Round(s.WindowWidth));
                w.WriteNumber("windowHeight", Math.Round(s.WindowHeight));
                if (s.WindowX is int wx) w.WriteNumber("windowX", wx); else w.WriteNull("windowX");
                if (s.WindowY is int wy) w.WriteNumber("windowY", wy); else w.WriteNull("windowY");
                w.WriteBoolean("maximized", s.Maximized);
                w.WriteBoolean("alwaysOnTop", s.AlwaysOnTop);
                if (s.LastFolder is null) w.WriteNull("lastFolder"); else w.WriteString("lastFolder", s.LastFolder);
                w.WriteStartArray("recentFiles");
                foreach (var p in s.RecentFiles) w.WriteStringValue(p);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            File.Move(tmp, _paths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("保存设置失败: " + ex.Message);
        }
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback)
        => root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private static double ReadDouble(JsonElement root, string name, double fallback)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : fallback;

    private static int? ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)Math.Round(d) : null;

    private static string? ReadString(JsonElement root, string name, string? fallback)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : fallback;

    private static SortMode ReadEnum(JsonElement root, string name, SortMode fallback)
    {
        if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && Enum.TryParse<SortMode>(v.GetString(), true, out var mode) && Enum.IsDefined(mode))
        {
            return mode;
        }
        return fallback;
    }
}
