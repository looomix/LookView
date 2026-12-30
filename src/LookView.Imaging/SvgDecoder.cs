using System.Runtime.InteropServices;
using LookView.Core;
using SkiaSharp;

namespace LookView.Imaging;

/// <summary>Rasterises SVG files to a bitmap with Svg.Skia.</summary>
public static class SvgDecoder
{
    public static bool TryDecode(string path, int maxDimension, out DecodedPixels? result, out string? error)
    {
        result = null;
        error = null;
        try
        {
            using var svg = new Svg.Skia.SKSvg();
            svg.Load(path);
            var picture = svg.Picture;
            if (picture is null)
            {
                error = Loc.T("load.err.svg_empty");
                return false;
            }

            var cull = picture.CullRect;
            float logicalW = float.IsFinite(cull.Width) && cull.Width > 0.5f && cull.Width < 1_000_000f ? cull.Width : 1024f;
            float logicalH = float.IsFinite(cull.Height) && cull.Height > 0.5f && cull.Height < 1_000_000f ? cull.Height : 1024f;
            float scale = 1f;
            float longest = Math.Max(logicalW, logicalH);
            if (maxDimension > 0 && longest > maxDimension) scale = maxDimension / longest;
            // Render small SVGs at least at 2x so they look crisp when zoomed, within the cap.
            if (scale == 1f && longest < 1024f) scale = Math.Min(2f, (maxDimension > 0 ? maxDimension : 4096) / longest);

            int outW = Math.Max(1, (int)MathF.Ceiling(logicalW * scale));
            int outH = Math.Max(1, (int)MathF.Ceiling(logicalH * scale));
            if (maxDimension > 0 && Math.Max(outW, outH) > maxDimension)
            {
                float clamp = (float)maxDimension / Math.Max(outW, outH);
                outW = Math.Max(1, (int)(outW * clamp));
                outH = Math.Max(1, (int)(outH * clamp));
            }

            using var bmp = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(outW / logicalW, outH / logicalH);
                canvas.Translate(-cull.Left, -cull.Top);
                canvas.DrawPicture(picture);
                canvas.Flush();
            }

            int rowBytes = outW * 4;
            var bytes = new byte[rowBytes * outH];
            var ptr = bmp.GetPixels();
            if (bmp.RowBytes == rowBytes)
            {
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
            }
            else
            {
                for (int y = 0; y < outH; y++) Marshal.Copy(ptr + y * bmp.RowBytes, bytes, y * rowBytes, rowBytes);
            }
            result = new DecodedPixels(bytes, outW, outH, "Svg.Skia");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
