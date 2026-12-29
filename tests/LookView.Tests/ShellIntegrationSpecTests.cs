using LookView.Core;
using Xunit;

namespace LookView.Tests;

public class ShellIntegrationSpecTests
{
    [Fact]
    public void Groups_PartitionAllKnownExtensions()
    {
        var core = ShellIntegrationSpec.ExtensionsFor(Packs.Core);
        var raster = ShellIntegrationSpec.ExtensionsFor(Packs.Raster);
        var cad = ShellIntegrationSpec.ExtensionsFor(Packs.Cad);

        Assert.NotEmpty(core);
        Assert.NotEmpty(raster);
        Assert.NotEmpty(cad);

        var union = core.Concat(raster).Concat(cad).ToArray();
        Assert.Equal(union.Length, union.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(
            FormatRegistry.AllExtensions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            union.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Groups_ContainExpectedExtensions()
    {
        var core = ShellIntegrationSpec.ExtensionsFor(Packs.Core);
        foreach (var ext in new[] { ".jpg", ".png", ".gif", ".webp", ".bmp", ".ico", ".svg" })
            Assert.Contains(ext, core);

        Assert.Equal(new[] { ".dwg", ".dxf" }, ShellIntegrationSpec.ExtensionsFor(Packs.Cad));

        var raster = ShellIntegrationSpec.ExtensionsFor(Packs.Raster);
        foreach (var ext in new[] { ".tif", ".tiff", ".psd", ".heic", ".avif", ".jxl", ".exr", ".cr2", ".dng" })
            Assert.Contains(ext, raster);
    }

    [Fact]
    public void ProgId_MapsByPackAndExtension()
    {
        Assert.Equal(ShellIntegrationSpec.ImageProgId, ShellIntegrationSpec.ProgIdForPack(Packs.Core));
        Assert.Equal(ShellIntegrationSpec.RasterProgId, ShellIntegrationSpec.ProgIdForPack(Packs.Raster));
        Assert.Equal(ShellIntegrationSpec.CadProgId, ShellIntegrationSpec.ProgIdForPack(Packs.Cad));

        Assert.Equal(ShellIntegrationSpec.ImageProgId, ShellIntegrationSpec.ProgIdForExtension(".png"));
        Assert.Equal(ShellIntegrationSpec.ImageProgId, ShellIntegrationSpec.ProgIdForExtension(".PNG"));
        Assert.Equal(ShellIntegrationSpec.RasterProgId, ShellIntegrationSpec.ProgIdForExtension(".psd"));
        Assert.Equal(ShellIntegrationSpec.CadProgId, ShellIntegrationSpec.ProgIdForExtension(".dwg"));
        Assert.Equal(ShellIntegrationSpec.CadProgId, ShellIntegrationSpec.ProgIdForExtension(".DXF"));
    }

    [Fact]
    public void ProgIdNames_AreNonEmptyAndDistinct()
    {
        var a = ShellIntegrationSpec.ProgIdDisplayName(ShellIntegrationSpec.ImageProgId);
        var b = ShellIntegrationSpec.ProgIdDisplayName(ShellIntegrationSpec.RasterProgId);
        var c = ShellIntegrationSpec.ProgIdDisplayName(ShellIntegrationSpec.CadProgId);
        Assert.All(new[] { a, b, c }, s => Assert.False(string.IsNullOrWhiteSpace(s)));
        Assert.Equal(3, new[] { a, b, c }.Distinct().Count());
    }

    [Fact]
    public void RegistryKeys_UsePerUserClassesLayout()
    {
        Assert.Equal(@"Software\Classes\.png", ShellIntegrationSpec.ClassesKey(".png"));
        Assert.Equal(@"Software\Classes\.png\OpenWithProgids", ShellIntegrationSpec.OpenWithProgIdsKey(".png"));
        Assert.Equal(@"Software\Classes\LookView.Cad", ShellIntegrationSpec.ProgIdKey("LookView.Cad"));
        Assert.Equal(@"Software\Classes\LookView.Cad\shell\open\command", ShellIntegrationSpec.ProgIdCommandKey("LookView.Cad"));
        Assert.Equal(@"Software\Classes\LookView.Cad\DefaultIcon", ShellIntegrationSpec.ProgIdIconKey("LookView.Cad"));
        Assert.Equal(@"Software\Classes\*\shell\LookView", ShellIntegrationSpec.ContextMenuKey);
        Assert.Equal(@"Software\Classes\*\shell\LookView\command", ShellIntegrationSpec.ContextMenuCommandKey);
        Assert.Equal(@"Software\Classes\Applications\LookView.exe\shell\open\command", ShellIntegrationSpec.ApplicationCommandKey);
        Assert.Equal(@"Software\Classes\Applications\LookView.exe\SupportedTypes", ShellIntegrationSpec.ApplicationSupportedTypesKey);
        Assert.StartsWith("Software\\LookView\\", ShellIntegrationSpec.IntegrationKey);
        Assert.StartsWith("Software\\Classes\\", ShellIntegrationSpec.ApplicationIconKey);
    }

    [Fact]
    public void BackupNames_AreUniquePerExtension()
    {
        var all = FormatRegistry.AllExtensions.ToArray();
        var names = all.Select(ShellIntegrationSpec.BackupValueName).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.StartsWith("default.", n));
        Assert.NotEqual(ShellIntegrationSpec.NoPreviousDefault, ShellIntegrationSpec.BackupValueName(".png"));
        Assert.False(string.IsNullOrEmpty(ShellIntegrationSpec.NoPreviousDefault));
    }

    [Fact]
    public void OpenCommand_QuotesExeAndArgument()
    {
        Assert.Equal(
            "\"C:\\Program Files\\LookView\\LookView.exe\" \"%1\"",
            ShellIntegrationSpec.OpenCommand(@"C:\Program Files\LookView\LookView.exe", "%1"));
    }

    [Fact]
    public void ContextMenu_LabelIsReadable()
    {
        Assert.Equal("用 LookView 打开", ShellIntegrationSpec.ContextMenuLabel);
        Assert.Equal("LookView", ShellIntegrationSpec.ContextMenuVerb);
        Assert.EndsWith("\\" + ShellIntegrationSpec.ContextMenuVerb, ShellIntegrationSpec.ContextMenuKey);
    }

    [Fact]
    public void IconSpec_QuotesPathsWithSpaces()
    {
        Assert.Equal(
            "\"C:\\Program Files\\LookView\\LookView.exe\",0",
            ShellIntegrationSpec.IconSpec(@"C:\Program Files\LookView\LookView.exe"));
    }

    [Fact]
    public void Capabilities_UsePerUserSettingsRegistration()
    {
        Assert.Equal(@"Software\LookView\Capabilities", ShellIntegrationSpec.CapabilitiesKey);
        Assert.Equal(@"Software\LookView\Capabilities\FileAssociations", ShellIntegrationSpec.CapabilitiesFileAssociationsKey);
        Assert.Equal(@"Software\RegisteredApplications", ShellIntegrationSpec.RegisteredApplicationsKey);
        Assert.Equal(@"Software\LookView\Capabilities", ShellIntegrationSpec.CapabilitiesPath);
        Assert.Equal("ms-settings:defaultapps?registeredAppUser=LookView", ShellIntegrationSpec.DefaultAppsSettingsUri);
    }

    [Fact]
    public void UserChoiceHash_MatchesWindowsStoredValue()
    {
        // Vector captured from the current user's real .jpg UserChoice key on Windows 11 26H2.
        string hash = ShellIntegration.ComputeUserChoiceHash(
            ".jpg",
            "S-1-5-21-3992431903-2888756033-556318821-1001",
            "AppX4mntx4h978m1v9gtzv0ewksfd6pmwsre",
            new DateTime(2026, 12, 10, 9, 38, 45, 496, DateTimeKind.Utc).AddTicks(3488));
        Assert.Equal("12ZWgn6c+Y0=", hash);
    }

    [Fact]
    public void UserChoiceHash_IsStableWithinTheSameMinute()
    {
        var sid = "S-1-5-21-3992431903-2888756033-556318821-1001";
        var a = ShellIntegration.ComputeUserChoiceHash(".png", sid, "AppX4mntx4h978m1v9gtzv0ewksfd6pmwsre",
            new DateTime(2026, 12, 10, 9, 38, 1, DateTimeKind.Utc));
        var b = ShellIntegration.ComputeUserChoiceHash(".png", sid, "AppX4mntx4h978m1v9gtzv0ewksfd6pmwsre",
            new DateTime(2026, 12, 10, 9, 38, 59, DateTimeKind.Utc));
        Assert.Equal(a, b);
        Assert.Equal(12, a.Length);
    }
}