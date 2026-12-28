using LookView.Core;

namespace LookView.Imaging;

/// <summary>Decoded pixels in premultiplied BGRA8888, top-down, ready for WriteableBitmap.</summary>
public sealed class DecodedPixels
{
    public byte[] Bgra { get; }
    public int Width { get; }
    public int Height { get; }
    public string Decoder { get; }

    public DecodedPixels(byte[] bgra, int width, int height, string decoder)
    {
        Bgra = bgra;
        Width = width;
        Height = height;
        Decoder = decoder;
    }
}

public enum LoadStatus
{
    Ok = 0,
    Unsupported = 1,
    NeedsExtensionPack = 2,
    Failed = 3,
}

public sealed class ImageLoadResult
{
    public LoadStatus Status { get; init; }
    public DecodedPixels? Pixels { get; init; }
    public string? Error { get; init; }
    public string? RequiredPack { get; init; }
    public string? Decoder { get; init; }
    public string? FormatName { get; init; }

    /// <summary>Present for animated GIF / WebP; Pixels then holds frame 0.</summary>
    public AnimationData? Animation { get; init; }

    public static ImageLoadResult Ok(DecodedPixels pixels, string formatName, AnimationData? animation = null) => new()
    {
        Status = LoadStatus.Ok,
        Pixels = pixels,
        Decoder = pixels.Decoder,
        FormatName = formatName,
        Animation = animation,
    };

    public static ImageLoadResult Fail(string error) => new() { Status = LoadStatus.Failed, Error = error };
}

public sealed record ExifEntry(string Label, string Value);
