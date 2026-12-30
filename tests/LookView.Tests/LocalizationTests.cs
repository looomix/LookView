using System.Reflection;
using LookView.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace LookView.Tests;

public class LocalizationTests
{
    [Fact]
    public void HasTenLanguagesInExpectedOrder()
    {
        Assert.Equal(new[] { "zh-Hans", "zh-Hant", "en", "ko", "ja", "ru", "de", "fr", "es", "ar" },
            Loc.Languages.Select(l => l.Code).ToArray());
        Assert.Equal(10, Loc.Languages.Select(l => l.NativeName).Distinct().Count());
    }

    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("en-US", "en")]
    [InlineData("ko-KR", "ko")]
    [InlineData("ja-JP", "ja")]
    [InlineData("ru-RU", "ru")]
    [InlineData("de-DE", "de")]
    [InlineData("fr-FR", "fr")]
    [InlineData("es-ES", "es")]
    [InlineData("ar-SA", "ar")]
    [InlineData("unknown", "zh-Hans")]
    [InlineData("", "zh-Hans")]
    public void NormalizeMapsCultureNames(string input, string expected)
    {
        Assert.Equal(expected, Loc.Normalize(input));
    }

    [Fact]
    public void EveryEntryHasTenNonEmptyColumns()
    {
        var field = typeof(Loc).GetField("Table", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        var table = (Dictionary<string, string[]>)field!.GetValue(null)!;
        Assert.True(table.Count > 100);
        foreach (var (key, cols) in table)
        {
            Assert.Equal(10, cols.Length);
            for (int i = 0; i < cols.Length; i++)
                Assert.False(string.IsNullOrWhiteSpace(cols[i]), $"Empty translation: {key}[{i}]");
        }
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    [InlineData("ko")]
    [InlineData("ja")]
    [InlineData("ru")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("ar")]
    public void CommonKeysResolveInEveryLanguage(string code)
    {
        Loc.SetLanguage(code);
        Assert.Equal(code, Loc.CurrentCode);
        Assert.NotEqual("btn.open", Loc.T("btn.open"));
        Assert.NotEqual("menu.about", Loc.T("menu.about"));
        Assert.NotEqual("setup.lang.continue", Loc.T("setup.lang.continue"));
        Assert.NotEqual("err.notfound.title", Loc.T("err.notfound.title"));
        Assert.Equal(code == "ar", Loc.IsRightToLeft);
        Loc.SetLanguage(Loc.DefaultCode);
    }

    [Fact]
    public void UnknownKeyFallsBackToKeyAndRightToLeftIsArabicOnly()
    {
        Loc.SetLanguage("en");
        Assert.Equal("no.such.key", Loc.T("no.such.key"));
        Assert.False(Loc.IsRightToLeft);
        Loc.SetLanguage("ar");
        Assert.True(Loc.IsRightToLeft);
        Loc.SetLanguage(Loc.DefaultCode);
    }

    [Fact]
    public void SettingsStoreRoundTripsLanguage()
    {
        string root = Path.Combine(Path.GetTempPath(), "lv-loc-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.CreatePortable(root);
            paths.EnsureDataDirectories();
            var store = new SettingsStore(paths);
            var s = new AppSettings { Language = "ja" };
            store.Save(s);
            Assert.Equal("ja", store.Load().Language);

            // Normalized on load
            File.WriteAllText(paths.SettingsFile, "{\"language\":\"zh-TW\"}");
            Assert.Equal("zh-Hant", store.Load().Language);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void RenameValidationMessagesFollowCurrentLanguage()
    {
        string original = Loc.CurrentCode;
        try
        {
            Loc.SetLanguage("en");
            string? emptyErr = FileNameRules.Validate("", "a.jpg", out _);
            Assert.NotNull(emptyErr);
            Assert.StartsWith("File name", emptyErr);
            string? invalidErr = FileNameRules.Validate("a<b.jpg", "a.jpg", out _);
            Assert.NotNull(invalidErr);
            Assert.StartsWith("File name", invalidErr);
            Loc.SetLanguage("zh-Hans");
            Assert.Equal("文件名不能为空", FileNameRules.Validate("", "a.jpg", out _));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }
}