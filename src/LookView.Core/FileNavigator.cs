using System.Runtime.InteropServices;

namespace LookView.Core;

/// <summary>Folder-scoped file list with natural sorting and wrap-around navigation.</summary>
public sealed class FileNavigator
{
    private readonly List<string> _files;
    public string Directory { get; }

    private FileNavigator(string directory, List<string> files)
    {
        Directory = directory;
        _files = files;
    }

    public IReadOnlyList<string> Files => _files;
    public int Count => _files.Count;

    public static FileNavigator Load(string directory, SortMode sortMode)
    {
        var files = new List<string>();
        try
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.System | FileAttributes.Hidden,
            };
            foreach (var path in System.IO.Directory.EnumerateFiles(directory, "*", opts))
            {
                if (FormatRegistry.IsKnown(path)) files.Add(path);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"枚举目录失败 {directory}: {ex.Message}");
        }

        Sort(files, sortMode);
        return new FileNavigator(directory, files);
    }

    /// <summary>Builds an ad-hoc list from explicitly opened files (e.g. multi-select open or multi-file drop).</summary>
    public static FileNavigator FromFiles(string directory, IEnumerable<string> files, SortMode sortMode)
    {
        var list = files
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Sort(list, sortMode);
        return new FileNavigator(directory, list);
    }

    public static void Sort(List<string> files, SortMode sortMode)
    {
        switch (sortMode)
        {
            case SortMode.Modified:
                files.Sort((a, b) =>
                {
                    int c = SafeLastWrite(a).CompareTo(SafeLastWrite(b));
                    return c != 0 ? c : NaturalComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b));
                });
                break;
            case SortMode.Size:
                files.Sort((a, b) =>
                {
                    long sa = SafeLength(a), sb = SafeLength(b);
                    int c = sa.CompareTo(sb);
                    return c != 0 ? c : NaturalComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b));
                });
                break;
            default:
                files.Sort((a, b) => NaturalComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b)));
                break;
        }
    }

    private static DateTime SafeLastWrite(string p) { try { return File.GetLastWriteTimeUtc(p); } catch { return DateTime.MinValue; } }
    private static long SafeLength(string p) { try { return new FileInfo(p).Length; } catch { return 0; } }

    public int IndexOf(string path) => _files.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Index of the neighbour in direction delta (+1 next, -1 prev). Returns -1 when at the end and loop is off.</summary>
    public int NeighbourIndex(int fromIndex, int delta, bool loop)
    {
        if (_files.Count == 0) return -1;
        // No current item in the list (e.g. current file is hidden/excluded): enter from the matching edge.
        if (fromIndex < 0) return delta >= 0 ? 0 : _files.Count - 1;
        var i = fromIndex + delta;
        if (loop)
        {
            i %= _files.Count;
            if (i < 0) i += _files.Count;
            return i;
        }
        return i >= 0 && i < _files.Count ? i : -1;
    }

    public string? FileAt(int index) => index >= 0 && index < _files.Count ? _files[index] : null;

    public void Remove(string path)
    {
        var i = IndexOf(path);
        if (i >= 0) _files.RemoveAt(i);
    }
}

/// <summary>Natural filename ordering (Explorer style) via shlwapi!StrCmpLogicalW, with a managed fallback.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        try
        {
            return StrCmpLogicalW(x, y);
        }
        catch
        {
            return CompareFallback(x, y);
        }
    }

    private static int CompareFallback(string x, string y)
    {
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                // Compare digit runs by significant length then lexicographically: no overflow on very long numbers.
                int si = i, sj = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var dx = x.AsSpan(si, i - si).TrimStart('0');
                var dy = y.AsSpan(sj, j - sj).TrimStart('0');
                if (dx.Length != dy.Length) return dx.Length.CompareTo(dy.Length);
                int dc = dx.SequenceCompareTo(dy);
                if (dc != 0) return dc;
            }
            else
            {
                int c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
