using LookView.Extensions.Cad;
using SkiaSharp;
using Xunit;

namespace LookView.Tests;

public class CadLayoutLinetypeTests
{
    private static string? FindRepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private const string DashedDxf = """
0
SECTION
2
TABLES
0
TABLE
2
LTYPE
70
1
0
LTYPE
2
DASHED
70
0
3
Dashed __ __ __
72
65
73
2
40
7.5
49
5.0
49
-2.5
0
ENDTAB
0
ENDSEC
0
SECTION
2
ENTITIES
0
LINE
8
0
6
DASHED
10
0.0
20
0.0
11
100.0
21
0.0
0
ENDSEC
0
EOF
""";

    private const string SolidDxf = """
0
SECTION
2
ENTITIES
0
LINE
8
0
10
0.0
20
0.0
11
100.0
21
0.0
0
ENDSEC
0
EOF
""";

    private static (int Transitions, int Foreground) ScanLineRuns(string pngPath)
    {
        using var bmp = SKBitmap.Decode(pngPath);
        Assert.NotNull(bmp);
        var bg = new SKColor(0x14, 0x17, 0x1C);
        bool IsFg(SKColor c) => Math.Abs(c.Red - bg.Red) + Math.Abs(c.Green - bg.Green) + Math.Abs(c.Blue - bg.Blue) > 40;

        int bestRow = -1, bestCount = -1;
        for (int y = 0; y < bmp!.Height; y++)
        {
            int count = 0;
            for (int x = 0; x < bmp.Width; x++) if (IsFg(bmp.GetPixel(x, y))) count++;
            if (count > bestCount) { bestCount = count; bestRow = y; }
        }
        Assert.True(bestRow >= 0);
        int transitions = 0;
        bool prev = IsFg(bmp.GetPixel(0, bestRow));
        for (int x = 1; x < bmp.Width; x++)
        {
            bool cur = IsFg(bmp.GetPixel(x, bestRow));
            if (cur != prev) transitions++;
            prev = cur;
        }
        return (transitions, bestCount);
    }

    [Fact]
    public void DashedLinetype_RendersDashesAndGaps()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dxf = Path.Combine(dir, "dashed.dxf");
            File.WriteAllText(dxf, DashedDxf);
            var png = Path.Combine(dir, "dashed.png");
            Assert.True(CadRenderer.TryRender(dxf, png, 800, darkTheme: true, out var stats, out var error), error);
            Assert.Equal(1, stats!.Entities);

            var (transitions, fg) = ScanLineRuns(png);
            // A solid 100-unit line spans ~760px; dashes of 5 units (~38px) / gaps of 2.5 units (~19px) create many runs.
            Assert.True(transitions >= 10, $"expected many dash transitions, got {transitions} (fg={fg})");
            Assert.True(fg < 700, $"expected gaps inside the line, foreground pixels={fg}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ContinuousLine_RendersSolid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dxf = Path.Combine(dir, "solid.dxf");
            File.WriteAllText(dxf, SolidDxf);
            var png = Path.Combine(dir, "solid.png");
            Assert.True(CadRenderer.TryRender(dxf, png, 800, darkTheme: true, out _, out var error), error);
            var (transitions, fg) = ScanLineRuns(png);
            Assert.InRange(transitions, 1, 2);
            Assert.True(fg > 700, $"expected a solid line, foreground pixels={fg}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("samples/demo-floorplan.dxf")]
    [InlineData("samples/demo-floorplan.dwg")]
    public void DemoDrawing_ListsPaperLayouts_AndRendersThem(string relative)
    {
        var sample = FindRepoFile(relative);
        Assert.NotNull(sample);

        Assert.True(CadRenderer.ListLayouts(sample!, out var layouts, out var err), err);
        Assert.Contains("Layout1", layouts, StringComparer.OrdinalIgnoreCase);

        var outPng = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N") + "-layout.png");
        Directory.CreateDirectory(Path.GetDirectoryName(outPng)!);
        try
        {
            Assert.True(CadRenderer.TryRender(sample!, outPng, 900, darkTheme: true, out var stats, out var error, layoutName: "Layout1"), error);
            Assert.NotNull(stats);
            Assert.True(stats!.Entities >= 5, "layout entities=" + stats.Entities);
            Assert.True(stats.Width >= 500 && stats.Height >= 300);
            Assert.True(new FileInfo(outPng).Length > 3000);
        }
        finally { if (File.Exists(outPng)) File.Delete(outPng); }
    }

    [Fact]
    public void UnknownLayout_FailsWithMessage()
    {
        var sample = FindRepoFile("samples/demo-floorplan.dxf");
        Assert.NotNull(sample);
        var outPng = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(outPng)!);
        try
        {
            Assert.False(CadRenderer.TryRender(sample!, outPng, 600, true, out _, out var error, layoutName: "NoSuchLayout"));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally { if (File.Exists(outPng)) File.Delete(outPng); }
    }
}