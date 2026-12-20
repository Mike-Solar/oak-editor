using Oak.Application;
using Xunit;

public sealed class LanguagePackTests
{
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
