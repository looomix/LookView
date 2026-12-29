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

/// <summary>Why a load did not produce pixels; used by the UI to explain the problem and offer the right next step.</summary>
public enum LoadFailureKind
{
    None = 0,
    NotFound = 1,
    Unsupported = 2,
    NeedsExtensionPack = 3,
    /// <summary>The image exceeds the safety pixel limit and was refused before decoding.</summary>
    TooLarge = 4,
    /// <summary>The file could not be parsed as the expected image format (damaged / truncated / not really that format).</summary>
    Corrupted = 5,
    /// <summary>No read permission, or the file is locked by another process.</summary>
    AccessDenied = 6,
    /// <summary>An extension host (CAD / professional formats) took too long and was stopped.</summary>
    Timeout = 7,
    Cancelled = 8,
    DecoderFailed = 9,
    /// <summary>The offline extension host failed or could not be started.</summary>
    ExtensionHost = 10,
}

public sealed class ImageLoadResult
{
    public LoadStatus Status { get; init; }
    public LoadFailureKind FailureKind { get; init; }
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

    public static ImageLoadResult Fail(string error) => Fail(LoadFailureKind.DecoderFailed, error);

    public static ImageLoadResult Fail(LoadFailureKind kind, string error) => new()
    {
        Status = LoadStatus.Failed,
        FailureKind = kind,
        Error = error,
    };
}

public sealed record ExifEntry(string Label, string Value);
