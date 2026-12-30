using LookView.Core;

namespace LookView.Imaging;

/// <summary>Single entry point to turn any supported file into pixels, routing to core or offline extension packs.</summary>
public sealed class ImageLoader
{
    public const int DefaultMaxDimension = 12000;
    /// <summary>Neighbour preloading is limited to small static images decoded at this size.</summary>
    public const int PreloadMaxDimension = 4096;
    public const long PreloadMaxPixels = 12_000_000;

    private readonly AppPaths _paths;

    public ImageLoader(AppPaths paths) => _paths = paths;

    /// <summary>Returns paper-space layout names for a CAD file, or an empty list when unavailable.</summary>
    public List<string> ListCadLayouts(string path, CancellationToken ct = default)
    {
        var spec = FormatRegistry.Find(path);
        if (spec is null || spec.Pack != Packs.Cad) return new List<string>();
        var host = _paths.FindExtensionHost(spec.Pack);
        if (host is null) return new List<string>();
        return ExternalToolDecoder.ListCadLayouts(host, path, ct);
    }

    /// <summary>
    /// Cheap policy check for the neighbour preloader: only plainly static, reasonably small core images are cached.
    /// Large images (tiled pipeline) and animated GIF/WebP are excluded so one preload can never cost hundreds of MB.
    /// </summary>
    public static bool CanPreloadNeighbor(string path)
    {
        var spec = FormatRegistry.Find(path);
        if (spec is null || spec.Pack != Packs.Core) return false;
        if (AnimationDecoder.IsAnimationCandidate(path)) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".svg" or ".ico") return false;
        if (!SkiaDecoder.TryProbeSize(path, out int w, out int h)) return false;
        if (Math.Max(w, h) > PreloadMaxDimension) return false;
        if ((long)w * h > PreloadMaxPixels) return false;
        return true;
    }

    public ImageLoadResult Load(string path, int maxDimension = DefaultMaxDimension, string? cadLayout = null, string? theme = null, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return ImageLoadResult.Fail(LoadFailureKind.Cancelled, Loc.T("load.err.cancelled"));
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return ImageLoadResult.Fail(LoadFailureKind.NotFound, Loc.T("load.err.not_found"));
        }

        var spec = FormatRegistry.Find(path);
        if (spec is null)
        {
            return new ImageLoadResult { Status = LoadStatus.Unsupported, FailureKind = LoadFailureKind.Unsupported, Error = Loc.F("load.err.unsupported", Path.GetExtension(path)) };
        }

        if (spec.Pack == Packs.Core)
        {
            // Refuse decompression bombs / gigantic images before any full decode.
            if (SkiaDecoder.TryProbeSize(path, out int pw, out int ph) && (long)pw * ph > SkiaDecoder.MaxDecodePixels)
            {
                return ImageLoadResult.Fail(LoadFailureKind.TooLarge,
                    Loc.F("load.err.too_large", pw, ph, ((long)pw * ph / 1_000_000.0).ToString("0"), SkiaDecoder.MaxDecodePixels / 1_000_000));
            }
            if (AnimationDecoder.IsAnimationCandidate(path))
            {
                var anim = AnimationDecoder.TryDecode(path, maxDimension, ct);
                if (ct.IsCancellationRequested) return ImageLoadResult.Fail(LoadFailureKind.Cancelled, Loc.T("load.err.cancelled"));
                if (anim is not null && anim.IsAnimated)
                {
                    return ImageLoadResult.Ok(anim.Frames[0], spec.DisplayName, anim);
                }
            }
            if (SkiaDecoder.TryDecodeFile(path, maxDimension, out var pixels, out var error, out var kind) && pixels is not null)
            {
                return ImageLoadResult.Ok(pixels, spec.DisplayName);
            }
            return ImageLoadResult.Fail(kind == LoadFailureKind.None ? LoadFailureKind.Corrupted : kind, error ?? Loc.T("load.err.decode_failed"));
        }

        var host = _paths.FindExtensionHost(spec.Pack);
        if (host is null)
        {
            return new ImageLoadResult
            {
                Status = LoadStatus.NeedsExtensionPack,
                FailureKind = LoadFailureKind.NeedsExtensionPack,
                RequiredPack = spec.Pack,
                FormatName = spec.DisplayName,
                Error = Loc.F("pack.needed_title", Packs.DisplayName(spec.Pack)),
            };
        }

        if (ExternalToolDecoder.TryDecode(host, path, spec.Pack, maxDimension, cadLayout, theme, ct,
                out var extPixels, out var extError, out var extKind) && extPixels is not null)
        {
            return ImageLoadResult.Ok(extPixels, spec.DisplayName);
        }

        return ImageLoadResult.Fail(extKind == LoadFailureKind.None ? LoadFailureKind.DecoderFailed : extKind, extError ?? Loc.T("load.err.ext_decode_failed"));
    }
}
