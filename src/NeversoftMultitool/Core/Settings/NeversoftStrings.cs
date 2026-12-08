// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text.Json;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Core.Settings;

/// <summary>
///     Loads this application's own strings, which are kept in their own keys file rather than in the shared Explore
///     catalog (<see cref="ExploreStrings" />).
/// </summary>
public static class NeversoftStrings
{
    private const string ResourceName = "NeversoftMultitool.Neversoft.en-US.json";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> English = new(Load);

    /// <summary>Creates a culture-aware catalog with an American English fallback.</summary>
    /// <param name="culture">The display culture, or null for the current UI culture.</param>
    /// <param name="pseudoLocalize">Whether to wrap each string for pseudo-localization checks.</param>
    /// <returns>The catalog.</returns>
    public static IStringCatalog Create(CultureInfo? culture = null, bool pseudoLocalize = false)
    {
        return new StringCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en-US"] = English.Value
        }, culture ?? CultureInfo.CurrentUICulture, pseudoLocalize);
    }

    /// <summary>Resolves one string in the current UI culture.</summary>
    /// <param name="key">The key in the Neversoft keys file.</param>
    /// <returns>The string.</returns>
    internal static string Get(string key) => Create().GetString(key);

    /// <summary>Resolves and formats one composite string in the current UI culture.</summary>
    /// <param name="key">The key in the Neversoft keys file.</param>
    /// <param name="arguments">The values the string's placeholders take.</param>
    /// <returns>The formatted string.</returns>
    internal static string Format(string key, params object?[] arguments) => Create().Format(key, arguments);

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var stream = typeof(NeversoftStrings).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The Neversoft string catalog is missing.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateObject().ToDictionary(entry => entry.Name,
            entry => entry.Value.GetString() ?? "", StringComparer.Ordinal);
    }
}
