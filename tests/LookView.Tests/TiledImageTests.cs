using SkiaSharp;
using LookView.Imaging;
using Xunit;

namespace LookView.Tests;

public class TiledImageTests
{
    private static string MakeQuadrantJpeg(int w, int h)
    {
        var path = Path.Combine(Path.GetTempPath(), "lookview-tile-" + Guid.NewGuid().ToString("N") + ".jpg");
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            using var p = new SKPaint { IsAntialias = false };
            p.Color = new SKColor(220, 30, 30); c.DrawRect(0, 0, w / 2, h / 2, p);
            p.Color = new SKColor(30, 200, 60); c.DrawRect(w / 2, 0, w / 2, h / 2, p);
            p.Color = new SKColor(30, 60, 220); c.DrawRect(0, h / 2, w / 2, h / 2, p);
            p.Color = new SKColor(230, 220, 40); c.DrawRect(w / 2, h / 2, w / 2, h / 2, p);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static string MakeSolidPng(int w, int h, SKColor color)
    {
        var path = Path.Combine(Path.GetTempPath(), "lookview-tile-" + Guid.NewGuid().ToString("N") + ".png");
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 80);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static (int R, int G, int B) Average(DecodedPixels px)
    {
        long r = 0, g = 0, b = 0;
        int n = px.Width * px.Height;
        for (int i = 0; i < n; i++)
        {
            b += px.Bgra[i * 4];
            g += px.Bgra[i * 4 + 1];
            r += px.Bgra[i * 4 + 2];
        }
        return ((int)(r / n), (int)(g / n), (int)(b / n));
    }

    [Fact]
    public void HugeJpeg_BuildsLevelsUnderBudget_AndOverviewIsCoarse()
    {
        var path = MakeQuadrantJpeg(13000, 9000);
        try
        {
            Assert.True(TiledImageSource.IsTiledCandidate(path, out var w, out var h));
            Assert.Equal(13000, w);
            Assert.Equal(9000, h);

            using var src = TiledImageSource.TryOpen(path, out var err);
            Assert.NotNull(src);
            Assert.Null(err);
            Assert.Equal(13000, src!.Width);
            Assert.Equal(9000, src.Height);

            // 13000x9000 (117 MP) exceeds the 48 MP level budget, so the finest level is 6500x4500.
            Assert.True(src.Levels.Count >= 3);
            Assert.Equal(6500, src.Levels[0].Width);
            Assert.Equal(4500, src.Levels[0].Height);
            foreach (var lv in src.Levels) Assert.True((long)lv.Width * lv.Height <= TiledImageSource.LevelPixelBudget);
            Assert.InRange(Math.Max(src.Levels[src.OverviewLevelIndex].Width, src.Levels[src.OverviewLevelIndex].Height), 1024, TiledImageSource.OverviewMaxDimension);

            var ov = src.GetOverview();
            Assert.NotNull(ov);
            Assert.Equal(src.Levels[src.OverviewLevelIndex].Width, ov!.Width);
            Assert.Equal(src.Levels[src.OverviewLevelIndex].Height, ov.Height);
            // Top-left quadrant of the overview must be red.
            int cx = ov.Width / 4, cy = ov.Height / 4;
            long r = 0, g = 0, b = 0;
            int n = 0;
            for (int y = cy - 20; y < cy + 20; y++)
                for (int x = cx - 20; x < cx + 20; x++)
                {
                    int i = (y * ov.Width + x) * 4;
                    b += ov.Bgra[i]; g += ov.Bgra[i + 1]; r += ov.Bgra[i + 2]; n++;
                }
            Assert.True(r / n > 150 && g / n < 90 && b / n < 90, $"expected red, got {r / n},{g / n},{b / n}");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Tiles_CutFromFinestLevel_HaveExpectedColoursAndEdges()
    {
        var path = MakeQuadrantJpeg(13000, 9000);
        try
        {
            using var src = TiledImageSource.TryOpen(path, out _);
            Assert.NotNull(src);

            var grid = src!.TileGrid(0);
            Assert.Equal(13, grid.Cols); // ceil(6500 / 512)
            Assert.Equal(9, grid.Rows);  // ceil(4500 / 512)

            var tl = src.GetTile(0, 0, 0);
            Assert.NotNull(tl);
            Assert.Equal(512, tl!.Width);
            Assert.Equal(512, tl.Height);
            var c1 = Average(tl);
            Assert.True(c1.R > 150 && c1.G < 90 && c1.B < 90, $"tile(0,0) should be red, got {c1}");

            // Bottom-right corner of the image -> yellow-ish tile.
            var br = src.GetTile(0, grid.Cols - 1, grid.Rows - 1);
            Assert.NotNull(br);
            Assert.True(br!.Width > 0 && br.Width <= 512 && br.Height > 0 && br.Height <= 512);
            var c2 = Average(br);
            Assert.True(c2.R > 150 && c2.G > 150 && c2.B < 110, $"corner tile should be yellow, got {c2}");

            // A tile straddling the centre belongs to mixed colours; out-of-range tile is null.
            Assert.Null(src.GetTile(0, grid.Cols, 0));
            Assert.Null(src.GetTile(0, 0, grid.Rows));
            Assert.Null(src.GetTile(99, 0, 0));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Png_WithinBudget_UsesNativeLevel_AndCoarserLevelsDownscale()
    {
        var path = MakeSolidPng(5000, 4200, new SKColor(20, 90, 200));
        try
        {
            Assert.True(TiledImageSource.IsTiledCandidate(path, out var w, out var h));
            Assert.Equal(5000, w);
            Assert.Equal(4200, h);

            using var src = TiledImageSource.TryOpen(path, out _);
            Assert.NotNull(src);
            Assert.Equal(5000, src!.Levels[0].Width); // native resolution fits the 48 MP budget
            Assert.Equal(4200, src.Levels[0].Height);
            Assert.True(src.Levels.Count >= 2);

            var tile = src.GetTile(0, 3, 2);
            Assert.NotNull(tile);
            Assert.Equal(512, tile!.Width);
            var c = Average(tile);
            Assert.True(c.B > 150 && c.R < 90, $"expected blue tile, got {c}");

            // Coarser level keeps the same colour.
            var coarse = src.GetTile(1, 0, 0);
            Assert.NotNull(coarse);
            Assert.Equal(2500, src.Levels[1].Width);
            var cc = Average(coarse!);
            Assert.True(cc.B > 150 && cc.R < 90, $"expected blue coarse tile, got {cc}");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SmallImage_IsNotTiledCandidate()
    {
        var path = MakeSolidPng(800, 600, SKColors.White);
        try
        {
            Assert.False(TiledImageSource.IsTiledCandidate(path, out _, out _));
        }
        finally { File.Delete(path); }
    }
}