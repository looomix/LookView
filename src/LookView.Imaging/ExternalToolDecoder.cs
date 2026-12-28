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
        out DecodedPixels? pixels, out string? error, string? cadLayout = null, string? theme = null)
    {
        pixels = null;
        error = null;
        var tmpDir = Path.Combine(Path.GetTempPath(), "LookView");
        var tmpPng = Path.Combine(tmpDir, "ext_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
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

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                error = "无法启动扩展包进程";
                return false;
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(pack == Packs.Cad ? 120_000 : 90_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                error = "扩展包处理超时";
                return false;
            }
            Task.WaitAll(stdoutTask, stderrTask);
            var stdout = stdoutTask.Result;
            var stderr = stderrTask.Result;
            if (proc.ExitCode != 0)
            {
                error = $"扩展包返回错误（{proc.ExitCode}）：{FirstLine(stderr, stdout)}";
                Log.Warn($"扩展包 {pack} 解码失败: {error}");
                return false;
            }
            if (!File.Exists(tmpPng))
            {
                error = "扩展包没有生成图像输出";
                return false;
            }
            if (!SkiaDecoder.TryDecodeFile(tmpPng, maxDimension, out pixels, out error))
            {
                return false;
            }
            pixels = new DecodedPixels(pixels!.Bgra, pixels.Width, pixels.Height, pack == Packs.Cad ? "CadHost" : "RasterHost");
            Log.Info($"扩展包 {pack} 输出: {pixels.Width}x{pixels.Height} {FirstLine(stdout, "")}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Warn($"扩展包调用异常: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (File.Exists(tmpPng)) File.Delete(tmpPng); } catch { /* ignore */ }
        }
    }

    /// <summary>Asks the CAD extension host for its paper-space layout names (model space is implicit).</summary>
    public static List<string> ListCadLayouts(string exePath, string inputPath)
    {
        var result = new List<string>();
        try
        {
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
            using var proc = Process.Start(psi);
            if (proc is null) return result;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(15_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return result;
            }
            Task.WaitAll(stdoutTask, stderrTask);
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
