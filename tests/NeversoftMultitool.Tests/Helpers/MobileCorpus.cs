using System.Collections.Concurrent;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>
///     Locates mobile (J2ME / N-Gage / Zodiac) sample packages by their catalog SHA-256 identity.
///     Callers with a pre-catalog fixture may also supply its exact historical relative directory,
///     which is used only when the catalog has no mapping for that identity.
///     <para>
///         Sample/Builds/mobile-catalog.json lists every package with the build directory that
///         holds its extracted <c>Contents</c>. A build directory holds the game's files and nothing
///         else, so the package itself lives in the shared media root, in the directory named after
///         the build: <c>../Media/&lt;build&gt;/&lt;original file name&gt;</c>. Trees imported by the
///         retired generator kept the package beside <c>Contents</c> as <c>original.jar</c> or
///         <c>original.zip</c>; that layout is still understood.
///     </para>
///     A package that cannot be found resolves to a path that does not exist, so the usual
///     <c>Assert.SkipWhen(!File.Exists(...))</c> guards keep working.
/// </summary>
internal static class MobileCorpus
{
    private const string CatalogName = "mobile-catalog.json";

    private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<string, string>>> Catalogs =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The package file (JAR or ZIP) with this SHA-256.</summary>
    internal static string Package(string? buildsRoot, string packageSha256)
    {
        return PackageIn(BuildDirectory(buildsRoot, packageSha256));
    }

    /// <summary>Locates a package, using its exact legacy directory only when the catalog has no mapping.</summary>
    /// <param name="buildsRoot">The available corpus build root.</param>
    /// <param name="packageSha256">The unchanged package identity requested by the test.</param>
    /// <param name="legacyRelativeDirectory">The caller's pre-migration directory relative to the build root.</param>
    /// <returns>The catalog-selected package or the package in the caller's exact legacy directory.</returns>
    internal static string Package(string? buildsRoot, string packageSha256, string legacyRelativeDirectory)
    {
        return PackageIn(BuildDirectory(buildsRoot, packageSha256, legacyRelativeDirectory));
    }

    /// <summary>The extracted tree of the package with this SHA-256.</summary>
    internal static string Contents(string? buildsRoot, string packageSha256)
    {
        return Path.Combine(BuildDirectory(buildsRoot, packageSha256), "Contents");
    }

    /// <summary>Locates extracted content, retaining a known legacy directory only for an unmapped identity.</summary>
    /// <param name="buildsRoot">The available corpus build root.</param>
    /// <param name="packageSha256">The unchanged package identity requested by the test.</param>
    /// <param name="legacyRelativeDirectory">The caller's pre-migration directory relative to the build root.</param>
    /// <returns>The selected build directory's Contents path, whether or not it currently exists.</returns>
    internal static string Contents(string? buildsRoot, string packageSha256, string legacyRelativeDirectory)
    {
        return Path.Combine(BuildDirectory(buildsRoot, packageSha256, legacyRelativeDirectory), "Contents");
    }

    /// <summary>The build directory that holds the package's <c>Contents</c>.</summary>
    internal static string BuildDirectory(string? buildsRoot, string packageSha256)
    {
        return BuildDirectory(buildsRoot, packageSha256, null);
    }

    /// <summary>Resolves catalog identity before considering an explicit historical directory.</summary>
    /// <param name="buildsRoot">The available corpus build root.</param>
    /// <param name="packageSha256">The package's existing catalog key.</param>
    /// <param name="legacyRelativeDirectory">An exact caller-supplied fallback, or null for the existing missing sentinel.</param>
    /// <returns>The mapped directory, explicit legacy directory, or existing missing-package path.</returns>
    /// <remarks>A mapped but absent package never falls back to a different legacy input. Malformed catalogs remain errors.</remarks>
    private static string BuildDirectory(string? buildsRoot, string packageSha256, string? legacyRelativeDirectory)
    {
        var root = buildsRoot ?? "";
        if (OutputPaths(root).TryGetValue(packageSha256, out var mapped))
        {
            return Path.Combine(root, mapped);
        }

        return Path.Combine(root, legacyRelativeDirectory ?? Path.Combine("missing-mobile-package", packageSha256));
    }

    /// <summary>
    ///     Every imported package of one catalogued title (for example <c>thp8-j2me</c>), as its
    ///     SHA-256 and its file, ordered by hash. Empty when the corpus is unavailable.
    /// </summary>
    internal static IReadOnlyList<(string Sha256, string Path)> Packages(string? buildsRoot, string titleId)
    {
        var root = buildsRoot ?? "";
        var catalog = System.IO.Path.Combine(root, CatalogName);
        if (!File.Exists(catalog))
        {
            return [];
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(catalog));
        return
        [
            .. document.RootElement.GetProperty("variants").EnumerateArray()
                .Where(variant => variant.GetProperty("status").GetString() == "imported" &&
                                  variant.GetProperty("title").ValueKind == JsonValueKind.Object &&
                                  variant.GetProperty("title").GetProperty("id").GetString() == titleId)
                .Select(variant => variant.GetProperty("sha256").GetString()!)
                .Order(StringComparer.Ordinal)
                .Select(hash => (hash, Package(root, hash)))
        ];
    }

    /// <summary>The package file that belongs to a build directory.</summary>
    internal static string PackageIn(string buildDirectory)
    {
        foreach (var legacy in new[] { "original.jar", "original.zip" })
        {
            var beside = Path.Combine(buildDirectory, legacy);
            if (File.Exists(beside))
            {
                return beside;
            }
        }

        // <repo>/Sample/Builds/<build> -> <repo>/../Media/<build>
        var build = Path.GetFileName(Path.TrimEndingDirectorySeparator(buildDirectory));
        var media = Path.GetFullPath(Path.Combine(buildDirectory, "..", "..", "..", "..", "Media", build));
        if (Directory.Exists(media))
        {
            var packages = Directory.GetFiles(media)
                .Where(static file => Path.GetExtension(file).ToLowerInvariant() is ".jar" or ".zip")
                .ToArray();
            if (packages.Length == 1)
            {
                return packages[0];
            }
        }

        return Path.Combine(buildDirectory, "original.jar");
    }

    /// <summary>Gets the first lazily loaded catalog snapshot for a normalized corpus root.</summary>
    /// <param name="buildsRoot">The relative or absolute build root; an empty value uses the working directory.</param>
    /// <returns>Package identities mapped to their catalog-relative build directories.</returns>
    /// <remarks>The process retains both successful snapshots and loading failures for each root; catalog changes are not reloaded.</remarks>
    private static IReadOnlyDictionary<string, string> OutputPaths(string buildsRoot)
    {
        return Catalogs.GetOrAdd(Path.GetFullPath(buildsRoot.Length == 0 ? "." : buildsRoot),
            static root => new Lazy<IReadOnlyDictionary<string, string>>(() => Load(root))).Value;
    }

    /// <summary>Reads package-directory mappings from one catalog, returning an empty map when it is absent.</summary>
    /// <param name="buildsRoot">The normalized directory containing mobile-catalog.json.</param>
    /// <returns>A case-insensitive package-key map with platform-normalized directory separators.</returns>
    /// <remarks>File I/O, malformed JSON, and unexpected catalog structure errors propagate to the caller.</remarks>
    private static Dictionary<string, string> Load(string buildsRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var catalog = Path.Combine(buildsRoot, CatalogName);
        if (!File.Exists(catalog))
        {
            return map;
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(catalog));
        foreach (var variant in document.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.TryGetProperty("sha256", out var hash) && hash.ValueKind == JsonValueKind.String &&
                variant.TryGetProperty("outputPath", out var output) && output.ValueKind == JsonValueKind.String)
            {
                map[hash.GetString()!] = output.GetString()!.Replace('/', Path.DirectorySeparatorChar);
            }
        }

        return map;
    }
}
