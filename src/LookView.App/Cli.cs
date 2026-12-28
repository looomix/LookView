using LookView.Core;
using LookView.Imaging;

namespace LookView.App;

/// <summary>Headless commands for smoke testing the decoding pipeline without showing a window.</summary>
internal static class Cli
{
    public static void PrintHelp()
    {
        Console.WriteLine("LookView " + AppInfo.Version);
        Console.WriteLine("用法：");
        Console.WriteLine("  LookView.exe [图片或图纸路径]        启动图形界面并打开文件");
        Console.WriteLine("  LookView.exe --render <input> <output.bmp> [maxDim] [--bg #RRGGBB] [--layout <CAD 布局名>]");
        Console.WriteLine("                                        无界面渲染为 32 位 BMP（用于测试/批处理/扩展包验证）");
        Console.WriteLine("  LookView.exe --help                 显示此帮助");
    }

    public static int RunRender(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* no console attached */ }
        if (args.Length < 3)
        {
            Console.Error.WriteLine("用法: LookView --render <input> <output.bmp> [maxDim] [--bg #RRGGBB]");
            return 64;
        }

        var input = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        int maxDim = ImageLoader.DefaultMaxDimension;
        string? bgHex = null;
        string? cadLayout = null;
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--bg" && i + 1 < args.Length)
            {
                bgHex = args[++i];
            }
            else if (args[i] == "--layout" && i + 1 < args.Length)
            {
                cadLayout = args[++i];
            }
            else if (int.TryParse(args[i], out var v) && v >= 64)
            {
                maxDim = v;
            }
        }

        if (!File.Exists(input))
        {
            Console.Error.WriteLine("文件不存在: " + input);
            return 66;
        }

        try
        {
            var paths = AppPaths.Create();
            paths.EnsureDataDirectories();
            Log.Attach(paths);
            var loader = new ImageLoader(paths);
            var result = loader.Load(input, maxDim, cadLayout);
            if (result.Status != LoadStatus.Ok || result.Pixels is null)
            {
                Console.Error.WriteLine($"渲染失败 [{result.Status}]: {result.Error ?? "未知错误"}" +
                                        (result.RequiredPack is null ? "" : $" (需要扩展包 {result.RequiredPack})"));
                return 3;
            }

            var px = result.Pixels;
            if (bgHex is not null && TryParseColor(bgHex, out var r, out var g, out var b))
            {
                OverBackground(px, r, g, b);
            }

            var dir = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            WriteBmp(output, px);
            Console.WriteLine($"OK {px.Width}x{px.Height} decoder={result.Decoder ?? "?"} format={result.FormatName ?? "?"} bytes={new FileInfo(output).Length}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("渲染异常: " + ex);
            return 1;
        }
    }

    private static bool TryParseColor(string hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v))
        {
            r = (byte)(v >> 16);
            g = (byte)(v >> 8);
            b = (byte)v;
            return true;
        }
        return false;
    }

    private static void OverBackground(DecodedPixels px, byte r, byte g, byte b)
    {
        var data = px.Bgra;
        for (int i = 0; i + 3 < data.Length; i += 4)
        {
            int a = data[i + 3];
            int ia = 255 - a;
            data[i] = (byte)((data[i] * a + b * ia + 127) / 255);
            data[i + 1] = (byte)((data[i + 1] * a + g * ia + 127) / 255);
            data[i + 2] = (byte)((data[i + 2] * a + r * ia + 127) / 255);
            data[i + 3] = 255;
        }
    }

    /// <summary>Writes a 32-bit BI_RGB BMP (bottom-up BGRA) — lossless and trivial to write or verify in tests.</summary>
    private static void WriteBmp(string path, DecodedPixels px)
    {
        int w = px.Width, h = px.Height;
        int rowSize = w * 4;
        int pixelBytes = rowSize * h;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((byte)'B'); bw.Write((byte)'M');
        bw.Write(54 + pixelBytes);
        bw.Write(0);
        bw.Write(54);
        bw.Write(40);
        bw.Write(w);
        bw.Write(h);
        bw.Write((short)1);
        bw.Write((short)32);
        bw.Write(0);
        bw.Write(pixelBytes);
        bw.Write(2835); bw.Write(2835);
        bw.Write(0); bw.Write(0);
        var row = new byte[rowSize];
        for (int y = h - 1; y >= 0; y--)
        {
            Buffer.BlockCopy(px.Bgra, y * rowSize, row, 0, rowSize);
            bw.Write(row);
        }
    }
}
