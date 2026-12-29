using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using LookView.Core;

namespace LookView.Setup;

public sealed record InstallProgress(
    double Fraction,
    int StepIndex,
    string Stage,
    string Detail,
    long BytesDone,
    long BytesTotal,
    double BytesPerSecond);

public sealed record PayloadStats(double PackageBytes, double InstalledBytes, int FileCount, string Version);
public sealed record UninstallProgress(double Fraction, int StepIndex, string Stage, string Detail);

/// <summary>安装/卸载的真实执行引擎（与界面完全解耦，便于单元测试）。</summary>
public sealed class InstallerEngine
{
    public const string PayloadResourceName = "payload.zip";
    public const string UninstallerResourceName = "uninstaller.exe";
    public const string UninstallRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LookView";
    private const string DisplayName = "LookView 专业看图";
    private const string Publisher = "LookView contributors";
    private const string AppExeName = "LookView.exe";
    private const string UninstallExeName = "uninstall.exe";

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LookView");

    public static string UserDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LookView");

    public static long PackageSize
    {
        get
        {
            try
            {
                using var s = typeof(InstallerEngine).Assembly.GetManifestResourceStream(PayloadResourceName);
                return s?.Length ?? 0;
            }
            catch
            {
                return 0;
            }
        }
    }

    public static long UninstallerResourceSize
    {
        get
        {
            try
            {
                using var s = typeof(InstallerEngine).Assembly.GetManifestResourceStream(UninstallerResourceName);
                return s?.Length ?? 0;
            }
            catch
            {
                return 0;
            }
        }
    }

    public static PayloadStats GetPayloadStats()
    {
        try
        {
            long uninstallerBytes = UninstallerResourceSize;
            using var s = typeof(InstallerEngine).Assembly.GetManifestResourceStream(PayloadResourceName);
            if (s == null)
                return new PayloadStats(0, 0, 0, string.Empty);
            long pkg = s.Length;
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            long installed = uninstallerBytes;
            int count = uninstallerBytes > 0 ? 1 : 0;
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name))
                    continue;
                installed += e.Length;
                count++;
            }
            return new PayloadStats(pkg + uninstallerBytes, installed, count, AppVersion);
        }
        catch
        {
            return new PayloadStats(0, 0, 0, string.Empty);
        }
    }

    public static string AppVersion
    {
        get
        {
            var v = typeof(InstallerEngine).Assembly.GetName().Version;
            return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>是否已有 LookView 主程序在运行（安装/卸载前必须关闭，避免文件被占用）。</summary>
    public static bool IsLookViewRunning()
    {
        try
        {
            var current = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("LookView"))
            {
                try
                {
                    if (p.Id != current && !p.HasExited)
                        return true;
                }
                catch
                {
                    // 进程可能刚好退出
                }
            }
        }
        catch
        {
            // 查询失败时不阻塞安装
        }
        return false;
    }

    public static string NormalizeDirectory(string path) =>
        Path.GetFullPath(path.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>校验最终安装目录：拒绝系统关键位置与非空的无关联目录。</summary>
    public static void ValidateInstallDirectory(string normalizedDir, out bool isExistingInstall)
    {
        if (string.IsNullOrWhiteSpace(normalizedDir) || normalizedDir.Length <= 3)
            throw new InvalidOperationException("安装位置无效，请选择一个普通文件夹。");

        string root = Path.GetPathRoot(normalizedDir)?.TrimEnd(Path.DirectorySeparatorChar) ?? string.Empty;
        if (string.Equals(normalizedDir, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能直接安装到磁盘根目录，请选择一个子文件夹。");

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows) &&
            (string.Equals(normalizedDir, windows, StringComparison.OrdinalIgnoreCase) ||
             normalizedDir.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("不能安装到系统目录，请选择其他位置。");

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && string.Equals(normalizedDir, profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请不要直接安装到用户主目录，请选择其下的子文件夹。");

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if ((!string.IsNullOrEmpty(desktop) && string.Equals(normalizedDir, desktop, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(docs) && string.Equals(normalizedDir, docs, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请不要直接安装到桌面或文档目录，请选择其下的子文件夹。");

        isExistingInstall = File.Exists(Path.Combine(normalizedDir, AppExeName));
        if (!isExistingInstall && Directory.Exists(normalizedDir))
        {
            bool hasAny;
            try
            {
                hasAny = Directory.EnumerateFileSystemEntries(normalizedDir).Any();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"无法访问所选文件夹：{ex.Message}");
            }
            if (hasAny)
                throw new InvalidOperationException("所选文件夹不是空文件夹。请选择空文件夹，或已有的 LookView 安装目录（用于升级覆盖）。");
        }
    }

    /// <summary>
    /// 将文件夹选择器中选中的位置解析为最终安装目录：
    /// - 已存在的 LookView 安装目录、空文件夹或尚不存在的新目录：直接使用；
    /// - 磁盘根目录或已有内容的普通文件夹：视为父目录，自动使用/创建其下的 LookView 子文件夹；
    /// - 系统目录与名为 LookView 的非空无关文件夹：拒绝并给出明确提示。
    /// </summary>
    public static string ResolveInstallDirectory(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
            throw new InvalidOperationException("安装位置无效，请选择一个普通文件夹。");

        string normalized = NormalizeDirectory(selectedPath);
        if (normalized.Length == 2 && char.IsLetter(normalized[0]) && normalized[1] == ':')
            normalized += Path.DirectorySeparatorChar;

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows) &&
            (string.Equals(normalized, windows, StringComparison.OrdinalIgnoreCase) ||
             normalized.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("不能安装到系统目录，请选择其他位置。");

        bool isExistingInstall = File.Exists(Path.Combine(normalized, AppExeName));
        if (!isExistingInstall && Directory.Exists(normalized))
        {
            bool hasAny;
            try
            {
                hasAny = Directory.EnumerateFileSystemEntries(normalized).Any();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"无法访问所选文件夹：{ex.Message}");
            }

            if (hasAny)
            {
                if (string.Equals(Path.GetFileName(normalized), "LookView", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("所选 LookView 文件夹不是空文件夹，也不是有效的 LookView 安装目录。");
                normalized = Path.Combine(normalized, "LookView");
            }
        }

        ValidateInstallDirectory(normalized, out _);
        return normalized;
    }

    public async Task InstallAsync(string installDir, bool desktopShortcut, bool associateImages, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (IsLookViewRunning())
            throw new InvalidOperationException("检测到 LookView 正在运行。请先关闭所有 LookView 窗口，再重新安装。");

        string root = NormalizeDirectory(installDir);
        ValidateInstallDirectory(root, out bool isExistingInstall);

        string selfPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("无法定位安装程序自身路径。");
        string targetExe = Path.Combine(root, AppExeName);
        string targetUninstall = Path.Combine(root, UninstallExeName);
        long selfSize = new FileInfo(selfPath).Length;
        long uninstallerSize = UninstallerResourceSize;
        // 正式发布包内嵌独立的轻量卸载程序（约 50 MB，而不是把整个安装器 170 MB 复制进去）；
        // 开发/测试构建没有内嵌卸载程序时退回复制安装器自身，保证功能仍可用。
        bool needCopySelf = uninstallerSize <= 0;
        long installedUninstallerBytes = needCopySelf ? selfSize : uninstallerSize;

        using var payloadStream = typeof(InstallerEngine).Assembly.GetManifestResourceStream(PayloadResourceName)
                                  ?? throw new InvalidOperationException("安装包数据缺失（payload.zip）。请重新下载安装程序。");
        using var zip = new ZipArchive(payloadStream, ZipArchiveMode.Read);

        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        if (files.Count == 0)
            throw new InvalidOperationException("安装包内容为空，无法安装。");

        string? commonRoot = DetectCommonRoot(zip.Entries);
        long payloadBytes = files.Sum(e => e.Length);
        long totalBytes = payloadBytes + installedUninstallerBytes;
        var reporter = new Reporter(progress, totalBytes);

        try
        {
            await InstallCoreAsync(root, isExistingInstall, desktopShortcut, associateImages, selfPath, targetExe, targetUninstall, needCopySelf, commonRoot, files, totalBytes, reporter, ct).ConfigureAwait(false);
        }
        catch
        {
            // 全新安装失败/取消：清掉本次创建的半成品目录，保证可以立即重试；
            // 覆盖升级失败时保留旧文件以便重试覆盖，不删除用户原有安装。
            if (!isExistingInstall)
                TryDeleteDirectory(root);
            throw;
        }

        reporter.Report(3, "完成", "LookView 已安装完成", 1.0, force: true);
    }

    private static async Task InstallCoreAsync(
        string root, bool isExistingInstall, bool desktopShortcut, bool associateImages, string selfPath,
        string targetExe, string targetUninstall, bool needCopySelf,
        string? commonRoot, List<ZipArchiveEntry> files, long totalBytes, Reporter reporter, CancellationToken ct)
    {
        // ── 阶段 0：准备 ──
        reporter.Report(0, "准备安装", isExistingInstall ? "检查已有安装并准备更新…" : "准备安装目录…", 0.01, force: true);
        ct.ThrowIfCancellationRequested();

        Directory.CreateDirectory(root);
        ct.ThrowIfCancellationRequested();

        // 写权限探测：尽早发现只读/无权限目录
        string probe = Path.Combine(root, ".lookview-write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await File.WriteAllBytesAsync(probe, new byte[] { 1 }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException($"该位置没有写入权限：{ex.Message}", ex);
        }
        finally
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { /* 忽略 */ }
        }

        // 覆盖升级时清理旧扩展包与示例，避免残留旧版本文件；全新空目录无需清理
        if (isExistingInstall)
        {
            reporter.Report(0, "准备安装", "清理旧版扩展包与示例…", 0.03, force: true);
            TryDeleteDirectory(Path.Combine(root, "extensions"));
            TryDeleteDirectory(Path.Combine(root, "samples"));
        }

        string rootWithSep = root + Path.DirectorySeparatorChar;
        reporter.Report(1, "复制文件", $"正在释放 {files.Count} 个文件…", 0.04, force: true);

        // ── 阶段 1：复制文件（边解压边按字节回报进度） ──
        byte[] buffer = new byte[1024 * 1024];
        foreach (var entry in files)
        {
            ct.ThrowIfCancellationRequested();
            string rel = entry.FullName;
            if (commonRoot != null && rel.StartsWith(commonRoot, StringComparison.Ordinal))
                rel = rel.Substring(commonRoot.Length);
            rel = rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (rel.Length == 0)
                continue;

            string destPath = Path.GetFullPath(Path.Combine(root, rel));
            if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"安装包包含非法路径：{entry.FullName}");

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            await using (var src = entry.Open())
            await using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int read;
                while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    reporter.BytesDone += read;
                    double frac = 0.04 + 0.82 * (reporter.BytesDone / (double)Math.Max(1, totalBytes));
                    reporter.Report(1, "复制文件", $"正在释放 {Path.GetFileName(destPath)}", frac);
                }
            }

            try { File.SetLastWriteTimeUtc(destPath, entry.LastWriteTime.UtcDateTime); } catch { /* 某些文件系统不支持，忽略 */ }
        }

        // ── 阶段 1b：写入卸载程序（优先使用内嵌的轻量卸载程序，回退为复制安装器自身） ──
        if (needCopySelf)
        {
            ct.ThrowIfCancellationRequested();
            reporter.Report(1, "复制文件", "写入卸载程序…", 0.04 + 0.82 * (reporter.BytesDone / (double)Math.Max(1, totalBytes)), force: true);
            await using var src = new FileStream(selfPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var dst = new FileStream(targetUninstall, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
            int read;
            while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                reporter.BytesDone += read;
                double frac = 0.04 + 0.82 * (reporter.BytesDone / (double)Math.Max(1, totalBytes));
                reporter.Report(1, "复制文件", "写入卸载程序…", frac);
            }
        }
        else
        {
            ct.ThrowIfCancellationRequested();
            reporter.Report(1, "复制文件", "写入卸载程序…", 0.04 + 0.82 * (reporter.BytesDone / (double)Math.Max(1, totalBytes)), force: true);
            using var uninst = typeof(InstallerEngine).Assembly.GetManifestResourceStream(UninstallerResourceName)
                               ?? throw new InvalidOperationException("安装包缺少卸载程序组件，请重新下载安装程序。");
            await using var dst = new FileStream(targetUninstall, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
            int read;
            while ((read = await uninst.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                reporter.BytesDone += read;
                double frac = 0.04 + 0.82 * (reporter.BytesDone / (double)Math.Max(1, totalBytes));
                reporter.Report(1, "复制文件", "写入卸载程序…", frac);
            }
        }

        if (!File.Exists(targetExe))
            throw new InvalidOperationException("安装包中未找到 LookView.exe，安装无法继续。");

        // ── 阶段 2：写入系统集成（快捷方式 + 卸载登记） ──
        ct.ThrowIfCancellationRequested();
        reporter.Report(2, "写入系统集成", "创建开始菜单快捷方式…", 0.90, force: true);
        string description = "LookView 专业看图 - 干净、轻快、开源的看图软件";
        ShortcutHelper.CreateShortcut(ShortcutHelper.StartMenuShortcutPath, targetExe, root, description, targetExe);

        ct.ThrowIfCancellationRequested();
        if (desktopShortcut)
        {
            reporter.Report(2, "写入系统集成", "创建桌面快捷方式…", 0.93, force: true);
            ShortcutHelper.CreateShortcut(ShortcutHelper.DesktopShortcutPath, targetExe, root, description, targetExe);
        }
        else if (ShortcutHelper.IsShortcutFor(ShortcutHelper.DesktopShortcutPath, targetExe))
        {
            ShortcutHelper.TryDeleteShortcut(ShortcutHelper.DesktopShortcutPath);
        }

        ct.ThrowIfCancellationRequested();
        reporter.Report(2, "写入系统集成", "登记卸载信息…", 0.96, force: true);
        WriteUninstallRegistration(root, targetExe, targetUninstall, totalBytes);

        // 图片文件关联与图标：所有写入均在 HKCU，无需管理员权限。
        // 保留用户在设置中已有的 CAD / 右键菜单选择；raster 扩展包随完整安装包一起提供时默认登记图片专业格式。
        if (associateImages)
        {
            ct.ThrowIfCancellationRequested();
            reporter.Report(2, "写入系统集成", "登记图片打开方式与图标…", 0.98, force: true);
            try
            {
                var shell = new ShellIntegration(targetExe);
                bool raster = Directory.Exists(Path.Combine(root, "extensions", "Raster"));
                bool keepCad = Directory.Exists(Path.Combine(root, "extensions", "Cad")) && shell.IsGroupRegistered(Packs.Cad);
                bool keepMenu = shell.IsContextMenuRegistered;
                shell.Apply(images: true, raster: raster, cad: keepCad, contextMenu: keepMenu);
            }
            catch
            {
                // 关联登记失败不破坏主程序安装；用户仍可在应用内「文件关联与右键菜单」中重试。
            }
        }
    }

    public async Task UninstallAsync(string installDir, bool removeUserData, IProgress<UninstallProgress>? progress, CancellationToken ct)
    {
        string root = NormalizeDirectory(installDir);
        if (!File.Exists(Path.Combine(root, AppExeName)))
            throw new InvalidOperationException("未找到 LookView 安装目录，无法卸载。");
        if (IsLookViewRunning())
            throw new InvalidOperationException("检测到 LookView 正在运行。请先关闭所有 LookView 窗口，再卸载。");

        string selfPath = Environment.ProcessPath ?? string.Empty;
        var sw = Stopwatch.StartNew();
        double lastReport = -1;
        void Report(double frac, int step, string stage, string detail, bool force = false)
        {
            double now = sw.Elapsed.TotalSeconds;
            if (!force && step == 1 && now - lastReport < 0.045)
                return;
            lastReport = now;
            progress?.Report(new UninstallProgress(Math.Clamp(frac, 0, 1), step, stage, detail));
        }

        Report(0.01, 0, "准备卸载", "正在检查安装目录…", force: true);
        ct.ThrowIfCancellationRequested();

        var allFiles = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList();
        long totalBytes = 0;
        foreach (var f in allFiles)
        {
            if (SamePath(f, selfPath))
                continue;
            try { totalBytes += new FileInfo(f).Length; } catch { /* 忽略 */ }
        }

        long doneBytes = 0;
        var failures = new List<string>();
        var selfName = Path.GetFileName(selfPath);
        Report(0.04, 1, "移除文件", "正在移除程序文件…", force: true);

        foreach (var file in allFiles)
        {
            ct.ThrowIfCancellationRequested();
            long len = 0;
            try { len = new FileInfo(file).Length; } catch { /* 忽略 */ }

            // 卸载程序自身（当前进程的可执行文件）保留到最后由 cmd 删除
            if (SamePath(file, selfPath) ||
                (string.Equals(Path.GetFileName(file), selfName, StringComparison.OrdinalIgnoreCase) && SamePath(file, selfPath)))
            {
                continue;
            }

            // 兼容：如果当前是从别处启动的 uninstall 且安装目录还有 uninstall.exe，也保留它交给 cmd 清理？不，可正常删除旧的。
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(file)}（{ex.Message}）");
            }

            doneBytes += len;
            Report(0.04 + 0.80 * (doneBytes / (double)Math.Max(1, totalBytes)), 1, "移除文件", $"正在移除 {Path.GetFileName(file)}");
        }

        // 删除空子目录（保留根目录与正在运行的卸载程序）
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                ct.ThrowIfCancellationRequested();
                if (SamePath(dir, root))
                    continue;
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, false);
                }
                catch
                {
                    // 目录中仍有保留文件（例如自删中的 uninstall.exe）时忽略
                }
            }
        }
        catch
        {
            // 枚举失败时忽略
        }

        ct.ThrowIfCancellationRequested();
        Report(0.88, 2, "清理登记", "移除快捷方式、文件关联与卸载登记…", force: true);
        ShortcutHelper.TryDeleteShortcut(ShortcutHelper.StartMenuShortcutPath);
        ShortcutHelper.TryDeleteShortcut(ShortcutHelper.DesktopShortcutPath);
        try
        {
            new ShellIntegration(Path.Combine(root, AppExeName)).UnregisterAll();
        }
        catch (Exception ex)
        {
            failures.Add($"文件关联清理（{ex.Message}）");
        }
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegSubKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            failures.Add($"卸载登记（{ex.Message}）");
        }

        if (removeUserData)
        {
            ct.ThrowIfCancellationRequested();
            Report(0.94, 2, "清理登记", "移除设置、缓存与日志…", force: true);
            if (!TryDeleteDirectory(UserDataDir))
                failures.Add("用户数据目录（部分文件可能正被占用）");
        }

        // 为“完成”界面稍作停顿，避免进度条瞬间跳完；取消时立即返回
        try { await Task.Delay(220, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; }

        Report(1.0, 3, "完成", "程序文件已移除，关闭窗口后将清理安装目录", force: true);

        if (failures.Count > 0)
            throw new IOException("以下项目未能完全移除：\n" + string.Join("\n", failures));
    }

    public static void WriteUninstallRegistration(string root, string exePath, string uninstallExePath, long totalBytes)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegSubKey, writable: true)
                        ?? throw new InvalidOperationException("无法写入当前用户的卸载登记信息。");
        key.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
        key.SetValue("Publisher", Publisher, RegistryValueKind.String);
        key.SetValue("DisplayIcon", "\"" + exePath + "\",0", RegistryValueKind.String);
        key.SetValue("InstallLocation", root, RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{uninstallExePath}\" --uninstall", RegistryValueKind.String);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        try
        {
            key.SetValue("EstimatedSize", (int)Math.Max(1, totalBytes / 1024), RegistryValueKind.DWord);
        }
        catch
        {
            // 文件过大时忽略大小估算
        }
        key.SetValue("Comments", "干净、轻快、免费开源的 Windows 看图软件（支持 CAD 图纸与离线扩展包）", RegistryValueKind.String);
        key.SetValue("URLInfoAbout", "https://github.com/looomix/LookView", RegistryValueKind.String);
    }

    public static bool TryDeleteDirectory(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return true;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { /* 忽略 */ }
            }
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>如果 zip 所有条目都在同一个顶层目录中，返回带结尾分隔符的前缀（如 "LookView-0.3.1-win-x64/"）。</summary>
    public static string? DetectCommonRoot(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        if (entries.Count == 0)
            return null;
        string? first = null;
        foreach (var e in entries)
        {
            string name = e.FullName.Replace('\\', '/');
            int idx = name.IndexOf('/');
            if (idx <= 0)
                return null;
            string seg = name.Substring(0, idx + 1);
            if (first == null)
                first = seg;
            else if (!string.Equals(first, seg, StringComparison.Ordinal))
                return null;
        }
        return first;
    }

    /// <summary>供测试注入：把某个安装目录从 zip 条目路径映射到目标路径（含 zip-slip 防护）。</summary>
    public static string? ResolveEntryDestination(string root, string? commonRoot, string entryFullName)
    {
        string rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string rel = entryFullName;
        if (commonRoot != null && rel.StartsWith(commonRoot, StringComparison.Ordinal))
            rel = rel.Substring(commonRoot.Length);
        rel = rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        if (rel.Length == 0)
            return null;
        string destPath = Path.GetFullPath(Path.Combine(root, rel));
        if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            return null;
        return destPath;
    }

    private sealed class Reporter
    {
        private readonly IProgress<InstallProgress>? _progress;
        private readonly Stopwatch _sw;
        private double _lastReportAt = -1;
        private int _lastStep = -1;
        public long BytesDone;
        public long BytesTotal { get; }

        public Reporter(IProgress<InstallProgress>? progress, long totalBytes)
        {
            _progress = progress;
            BytesTotal = totalBytes;
            _sw = Stopwatch.StartNew();
        }

        public void Report(int step, string stage, string detail, double fraction, bool force = false)
        {
            if (_progress == null)
                return;
            double now = _sw.Elapsed.TotalSeconds;
            if (!force && step == _lastStep && now - _lastReportAt < 0.045)
                return;
            _lastReportAt = now;
            _lastStep = step;
            double speed = now > 0.25 ? BytesDone / now : 0;
            _progress.Report(new InstallProgress(
                Math.Clamp(fraction, 0, 1),
                step,
                stage,
                detail,
                BytesDone,
                BytesTotal,
                speed));
        }
    }
}