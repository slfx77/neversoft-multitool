// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

/// <summary>Shares the existing application catalog for CLI help and retained command presentation.</summary>
internal static class CliHelp
{
    private static readonly AsyncLocal<CatalogScope?> Current = new();
    private static readonly Lazy<IStringCatalog> Fallback = new(() => ExploreStrings.Create());

    /// <summary>Gets the construction snapshot, or the existing fallback for a directly constructed command.</summary>
    internal static IStringCatalog Catalog => Current.Value?.Catalog ?? Fallback.Value;

    /// <summary>Resolves a human-readable command, argument or option description.</summary>
    /// <param name="key">The existing application catalog key.</param>
    /// <returns>The description, with the catalog's ordinary fallback and pseudo-localization.</returns>
    internal static string Get(string key) => Catalog.GetString(key);

    /// <summary>Preserves the numeric culture previously used by interpolated help descriptions.</summary>
    /// <param name="key">The composite-format help resource.</param>
    /// <param name="arguments">The original interpolation arguments.</param>
    /// <returns>The description formatted using the unchanged current numeric culture.</returns>
    internal static string Format(string key, params object?[] arguments) =>
        Format(Catalog, key, arguments);

    /// <summary>Formats an authored message with the command's retained catalog and original numeric culture.</summary>
    /// <param name="catalog">The application catalog captured by the command.</param>
    /// <param name="key">The complete composite-format resource.</param>
    /// <param name="arguments">The original interpolation arguments, without changing identifiers or data.</param>
    /// <returns>The localized message for a plain-text output sink.</returns>
    internal static string Format(IStringCatalog catalog, string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);

    /// <summary>Preserves authored Spectre markup while escaping the catalog's pseudo-localization wrapper.</summary>
    /// <param name="catalog">The application catalog captured by the command.</param>
    /// <param name="key">The complete composite-format markup resource.</param>
    /// <param name="arguments">Original values; source paths and diagnostics must already be markup-escaped.</param>
    /// <returns>The formatted markup for the caller's existing Spectre output sink.</returns>
    internal static string Markup(IStringCatalog catalog, string key, params object?[] arguments)
    {
        var text = Format(catalog, key, arguments);
        return catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text;
    }

    /// <summary>Writes localized markup with the invocation's captured catalog.</summary>
    internal static void WriteMarkup(IStringCatalog catalog, string key, params object?[] arguments) =>
        Spectre.Console.AnsiConsole.MarkupLine(Markup(catalog, key, arguments));

    /// <summary>Retains one catalog during command construction or invocation without changing process culture.</summary>
    /// <param name="catalog">The application's existing catalog snapshot.</param>
    /// <returns>A scope that restores the previous context; asynchronous invocations must await within the scope.</returns>
    /// <exception cref="ArgumentNullException">The catalog is null.</exception>
    internal static IDisposable Use(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new CatalogScope(catalog);
    }

    /// <summary>Restores nested command contexts; commands retain resolved text or their own catalog reference.</summary>
    private sealed class CatalogScope : IDisposable
    {
        private readonly CatalogScope? _previous;
        private bool _disposed;

        /// <summary>Publishes the supplied snapshot only for this construction context.</summary>
        internal CatalogScope(IStringCatalog catalog)
        {
            Catalog = catalog;
            _previous = Current.Value;
            Current.Value = this;
        }

        /// <summary>Gets the catalog borrowed for tree construction.</summary>
        internal IStringCatalog Catalog { get; }

        /// <summary>Restores the prior context, retaining active outer construction.</summary>
        /// <exception cref="InvalidOperationException">Scopes are disposed out of nesting order.</exception>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (!ReferenceEquals(Current.Value, this))
            {
                throw new InvalidOperationException("CLI help catalog scopes must be disposed in nesting order.");
            }

            Current.Value = _previous;
            _disposed = true;
        }
    }
}
