using System.Buffers.Binary;
using System.Text;
using LookView.Core;
using LookView.Imaging;
using SkiaSharp;
using Xunit;

namespace LookView.Tests;

public class ImagingTests
{
    private static string TempFile(string ext)
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "img" + ext);
    }

    private static void SavePng(string path, int w, int h, SKColor leftTop, SKColor rightBottom)
    {
        using var bmp = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(leftTop);
            using var paint = new SKPaint { Color = rightBottom };
            canvas.DrawRect(w / 2f, h / 2f, w / 2f, h / 2f, paint);
        }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static (byte B, byte G, byte R, byte A) Pixel(DecodedPixels px, int x, int y)
    {
        int i = (y * px.Width + x) * 4;
        return (px.Bgra[i], px.Bgra[i + 1], px.Bgra[i + 2], px.Bgra[i + 3]);
    }

    [Fact]
    public void Png_DecodesWithCorrectSizeAndPixels()
    {
        var path = TempFile(".png");
        try
        {
            SavePng(path, 300, 200, new SKColor(255, 0, 0, 255), new SKColor(0, 0, 255, 255));
            Assert.True(SkiaDecoder.TryDecodeFile(path, 12000, out var px, out var err), err);
            Assert.NotNull(px);
            Assert.Equal(300, px!.Width);
            Assert.Equal(200, px.Height);
            var tl = Pixel(px, 2, 2);
            Assert.Equal((byte)255, tl.R);
            Assert.Equal((byte)0, tl.B);
            var br = Pixel(px, 290, 190);
            Assert.Equal((byte)255, br.B);
            Assert.Equal((byte)0, br.R);
            Assert.Equal((byte)255, br.A);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void Png_IsDownscaledToMaxDimension_PreservingAspect()
    {
        var path = TempFile(".png");
        try
        {
            SavePng(path, 400, 200, SKColors.White, SKColors.Black);
            Assert.True(SkiaDecoder.TryDecodeFile(path, 100, out var px, out var err), err);
            Assert.NotNull(px);
            Assert.True(px!.Width <= 100 && px.Height <= 100, $"decoded to {px.Width}x{px.Height}");
            Assert.InRange(px.Width, 99, 100);
            Assert.InRange(px.Height, 49, 51);
            Assert.Equal(px.Width * 4 * px.Height, px.Bgra.Length);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void CorruptFile_FailsGracefully()
    {
        var path = TempFile(".png");
        try
        {
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            Assert.False(SkiaDecoder.TryDecodeFile(path, 1000, out var px, out var err));
            Assert.Null(px);
            Assert.False(string.IsNullOrWhiteSpace(err));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void Svg_DecodesToRedCanvas()
    {
        var path = TempFile(".svg");
        try
        {
            File.WriteAllText(path, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"32\" viewBox=\"0 0 64 32\"><rect width=\"64\" height=\"32\" fill=\"#ff0000\"/></svg>");
            Assert.True(SkiaDecoder.TryDecodeFile(path, 4000, out var px, out var err), err);
            Assert.NotNull(px);
            Assert.True(px!.Width > 0 && px.Height > 0);
            var c = Pixel(px, px.Width / 2, px.Height / 2);
            Assert.True(c.R > 200, $"R={c.R}");
            Assert.True(c.G < 40, $"G={c.G}");
            Assert.True(c.B < 40, $"B={c.B}");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void ImageLoader_RoutesByPack_AndReportsMissingCadPack()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lookview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var paths = AppPaths.CreatePortable(dir); // no extensions folder → packs are "not installed"
            paths.EnsureDataDirectories();
            var loader = new ImageLoader(paths);

            var png = Path.Combine(dir, "a.png");
            SavePng(png, 40, 30, SKColors.Green, SKColors.Green);
            var r1 = loader.Load(png);
            Assert.Equal(LoadStatus.Ok, r1.Status);
            Assert.Equal("Skia", r1.Decoder);

            var dxf = Path.Combine(dir, "plan.dxf");
            File.WriteAllText(dxf, "0\nEOF\n");
            var r2 = loader.Load(dxf);
            Assert.Equal(LoadStatus.NeedsExtensionPack, r2.Status);
            Assert.Equal(Packs.Cad, r2.RequiredPack);
            Assert.Equal("AutoCAD 交换格式 (DXF)", r2.FormatName);

            var psd = Path.Combine(dir, "poster.psd");
            File.WriteAllBytes(psd, new byte[] { 0 });
            var r3 = loader.Load(psd);
            Assert.Equal(LoadStatus.NeedsExtensionPack, r3.Status);
            Assert.Equal(Packs.Raster, r3.RequiredPack);

            var txt = Path.Combine(dir, "a.txt");
            File.WriteAllText(txt, "hi");
            Assert.Equal(LoadStatus.Unsupported, loader.Load(txt).Status);
            Assert.Equal(LoadStatus.Failed, loader.Load(Path.Combine(dir, "missing.png")).Status);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ExifReader_ParsesCommonCameraFields()
    {
        var path = TempFile(".jpg");
        try
        {
            File.WriteAllBytes(path, BuildSyntheticExifJpeg());
            var exif = ExifReader.Read(path);
            var map = exif.ToDictionary(e => e.Label, e => e.Value);
            Assert.Equal("TestCam", map["相机品牌"]);
            Assert.Equal("X100", map["相机型号"]);
            Assert.Equal("CV Lens 50mm", map["镜头"]);
            Assert.Equal("1/250 s", map["快门"]);
            Assert.Equal("f/2.8", map["光圈"]);
            Assert.Equal("ISO 200", map["ISO"]);
            Assert.Equal("50 mm", map["焦距"]);
            Assert.Equal("2026:12:28 10:00:00", map["拍摄时间"]);
            Assert.Equal("CV1.0", map["处理软件"]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void ExifReader_NonJpeg_ReturnsEmpty()
    {
        var path = TempFile(".png");
        try
        {
            SavePng(path, 10, 10, SKColors.White, SKColors.White);
            Assert.Empty(ExifReader.Read(path));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    /// <summary>Builds a minimal JPEG container holding only an APP1/Exif segment understood by ExifReader.</summary>
    private static byte[] BuildSyntheticExifJpeg()
    {
        // TIFF payload with little-endian byte order.
        var tiff = new MemoryStream();
        var w = new BinaryWriter(tiff);
        w.Write((byte)'I'); w.Write((byte)'I');
        w.Write((ushort)42);
        w.Write((uint)8); // IFD0 offset

        // Reserve IFD0: 4 entries → 2 + 4*12 + 4 = 54 bytes; starts at 8, data starts at 62.
        long ifd0Start = tiff.Position;
        w.Write((ushort)4);

        void WriteEntry(ushort tag, ushort type, uint count, uint valueOrOffset)
        {
            w.Write(tag); w.Write(type); w.Write(count); w.Write(valueOrOffset);
        }

        // Placeholder offsets are patched after writing data.
        // IFD0 entries: Make, Model, Software, ExifIFDPointer
        int makeLen = 8, modelLen = 5, swLen = 6;
        // We'll compute data offsets relative to TIFF start.
        long dataStart = ifd0Start + 2 + 4 * 12 + 4; // 62
        uint makeOff = (uint)dataStart;
        uint modelOff = (uint)(dataStart + makeLen);
        uint swOff = (uint)(dataStart + makeLen + modelLen);
        long exifIfdRel = dataStart + makeLen + modelLen + swLen;
        // align
        if (exifIfdRel % 2 != 0) exifIfdRel++;

        WriteEntry(0x010F, 2, (uint)makeLen, makeOff);
        WriteEntry(0x0110, 2, (uint)modelLen, modelOff);
        WriteEntry(0x0131, 2, (uint)swLen, swOff);
        WriteEntry(0x8769, 4, 1, (uint)exifIfdRel);
        w.Write((uint)0); // next IFD

        void WriteAscii(string s, int len)
        {
            var b = new byte[len];
            Encoding.ASCII.GetBytes(s, 0, Math.Min(s.Length, len - 1), b, 0);
            w.Write(b);
        }
        WriteAscii("TestCam", makeLen);
        WriteAscii("X100", modelLen);
        WriteAscii("CV1.0", swLen);
        while (tiff.Position < exifIfdRel) w.Write((byte)0);

        // Exif sub-IFD: 6 entries.
        long exifIfdStart = tiff.Position;
        w.Write((ushort)6);
        long exifDataStart = exifIfdStart + 2 + 6 * 12 + 4;
        int dtLen = 20, lensLen = 15;
        uint expOff = (uint)exifDataStart;              // RATIONAL 2*u32 = 8 bytes
        uint fnOff = expOff + 8;
        uint flOff = fnOff + 8;
        uint dtOff = flOff + 8;
        uint lensOff = dtOff + (uint)dtLen;
        if (lensOff % 2 != 0) lensOff++;
        WriteEntry(0x829A, 5, 1, expOff);
        WriteEntry(0x829D, 5, 1, fnOff);
        WriteEntry(0x8827, 3, 1, 200); // SHORT inline
        WriteEntry(0x920A, 5, 1, flOff);
        WriteEntry(0x9003, 2, (uint)dtLen, dtOff);
        WriteEntry(0xA434, 2, (uint)lensLen, lensOff);
        w.Write((uint)0);

        void Rational(uint num, uint den) { w.Write(num); w.Write(den); }
        Rational(1, 250);
        Rational(28, 10);
        Rational(50, 1);
        WriteAscii("2026:12:28 10:00:00", dtLen);
        while (tiff.Position < lensOff) w.Write((byte)0);
        WriteAscii("CV Lens 50mm", lensLen);
        w.Flush();
        var tiffBytes = tiff.ToArray();

        using var jpg = new MemoryStream();
        jpg.WriteByte(0xFF); jpg.WriteByte(0xD8); // SOI
        int app1Len = 2 + 6 + tiffBytes.Length;
        jpg.WriteByte(0xFF); jpg.WriteByte(0xE1);
        jpg.WriteByte((byte)(app1Len >> 8)); jpg.WriteByte((byte)(app1Len & 0xFF));
        jpg.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
        jpg.Write(tiffBytes);
        jpg.WriteByte(0xFF); jpg.WriteByte(0xD9); // EOI
        return jpg.ToArray();
    }
}
