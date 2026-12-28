using LookView.Core;

namespace LookView.Imaging;

/// <summary>Single entry point to turn any supported file into pixels, routing to core or offline extension packs.</summary>
public sealed class ImageLoader
{
    public const int DefaultMaxDimension = 12000;

    private readonly AppPaths _paths;

    public ImageLoader(AppPaths paths) => _paths = paths;

    /// <summary>Returns paper-space layout names for a CAD file, or an empty list when unavailable.</summary>
    public List<string> ListCadLayouts(string path)
    {
        var spec = FormatRegistry.Find(path);
        if (spec is null || spec.Pack != Packs.Cad) return new List<string>();
        var host = _paths.FindExtensionHost(spec.Pack);
        if (host is null) return new List<string>();
        return ExternalToolDecoder.ListCadLayouts(host, path);
    }

    public ImageLoadResult Load(string path, int maxDimension = DefaultMaxDimension, string? cadLayout = null, string? theme = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return ImageLoadResult.Fail("文件不存在或无法访问");
        }

        var spec = FormatRegistry.Find(path);
        if (spec is null)
        {
            return new ImageLoadResult
            {
                Status = LoadStatus.Unsupported,
                Error = $"暂不支持该格式：{Path.GetExtension(path)}",
            };
        }

        if (spec.Pack == Packs.Core)
        {
            if (AnimationDecoder.IsAnimationCandidate(path))
            {
                var anim = AnimationDecoder.TryDecode(path, maxDimension);
                if (anim is not null && anim.IsAnimated)
                {
                    return ImageLoadResult.Ok(anim.Frames[0], spec.DisplayName, anim);
                }
            }
            if (SkiaDecoder.TryDecodeFile(path, maxDimension, out var pixels, out var error) && pixels is not null)
            {
                return ImageLoadResult.Ok(pixels, spec.DisplayName);
            }
            return ImageLoadResult.Fail(error ?? "解码失败");
        }

        var host = _paths.FindExtensionHost(spec.Pack);
        if (host is null)
        {
            return new ImageLoadResult
            {
                Status = LoadStatus.NeedsExtensionPack,
                RequiredPack = spec.Pack,
                FormatName = spec.DisplayName,
                Error = $"打开 {spec.DisplayName} 需要安装「{Packs.DisplayName(spec.Pack)}」",
            };
        }

        if (ExternalToolDecoder.TryDecode(host, path, spec.Pack, maxDimension, out var extPixels, out var extError, cadLayout, theme) && extPixels is not null)
        {
            return ImageLoadResult.Ok(extPixels, spec.DisplayName);
        }

        return ImageLoadResult.Fail(extError ?? "扩展包解码失败");
    }
}
