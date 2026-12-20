using Oak.Application;
using Xunit;

public sealed class LanguagePackTests
{
    [Theory]
    [InlineData("de", "Über Oak")]
    [InlineData("en-US", "About Oak")]
    [InlineData("es", "Acerca de Oak")]
    [InlineData("fr", "À propos d'Oak")]
    [InlineData("ja", "Oak について")]
    [InlineData("pt", "Sobre o Oak")]
    [InlineData("ru", "О программе Oak")]
    [InlineData("zh-CN", "关于 Oak")]
    public void AboutDialogUsesBundledTranslationsWithoutEnglishFallback(string code, string title)
    {
        var catalog = new LanguagePacks([], code);
        Assert.Equal(code, catalog.Active);
        Assert.Equal(title, catalog.Get("about.title", ""));
        Assert.Equal(title + "…", catalog.Get("menu.help.about", ""));

        // Every bundled translation of these strings differs from English.
        // A missing key would otherwise silently resolve to the English value.
        foreach (string key in new[] { "about.description", "about.thanks", "about.fork_notice",
            "menu.help.bug_report", "menu.help.feedback", "update.download", "dialog.close" })
        {
            catalog.Select("en-US");
            string english = catalog.Get(key, "");
            catalog.Select(code);
            string text = catalog.Get(key, "");
            Assert.False(string.IsNullOrWhiteSpace(text), $"{code} is missing {key}");
            if (code != "en-US")
                Assert.NotEqual(english, text);
        }
    }

    [Fact]
    public void BundledRustPacksKeepTheirNamesAndUseEnglishAsFallback()
    {
        var catalog = new LanguagePacks([], "zh-Hans");
        Assert.Equal(8, catalog.Codes.Count());
        Assert.Equal("简体中文", catalog.Name("zh-CN"));
        Assert.Equal("重命名", catalog.Get("menu.edit.rename", "missing"));
        catalog.Select("fr-FR");
        Assert.Equal("fr", catalog.Active);
        Assert.NotEqual("Rename", catalog.Get("menu.edit.rename", "missing"));
        catalog.Select("unknown");
        Assert.Equal("en-US", catalog.Active);
        Assert.Equal("fallback", catalog.Get("not.found", "fallback"));
    }

    [Fact]
    public void UserOverridesArePerKeyAndInvalidPacksAreIgnoredAsAWhole()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var system = root.CreateSubdirectory("system");
            var user = root.CreateSubdirectory("user");
            File.WriteAllText(Path.Combine(system.FullName, "test.yaml"), "language.name: Test\nmenu.edit: Foo\n");
            File.WriteAllText(Path.Combine(user.FullName, "test.yaml"), "menu.edit: 'Bar'\n");
            File.WriteAllText(Path.Combine(user.FullName, "bad.yaml"), "x: 1\nx: 2");
            File.WriteAllText(Path.Combine(user.FullName, "broken.yaml"), "x: [");
            File.WriteAllText(Path.Combine(user.FullName, "empty.yaml"), "");
            var catalog = new LanguagePacks([system.FullName, user.FullName], "test");
            Assert.Equal("Bar", catalog.Get("menu.edit", "missing"));
            Assert.Equal("Test", catalog.Name("test"));
            Assert.Equal("Rename", catalog.Get("menu.edit.rename", "missing"));
            Assert.Equal(9, catalog.Codes.Count());
            Assert.Equal(LanguagePacks.PersonalDirectory, LanguagePacks.Directories().Last());
            if (OperatingSystem.IsLinux())
            {
                Assert.Contains("/etc/oak/i18n", LanguagePacks.Directories());
                Assert.Equal(new[] { "/usr/share/oak/i18n", "/usr/local/share/oak/i18n" },
                    LanguagePacks.SystemDataDirectories(""));
                Assert.Equal(new[] { "/shared/oak/i18n", "/priority/oak/i18n" },
                    LanguagePacks.SystemDataDirectories("/priority:relative::/shared"));
            }
            Assert.All(LanguagePacks.Directories(), path => Assert.Equal("i18n", Path.GetFileName(path)));
        }
        finally { root.Delete(true); }
    }
}
