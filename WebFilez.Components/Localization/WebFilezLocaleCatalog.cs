using System.Text.Json;
using Localize;
using Microsoft.Extensions.Localization;

namespace WebFilez.Components.Localization;

/// <summary>
/// Built-in catalogs are embedded next to this assembly. A host adds a language by dropping
/// <c>{tag}.json</c> in <see cref="WebFilezLocalizationOptions.Directory"/>, or in
/// <c>WebFilez/Locales</c> beside the app. Missing keys fall back through parent tags to English.
/// </summary>
public sealed class WebFilezLocaleCatalog : IWebFilezLocalizer
{
    private const string ResourcePrefix = "WebFilez.Components.Locales.";
    private const string RtlKey = "@rtl";
    private const string NameKey = "@name";

    // Declared before Shared. Shared's initializer builds the language menu, and on a host with
    // invariant globalization that menu reads this table. A later static field would still be null.
    private static readonly Dictionary<string, string> ShippedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["ar"] = "العربية",
        ["de-AT"] = "Deutsch (Österreich)",
        ["de-DE"] = "Deutsch (Deutschland)",
        ["es-ES"] = "español (España)",
        ["es-MX"] = "español (México)",
        ["fr-CA"] = "français (Canada)",
        ["fr-FR"] = "français (France)",
        ["he"] = "עברית",
        ["hi"] = "हिन्दी",
        ["id"] = "Indonesia",
        ["it"] = "italiano",
        ["ja"] = "日本語",
        ["ko"] = "한국어",
        ["nl"] = "Nederlands",
        ["pl"] = "polski",
        ["pt-BR"] = "português (Brasil)",
        ["pt-PT"] = "português (Portugal)",
        ["ru"] = "русский",
        ["sv"] = "svenska",
        ["tr"] = "Türkçe",
        ["vi"] = "Tiếng Việt",
        ["zh-Hans"] = "中文（简体）",
        ["zh-Hant"] = "中文（繁體）",
    };

    /// <summary>The catalogs used when the host has not registered its own. Loading them publishes the built-in packs.</summary>
    public static WebFilezLocaleCatalog Shared { get; } = CreateShared();

    private readonly Dictionary<string, Dictionary<string, string>> catalogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> overlays = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads the embedded catalogs, then any JSON files in the configured directory and in WebFilez/Locales beside the app.</summary>
    /// <param name="options">Where extra catalogs live. A missing directory is ignored.</param>
    public WebFilezLocaleCatalog(WebFilezLocalizationOptions options)
    {
        LoadEmbedded();
        LoadDirectory(options.Directory);
        LoadDirectory(Path.Combine(AppContext.BaseDirectory, "WebFilez", "Locales"));
    }

    /// <inheritdoc />
    public IReadOnlyList<WebFilezLanguage> Languages { get; private set; } = [];

    /// <inheritdoc />
    public WebFilezText Resolve(string? languageTag)
    {
        string requested = string.IsNullOrWhiteSpace(languageTag) ? "en" : languageTag.Trim().Replace('_', '-');
        var chain = new List<Dictionary<string, string>>();
        string? matched = null;

        foreach (string tag in FallbackTags(requested))
        {
            if (!catalogs.TryGetValue(tag, out var catalog))
            {
                continue;
            }

            matched ??= tag;
            chain.Add(catalog);
        }

        if (catalogs.TryGetValue("en", out var english) && chain.All(catalog => !ReferenceEquals(catalog, english)))
        {
            chain.Add(english);
        }

        string language = matched ?? "en";
        var culture = TryCulture(language) ?? CultureInfo.InvariantCulture;
        bool rtl = RightToLeft(language, culture, DeclaredDirection(chain));

        return new WebFilezText(language, culture, rtl, chain);
    }

    /// <summary>
    /// The strings for a language tag. Values from <paramref name="localizer"/> replace the built-in text when that localizer has them.
    /// A null localizer is <see cref="Resolve(string?)"/>. A host that cannot select the culture, such as invariant globalization, keeps the catalog text.
    /// </summary>
    /// <param name="languageTag">An IETF tag such as <c>fr-CA</c>, or <see langword="null"/>.</param>
    /// <param name="localizer">The host localizer, or <see langword="null"/> to use only these catalogs.</param>
    /// <returns>The strings, including the fallback chain.</returns>
    public WebFilezText Resolve(string? languageTag, IStringLocalizer? localizer)
    {
        var text = Resolve(languageTag);
        // Invariant globalization cannot select fr-FR. The localizer would then answer from the
        // English pack and replace every string the catalog already resolved.
        if (localizer is null || text.Culture.Name.Length == 0)
        {
            return text;
        }

        var previousUi = CultureInfo.CurrentUICulture;
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = text.Culture;
            CultureInfo.CurrentCulture = text.Culture;

            var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in text.Keys)
            {
                if (key.StartsWith('@'))
                {
                    continue;
                }

                LocalizedString localized = localizer[WebFilezStrings.Prefix + key];
                if (!localized.ResourceNotFound && !string.IsNullOrEmpty(localized.Value))
                {
                    replacements[key] = localized.Value;
                }
            }

            return replacements.Count == 0 ? text : text.WithOverrides(replacements);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Publishes the built-in catalogs so a host <c>AddLocalize()</c> can override <c>WebFilez/</c> keys.</summary>
    internal void PublishEmbedded() => Publish(catalogs, invariantEnglish: true);

    /// <summary>Publishes host JSON files. A key in a file replaces the built-in text for that culture.</summary>
    internal void PublishOverlays() => Publish(overlays, invariantEnglish: false);

    private void LoadEmbedded()
    {
        var assembly = typeof(WebFilezLocaleCatalog).Assembly;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string tag = name[ResourcePrefix.Length..^".json".Length];
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is not null)
            {
                Merge(tag, stream, replace: false);
            }
        }

        RebuildLanguages();
    }

    private void LoadDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            string tag = Path.GetFileNameWithoutExtension(file);
            if (!IsLanguageTag(tag))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(file);
                Merge(tag, stream, replace: true);
            }
            catch (IOException)
            {
                // A file the host is still writing should not take the file manager down.
            }
            catch (JsonException)
            {
                // One broken catalog is skipped; its keys keep their built-in or English text.
            }
        }

        RebuildLanguages();
    }

    private void Merge(string tag, Stream stream, bool replace)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        if (parsed is null)
        {
            return;
        }

        if (!catalogs.TryGetValue(tag, out var target))
        {
            target = new Dictionary<string, string>(StringComparer.Ordinal);
            catalogs[tag] = target;
        }

        foreach (var (key, value) in parsed)
        {
            if (string.IsNullOrEmpty(key) || (!replace && target.ContainsKey(key)))
            {
                continue;
            }

            if (string.IsNullOrEmpty(value) && !key.StartsWith('@'))
            {
                continue;
            }

            target[key] = value;
            if (replace && !key.StartsWith('@'))
            {
                if (!overlays.TryGetValue(tag, out var overlay))
                {
                    overlay = new Dictionary<string, string>(StringComparer.Ordinal);
                    overlays[tag] = overlay;
                }

                overlay[key] = value;
            }
        }
    }

    private static WebFilezLocaleCatalog CreateShared()
    {
        var catalog = new WebFilezLocaleCatalog(new WebFilezLocalizationOptions());
        catalog.PublishEmbedded();
        return catalog;
    }

    private static void Publish(Dictionary<string, Dictionary<string, string>> source, bool invariantEnglish)
    {
        foreach (var (tag, entries) in source)
        {
            var strings = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
            foreach (var (key, value) in entries)
            {
                if (!key.StartsWith('@') && !string.IsNullOrEmpty(value))
                {
                    strings[WebFilezStrings.Prefix + key] = value;
                }
            }

            if (strings.Count == 0)
            {
                continue;
            }

            if (invariantEnglish && tag.Equals("en", StringComparison.OrdinalIgnoreCase))
            {
                LocalizePacks.Add(null, strings);
            }

            LocalizePacks.Add(tag, strings);
        }
    }

    private void RebuildLanguages()
    {
        Languages = catalogs.Keys
            .OrderBy(tag => tag.Equals("en", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(MenuName, StringComparer.CurrentCultureIgnoreCase)
            .Select(tag => new WebFilezLanguage(tag, MenuName(tag), MenuIsRightToLeft(tag)))
            .ToList();
    }

    private string MenuName(string tag)
    {
        string? given = null;
        if (catalogs.TryGetValue(tag, out var catalog))
        {
            catalog.TryGetValue(NameKey, out given);
        }

        return LanguageName(tag, TryCulture(tag), given);
    }

    private bool MenuIsRightToLeft(string tag)
    {
        string? declared = null;
        if (catalogs.TryGetValue(tag, out var catalog))
        {
            catalog.TryGetValue(RtlKey, out declared);
        }

        return RightToLeft(tag, TryCulture(tag), declared);
    }

    private static IEnumerable<string> FallbackTags(string tag)
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (yielded.Add(tag))
        {
            yield return tag;
        }

        var culture = TryCulture(tag);
        if (culture is not null)
        {
            while (culture.Parent is { Name.Length: > 0 } parent)
            {
                if (yielded.Add(parent.Name))
                {
                    yield return parent.Name;
                }

                culture = parent;
            }
        }
        else
        {
            int dash = tag.LastIndexOf('-');
            while (dash > 0)
            {
                string parent = tag[..dash];
                if (yielded.Add(parent))
                {
                    yield return parent;
                }

                dash = parent.LastIndexOf('-');
            }
        }

        if (yielded.Add("en"))
        {
            yield return "en";
        }
    }

    private static string? DeclaredDirection(IReadOnlyList<Dictionary<string, string>> chain)
    {
        foreach (var catalog in chain)
        {
            if (catalog.TryGetValue(RtlKey, out var flag) && flag.Length > 0)
            {
                return flag;
            }
        }

        return null;
    }

    /// <summary>
    /// The name shown in the language menu. A catalog <c>@name</c> wins. Otherwise the culture's own name is used.
    /// Invariant globalization has no native names, so the shipped languages keep the names .NET would have shown.
    /// </summary>
    internal static string LanguageName(string tag, CultureInfo? culture, string? catalogName)
    {
        if (!string.IsNullOrEmpty(catalogName))
        {
            return catalogName;
        }

        if (culture is not null && !string.Equals(culture.NativeName, culture.Name, StringComparison.Ordinal))
        {
            return culture.NativeName;
        }

        return ShippedNames.TryGetValue(tag, out var name) ? name : tag;
    }

    /// <summary>
    /// Whether a language lays out right to left. A catalog <c>@rtl</c> wins.
    /// Invariant globalization reports every culture as left to right, so Arabic and Hebrew stay right to left.
    /// </summary>
    internal static bool RightToLeft(string tag, CultureInfo? culture, string? declared)
    {
        if (!string.IsNullOrEmpty(declared))
        {
            return declared.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        if (culture?.TextInfo.IsRightToLeft == true)
        {
            return true;
        }

        string language = tag;
        int dash = tag.IndexOf('-');
        if (dash > 0)
        {
            language = tag[..dash];
        }

        return language is "ar" or "he" or "fa" or "ur" or "ps" or "sd" or "dv" or "yi" or "ug";
    }

    private static CultureInfo? TryCulture(string tag)
    {
        try
        {
            return CultureInfo.GetCultureInfo(tag);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static bool IsLanguageTag(string tag) =>
        tag.Length is >= 2 and <= 16
        && tag.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
}