using LookView.Core;
using Xunit;

namespace LookView.Tests;

public class CoreTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void NaturalSort_OrdersNumbersLikeExplorer()
    {
        var files = new List<string> { "img10.png", "img2.png", "img1.png", "IMG20.png", "a.png" };
        FileNavigator.Sort(files, SortMode.Name);
        Assert.Equal(new[] { "a.png", "img1.png", "img2.png", "img10.png", "IMG20.png" }, files.Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void FileNavigator_FiltersToKnownFormats_AndWrapsAround()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "b2.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(dir, "b10.dwg"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(dir, "b1.jpg"), new byte[] { 1 });
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "ignore me");

            var nav = FileNavigator.Load(dir, SortMode.Name);
            Assert.Equal(3, nav.Count);
            Assert.Equal("b1.jpg", Path.GetFileName(nav.FileAt(0)));

            Assert.Equal(1, nav.NeighbourIndex(0, 1, loop: true));
            Assert.Equal(2, nav.NeighbourIndex(1, 1, loop: true));
            Assert.Equal(0, nav.NeighbourIndex(2, 1, loop: true));
            Assert.Equal(-1, nav.NeighbourIndex(2, 1, loop: false));
            Assert.Equal(-1, nav.NeighbourIndex(0, -1, loop: false));
            Assert.Equal(2, nav.NeighbourIndex(0, -1, loop: true));

            nav.Remove(Path.Combine(dir, "b2.png"));
            Assert.Equal(2, nav.Count);
            Assert.Equal(-1, nav.IndexOf(Path.Combine(dir, "b2.png")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FormatRegistry_RoutesCoreAndExtensionPacks()
    {
        Assert.Equal(Packs.Core, FormatRegistry.Find("a/b/photo.JPG")!.Pack);
        Assert.Equal(Packs.Core, FormatRegistry.Find("logo.svg")!.Pack);
        Assert.Equal(Packs.Raster, FormatRegistry.Find("shot.CR3")!.Pack);
        Assert.Equal(Packs.Raster, FormatRegistry.Find("poster.psd")!.Pack);
        Assert.Equal(Packs.Cad, FormatRegistry.Find("plan.DWG")!.Pack);
        Assert.Equal(Packs.Cad, FormatRegistry.Find("plan.dxf")!.Pack);
        Assert.Null(FormatRegistry.Find("readme.txt"));
        Assert.Contains("*.dwg", FormatRegistry.OpenDialogPatterns());
        Assert.Contains("*.cr2", FormatRegistry.OpenDialogPatterns());
    }

    [Fact]
    public void SettingsStore_RoundTripsAllFields()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            var store = new SettingsStore(paths);
            var s = store.Load();
            Assert.Equal(SortMode.Name, s.SortMode);
            Assert.True(s.LoopNavigation);
            Assert.Equal(1280, s.WindowWidth);

            s.SortMode = SortMode.Size;
            s.LoopNavigation = false;
            s.ShowInfoPanel = false;
            s.BackgroundMode = "dark";
            s.WindowWidth = 1366;
            s.WindowHeight = 768;
            s.Maximized = true;
            s.AlwaysOnTop = true;
            s.LastFolder = dir;
            s.AddRecent(Path.Combine(dir, "b.png"));
            s.AddRecent(Path.Combine(dir, "a.png"));
            store.Save(s);

            var loaded = store.Load();
            Assert.Equal(SortMode.Size, loaded.SortMode);
            Assert.False(loaded.LoopNavigation);
            Assert.False(loaded.ShowInfoPanel);
            Assert.Equal("dark", loaded.BackgroundMode);
            Assert.Equal(1366, loaded.WindowWidth);
            Assert.Equal(768, loaded.WindowHeight);
            Assert.True(loaded.Maximized);
            Assert.True(loaded.AlwaysOnTop);
            Assert.Equal(dir, loaded.LastFolder);
            Assert.Equal(2, loaded.RecentFiles.Count);
            Assert.EndsWith("a.png", loaded.RecentFiles[0]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_CorruptFile_FallsBackToDefaults()
    {
        var dir = NewTempDir();
        try
        {
            var paths = AppPaths.CreatePortable(dir);
            paths.EnsureDataDirectories();
            File.WriteAllText(paths.SettingsFile, "{ this is not json");
            var s = new SettingsStore(paths).Load();
            Assert.Equal(SortMode.Name, s.SortMode);
            Assert.Equal("checker", s.BackgroundMode);
            Assert.Empty(s.RecentFiles);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AddRecent_DeduplicatesAndCapsAtEight()
    {
        var s = new AppSettings();
        for (int i = 0; i < 12; i++) s.AddRecent($@"C:\pics\img{i}.png");
        Assert.Equal(8, s.RecentFiles.Count);
        Assert.EndsWith("img11.png", s.RecentFiles[0]);
        s.AddRecent(@"C:\pics\img7.png");
        Assert.Equal(8, s.RecentFiles.Count);
        Assert.EndsWith("img7.png", s.RecentFiles[0]);
        Assert.Single(s.RecentFiles, p => p.EndsWith("img7.png"));
    }

    [Fact]
    public void PackDisplayNames_AreChinese()
    {
        Assert.Contains("专业格式", Packs.DisplayName(Packs.Raster));
        Assert.Contains("CAD", Packs.DisplayName(Packs.Cad));
        Assert.Equal("内置解码", Packs.DisplayName(Packs.Core));
    }
}
