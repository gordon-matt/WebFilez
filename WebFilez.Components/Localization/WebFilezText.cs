namespace WebFilez.Components.Localization;

/// <summary>
/// The strings for one language. The indexer returns English when this catalog has no value for
/// a key, and the key itself only when English has no value either.
/// </summary>
public sealed class WebFilezText
{
    /// <summary>The English catalog, used when a translation is missing.</summary>
    public static WebFilezText English { get; } = WebFilezLocaleCatalog.Shared.Resolve("en");

    private readonly IReadOnlyList<Dictionary<string, string>> chain;

    internal WebFilezText(string language, CultureInfo culture, bool isRightToLeft, IReadOnlyList<Dictionary<string, string>> chain)
    {
        Language = language;
        Culture = culture;
        IsRightToLeft = isRightToLeft;
        this.chain = chain;
    }

    /// <summary>The tag that was resolved, such as <c>fr-CA</c>.</summary>
    public string Language { get; }

    /// <summary>The culture used to format numbers and dates.</summary>
    public CultureInfo Culture { get; }

    /// <summary>Whether the catalog asks for a right-to-left layout.</summary>
    public bool IsRightToLeft { get; }

    /// <summary>Every key this text can answer, including ones that fall back to English.</summary>
    internal IEnumerable<string> Keys
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int index = chain.Count - 1; index >= 0; index--)
            {
                foreach (string key in chain[index].Keys)
                {
                    seen.Add(key);
                }
            }

            return seen;
        }
    }

    /// <summary>A copy of this text whose values win over the catalogs underneath.</summary>
    internal WebFilezText WithOverrides(Dictionary<string, string> overrides)
    {
        var next = new List<Dictionary<string, string>>(chain.Count + 1) { overrides };
        foreach (var catalog in chain)
        {
            next.Add(catalog);
        }

        return new WebFilezText(Language, Culture, IsRightToLeft, next);
    }

    /// <summary>The text for a key. A missing key falls back, and the key itself is returned when English has none.</summary>
    /// <param name="key">The catalog key.</param>
    /// <returns>The translated text, or the key.</returns>
    public string this[string key] => Get(key);

    /// <summary>The text for a key. A missing key falls back, and the key itself is returned when English has none.</summary>
    /// <param name="key">The catalog key.</param>
    /// <returns>The translated text, or the key.</returns>
    public string Get(string key)
    {
        foreach (var catalog in chain)
        {
            if (catalog.TryGetValue(key, out var value) && value.Length > 0)
            {
                return value;
            }
        }

        return key;
    }

    /// <summary>Formats the text for a key with <paramref name="args"/>. A format that does not match the arguments returns the template unchanged.</summary>
    /// <param name="key">The catalog key.</param>
    /// <param name="args">The values substituted into the template.</param>
    /// <returns>The formatted text, or the template when the format is wrong.</returns>
    public string Format(string key, params object?[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(Culture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>
    /// Picks <c>{key}.One</c>, <c>{key}.Other</c> and the other CLDR categories this language uses.
    /// A missing category uses <c>.Other</c>, then English.
    /// </summary>
    /// <param name="key">The catalog key, without the category suffix.</param>
    /// <param name="count">The number that selects the category and is formatted into the text.</param>
    /// <returns>The chosen phrase.</returns>
    public string Plural(string key, int count)
    {
        foreach (string category in Categories(count))
        {
            string candidate = key + "." + category;
            if (Has(candidate))
            {
                return Format(candidate, count);
            }
        }

        return Format(key, count);
    }

    private bool Has(string key)
    {
        foreach (var catalog in chain)
        {
            if (catalog.TryGetValue(key, out var value) && value.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private IEnumerable<string> Categories(int count)
    {
        switch (PrimaryLanguage())
        {
            case "ar":
                if (count == 0)
                {
                    yield return "Zero";
                }
                else if (count == 1)
                {
                    yield return "One";
                }
                else if (count == 2)
                {
                    yield return "Two";
                }
                else if (count % 100 is >= 3 and <= 10)
                {
                    yield return "Few";
                }
                else if (count % 100 is >= 11 and <= 99)
                {
                    yield return "Many";
                }

                break;

            case "he":
                if (count == 1)
                {
                    yield return "One";
                }
                else if (count == 2)
                {
                    yield return "Two";
                }
                else if (count != 0 && count % 10 == 0)
                {
                    yield return "Many";
                }

                break;

            case "fr":
            case "hi":
                if (count is 0 or 1)
                {
                    yield return "One";
                }

                break;

            case "pl":
                if (count == 1)
                {
                    yield return "One";
                }
                else if (count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14))
                {
                    yield return "Few";
                }
                else
                {
                    yield return "Many";
                }

                break;

            case "ru":
                if (count % 10 == 1 && count % 100 != 11)
                {
                    yield return "One";
                }
                else if (count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14))
                {
                    yield return "Few";
                }
                else
                {
                    yield return "Many";
                }

                break;

            case "zh":
            case "ja":
            case "ko":
            case "vi":
            case "id":
                break;

            default:
                if (count == 1)
                {
                    yield return "One";
                }

                break;
        }

        yield return "Other";
    }

    private string PrimaryLanguage()
    {
        int dash = Language.IndexOf('-');
        return dash < 0 ? Language : Language[..dash];
    }
}