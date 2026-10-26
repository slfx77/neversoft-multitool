// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

/// <summary>Shares the existing application catalog while constructing one CLI help tree.</summary>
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
        string.Format(CultureInfo.CurrentCulture, Catalog.GetString(key), arguments);

    /// <summary>Retains one catalog during synchronous tree construction without changing process culture.</summary>
    /// <param name="catalog">The application's existing catalog snapshot.</param>
    /// <returns>A scope that restores the previous construction context.</returns>
    /// <exception cref="ArgumentNullException">The catalog is null.</exception>
    internal static IDisposable Use(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new CatalogScope(catalog);
    }

    /// <summary>Restores nested construction contexts; commands retain resolved text or their own catalog reference.</summary>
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
