using System.Runtime.InteropServices;
using System.Text;
using LookView.Core;
using LookView.Imaging;

namespace LookView.App;

/// <summary>Headless commands for smoke testing the decoding pipeline without showing a window.</summary>
internal static class Cli
{
    private const int AttachParentProcess = -1;
    private static readonly StringBuilder Transcript = new();
    private static string? _transcriptPath;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    /// <summary>
    /// LookView is a WinExe (no console of its own). Attach to the parent terminal so --help / --render output is visible;
    /// when started without a terminal and without redirected output, allocate a console window for it.
    /// </summary>
    public static void AttachParentConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (AttachConsole(AttachParentProcess))
            {
                try { Console.OutputEncoding = Encoding.UTF8; } catch { /* redirected handle */ }
                return;
            }
            if (!Console.IsOutputRedirected && AllocConsole())
            {
                try { Console.OutputEncoding = Encoding.UTF8; } catch { /* ignore */ }
            }
        }
        catch
        {
            // No console available: output still goes to the transcript file.
        }
    }

    private static void Out(string text)
    {
        Transcript.AppendLine(text);
        try { Console.WriteLine(text); } catch { /* ignore */ }
    }

    private static void Err(string text)
    {
        Transcript.AppendLine(text);
        try { Console.Error.WriteLine(text); } catch { /* ignore */ }
    }

    /// <summary>Keeps a copy of the last CLI run in %TEMP%\LookView\last-render.log so results are inspectable even without a console.</summary>
    private static void FlushTranscript()
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "LookView");
            Directory.CreateDirectory(dir);
            _transcriptPath = Path.Combine(dir, "last-render.log");
            File.WriteAllText(_transcriptPath, Transcript.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // ignore
        }
    }

    public static void PrintHelp()
    {
        Out("LookView " + AppInfo.Version + "（" + AppInfo.DisplayName + "）");
        Out("用法：");
        Out("  LookView.exe [图片或图纸路径 | 文件夹路径]        启动图形界面并打开文件或文件夹");
        Out("  LookView.exe --render <input> <output.bmp> [maxDim] [--bg #RRGGBB] [--layout <CAD 布局名>]");
        Out("                                                  无界面渲染为 32 位 BMP（用于测试/批处理/扩展包验证）");
        Out("  LookView.exe --help                             显示此帮助");
        Out("输出同时写入 " + Path.Combine(Path.GetTempPath(), "LookView", "last-render.log"));
        FlushTranscript();
    }

    public static int RunRender(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* no console attached */ }
        try
        {
            if (args.Length < 3)
            {
                Err("用法: LookView --render <input> <output.bmp> [maxDim] [--bg #RRGGBB] [--layout <CAD 布局名>]");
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
                Err("文件不存在: " + input);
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
                    Err($"渲染失败 [{result.Status}/{result.FailureKind}]: {result.Error ?? "未知错误"}" +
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
                Out($"OK {px.Width}x{px.Height} decoder={result.Decoder ?? "?"} format={result.FormatName ?? "?"} bytes={new FileInfo(output).Length}");
                return 0;
            }
            catch (Exception ex)
            {
                Err("渲染异常: " + ex);
                return 1;
            }
        }
        finally
        {
            FlushTranscript();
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
