namespace LookView.Core;

public enum SortMode
{
    Name = 0,
    Modified = 1,
    Size = 2,
}

/// <summary>Description of one image/document format handled by core or by an offline extension pack.</summary>
public sealed record FormatSpec(string Extension, string DisplayName, string Pack);

public static class Packs
{
    public const string Core = "core";
    public const string Raster = "Raster";
    public const string Cad = "Cad";

    public static string DisplayName(string pack) => pack switch
    {
        Raster => Loc.T("packs.raster_name"),
        Cad => Loc.T("packs.cad_name"),
        _ => Loc.T("packs.core_name"),
    };

    public static string Description(string pack) => pack switch
    {
        Raster => "TIFF / PSD / HEIC / AVIF / JXL / EXR / RAW",
        Cad => "DWG / DXF",
        _ => "JPEG / PNG / GIF / WebP / BMP / ICO / SVG",
    };
}

public static class FormatRegistry
{
    private static readonly Dictionary<string, FormatSpec> Map = Build();

    private static Dictionary<string, FormatSpec> Build()
    {
        var list = new List<FormatSpec>();

        void Add(string pack, string display, params string[] exts)
        {
            foreach (var e in exts)
            {
                list.Add(new FormatSpec(e, display, pack));
            }
        }

        // Built into the lightweight core (SkiaSharp + Svg.Skia).
        Add(Packs.Core, "JPEG 图片", ".jpg", ".jpeg", ".jpe", ".jfif");
        Add(Packs.Core, "PNG 图片", ".png");
        Add(Packs.Core, "BMP 图片", ".bmp");
        Add(Packs.Core, "GIF 图片", ".gif");
        Add(Packs.Core, "WebP 图片", ".webp");
        Add(Packs.Core, "ICO 图标", ".ico");
        Add(Packs.Core, "SVG 矢量图", ".svg");

        // Optional offline extension pack: professional raster formats.
        Add(Packs.Raster, "TIFF 图片", ".tif", ".tiff");
        Add(Packs.Raster, "Photoshop 文档", ".psd", ".psb");
        Add(Packs.Raster, "HEIC 图片", ".heic", ".heif");
        Add(Packs.Raster, "AVIF 图片", ".avif");
        Add(Packs.Raster, "JPEG XL 图片", ".jxl");
        Add(Packs.Raster, "OpenEXR 图片", ".exr");
        Add(Packs.Raster, "Radiance HDR 图片", ".hdr");
        Add(Packs.Raster, "TGA 图片", ".tga");
        Add(Packs.Raster, "DDS 贴图", ".dds");
        Add(Packs.Raster, "QOI 图片", ".qoi");
        Add(Packs.Raster, "相机 RAW", ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".dng",
            ".raf", ".orf", ".rw2", ".pef", ".srw", ".raw", ".3fr", ".erf", ".kdc", ".mrw", ".x3f");

        // Optional offline extension pack: CAD drawings.
        Add(Packs.Cad, "AutoCAD 图纸 (DWG)", ".dwg");
        Add(Packs.Cad, "AutoCAD 交换格式 (DXF)", ".dxf");

        return list.ToDictionary(x => x.Extension, StringComparer.OrdinalIgnoreCase);
    }

    public static FormatSpec? Find(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return null;
        return Map.TryGetValue(ext, out var spec) ? spec : null;
    }

    public static bool IsKnown(string path) => Find(path) is not null;

    /// <summary>Localized display name for a format spec (e.g. "JPEG 图片" / "JPEG image").</summary>
    public static string LocalizedDisplayName(FormatSpec? spec)
    {
        if (spec is null) return Loc.T("fmt.unknown");
        string raw = spec.DisplayName;
        if (raw == "Photoshop 文档") return Loc.T("fmt.psd");
        if (raw == "DDS 贴图") return Loc.T("fmt.dds");
        if (raw == "相机 RAW") return Loc.T("fmt.raw");
        if (raw.StartsWith("AutoCAD 图纸", StringComparison.Ordinal)) return Loc.T("fmt.dwg");
        if (raw.StartsWith("AutoCAD 交换格式", StringComparison.Ordinal)) return Loc.T("fmt.dxf");
        if (raw.EndsWith(" 图片", StringComparison.Ordinal)) return Loc.F("fmt.image", raw[..^3]);
        if (raw.EndsWith(" 图标", StringComparison.Ordinal)) return Loc.F("fmt.icon", raw[..^3]);
        if (raw.EndsWith(" 矢量图", StringComparison.Ordinal)) return Loc.F("fmt.vector", raw[..^4]);
        if (raw.EndsWith(" 图纸", StringComparison.Ordinal)) return Loc.F("fmt.drawing", raw[..^3]);
        return raw;
    }

    public static IReadOnlyCollection<string> AllExtensions => Map.Keys;

    public static string OpenDialogPatterns()
    {
        var exts = Map.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(x => "*" + x);
        return string.Join(";", exts);
    }
}
