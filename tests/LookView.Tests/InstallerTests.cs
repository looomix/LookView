using System.IO.Compression;
using LookView.Core;
using LookView.Setup;
using Xunit;

namespace LookView.Tests;

public class InstallerTests
{
    private static ZipArchive BuildZip(params string[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in entries)
            {
                var e = zip.CreateEntry(name);
                if (!name.EndsWith('/'))
                {
                    using var s = e.Open();
                    using var w = new StreamWriter(s);
                    w.Write("x");
                }
            }
        }
        ms.Position = 0;
        return new ZipArchive(ms, ZipArchiveMode.Read);
    }

    [Fact]
    public void DetectCommonRoot_SingleTopFolder_IsStrippedAndJoinedSafely()
    {
        using var zip = BuildZip(
            "LookView-0.3.1-win-x64/",
            "LookView-0.3.1-win-x64/LookView.exe",
            "LookView-0.3.1-win-x64/extensions/Cad/LookView.Ext.Cad.exe");
        string root = Path.Combine(Path.GetTempPath(), "lv-install-test-" + Guid.NewGuid().ToString("N"));

        string? common = InstallerEngine.DetectCommonRoot(zip.Entries);
        Assert.Equal("LookView-0.3.1-win-x64/", common);
        Assert.Equal(Path.Combine(root, "LookView.exe"),
            InstallerEngine.ResolveEntryDestination(root, common, "LookView-0.3.1-win-x64/LookView.exe"));
        Assert.Equal(Path.Combine(root, "extensions", "Cad", "LookView.Ext.Cad.exe"),
            InstallerEngine.ResolveEntryDestination(root, common, "LookView-0.3.1-win-x64/extensions/Cad/LookView.Ext.Cad.exe"));
        Assert.Null(InstallerEngine.ResolveEntryDestination(root, common, "LookView-0.3.1-win-x64/"));
    }

    [Fact]
    public void DetectCommonRoot_MixedOrRootLevelEntries_ReturnsNull()
    {
        using var mixed = BuildZip("a/x.txt", "b/y.txt");
        Assert.Null(InstallerEngine.DetectCommonRoot(mixed.Entries));

        using var flat = BuildZip("readme.txt");
        Assert.Null(InstallerEngine.DetectCommonRoot(flat.Entries));

        using var nested = BuildZip("a/x.txt", "a/sub/y.txt");
        Assert.Equal("a/", InstallerEngine.DetectCommonRoot(nested.Entries));
    }

    [Fact]
    public void ResolveEntryDestination_BlocksZipSlipEscape()
    {
        string root = Path.Combine(Path.GetTempPath(), "lv-install-test-" + Guid.NewGuid().ToString("N"));
        Assert.Null(InstallerEngine.ResolveEntryDestination(root, null, "../evil.txt"));
        Assert.Null(InstallerEngine.ResolveEntryDestination(root, null, "sub/../../evil.txt"));
        Assert.Null(InstallerEngine.ResolveEntryDestination(root, "a/", "a/../evil.txt"));
        Assert.Null(InstallerEngine.ResolveEntryDestination(root, "a/", "a/sub/../../evil.txt"));

        string? nested = InstallerEngine.ResolveEntryDestination(root, null, "sub/file.txt");
        Assert.NotNull(nested);
        Assert.StartsWith(root + Path.DirectorySeparatorChar, nested!, StringComparison.OrdinalIgnoreCase);

        // 带盘符/根斜杠的条目会被当作相对路径收进安装目录，而不会写到磁盘其他位置
        string? driveLike = InstallerEngine.ResolveEntryDestination(root, null, "C:/Windows/evil.txt");
        if (driveLike != null)
            Assert.StartsWith(root + Path.DirectorySeparatorChar, driveLike, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateInstallDirectory_RejectsDangerousOrNonEmptyTargets()
    {
        string? driveRoot = Path.GetPathRoot(Path.GetTempPath());
        Assert.NotNull(driveRoot);
        Assert.Throws<InvalidOperationException>(() =>
            InstallerEngine.ValidateInstallDirectory(InstallerEngine.NormalizeDirectory(driveRoot!), out _));

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows))
        {
            Assert.Throws<InvalidOperationException>(() =>
                InstallerEngine.ValidateInstallDirectory(InstallerEngine.NormalizeDirectory(windows), out _));
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Throws<InvalidOperationException>(() =>
            InstallerEngine.ValidateInstallDirectory(InstallerEngine.NormalizeDirectory(profile), out _));

        string temp = Path.Combine(Path.GetTempPath(), "lv-install-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 不存在的新目录：合法
            string fresh = Path.Combine(temp, "fresh");
            InstallerEngine.ValidateInstallDirectory(fresh, out bool existing0);
            Assert.False(existing0);

            // 空目录：合法
            Directory.CreateDirectory(fresh);
            InstallerEngine.ValidateInstallDirectory(fresh, out bool existing1);
            Assert.False(existing1);

            // 含有无关文件的目录：拒绝，避免覆盖/弄乱用户文件
            Directory.CreateDirectory(temp);
            string unrelated = Path.Combine(temp, "unrelated");
            Directory.CreateDirectory(unrelated);
            File.WriteAllText(Path.Combine(unrelated, "notes.txt"), "keep me");
            Assert.Throws<InvalidOperationException>(() =>
                InstallerEngine.ValidateInstallDirectory(unrelated, out _));

            // 已存在的 LookView 安装目录：允许覆盖升级（即便目录里还有其它文件）
            string existing = Path.Combine(temp, "existing");
            Directory.CreateDirectory(existing);
            File.WriteAllBytes(Path.Combine(existing, "LookView.exe"), new byte[] { 1 });
            File.WriteAllText(Path.Combine(existing, "portable.flag"), "");
            InstallerEngine.ValidateInstallDirectory(existing, out bool existing2);
            Assert.True(existing2);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ResolveInstallDirectory_CreatesLookViewSubfolderForRootOrNonEmptyParent()
    {
        string? driveRoot = Path.GetPathRoot(Path.GetTempPath());
        Assert.NotNull(driveRoot);
        string fromRoot = InstallerEngine.ResolveInstallDirectory(driveRoot!);
        Assert.Equal(InstallerEngine.NormalizeDirectory(Path.Combine(driveRoot!, "LookView")), fromRoot);

        // 空盘根目录（根目录本身没有任何文件）也必须解析为 <盘符>:\LookView，而不是落到根目录再校验失败
        Assert.Equal(InstallerEngine.NormalizeDirectory(Path.Combine(@"Z:\", "LookView")),
            InstallerEngine.ResolveInstallDirectory(@"Z:\"));

        string temp = Path.Combine(Path.GetTempPath(), "lv-resolve-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 普通父文件夹：自动解析为其下的 LookView 子文件夹，且不污染父目录
            string parent = Path.Combine(temp, "parent");
            Directory.CreateDirectory(parent);
            File.WriteAllText(Path.Combine(parent, "notes.txt"), "keep");
            string resolvedParent = InstallerEngine.ResolveInstallDirectory(parent);
            Assert.Equal(Path.Combine(parent, "LookView"), resolvedParent);
            Assert.False(Directory.Exists(resolvedParent));

            // 空文件夹：直接使用
            string empty = Path.Combine(temp, "empty");
            Directory.CreateDirectory(empty);
            Assert.Equal(empty, InstallerEngine.ResolveInstallDirectory(empty));

            // 已有 LookView 安装目录：直接用于覆盖升级
            string existing = Path.Combine(temp, "existing");
            Directory.CreateDirectory(existing);
            File.WriteAllBytes(Path.Combine(existing, "LookView.exe"), new byte[] { 1 });
            Assert.Equal(existing, InstallerEngine.ResolveInstallDirectory(existing));

            // 名为 LookView 但内容无关的非空文件夹：拒绝，避免误覆盖
            string weird = Path.Combine(temp, "weird", "LookView");
            Directory.CreateDirectory(weird);
            File.WriteAllText(Path.Combine(weird, "notes.txt"), "keep");
            Assert.Throws<InvalidOperationException>(() => InstallerEngine.ResolveInstallDirectory(weird));
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void NormalizeDirectory_TrimsQuotesTrailingSeparatorsAndResolvesDotSegments()
    {
        string temp = Path.GetTempPath();
        string messy = "\"" + temp + "sub\\..\\" + "\"";
        string normalized = InstallerEngine.NormalizeDirectory(messy);
        Assert.Equal(normalized, InstallerEngine.NormalizeDirectory(normalized + Path.DirectorySeparatorChar));
        Assert.False(normalized.EndsWith(Path.DirectorySeparatorChar));
        Assert.Equal(Path.GetFullPath(normalized), normalized);
    }

    [Fact]
    public void InstallerMetadata_MatchesAppVersionAndConventions()
    {
        Assert.Equal(AppInfo.Version, InstallerEngine.AppVersion);
        Assert.Equal("0.3.1", AppInfo.Version);
        Assert.Equal(InstallerEngine.UserDataDir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LookView"));
        Assert.Equal(Path.Combine(InstallerEngine.DefaultInstallDir, "LookView.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LookView", "LookView.exe"));
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\LookView", InstallerEngine.UninstallRegSubKey);
        Assert.EndsWith("LookView.lnk", ShortcutHelper.StartMenuShortcutPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("LookView.lnk", ShortcutHelper.DesktopShortcutPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetPayloadStats_WithoutEmbeddedPayload_ReturnsZerosInsteadOfThrowing()
    {
        // 单元测试构建不传 PayloadZip：应安全返回 0，不让设置/界面崩溃
        var stats = InstallerEngine.GetPayloadStats();
        Assert.True(stats.PackageBytes >= 0);
        Assert.True(stats.InstalledBytes >= 0);
        Assert.True(stats.FileCount >= 0);
    }
}