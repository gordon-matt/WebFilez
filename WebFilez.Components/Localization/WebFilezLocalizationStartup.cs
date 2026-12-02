using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace WebFilez.Components.Localization;

/// <summary>Publishes the built-in catalogs when this assembly loads, before a host asks for strings.</summary>
internal static class WebFilezLocalizationStartup
{
    /// <summary>Loads <see cref="WebFilezLocaleCatalog.Shared"/>, which registers the packs.</summary>
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries", Justification = "The packs have to be registered when the assembly loads, before a host localizer reads them.")]
    internal static void PublishPacks() => _ = WebFilezLocaleCatalog.Shared;
}