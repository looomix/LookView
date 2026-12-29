using System.Runtime.InteropServices;
using SkiaSharp;

namespace LookView.Imaging;

/// <summary>Decoded multi-frame image (GIF / animated WebP): frames share one canvas size.</summary>
public sealed class AnimationData
{
    public List<DecodedPixels> Frames { get; } = new();
    public List<int> DelaysMs { get; } = new();
    /// <summary>Total number of plays: 0 = loop forever, N = play exactly N times (including the first pass).</summary>
    public int LoopCount { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsAnimated => Frames.Count > 1;
    public bool Truncated { get; set; }
}

/// <summary>Decodes animated GIF / WebP into premultiplied BGRA frames with disposal handling delegated to Skia.</summary>
public static class AnimationDecoder
{
    public const int MaxFrames = 400;
    public const long MaxFrameBufferBytes = 160L * 1024 * 1024;

    public static bool IsAnimationCandidate(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".gif" or ".webp";
    }

    /// <summary>
    /// Converts Skia's "repetition count" (extra repeats after the first play; -1 = forever) into a total play count.
    /// Example: repetition 0 → 1 play, repetition 1 → 2 plays, -1 → 0 (infinite).
    /// </summary>
    public static int TotalPlaysFromRepetition(long repetitionCount)
        => repetitionCount < 0 ? 0 : (int)Math.Min(repetitionCount + 1, int.MaxValue);

    /// <summary>Quickly reports whether the file holds more than one frame (cheap header-only probe).</summary>
    public static bool HasMultipleFrames(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var managed = new SKManagedStream(fs, disposeManagedStream: false);
            using var codec = SKCodec.Create(managed);
            return codec is not null && codec.FrameCount > 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Returns null when the file is a still image, cannot be read, or exceeds the safety limits.</summary>
    public static AnimationData? TryDecode(string path, int maxDimension, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return null;
        try
        {
            using var fs = File.OpenRead(path);
            using var managed = new SKManagedStream(fs, disposeManagedStream: false);
            using var codec = SKCodec.Create(managed);
            if (codec is null) return null;
            int frameCount = codec.FrameCount;
            if (frameCount <= 1) return null;

            int srcW = codec.Info.Width, srcH = codec.Info.Height;
            if (srcW <= 0 || srcH <= 0) return null;

            float scale = 1f;
            if (maxDimension > 0 && Math.Max(srcW, srcH) > maxDimension)
                scale = (float)maxDimension / Math.Max(srcW, srcH);
            int w = Math.Max(1, (int)MathF.Round(srcW * scale));
            int h = Math.Max(1, (int)MathF.Round(srcH * scale));

            long frameBytes = (long)w * h * 4;
            int limitByMemory = (int)Math.Min(MaxFrames, Math.Max(1, MaxFrameBufferBytes / Math.Max(1, frameBytes)));
            bool truncated = frameCount > limitByMemory;
            int count = Math.Min(frameCount, limitByMemory);

            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            var anim = new AnimationData { Width = w, Height = h, Truncated = truncated };
            var buffers = new List<byte[]>(count);
            var frameMeta = new List<SKCodecFrameInfo>(count);
            // Only read metadata for the frames we actually decode (huge GIFs can have thousands of frames).
            for (int i = 0; i < count; i++)
            {
                if (ct.IsCancellationRequested) return null;
                codec.GetFrameInfo(i, out var fi);
                frameMeta.Add(fi);
            }

            anim.LoopCount = TotalPlaysFromRepetition(codec.RepetitionCount);

            var work = new byte[frameBytes];
            var handle = GCHandle.Alloc(work, GCHandleType.Pinned);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (ct.IsCancellationRequested) return null;
                    var meta = frameMeta[i];
                    int prior = meta.RequiredFrame;
                    if (prior >= 0 && prior < buffers.Count)
                    {
                        Buffer.BlockCopy(buffers[prior], 0, work, 0, (int)frameBytes);
                    }
                    var opts = new SKCodecOptions { FrameIndex = i, PriorFrame = prior >= 0 ? prior : -1 };
                    var code = codec.GetPixels(info, handle.AddrOfPinnedObject(), opts);
                    if (code is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    {
                        if (i == 0) return null;
                        break;
                    }
                    var copy = new byte[frameBytes];
                    Buffer.BlockCopy(work, 0, copy, 0, (int)frameBytes);
                    buffers.Add(copy);
                    int delay = meta.Duration > 0 ? meta.Duration : 10;
                    // Browsers clamp very short delays; 10 ms floor keeps playback sane.
                    anim.DelaysMs.Add(Math.Clamp(delay, 10, 60000));
                }
            }
            finally
            {
                handle.Free();
            }

            if (buffers.Count <= 1) return null;
            for (int i = 0; i < buffers.Count; i++)
                anim.Frames.Add(new DecodedPixels(buffers[i], w, h, "Skia"));
            return anim;
        }
        catch
        {
            return null;
        }
    }
}