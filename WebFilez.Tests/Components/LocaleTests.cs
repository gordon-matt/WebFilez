using System.Globalization;
using System.Text.Json;
using Localize;
using Microsoft.Extensions.Localization;
using WebFilez.Components.Localization;

namespace WebFilez.Tests.Components;

public class LocaleTests
{
    private static readonly string[] RequiredTags =
    [
        "en", "zh-Hans", "zh-Hant", "es-MX", "es-ES", "hi", "pt-BR", "pt-PT", "ja",
        "fr-FR", "fr-CA", "de-DE", "de-AT", "ko", "vi", "id", "ar", "he",
        "it", "nl", "pl", "ru", "tr", "sv",
    ];

    [Fact]
    public void ShippedCatalogsShareTheEnglishKeys()
    {
        var english = Read("en");
        Assert.DoesNotContain(english.Keys, key => key.StartsWith('@'));

        foreach (string tag in RequiredTags)
        {
            var catalog = Read(tag);
            var missing = english.Keys.Except(catalog.Keys, StringComparer.Ordinal).ToList();
            Assert.True(missing.Count == 0, $"{tag} is missing {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public void MissingKeysFallBackToEnglish()
    {
        using var directory = new TempLocaleDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "qa.json"), """{ "Toolbar.New": "QNew" }""");

        var text = new WebFilezLocaleCatalog(new WebFilezLocalizationOptions { Directory = directory.Path }).Resolve("qa-ZZ");

        Assert.Equal("qa", text.Language);
        Assert.Equal("QNew", text["Toolbar.New"]);
        Assert.Equal("Images", text["Kind.Images"]);
        Assert.False(text.IsRightToLeft);
    }

    [Fact]
    public void EmptyOverlayValuesKeepTheBuiltInText()
    {
        using var directory = new TempLocaleDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "fr-FR.json"), """{ "Toolbar.New": "", "Kind.All": "Tout overlay" }""");

        var text = new WebFilezLocaleCatalog(new WebFilezLocalizationOptions { Directory = directory.Path }).Resolve("fr-FR");

        Assert.Equal("Tout overlay", text["Kind.All"]);
        Assert.NotEqual("Toolbar.New", text["Toolbar.New"]);
        Assert.NotEqual(string.Empty, text["Toolbar.New"]);
    }

    [Theory]
    [InlineData("ar", true)]
    [InlineData("he", true)]
    [InlineData("en", false)]
    [InlineData("fr-CA", false)]
    public void RightToLeftFollowsTheCulture(string tag, bool rightToLeft) =>
        Assert.Equal(rightToLeft, WebFilezLocaleCatalog.Shared.Resolve(tag).IsRightToLeft);

    [Fact]
    public void LanguageMenuShowsNativeNames()
    {
        var languages = WebFilezLocaleCatalog.Shared.Languages;
        Assert.Equal("English", languages.Single(language => language.Tag == "en").NativeName);
        Assert.Equal("français (France)", languages.Single(language => language.Tag == "fr-FR").NativeName);
        Assert.Equal("العربية", languages.Single(language => language.Tag == "ar").NativeName);
        Assert.Equal("עברית", languages.Single(language => language.Tag == "he").NativeName);
        Assert.True(languages.Single(language => language.Tag == "ar").IsRightToLeft);
        Assert.True(languages.Single(language => language.Tag == "he").IsRightToLeft);
        Assert.False(languages.Single(language => language.Tag == "fr-FR").IsRightToLeft);
    }

    [Fact]
    public void NamesSurviveInvariantGlobalization()
    {
        Assert.Equal("العربية", WebFilezLocaleCatalog.LanguageName("ar", culture: null, catalogName: null));
        Assert.Equal("中文（简体）", WebFilezLocaleCatalog.LanguageName("zh-Hans", culture: null, catalogName: null));
        Assert.Equal("Custom", WebFilezLocaleCatalog.LanguageName("qa", culture: null, catalogName: "Custom"));
        Assert.True(WebFilezLocaleCatalog.RightToLeft("ar", culture: null, declared: null));
        Assert.True(WebFilezLocaleCatalog.RightToLeft("he", culture: null, declared: null));
        Assert.False(WebFilezLocaleCatalog.RightToLeft("ar", culture: null, declared: "false"));
        Assert.False(WebFilezLocaleCatalog.RightToLeft("fr-FR", culture: null, declared: null));
    }

    [Fact]
    public void PluralsFollowTheLanguage()
    {
        var arabic = WebFilezLocaleCatalog.Shared.Resolve("ar");
        var french = WebFilezLocaleCatalog.Shared.Resolve("fr-FR");
        var english = WebFilezLocaleCatalog.Shared.Resolve("en");

        Assert.NotEqual(arabic.Plural("Count.Items", 1), arabic.Plural("Count.Items", 2));
        Assert.NotEqual(arabic.Plural("Count.Items", 2), arabic.Plural("Count.Items", 5));
        Assert.Contains("élément", french.Plural("Count.Items", 0));
        Assert.DoesNotContain("éléments", french.Plural("Count.Items", 0));
        Assert.Contains("éléments", french.Plural("Count.Items", 2));
        Assert.NotEqual(english.Plural("Count.Items", 1), english.Plural("Count.Items", 2));
        Assert.Equal("New", english["Toolbar.New"]);

        var russian = WebFilezLocaleCatalog.Shared.Resolve("ru");
        var polish = WebFilezLocaleCatalog.Shared.Resolve("pl");
        Assert.NotEqual(russian.Plural("Count.Files", 1), russian.Plural("Count.Files", 2));
        Assert.NotEqual(russian.Plural("Count.Files", 2), russian.Plural("Count.Files", 5));
        Assert.NotEqual(polish.Plural("Count.Files", 1), polish.Plural("Count.Files", 2));
        Assert.NotEqual(polish.Plural("Count.Files", 2), polish.Plural("Count.Files", 5));
    }

    [Fact]
    public void BuiltInPacksMatchTheCatalog()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var value = new LanguagePackLocalizer([])[WebFilezStrings.Toolbar.New];
            Assert.False(value.ResourceNotFound);
            Assert.Equal(WebFilezLocaleCatalog.Shared.Resolve("fr-FR")["Toolbar.New"], value.Value);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void ALocalizerReplacesABuiltInString()
    {
        var text = WebFilezLocaleCatalog.Shared.Resolve("fr-FR", new OverlayLocalizer());
        Assert.Equal("Overridden", text["Toolbar.New"]);
        Assert.Equal(WebFilezLocaleCatalog.Shared.Resolve("fr-FR")["Kind.Images"], text["Kind.Images"]);
    }

    private static Dictionary<string, string> Read(string tag)
    {
        string path = Path.Combine(LocalesDirectory(), tag + ".json");
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Could not read {tag}.json.");
    }

    private static string LocalesDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "WebFilez.Components", "Locales");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find WebFilez.Components/Locales.");
    }

    private sealed class OverlayLocalizer : IStringLocalizer
    {
        public LocalizedString this[string name] =>
            name == WebFilezStrings.Toolbar.New
                ? new LocalizedString(name, "Overridden", resourceNotFound: false)
                : new LocalizedString(name, name, resourceNotFound: true);

        public LocalizedString this[string name, params object[] arguments] => this[name];

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }

    private sealed class TempLocaleDirectory : IDisposable
    {
        public TempLocaleDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "webfilez-locales-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}