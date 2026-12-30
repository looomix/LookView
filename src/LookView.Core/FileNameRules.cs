namespace LookView.Core;

/// <summary>
/// Pure, OS-independent validation rules for renaming files on Windows
/// (explicit invalid character set, reserved device names, trailing dots/spaces).
/// </summary>
public static class FileNameRules
{
    public const int MaxLength = 255;
    private const string InvalidChars = "\\/:*?\"<>|";

    private static readonly HashSet<string> ReservedDeviceNames = BuildReserved();

    private static HashSet<string> BuildReserved()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
        for (int i = 1; i <= 9; i++)
        {
            set.Add("COM" + i);
            set.Add("LPT" + i);
        }
        return set;
    }

    public static bool IsReservedDeviceName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        // Windows treats "CON.txt" the same as "CON": only the part before the first dot matters.
        int dot = name.IndexOf('.');
        var stem = (dot >= 0 ? name[..dot] : name).TrimEnd();
        return ReservedDeviceNames.Contains(stem);
    }

    /// <summary>
    /// Validates user input for a rename. Returns a user-facing error or null when valid.
    /// When the input has no extension the original extension is appended (written to <paramref name="normalized"/>).
    /// </summary>
    public static string? Validate(string? input, string originalName, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(input)) return Loc.T("rename.err.empty");

        var name = input.Trim();
        var originalExt = Path.GetExtension(originalName);

        foreach (var ch in name)
        {
            if (ch < 32) return Loc.T("rename.err.control");
            if (InvalidChars.IndexOf(ch) >= 0) return Loc.T("rename.err.invalid_chars");
        }
        if (name.EndsWith('.')) return Loc.T("rename.err.trailing_dot");

        // "a" → keep the original extension; "a.jpg" stays as typed.
        if (!Path.HasExtension(name)) name += originalExt;
        if (string.IsNullOrEmpty(Path.GetExtension(name))) return Loc.T("rename.err.no_ext");

        if (name.Length > MaxLength) return Loc.F("rename.err.too_long", MaxLength, name.Length);
        if (IsReservedDeviceName(name)) return Loc.F("rename.err.reserved", name.Split('.')[0]);

        normalized = name;
        return null;
    }

    public static bool ChangesExtension(string originalName, string newName)
        => !string.Equals(Path.GetExtension(originalName), Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase);
}
