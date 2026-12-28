using LookView.Extensions.Cad;
using Xunit;

namespace LookView.Tests;

public class CadTests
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

    [Theory]
    [InlineData("samples/demo-floorplan.dwg")]
    [InlineData("samples/demo-floorplan.dxf")]
    public void DemoFloorPlan_RendersWithEntitiesAndPngOutput(string relative)
    {
        var sample = FindRepoFile(relative);
        Assert.NotNull(sample);
        var outPng = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(outPng)!);
        try
        {
            Assert.True(CadRenderer.TryRender(sample!, outPng, 1200, darkTheme: true, out var stats, out var error), error);
            Assert.NotNull(stats);
            Assert.InRange(stats!.Width, 600, 1200);
            Assert.InRange(stats.Height, 600, 1200);
            Assert.True(stats.Entities >= 40, "entities=" + stats.Entities);
            Assert.True(stats.Layers >= 4, "layers=" + stats.Layers);
            Assert.True(stats.Primitives >= 40, "primitives=" + stats.Primitives);
            Assert.True(new FileInfo(outPng).Length > 8000);
            Assert.True(stats.MaxX > stats.MinX && stats.MaxY > stats.MinY);
        }
        finally
        {
            if (File.Exists(outPng)) File.Delete(outPng);
        }
    }

    [Fact]
    public void MinimalDxf_LineIsRendered()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dxf = Path.Combine(dir, "line.dxf");
            File.WriteAllText(dxf, "0\nSECTION\n2\nENTITIES\n0\nLINE\n8\n0\n10\n0.0\n20\n0.0\n11\n100.0\n21\n50.0\n0\nENDSEC\n0\nEOF\n");
            var png = Path.Combine(dir, "line.png");
            Assert.True(CadRenderer.TryRender(dxf, png, 800, true, out var stats, out var error), error);
            Assert.Equal(1, stats!.Entities);
            Assert.Equal(1, stats.Primitives);
            Assert.Equal(0, stats.MinX);
            Assert.Equal(100, stats.MaxX, 3);
            Assert.Equal(50, stats.MaxY, 3);
            Assert.Equal(800, stats.Width); // wide aspect ratio → width hits maxDim
            Assert.True(File.Exists(png));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void EmptyOrGarbageFile_FailsWithMessage()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dxf = Path.Combine(dir, "empty.dxf");
            File.WriteAllText(dxf, "not a drawing at all");
            var png = Path.Combine(dir, "empty.png");
            Assert.False(CadRenderer.TryRender(dxf, png, 800, true, out _, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.False(File.Exists(png));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
