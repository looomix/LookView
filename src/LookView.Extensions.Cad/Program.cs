using System.Diagnostics;
using System.Text.Json;

namespace LookView.Extensions.Cad;

internal static class Program
{
    private static int Main(string[] args)
    {
        string? input = null, output = null, theme = "dark", layout = null;
        bool listLayouts = false;
        int maxDim = 2400;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--input" when i + 1 < args.Length: input = args[++i]; break;
                case "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--max-dim" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int parsedMax) && parsedMax > 0)
                        maxDim = parsedMax;
                    break;
                case "--theme" when i + 1 < args.Length: theme = args[++i]; break;
                case "--layout" when i + 1 < args.Length: layout = args[++i]; break;
                case "--list-layouts": listLayouts = true; break;
                case "--version": Console.WriteLine("LookView.Ext.Cad 0.3.1 (ACadSharp + SkiaSharp)"); return 0;
            }
        }
        if (string.IsNullOrWhiteSpace(input) || (!listLayouts && string.IsNullOrWhiteSpace(output)))
        {
            Console.Error.WriteLine("usage: LookView.Ext.Cad --input <dwg|dxf> --output <png> [--max-dim N] [--theme dark|light] [--layout <name>] | --list-layouts --input <dwg|dxf>");
            return 64;
        }
        if (!File.Exists(input))
        {
            Console.Error.WriteLine("input file not found");
            return 66;
        }
        maxDim = Math.Clamp(maxDim, 256, 12000);

        if (listLayouts)
        {
            if (!CadRenderer.ListLayouts(input, out var layouts, out var listError))
            {
                Console.Error.WriteLine(listError ?? "layout listing failed");
                return 1;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, layouts }));
            return 0;
        }

        var sw = Stopwatch.StartNew();
        if (!CadRenderer.TryRender(input, output!, maxDim, theme != "light", out var stats, out var error, layout))
        {
            Console.Error.WriteLine(error ?? "render failed");
            return 1;
        }
        sw.Stop();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true,
            width = stats!.Width,
            height = stats.Height,
            entities = stats.Entities,
            layers = stats.Layers,
            primitives = stats.Primitives,
            minX = stats.MinX,
            minY = stats.MinY,
            maxX = stats.MaxX,
            maxY = stats.MaxY,
            ms = sw.ElapsedMilliseconds,
        }));
        return 0;
    }
}
