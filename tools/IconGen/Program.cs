// Builds a multi-resolution app.ico (and a 256px app.png) from a square source PNG or SVG.
// Usage: IconGen <source.png|source.svg> <output.ico> <output-256.png>
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;
using Svg.Skia;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: IconGen <source.png|source.svg> <output.ico> <output-256.png>");
    return 2;
}

string srcPath = args[0], icoPath = args[1], pngPath = args[2];
SKBitmap? src;
if (srcPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
{
    // Vector source: rasterise at 1536px, then treat like a square RGBA bitmap.
    using var svg = new SKSvg();
    svg.Load(srcPath);
    var picture = svg.Picture;
    if (picture is null)
    {
        Console.Error.WriteLine("cannot load svg source");
        return 1;
    }
    var cull = picture.CullRect;
    const int rasterDim = 1536;
    src = new SKBitmap(new SKImageInfo(rasterDim, rasterDim, SKColorType.Bgra8888, SKAlphaType.Premul));
    using (var canvas = new SKCanvas(src))
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(rasterDim / cull.Width, rasterDim / cull.Height);
        canvas.Translate(-cull.Left, -cull.Top);
        canvas.DrawPicture(picture);
        canvas.Flush();
    }
}
else
{
    src = SKBitmap.Decode(srcPath);
}
if (src is null)
{
    Console.Error.WriteLine("cannot decode source image");
    return 1;
}
using var _srcOwner = src;

// Locate the non-background bounding box (background = pale, low-saturation backdrop or transparent).
int minX = src.Width, minY = src.Height, maxX = -1, maxY = -1;
int bgThreshold = 192;
for (int y = 0; y < src.Height; y++)
{
    for (int x = 0; x < src.Width; x++)
    {
        var c = src.GetPixel(x, y);
        if (c.Alpha < 16) continue;
        int max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
        int min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
        bool bg = min > bgThreshold && max - min < 60;   // pale backdrop (incl. soft outer glow)
        if (bg) continue;
        if (x < minX) minX = x;
        if (x > maxX) maxX = x;
        if (y < minY) minY = y;
        if (y > maxY) maxY = y;
    }
}

if (Environment.GetEnvironmentVariable("ICONGEN_DEBUG") == "1" && maxX >= minX)
{
    Console.WriteLine($"raw bbox ({minX},{minY})-({maxX},{maxY}); corner={src.GetPixel(2, 2)} edgeR={src.GetPixel(src.Width - 3, src.Height / 2)} edgeB={src.GetPixel(src.Width / 2, src.Height - 3)}");
}

if (maxX < minX || maxY < minY)
{
    Console.Error.WriteLine("no foreground content detected");
    return 1;
}

// Expand to a centred square and clamp to image bounds.
int side = Math.Max(maxX - minX + 1, maxY - minY + 1);
int cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
int left = cx - side / 2, top = cy - side / 2;
left = Math.Clamp(left, 0, Math.Max(0, src.Width - side));
top = Math.Clamp(top, 0, Math.Max(0, src.Height - side));
side = Math.Min(side, Math.Min(src.Width - left, src.Height - top));
var srcRect = new SKRect(left, top, left + side, top + side);
Console.WriteLine($"source {src.Width}x{src.Height}, content bbox ({minX},{minY})-({maxX},{maxY}), crop {srcRect}");

int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
var images = new List<(int Size, byte[] Data, bool Png)>();

static byte[] RenderSize(SKBitmap src, SKRect srcRect, int size)
{
    // Draw directly from source at supersampled density so small sizes stay crisp.
    var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
    using var bmp = new SKBitmap(info);
    using (var canvas = new SKCanvas(bmp))
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(size / (float)srcRect.Width);
        canvas.Translate(-srcRect.Left, -srcRect.Top);
        var rr = new SKRoundRect(new SKRect(srcRect.Left, srcRect.Top, srcRect.Right, srcRect.Bottom), srcRect.Width * 0.225f, srcRect.Width * 0.225f);
        canvas.ClipRoundRect(rr, SKClipOperation.Intersect, true);
        using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(src, 0, 0, paint);
        canvas.Flush();
    }

    using var image = SKImage.FromBitmap(bmp);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

byte[]? png256 = null;
foreach (int size in sizes)
{
    if (size >= 128)
    {
        // PNG-compressed frame (supported since Windows Vista).
        var png = RenderSize(src, srcRect, size);
        images.Add((size, png, true));
        if (size == 256) png256 = png;
    }
    else
    {
        // 32-bit DIB frame with an all-opaque AND mask + straight (non-premultiplied) BGRA rows.
        using var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        RenderInto(src, srcRect, bmp);
        images.Add((size, BuildDib(bmp), false));
    }
}

File.WriteAllBytes(pngPath, png256 ?? RenderSize(src, srcRect, 256));

using (var fs = File.Create(icoPath))
using (var w = new BinaryWriter(fs))
{
    w.Write((ushort)0);              // reserved
    w.Write((ushort)1);              // type = icon
    w.Write((ushort)images.Count);
    int offset = 6 + 16 * images.Count;
    foreach (var img in images)
    {
        w.Write((byte)(img.Size >= 256 ? 0 : img.Size));
        w.Write((byte)(img.Size >= 256 ? 0 : img.Size));
        w.Write((byte)0);            // palette count
        w.Write((byte)0);            // reserved
        w.Write((ushort)1);          // planes
        w.Write((ushort)32);         // bpp
        w.Write(img.Data.Length);
        w.Write(offset);
        offset += img.Data.Length;
    }
    foreach (var img in images) w.Write(img.Data);
}

Console.WriteLine($"wrote {icoPath} ({new FileInfo(icoPath).Length} bytes), {images.Count} frames; {pngPath} ({new FileInfo(pngPath).Length} bytes)");
return 0;

static void RenderInto(SKBitmap src, SKRect srcRect, SKBitmap dst)
{
    int size = dst.Width;
    using var canvas = new SKCanvas(dst);
    canvas.Clear(SKColors.Transparent);
    canvas.Scale(size / srcRect.Width);
    canvas.Translate(-srcRect.Left, -srcRect.Top);
    var rr = new SKRoundRect(new SKRect(srcRect.Left, srcRect.Top, srcRect.Right, srcRect.Bottom), srcRect.Width * 0.225f, srcRect.Width * 0.225f);
    canvas.ClipRoundRect(rr, SKClipOperation.Intersect, true);
    using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
    canvas.DrawBitmap(src, 0, 0, paint);
    canvas.Flush();
}

static byte[] BuildDib(SKBitmap bmp)
{
    int w = bmp.Width, h = bmp.Height;
    int stride = w * 4;
    var maskStride = ((w + 31) / 32) * 4;
    using var ms = new MemoryStream();
    using var bw = new BinaryWriter(ms);
    bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((ushort)1); bw.Write((ushort)32);
    bw.Write(0); bw.Write(stride * h + maskStride * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
    var row = new byte[stride];
    for (int y = h - 1; y >= 0; y--)
    {
        IntPtr p = bmp.GetPixels() + y * bmp.RowBytes;
        Marshal.Copy(p, row, 0, stride);
        for (int x = 0; x < w; x++)
        {
            byte a = row[x * 4 + 3];
            if (a is > 0 and < 255)
            {
                row[x * 4 + 0] = (byte)Math.Min(255, row[x * 4 + 0] * 255 / a);
                row[x * 4 + 1] = (byte)Math.Min(255, row[x * 4 + 1] * 255 / a);
                row[x * 4 + 2] = (byte)Math.Min(255, row[x * 4 + 2] * 255 / a);
            }
        }
        bw.Write(row);
    }
    // AND mask: fully opaque (all zeros) since alpha channel carries transparency.
    var zeroMask = new byte[maskStride];
    for (int y = 0; y < h; y++) bw.Write(zeroMask);
    return ms.ToArray();
}
