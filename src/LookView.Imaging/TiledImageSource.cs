using System.Runtime.InteropServices;
using SkiaSharp;

namespace LookView.Imaging;

/// <summary>
/// Multi-resolution tile source for very large raster images.
/// Levels are lazily decoded (scale-decoded by Skia) under a fixed pixel budget and cached (LRU),
/// tiles are 512x512 crops cut from the cached level bitmap.
/// </summary>
public sealed class TiledImageSource : IDisposable
{
    public const int TileSize = 512;
    /// <summary>Max pixels of one decoded level (~192 MB at BGRA8888).</summary>
    public const long LevelPixelBudget = 48_000_000;
    public const int OverviewMaxDimension = 2048;
    /// <summary>Images whose longer side exceeds this value are shown through the tiled pipeline.</summary>
    public const int TileThreshold = 4096;
    public const long MaxSourcePixels = 600_000_000;

    public sealed record Level(int Index, int Width, int Height);

    private readonly string _path;
    private readonly SKEncodedOrigin _origin;
    private readonly bool _swap;
    private readonly int _rawWidth, _rawHeight;
    private readonly List<Level> _levels = new();
    private readonly List<(int Level, SKBitmap Bitmap)> _cache = new();
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>Oriented (upright) pixel size.</summary>
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<Level> Levels => _levels;
    public int OverviewLevelIndex { get; private set; }
    public int FinestLevelIndex => 0;

    /// <summary>
    /// Upscale factor between the finest decoded level and the native pixel grid.
    /// 1.0 = true 1:1 at 100%; 2.0 = the finest level holds half the native resolution (100% zoom is interpolated).
    /// </summary>
    public double FinestLevelScale => _levels.Count == 0 ? 1.0 : (double)Width / Math.Max(1, _levels[0].Width);

    private TiledImageSource(string path, int rawW, int rawH, SKEncodedOrigin origin)
    {
        _path = path;
        _rawWidth = rawW;
        _rawHeight = rawH;
        _origin = origin;
        _swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        Width = _swap ? rawH : rawW;
        Height = _swap ? rawW : rawH;

        // Levels: finest first. Level 0 is native resolution when it fits the pixel budget.
        int lw = Width, lh = Height;
        int idx = 0;
        while (true)
        {
            if ((long)lw * lh <= LevelPixelBudget)
            {
                _levels.Add(new Level(idx, lw, lh));
                idx++;
            }
            int nw = Math.Max(1, lw / 2), nh = Math.Max(1, lh / 2);
            if (Math.Max(nw, nh) <= 1024) break;
            if (lw == 1 && lh == 1) break;
            lw = nw;
            lh = nh;
        }

        OverviewLevelIndex = 0;
        int best = int.MaxValue;
        for (int i = 0; i < _levels.Count; i++)
        {
            int m = Math.Max(_levels[i].Width, _levels[i].Height);
            if (m <= OverviewMaxDimension && m < best)
            {
                best = m;
                OverviewLevelIndex = i;
            }
        }
        if (best == int.MaxValue) OverviewLevelIndex = _levels.Count - 1;
    }

    /// <summary>Cheap header probe: is this file a core raster large enough to need tiled loading?</summary>
    public static bool IsTiledCandidate(string path, out int width, out int height)
    {
        width = height = 0;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".png" or ".bmp" or ".webp")) return false;
        try
        {
            using var fs = File.OpenRead(path);
            using var ms = new SKManagedStream(fs, disposeManagedStream: false);
            using var codec = SKCodec.Create(ms);
            if (codec is null) return false;
            int w = codec.Info.Width, h = codec.Info.Height;
            var o = codec.EncodedOrigin;
            bool swap = o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            width = swap ? h : w;
            height = swap ? w : h;
            if (Math.Max(width, height) <= TileThreshold) return false;
            if ((long)width * height > MaxSourcePixels) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static TiledImageSource? TryOpen(string path, out string? error)
    {
        error = null;
        try
        {
            using var fs = File.OpenRead(path);
            using var ms = new SKManagedStream(fs, disposeManagedStream: false);
            using var codec = SKCodec.Create(ms);
            if (codec is null)
            {
                error = "无法识别图片编码";
                return null;
            }
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0)
            {
                error = "图片尺寸无效";
                return null;
            }
            if ((long)w * h > MaxSourcePixels)
            {
                error = $"图片尺寸过大（{w} × {h}），超过分块加载上限";
                return null;
            }
            return new TiledImageSource(path, w, h, codec.EncodedOrigin);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Low-resolution whole-image preview (max side &lt;= 2048 by default), shown immediately while detail arrives.</summary>
    public DecodedPixels? GetOverview()
    {
        lock (_gate)
        {
            var bmp = GetLevelBitmapLocked(OverviewLevelIndex);
            if (bmp is null) return null;
            return CopyRegion(bmp, 0, 0, bmp.Width, bmp.Height);
        }
    }

    /// <summary>Decodes one tile (512x512 crop at the given level). Returns null when out of range or decode failed.</summary>
    public DecodedPixels? GetTile(int levelIndex, int col, int row)
    {
        lock (_gate)
        {
            if (levelIndex < 0 || levelIndex >= _levels.Count) return null;
            var lv = _levels[levelIndex];
            int x = col * TileSize, y = row * TileSize;
            if (x < 0 || y < 0 || x >= lv.Width || y >= lv.Height) return null;
            var bmp = GetLevelBitmapLocked(levelIndex);
            if (bmp is null) return null;
            if (x >= bmp.Width || y >= bmp.Height) return null;
            int tw = Math.Min(TileSize, bmp.Width - x);
            int th = Math.Min(TileSize, bmp.Height - y);
            if (tw <= 0 || th <= 0) return null;
            return CopyRegion(bmp, x, y, tw, th);
        }
    }

    /// <summary>Number of tiles per axis at a level.</summary>
    public (int Cols, int Rows) TileGrid(int levelIndex)
    {
        if (levelIndex < 0 || levelIndex >= _levels.Count) return (0, 0);
        var lv = _levels[levelIndex];
        return ((lv.Width + TileSize - 1) / TileSize, (lv.Height + TileSize - 1) / TileSize);
    }

    private SKBitmap? GetLevelBitmapLocked(int levelIndex)
    {
        if (_disposed) return null;
        for (int i = 0; i < _cache.Count; i++)
        {
            if (_cache[i].Level == levelIndex)
            {
                var hit = _cache[i];
                _cache.RemoveAt(i);
                _cache.Add(hit); // most-recently-used at the end
                return hit.Bitmap;
            }
        }

        // Drop the least-recently-used level once two levels are already resident.
        while (_cache.Count >= 2)
        {
            var old = _cache[0];
            _cache.RemoveAt(0);
            old.Bitmap.Dispose();
        }

        var bmp = DecodeLevel(levelIndex);
        if (bmp is null) return null;
        _cache.Add((levelIndex, bmp));
        return bmp;
    }

    private SKBitmap? DecodeLevel(int levelIndex)
    {
        var lv = _levels[levelIndex];
        try
        {
            // Target size in codec (un-rotated) space.
            int rawTargetW = _swap ? lv.Height : lv.Width;
            int rawTargetH = _swap ? lv.Width : lv.Height;

            SKBitmap? raw = TryDecodeScaled(rawTargetW, rawTargetH);

            if (raw is null)
            {
                // Codecs such as PNG cannot scale during decode: fall back to a native decode + resample.
                if ((long)_rawWidth * _rawHeight > 250_000_000) return null;
                using var full = SKBitmap.Decode(_path);
                if (full is null) return null;
                raw = ScaleToBgra(full, rawTargetW, rawTargetH);
                if (raw is null) return null;
            }
            else if (raw.Width != rawTargetW || raw.Height != rawTargetH)
            {
                // 编解码器可能接受与请求尺寸略有差异的缩放建议（容差 1/16）；
                // 统一重采样到该层级的精确尺寸，保证 GetTile / TileGrid 的坐标与位图严格一致。
                var normalized = ScaleToBgra(raw, rawTargetW, rawTargetH);
                raw.Dispose();
                if (normalized is null) return null;
                raw = normalized;
            }

            var oriented = SkiaDecoder.ApplyOrigin(raw, _origin);
            if (!ReferenceEquals(oriented, raw)) raw.Dispose(); // ApplyOrigin allocated a rotated copy
            return oriented;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Scale-during-decode path (fast for JPEG / WebP). Returns null when the codec refuses the scale.</summary>
    private SKBitmap? TryDecodeScaled(int targetW, int targetH)
    {
        using var fs = File.OpenRead(_path);
        using var ms = new SKManagedStream(fs, disposeManagedStream: false);
        using var codec = SKCodec.Create(ms);
        if (codec is null) return null;

        int tw = targetW, th = targetH;
        if (tw < _rawWidth || th < _rawHeight)
        {
            var suggested = codec.GetScaledDimensions(Math.Min((float)targetW / _rawWidth, (float)targetH / _rawHeight));
            bool ok = suggested.Width > 0 && suggested.Height > 0
                      && Math.Max(suggested.Width, suggested.Height) <= Math.Max(targetW, targetH) + 1
                      && Math.Abs(suggested.Width - targetW) <= Math.Max(2, targetW / 16)
                      && Math.Abs(suggested.Height - targetH) <= Math.Max(2, targetH / 16);
            if (ok)
            {
                tw = suggested.Width;
                th = suggested.Height;
            }
        }

        var info = new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        var code = codec.GetPixels(info, bmp.GetPixels());
        if (code is SKCodecResult.Success or SKCodecResult.IncompleteInput) return bmp;
        bmp.Dispose();
        return null;
    }

    private static SKBitmap? ScaleToBgra(SKBitmap src, int w, int h)
    {
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(dst))
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = false };
            canvas.DrawBitmap(src, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, w, h), paint);
        }
        return dst;
    }

    private static DecodedPixels CopyRegion(SKBitmap bmp, int x, int y, int w, int h)
    {
        int rowBytes = w * 4;
        var bytes = new byte[rowBytes * h];
        var ptr = bmp.GetPixels();
        if (ptr == IntPtr.Zero) throw new InvalidOperationException("tile pixels unavailable");
        for (int row = 0; row < h; row++)
        {
            Marshal.Copy(ptr + (y + row) * bmp.RowBytes + x * 4, bytes, row * rowBytes, rowBytes);
        }
        return new DecodedPixels(bytes, w, h, "Skia");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var c in _cache) c.Bitmap.Dispose();
            _cache.Clear();
        }
    }
}