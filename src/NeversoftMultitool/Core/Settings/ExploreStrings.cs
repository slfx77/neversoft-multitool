using System.Globalization;
using System.Text.Json;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Core.Settings;

/// <summary>Loads centralized application strings for the shared Explore workspace.</summary>
public static class ExploreStrings
{
    /// <summary>Creates a culture-aware catalog with an American English fallback.</summary>
    public static IStringCatalog Create(CultureInfo? culture = null, bool pseudoLocalize = false)
    {
        using var stream = typeof(ExploreStrings).Assembly.GetManifestResourceStream("NeversoftMultitool.Explore.en-US.json")
            ?? throw new InvalidOperationException("The Explore string catalog is missing.");
        using var document = JsonDocument.Parse(stream);
        var english = document.RootElement.EnumerateObject().ToDictionary(entry => entry.Name,
            entry => entry.Value.GetString() ?? "", StringComparer.Ordinal);
        return new StringCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en-US"] = english
        }, culture ?? CultureInfo.CurrentUICulture, pseudoLocalize);
    }
}
