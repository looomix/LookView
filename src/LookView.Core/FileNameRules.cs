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
        if (string.IsNullOrWhiteSpace(input)) return "文件名不能为空";

        var name = input.Trim();
        var originalExt = Path.GetExtension(originalName);

        foreach (var ch in name)
        {
            if (ch < 32) return "文件名不能包含控制字符";
            if (InvalidChars.IndexOf(ch) >= 0) return "文件名不能包含 \\ / : * ? \" < > | 这些字符";
        }
        if (name.EndsWith('.')) return "文件名不能以点结尾（Windows 会忽略结尾的点）";
        if (name.EndsWith(' ')) return "文件名不能以空格结尾";

        // "a" → keep the original extension; "a.jpg" stays as typed.
        if (!Path.HasExtension(name)) name += originalExt;
        if (string.IsNullOrEmpty(Path.GetExtension(name))) return "文件名缺少扩展名";

        if (name.Length > MaxLength) return $"文件名过长（最多 {MaxLength} 个字符，当前 {name.Length}）";
        if (IsReservedDeviceName(name)) return $"“{name.Split('.')[0]}” 是 Windows 保留的设备名，不能用作文件名";

        normalized = name;
        return null;
    }

    public static bool ChangesExtension(string originalName, string newName)
        => !string.Equals(Path.GetExtension(originalName), Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase);
}
