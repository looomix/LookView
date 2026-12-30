using System.Runtime.InteropServices;
using LookView.Core;
using SkiaSharp;

namespace LookView.Imaging;

/// <summary>Core decoder for everyday raster formats using SkiaSharp (JPEG, PNG, GIF, WebP, BMP, ICO) plus SVG via Svg.Skia.</summary>
public static class SkiaDecoder
{
    /// <summary>Hard safety cap: images with more pixels than this are refused before any full decode (250 MP ≈ 1 GB BGRA).</summary>
    public const long MaxDecodePixels = 250_000_000;

    /// <summary>Reads only the image header (cheap, no pixel allocation). Returns raw (un-rotated) dimensions.</summary>
    public static bool TryProbeSize(string path, out int width, out int height)
    {
        width = height = 0;
        try
        {
            using var fs = File.OpenRead(path);
            using var stream = new SKManagedStream(fs, disposeManagedStream: false);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return false;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0) return false;
            width = w;
            height = h;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryDecodeFile(string path, int maxDimension, out DecodedPixels? result, out string? error)
        => TryDecodeFile(path, maxDimension, out result, out error, out _);

    public static bool TryDecodeFile(string path, int maxDimension, out DecodedPixels? result, out string? error, out LoadFailureKind kind)
    {
        result = null;
        error = null;
        kind = LoadFailureKind.None;
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".svg")
            {
                bool svgOk = SvgDecoder.TryDecode(path, maxDimension, out result, out error);
                if (!svgOk) kind = LoadFailureKind.Corrupted;
                return svgOk;
            }

            // Refuse absurdly large images up front (decompression bombs, gigantic PNG/BMP) before opening pixel buffers.
            if (TryProbeSize(path, out int pw, out int ph) && (long)pw * ph > MaxDecodePixels)
            {
                error = Loc.F("load.err.too_large", pw, ph, ((long)pw * ph / 1_000_000.0).ToString("0"), MaxDecodePixels / 1_000_000);
                kind = LoadFailureKind.TooLarge;
                return false;
            }

            using (var fs = File.OpenRead(path))
            {
                if (TryDecodeStream(fs, maxDimension, out result, out error, out kind)) return true;
                if (kind == LoadFailureKind.TooLarge) return false;
            }

            // Fallback: independent decode straight from disk (never rewinds the native codec stream).
            using var bmp = SKBitmap.Decode(path);
            if (bmp is null)
            {
                error ??= Loc.T("load.err.decode_failed");
                if (kind == LoadFailureKind.None) kind = LoadFailureKind.Corrupted;
                return false;
            }
            kind = LoadFailureKind.None;
            return FinishFromBitmap(bmp, maxDimension, out result);
        }
        catch (UnauthorizedAccessException)
        {
            result = null;
            error = Loc.T("load.err.no_permission");
            kind = LoadFailureKind.AccessDenied;
            return false;
        }
        catch (IOException ex)
        {
            result = null;
            error = Loc.F("load.err.io_error", ex.Message);
            kind = LoadFailureKind.AccessDenied;
            return false;
        }
        catch (Exception ex)
        {
            result = null;
            error = ex.Message;
            kind = LoadFailureKind.DecoderFailed;
            return false;
        }
    }

    public static bool TryDecodeBytes(byte[] data, int maxDimension, out DecodedPixels? result, out string? error)
    {
        result = null;
        error = null;
        try
        {
            using (var ms = new MemoryStream(data, writable: false))
            {
                if (TryDecodeStream(ms, maxDimension, out result, out error, out var kind)) return true;
                // Honour the decompression-bomb cap instead of falling through to the unguarded fallback decode.
                if (kind == LoadFailureKind.TooLarge) { result = null; return false; }
            }
            using var bmp = SKBitmap.Decode(data);
            if (bmp is null)
            {
                error ??= Loc.T("load.err.decode_failed");
                return false;
            }
            return FinishFromBitmap(bmp, maxDimension, out result);
        }
        catch (Exception ex)
        {
            result = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool FinishFromBitmap(SKBitmap bmp, int maxDimension, out DecodedPixels? result)
    {
        SKBitmap normalised = Normalise(bmp);
        SKBitmap? ownedNormalised = ReferenceEquals(normalised, bmp) ? null : normalised;
        SKBitmap final = normalised;
        SKBitmap? resized = null;
        try
        {
            if (maxDimension > 0 && Math.Max(normalised.Width, normalised.Height) > maxDimension)
            {
                double scale = (double)maxDimension / Math.Max(normalised.Width, normalised.Height);
                int tw = Math.Max(1, (int)Math.Round(normalised.Width * scale));
                int th = Math.Max(1, (int)Math.Round(normalised.Height * scale));

                resized = normalised.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High);
                if (resized is null)
                {
                    // Manual high-quality scale via canvas as a last resort.
                    resized = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul));
                    using var canvas = new SKCanvas(resized);
                    canvas.Clear(SKColors.Transparent);
                    using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                    canvas.DrawBitmap(normalised, new SKRect(0, 0, tw, th), paint);
                }
                final = resized;
            }

            result = new DecodedPixels(ExtractBgra(final), final.Width, final.Height, "Skia");
            return true;
        }
        finally
        {
            resized?.Dispose();
            ownedNormalised?.Dispose();
        }
    }

    private static bool TryDecodeStream(Stream source, int maxDimension, out DecodedPixels? result, out string? error, out LoadFailureKind kind)
    {
        result = null;
        error = null;
        kind = LoadFailureKind.None;
        using var stream = new SKManagedStream(source, disposeManagedStream: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            error = Loc.T("load.err.bad_codec");
            kind = LoadFailureKind.Corrupted;
            return false;
        }

        SKSizeI dims = new(codec.Info.Width, codec.Info.Height);
        if (dims.Width <= 0 || dims.Height <= 0)
        {
            error = Loc.T("load.err.bad_size");
            kind = LoadFailureKind.Corrupted;
            return false;
        }
        if ((long)dims.Width * dims.Height > MaxDecodePixels)
        {
            error = Loc.F("load.err.too_large", dims.Width, dims.Height, ((long)dims.Width * dims.Height / 1_000_000.0).ToString("0"), MaxDecodePixels / 1_000_000);
            kind = LoadFailureKind.TooLarge;
            return false;
        }

        if (maxDimension > 0 && Math.Max(dims.Width, dims.Height) > maxDimension)
        {
            var scale = (float)maxDimension / Math.Max(dims.Width, dims.Height);
            int desiredW = Math.Max(1, (int)MathF.Round(dims.Width * scale));
            int desiredH = Math.Max(1, (int)MathF.Round(dims.Height * scale));
            var scaled = codec.GetScaledDimensions(scale);

            // Some codecs (e.g. PNG) report their native size when they cannot scale natively.
            // Only use the codec's suggestion when it actually respects maxDimension and is close to the target.
            bool supported = scaled.Width > 0 && scaled.Height > 0
                && Math.Max(scaled.Width, scaled.Height) <= maxDimension
                && Math.Abs(scaled.Width - desiredW) <= Math.Max(2, desiredW / 20)
                && Math.Abs(scaled.Height - desiredH) <= Math.Max(2, desiredH / 20);

            dims = supported ? scaled : new SKSizeI(desiredW, desiredH);
        }

        var info = new SKImageInfo(dims.Width, dims.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmp = new SKBitmap(info);
        var code = codec.GetPixels(info, bmp.GetPixels());
        if (code is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            error = Loc.F("load.err.codec_result", code);
            kind = LoadFailureKind.DecoderFailed;
            return false;
        }

        var final = ApplyOrigin(bmp, codec.EncodedOrigin);
        try
        {
            result = new DecodedPixels(ExtractBgra(final), final.Width, final.Height, "Skia");
            return true;
        }
        finally
        {
            if (!ReferenceEquals(final, bmp)) final.Dispose();
        }
    }

    private static SKBitmap Normalise(SKBitmap src)
    {
        if (src.ColorType == SKColorType.Bgra8888 && src.AlphaType == SKAlphaType.Premul) return src;
        var info = new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var dst = new SKBitmap(info);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    /// <summary>Applies the EXIF orientation encoded in the file so callers always get an upright image.</summary>
    internal static SKBitmap ApplyOrigin(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return src;

        int w = src.Width, h = src.Height;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var dst = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(dst))
        {
            canvas.Clear(SKColors.Transparent);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: // mirror horizontally
                    canvas.Translate(w, 0);
                    canvas.Scale(-1, 1);
                    break;
                case SKEncodedOrigin.BottomRight: // rotate 180
                    canvas.Translate(w, h);
                    canvas.RotateDegrees(180);
                    break;
                case SKEncodedOrigin.BottomLeft: // mirror vertically
                    canvas.Translate(0, h);
                    canvas.Scale(1, -1);
                    break;
                case SKEncodedOrigin.LeftTop: // transpose
                    canvas.RotateDegrees(90);
                    canvas.Scale(1, -1);
                    break;
                case SKEncodedOrigin.RightTop: // rotate 90 CW
                    canvas.Translate(h, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom: // transverse
                    canvas.Translate(h, 0);
                    canvas.RotateDegrees(90);
                    canvas.Translate(w, 0);
                    canvas.Scale(-1, 1);
                    break;
                case SKEncodedOrigin.LeftBottom: // rotate 270 CW
                    canvas.Translate(0, w);
                    canvas.RotateDegrees(-90);
                    break;
            }
            canvas.DrawBitmap(src, 0, 0);
            canvas.Flush();
        }
        return dst;
    }

    private static byte[] ExtractBgra(SKBitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int rowBytes = w * 4;
        var bytes = new byte[rowBytes * h];
        var ptr = bmp.GetPixels();
        if (ptr == IntPtr.Zero) throw new InvalidOperationException(Loc.T("load.err.empty_pixels"));
        if (bmp.RowBytes == rowBytes)
        {
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(ptr + y * bmp.RowBytes, bytes, y * rowBytes, rowBytes);
            }
        }
        return bytes;
    }
}
