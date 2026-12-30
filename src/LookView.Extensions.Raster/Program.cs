using ImageMagick;

namespace LookView.Extensions.Raster;

/// <summary>
/// Offline codec host for professional raster formats (TIFF, PSD, HEIC, AVIF, JXL, EXR, RAW...).
/// Renders the first page/frame to PNG; the main LookView app loads that PNG.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? input = null, output = null;
        int maxDim = 12000;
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
                case "--version": Console.WriteLine("LookView.Ext.Raster 0.3.1"); return 0;
            }
        }
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output))
        {
            Console.Error.WriteLine("usage: LookView.Ext.Raster --input <file> --output <png> [--max-dim N]");
            return 64;
        }
        if (!File.Exists(input))
        {
            Console.Error.WriteLine("input file not found");
            return 66;
        }
        maxDim = Math.Clamp(maxDim, 256, 12000);

        try
        {
            var settings = new MagickReadSettings
            {
                FrameIndex = 0,
                FrameCount = 1,
            };
            using var image = new MagickImage(input, settings);
            image.AutoOrient();

            if (maxDim > 0 && Math.Max(image.Width, image.Height) > (uint)maxDim)
            {
                var geometry = new MagickGeometry((uint)maxDim, (uint)maxDim)
                {
                    IgnoreAspectRatio = false,
                    Greater = true,
                };
                image.Resize(geometry);
            }

            image.Depth = 8;
            image.Format = MagickFormat.Png32;
            image.Write(output);
            Console.WriteLine($"{{\"ok\":true,\"width\":{image.Width},\"height\":{image.Height},\"format\":\"{image.Format}\"}}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
}
