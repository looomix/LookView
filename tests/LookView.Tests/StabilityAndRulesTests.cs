using System.Buffers.Binary;
using LookView.Core;
using LookView.Imaging;
using SkiaSharp;
using Xunit;

namespace LookView.Tests;

public class StabilityAndRulesTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string SaveSolidPng(string path, int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 60);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static string SaveSolidJpeg(string path, int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 80);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>Writes only a 24-bit BMP header (54 bytes) that declares an enormous canvas: a decompression-bomb shape.</summary>
    private static string WriteBombBmpHeader(string path, int width, int height)
    {
        var buf = new byte[54];
        buf[0] = (byte)'B'; buf[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(2), 54);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(10), 54); // pixel data offset
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(14), 40); // BITMAPINFOHEADER
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(26), 1);  // planes
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(28), 24); // bpp
        File.WriteAllBytes(path, buf);
        return path;
    }

    // ---------------- FileNameRules ----------------

    [Theory]
    [InlineData("photo", "a.png", "photo.png")]
    [InlineData("  假日 海边  ", "a.jpg", "假日 海边.jpg")]
    [InlineData("new.name.jpeg", "a.png", "new.name.jpeg")]
    public void FileNameRules_ValidInput_Normalizes(string input, string original, string expected)
    {
        var err = FileNameRules.Validate(input, original, out var normalized);
        Assert.Null(err);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b.png")]
    [InlineData("a:b.png")]
    [InlineData("a?b.png")]
    [InlineData("a*b.png")]
    [InlineData("a\"b.png")]
    [InlineData("a<b.png")]
    [InlineData("a>b.png")]
    [InlineData("a|b.png")]
    [InlineData("end.")]
    [InlineData("CON")]
    [InlineData("nul.png")]
    [InlineData("COM1")]
    [InlineData("lpt9.jpg")]
    [InlineData("bad\tname.png")]
    public void FileNameRules_InvalidInput_ReturnsError(string input)
    {
        var err = FileNameRules.Validate(input, "original.png", out var normalized);
        Assert.NotNull(err);
        Assert.Null(normalized);
    }

    [Fact]
    public void FileNameRules_TooLong_ReturnsError()
    {
        string name = new string('a', 252) + ".png"; // 256 chars
        Assert.NotNull(FileNameRules.Validate(name, "x.png", out _));
    }

    [Fact]
    public void FileNameRules_ExtensionDetection()
    {
        Assert.True(FileNameRules.ChangesExtension("a.png", "a.jpg"));
        Assert.False(FileNameRules.ChangesExtension("a.png", "a.PNG"));
        Assert.False(FileNameRules.ChangesExtension("a.png", "b.png"));
        Assert.True(FileNameRules.IsReservedDeviceName("com1.txt"));
        Assert.False(FileNameRules.IsReservedDeviceName("console.txt"));
    }

    // ---------------- Settings ----------------

    [Fact]
    public void Settings_NewFields_RoundTrip_AndDefaults()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var store = new SettingsStore(paths);
            var defaults = store.Load();
            Assert.True(defaults.ConfirmDelete);
            Assert.True(defaults.ShowShortcutBadges);
            Assert.Null(defaults.WindowX);
            Assert.Null(defaults.WindowY);

            defaults.ConfirmDelete = false;
            defaults.ShowShortcutBadges = false;
            defaults.WindowX = 120;
            defaults.WindowY = -40;
            store.Save(defaults);

            var loaded = store.Load();
            Assert.False(loaded.ConfirmDelete);
            Assert.False(loaded.ShowShortcutBadges);
            Assert.Equal(120, loaded.WindowX);
            Assert.Equal(-40, loaded.WindowY);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Settings_RecentRemoveClearPrune()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var store = new SettingsStore(paths);
            var s = store.Load();
            string a = Path.Combine(dir, "a.png"), b = Path.Combine(dir, "b.png"), missing = Path.Combine(dir, "gone.png");
            File.WriteAllBytes(a, new byte[] { 1 });
            File.WriteAllBytes(b, new byte[] { 1 });
            s.AddRecent(a);
            s.AddRecent(missing);
            s.AddRecent(b);

            Assert.True(s.PruneRecent()); // drops "gone.png"
            Assert.Equal(2, s.RecentFiles.Count);
            Assert.DoesNotContain(missing, s.RecentFiles);

            Assert.True(s.RemoveRecent(a));
            Assert.False(s.RemoveRecent(a)); // already gone
            Assert.Single(s.RecentFiles);

            Assert.True(s.ClearRecent());
            Assert.Empty(s.RecentFiles);
            Assert.False(s.ClearRecent());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FileNavigator_FromFiles_KeepsOnlyGivenFiles_Sorted()
    {
        var dir = NewTempDir();
        try
        {
            string p1 = Path.Combine(dir, "img10.png"), p2 = Path.Combine(dir, "img2.png"), p3 = Path.Combine(dir, "img1.png"), other = Path.Combine(dir, "img3.png");
            foreach (var p in new[] { p1, p2, p3, other }) File.WriteAllBytes(p, new byte[] { 1 });

            var nav = FileNavigator.FromFiles(dir, new[] { p1, p2, p3 }, SortMode.Name);
            Assert.Equal(3, nav.Count);
            Assert.Equal("img1.png", Path.GetFileName(nav.FileAt(0)));
            Assert.Equal("img2.png", Path.GetFileName(nav.FileAt(1)));
            Assert.Equal("img10.png", Path.GetFileName(nav.FileAt(2)));
            Assert.Equal(-1, nav.IndexOf(other));
            Assert.Equal(dir, nav.Directory);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------------- Animation loop semantics ----------------

    [Theory]
    [InlineData(-1L, 0)]   // infinite
    [InlineData(0L, 1)]    // play once
    [InlineData(1L, 2)]
    [InlineData(9L, 10)]
    public void Animation_TotalPlaysFromRepetition(long repetitionCount, int expectedPlays)
    {
        Assert.Equal(expectedPlays, AnimationDecoder.TotalPlaysFromRepetition(repetitionCount));
    }

    // ---------------- Preload policy ----------------

    [Fact]
    public void Preload_OnlySmallStaticCoreImages()
    {
        var dir = NewTempDir();
        try
        {
            string small = SaveSolidPng(Path.Combine(dir, "small.png"), 320, 200, new SKColor(10, 120, 200));
            string big = SaveSolidPng(Path.Combine(dir, "big.png"), 5000, 4200, new SKColor(10, 120, 200));
            string gif = Path.Combine(dir, "anim.gif");
            string svg = Path.Combine(dir, "vec.svg");
            string dwg = Path.Combine(dir, "plan.dwg");
            File.WriteAllBytes(gif, new byte[] { 1 });
            File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg'/>");
            File.WriteAllBytes(dwg, new byte[] { 1 });

            Assert.True(ImageLoader.CanPreloadNeighbor(small));
            Assert.False(ImageLoader.CanPreloadNeighbor(big));   // too many pixels
            Assert.False(ImageLoader.CanPreloadNeighbor(gif));   // animations decode on demand
            Assert.False(ImageLoader.CanPreloadNeighbor(svg));
            Assert.False(ImageLoader.CanPreloadNeighbor(dwg));   // extension packs never preload
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------------- Failure classification / guards ----------------

    [Fact]
    public void ImageLoader_ClassifiesMissingAndUnsupported()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var loader = new ImageLoader(paths);
            var missing = loader.Load(Path.Combine(dir, "nope.png"));
            Assert.Equal(LoadStatus.Failed, missing.Status);
            Assert.Equal(LoadFailureKind.NotFound, missing.FailureKind);

            string txt = Path.Combine(dir, "notes.txt");
            File.WriteAllText(txt, "hello");
            var unsupported = loader.Load(txt);
            Assert.Equal(LoadStatus.Unsupported, unsupported.Status);
            Assert.Equal(LoadFailureKind.Unsupported, unsupported.FailureKind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImageLoader_RefusesDecompressionBomb_AsTooLarge()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var loader = new ImageLoader(paths);
            string bomb = WriteBombBmpHeader(Path.Combine(dir, "bomb.bmp"), 20000, 20000); // 400 MP > 250 MP cap

            Assert.True(SkiaDecoder.TryProbeSize(bomb, out int w, out int h));
            Assert.Equal(20000, w);
            Assert.Equal(20000, h);

            var res = loader.Load(bomb);
            Assert.Equal(LoadStatus.Failed, res.Status);
            Assert.Equal(LoadFailureKind.TooLarge, res.FailureKind);

            var ok = SkiaDecoder.TryDecodeFile(bomb, 1024, out var px, out _, out var kind);
            Assert.False(ok);
            Assert.Null(px);
            Assert.Equal(LoadFailureKind.TooLarge, kind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImageLoader_CorruptCoreFile_IsCorrupted()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var loader = new ImageLoader(paths);
            string bad = Path.Combine(dir, "broken.png");
            File.WriteAllBytes(bad, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5 });
            var res = loader.Load(bad);
            Assert.Equal(LoadStatus.Failed, res.Status);
            Assert.Equal(LoadFailureKind.Corrupted, res.FailureKind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImageLoader_CancelledToken_ReportsCancelled()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var loader = new ImageLoader(paths);
            string png = SaveSolidPng(Path.Combine(dir, "a.png"), 16, 16, SKColors.Red);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var res = loader.Load(png, ct: cts.Token);
            Assert.Equal(LoadStatus.Failed, res.Status);
            Assert.Equal(LoadFailureKind.Cancelled, res.FailureKind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------------- Tiled detail scale ----------------

    [Fact]
    public void Tiled_FinestLevelScale_ReportsDetailFidelity()
    {
        var dir = NewTempDir();
        try
        {
            string huge = Path.Combine(dir, "huge.jpg");
            SaveSolidJpeg(huge, 13000, 9000, new SKColor(80, 90, 100));
            using (var t = TiledImageSource.TryOpen(huge, out _))
            {
                Assert.NotNull(t);
                Assert.True(t!.FinestLevelScale > 1.5, $"expected coarser finest level, got scale {t.FinestLevelScale}");
            }

            string png = SaveSolidPng(Path.Combine(dir, "medium.png"), 5000, 4200, new SKColor(80, 90, 100));
            using (var t = TiledImageSource.TryOpen(png, out _))
            {
                Assert.NotNull(t);
                Assert.Equal(1.0, t!.FinestLevelScale, 2);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppInfo_ReportsProductIdentity()
    {
        Assert.Equal("专业看图", AppInfo.DisplayName);
        Assert.StartsWith("0.3.", AppInfo.Version);
        Assert.Equal("https://github.com/looomix/LookView", AppInfo.ProjectUrl);
        Assert.StartsWith("https://github.com/looomix/LookView/releases", AppInfo.ReleasesUrl);
        Assert.Equal("wu011111@gmail.com", AppInfo.ContactEmail);

        string dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            string about = AppInfo.BuildAboutText(paths);
            Assert.Contains(AppInfo.ContactEmail, about);
            Assert.Contains(paths.DataDir, about);
            Assert.Contains("GNU GPL-3.0", about);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Settings_InvalidSortMode_FallsBackToName()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            paths.EnsureDataDirectories();
            File.WriteAllText(paths.SettingsFile, "{\"sortMode\":\"99\"}");
            Assert.Equal(SortMode.Name, new SettingsStore(paths).Load().SortMode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FileNavigator_NoCurrentItem_EntersFromMatchingEdge()
    {
        var dir = NewTempDir();
        try
        {
            string a = Path.Combine(dir, "a.png"), b = Path.Combine(dir, "b.png");
            File.WriteAllBytes(a, new byte[] { 1 });
            File.WriteAllBytes(b, new byte[] { 1 });
            var nav = FileNavigator.FromFiles(dir, new[] { a, b }, SortMode.Name);
            Assert.Equal(0, nav.NeighbourIndex(-1, 1, loop: true));
            Assert.Equal(1, nav.NeighbourIndex(-1, -1, loop: true));
            Assert.Equal(0, nav.NeighbourIndex(-1, 1, loop: false));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
