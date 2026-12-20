using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>
///     Locates mobile (J2ME / N-Gage / Zodiac) sample packages by their catalog SHA-256 identity.
///     Callers with a pre-catalog fixture may also supply its exact historical relative directory,
///     which is used only when the catalog has no mapping for that identity. An absent unmapped package
///     may also resolve to a recorded sourceRoot/sources original after its full SHA-256 is verified.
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

    private static readonly ConcurrentDictionary<string, Lazy<CatalogSnapshot>> Catalogs =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed record CatalogSnapshot(
        IReadOnlyDictionary<string, string> OutputPaths,
        IReadOnlyDictionary<string, string[]> OriginalSources);

    /// <summary>The package file (JAR or ZIP) with this SHA-256.</summary>
    internal static string Package(string? buildsRoot, string packageSha256)
    {
        return Package(buildsRoot, packageSha256, null);
    }

    /// <summary>Locates a package, using its exact legacy directory only when the catalog has no mapping.</summary>
    /// <param name="buildsRoot">The available corpus build root.</param>
    /// <param name="packageSha256">The unchanged package identity requested by the test.</param>
    /// <param name="legacyRelativeDirectory">The caller's pre-migration directory relative to the build root.</param>
    /// <returns>The catalog-selected package, existing legacy package, or verified exact recorded original.</returns>
    internal static string Package(string? buildsRoot, string packageSha256, string? legacyRelativeDirectory)
    {
        var root = buildsRoot ?? "";
        var package = PackageIn(BuildDirectory(root, packageSha256, legacyRelativeDirectory));
        if (File.Exists(package) || OutputPaths(root).ContainsKey(packageSha256))
        {
            return package;
        }

        return OriginalPackage(root, packageSha256) ?? package;
    }

    /// <summary>Reads an unchanged historical Contents member through its exact package identity without extracting files.</summary>
    /// <param name="buildsRoot">The corpus build root containing the package catalog.</param>
    /// <param name="legacyRelativePath">The original relative path, including Variants/package-SHA/Contents/member.</param>
    /// <returns>The original loose file, mapped member, or member of the verified exact original package.</returns>
    /// <remarks>Mapped but absent content remains an I/O failure; payload-equivalent packages are never substituted.</remarks>
    internal static byte[] ReadLegacyContent(string? buildsRoot, string legacyRelativePath)
    {
        var root = buildsRoot ?? "";
        var originalPath = Path.Combine(root, legacyRelativePath);
        var segments = legacyRelativePath.Replace('\\', '/').Split('/');
        var variants = Array.IndexOf(segments, "Variants");
        if (variants < 0 || variants + 3 >= segments.Length || segments[variants + 2] != "Contents" ||
            segments[variants + 1].Length != 64 || !segments[variants + 1].All(char.IsAsciiHexDigit))
        {
            return File.ReadAllBytes(originalPath);
        }

        var packageHash = segments[variants + 1];
        var legacyDirectory = Path.Combine(segments[..(variants + 2)]);
        var member = string.Join('/', segments[(variants + 3)..]);
        var content = Path.Combine(Contents(root, packageHash, legacyDirectory),
            member.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(content) || OutputPaths(root).ContainsKey(packageHash))
        {
            return File.ReadAllBytes(content);
        }

        using var input = File.OpenRead(Package(root, packageHash, legacyDirectory));
        VerifyPackage(input, packageHash);
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var entry = archive.GetEntry(member) ?? throw new InvalidDataException("Original package member is absent: " + member);
        using var source = entry.Open();
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>Finds only an exact recorded original when no mapped or historical package is available.</summary>
    private static string? OriginalPackage(string buildsRoot, string packageSha256)
    {
        if (!Catalog(buildsRoot).OriginalSources.TryGetValue(packageSha256, out var sources))
        {
            return null;
        }

        foreach (var source in sources)
        {
            if (!File.Exists(source))
            {
                continue;
            }

            using var input = File.OpenRead(source);
            VerifyPackage(input, packageSha256);
            return source;
        }

        return null;
    }

    /// <summary>Checks the full original archive, independently of any equal member or gameplay payload.</summary>
    private static void VerifyPackage(Stream input, string packageSha256)
    {
        var actual = Convert.ToHexStringLower(SHA256.HashData(input));
        if (!actual.Equals(packageSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Catalog original does not match the requested package SHA-256.");
        }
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

        // Source-only rehearsals link Sample to the original corpus, where its sibling Media lives.
        var sample = new DirectoryInfo(Path.GetFullPath(Path.Combine(buildDirectory, "..", "..")));
        var corpus = sample.Name.Equals("Sample", StringComparison.OrdinalIgnoreCase) && sample.Exists
            ? sample.ResolveLinkTarget(returnFinalTarget: true) ?? sample
            : sample;
        var build = Path.GetFileName(Path.TrimEndingDirectorySeparator(buildDirectory));
        var media = Path.GetFullPath(Path.Combine(corpus.FullName, "..", "..", "Media", build));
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
        return Catalog(buildsRoot).OutputPaths;
    }

    /// <summary>Retains directory mappings and recorded originals from the same immutable catalog snapshot.</summary>
    private static CatalogSnapshot Catalog(string buildsRoot)
    {
        return Catalogs.GetOrAdd(Path.GetFullPath(buildsRoot.Length == 0 ? "." : buildsRoot),
            static root => new Lazy<CatalogSnapshot>(() => Load(root))).Value;
    }

    /// <summary>Reads package-directory mappings from one catalog, returning an empty map when it is absent.</summary>
    /// <param name="buildsRoot">The normalized directory containing mobile-catalog.json.</param>
    /// <returns>Case-insensitive package mappings and recorded original paths with platform-normalized separators.</returns>
    /// <remarks>File I/O, malformed JSON, and unexpected catalog structure errors propagate to the caller.</remarks>
    private static CatalogSnapshot Load(string buildsRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var catalog = Path.Combine(buildsRoot, CatalogName);
        if (!File.Exists(catalog))
        {
            return new CatalogSnapshot(map, sources);
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(catalog));
        var sourceRoot = document.RootElement.TryGetProperty("sourceRoot", out var recordedRoot) &&
                         recordedRoot.ValueKind == JsonValueKind.String
            ? Path.GetFullPath(Path.Combine(buildsRoot, recordedRoot.GetString()!))
            : null;
        foreach (var variant in document.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.TryGetProperty("sha256", out var hash) && hash.ValueKind == JsonValueKind.String &&
                variant.TryGetProperty("outputPath", out var output) && output.ValueKind == JsonValueKind.String)
            {
                map[hash.GetString()!] = output.GetString()!.Replace('/', Path.DirectorySeparatorChar);
            }

            if (sourceRoot != null && variant.TryGetProperty("sha256", out var identity) &&
                identity.ValueKind == JsonValueKind.String && variant.TryGetProperty("sources", out var originalSources))
            {
                sources[identity.GetString()!] = originalSources.EnumerateArray()
                    .Select(source => Path.Combine(sourceRoot, source.GetString()!.Replace('/', Path.DirectorySeparatorChar)))
                    .ToArray();
            }
        }

        return new CatalogSnapshot(map, sources);
    }
}
