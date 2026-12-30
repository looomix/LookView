using System.Diagnostics;
using LookView.Core;

namespace LookView.Imaging;

/// <summary>
/// Runs an offline extension host (separate executable) that renders exotic formats into a temporary PNG.
/// Keeping hosts out-of-process keeps the core small and NativeAOT friendly.
/// </summary>
public static class ExternalToolDecoder
{
    public static bool TryDecode(string exePath, string inputPath, string pack, int maxDimension,
        string? cadLayout, string? theme, CancellationToken ct,
        out DecodedPixels? pixels, out string? error, out LoadFailureKind kind)
    {
        pixels = null;
        error = null;
        kind = LoadFailureKind.None;
        var tmpDir = Path.Combine(Path.GetTempPath(), "LookView");
        var tmpPng = Path.Combine(tmpDir, "ext_" + Guid.NewGuid().ToString("N") + ".png");
        Process? proc = null;
        try
        {
            if (ct.IsCancellationRequested) { error = Loc.T("load.err.cancelled"); kind = LoadFailureKind.Cancelled; return false; }
            Directory.CreateDirectory(tmpDir);
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--input");
            psi.ArgumentList.Add(inputPath);
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(tmpPng);
            // Rasterised CAD output is capped to keep memory and zoom-pan snappy even for huge drawings.
            int effectiveMax = pack == Packs.Cad ? Math.Min(maxDimension, 3840) : maxDimension;
            psi.ArgumentList.Add("--max-dim");
            psi.ArgumentList.Add(Math.Max(256, effectiveMax).ToString());
            if (pack == Packs.Cad)
            {
                psi.ArgumentList.Add("--theme");
                psi.ArgumentList.Add(theme == "light" ? "light" : "dark");
                if (!string.IsNullOrWhiteSpace(cadLayout))
                {
                    psi.ArgumentList.Add("--layout");
                    psi.ArgumentList.Add(cadLayout);
                }
            }

            proc = Process.Start(psi);
            if (proc is null)
            {
                error = Loc.T("load.err.ext_start");
                kind = LoadFailureKind.ExtensionHost;
                return false;
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            int timeoutMs = pack == Packs.Cad ? 120_000 : 90_000;
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (proc.WaitForExit(100)) break;
                if (ct.IsCancellationRequested)
                {
                    TryKill(proc);
                    error = Loc.T("load.err.cancelled");
                    kind = LoadFailureKind.Cancelled;
                    Log.Info($"扩展包 {pack} 处理已取消: {Path.GetFileName(inputPath)}");
                    return false;
                }
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    TryKill(proc);
                    error = Loc.F("load.err.ext_timeout", timeoutMs / 1000);
                    kind = LoadFailureKind.Timeout;
                    Log.Warn($"扩展包 {pack} 超时: {Path.GetFileName(inputPath)}");
                    return false;
                }
            }
            try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 3000); } catch { /* streams closed: ignore */ }
            if (!stdoutTask.IsCompleted || !stderrTask.IsCompleted)
            {
                TryKill(proc);
                error = Loc.F("load.err.ext_timeout", timeoutMs / 1000);
                kind = LoadFailureKind.Timeout;
                return false;
            }
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "";
            var stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "";
            if (proc.ExitCode != 0)
            {
                error = Loc.F("load.err.ext_exit", proc.ExitCode, FirstLine(stderr, stdout));
                kind = LoadFailureKind.ExtensionHost;
                Log.Warn($"扩展包 {pack} 解码失败: {error}");
                return false;
            }
            if (!File.Exists(tmpPng))
            {
                error = Loc.T("load.err.ext_no_output");
                kind = LoadFailureKind.ExtensionHost;
                return false;
            }
            if (!SkiaDecoder.TryDecodeFile(tmpPng, maxDimension, out pixels, out error, out kind))
            {
                return false;
            }
            pixels = new DecodedPixels(pixels!.Bgra, pixels.Width, pixels.Height, pack == Packs.Cad ? "CadHost" : "RasterHost");
            kind = LoadFailureKind.None;
            Log.Info($"扩展包 {pack} 输出: {pixels.Width}x{pixels.Height} {FirstLine(stdout, "")}");
            return true;
        }
        catch (OperationCanceledException)
        {
            TryKill(proc);
            error = Loc.T("load.err.cancelled");
            kind = LoadFailureKind.Cancelled;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            kind = LoadFailureKind.ExtensionHost;
            Log.Warn($"扩展包调用异常: {ex.Message}");
            return false;
        }
        finally
        {
            try { proc?.Dispose(); } catch { /* ignore */ }
            try { if (File.Exists(tmpPng)) File.Delete(tmpPng); } catch { /* ignore */ }
        }
    }

    private static void TryKill(Process? proc)
    {
        if (proc is null) return;
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
    }

    /// <summary>Asks the CAD extension host for its paper-space layout names (model space is implicit).</summary>
    public static List<string> ListCadLayouts(string exePath, string inputPath, CancellationToken ct = default)
    {
        var result = new List<string>();
        Process? proc = null;
        try
        {
            if (ct.IsCancellationRequested) return result;
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--list-layouts");
            psi.ArgumentList.Add("--input");
            psi.ArgumentList.Add(inputPath);
            proc = Process.Start(psi);
            if (proc is null) return result;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (proc.WaitForExit(100)) break;
                if (ct.IsCancellationRequested || sw.ElapsedMilliseconds > 15_000)
                {
                    TryKill(proc);
                    return result;
                }
            }
            try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 3000); } catch { return result; }
            if (!stdoutTask.IsCompleted || !stderrTask.IsCompleted)
            {
                TryKill(proc);
                return result;
            }
            if (proc.ExitCode != 0) return result;
            using var doc = System.Text.Json.JsonDocument.Parse(stdoutTask.Result);
            if (doc.RootElement.TryGetProperty("layouts", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var name = item.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) result.Add(name!);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取 CAD 布局列表失败: " + ex.Message);
        }
        finally
        {
            try { proc?.Dispose(); } catch { /* ignore */ }
        }
        return result;
    }

    private static string FirstLine(string a, string b)
    {
        foreach (var s in new[] { a, b })
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(line)) return line;
        }
        return "";
    }
}
