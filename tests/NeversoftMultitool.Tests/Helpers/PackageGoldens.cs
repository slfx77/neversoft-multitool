using System.Text.Json;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>
///     Compares complete references for explicitly selected packages without requiring unavailable corpus packages.
///     A key is a package SHA-256, optionally followed by <c>/</c> and a path inside that package.
///     Tests only read references. Candidate generation and review are separate from comparison.
/// </summary>
internal static class PackageGoldens
{
    /// <summary>Reads stored references and compares every expected output of the selected corpus packages.</summary>
    /// <param name="paths">The existing test fixture locating the golden directory.</param>
    /// <param name="name">The existing reference filename without its extension.</param>
    /// <param name="actual">Computed outputs, retaining their unchanged canonical hashes.</param>
    /// <param name="selectedPackageIds">Catalog-selected package identities captured independently of computed outputs.</param>
    /// <param name="packageReferenceName">An optional per-package reference that also identifies packages with zero outputs.</param>
    internal static void AssertMatches(TestPaths paths, string name, IReadOnlyDictionary<string, string> actual,
        IReadOnlyCollection<string> selectedPackageIds, string? packageReferenceName = null)
    {
        var file = Path.Combine(paths.GoldenFilesDir!, name + ".json");
        var packageReference = packageReferenceName is null ? ReadOnlyMemory<byte>.Empty :
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, packageReferenceName + ".json"));
        AssertMatches(name, File.ReadAllBytes(file), actual, selectedPackageIds, packageReference);
    }

    /// <summary>Compares immutable reference bytes without file access, reference generation or corpus discovery.</summary>
    /// <param name="name">The diagnostic name of the reference.</param>
    /// <param name="referenceJson">The stored output-key to hash map; duplicate properties are rejected.</param>
    /// <param name="actual">Computed outputs whose keys and values must exactly match the selected reference subset.</param>
    /// <param name="selectedPackageIds">Explicit package identities, including packages that produced no output.</param>
    /// <param name="packageReferenceJson">Optional per-package references establishing known zero-output packages.</param>
    internal static void AssertMatches(string name, ReadOnlyMemory<byte> referenceJson,
        IReadOnlyDictionary<string, string> actual, IReadOnlyCollection<string> selectedPackageIds,
        ReadOnlyMemory<byte> packageReferenceJson = default)
    {
        Assert.NotEmpty(selectedPackageIds);
        var golden = ReadGolden(name, referenceJson);
        var knownPackages = new HashSet<string>(StringComparer.Ordinal);
        if (packageReferenceJson.IsEmpty)
        {
            knownPackages.UnionWith(golden.Keys.Select(PackageId));
        }
        else
        {
            foreach (var package in ReadGolden(name + " package reference", packageReferenceJson).Keys)
            {
                Assert.False(package.Contains('/'), $"{name}: package reference key is not a package identity: {package}.");
                knownPackages.Add(PackageId(package));
            }
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in selectedPackageIds)
        {
            Assert.True(selected.Add(package), $"{name}: duplicate selected package {package}.");
            Assert.True(knownPackages.Contains(package), $"{name}: no package reference for {package}.");
        }
        foreach (var key in golden.Keys)
        {
            Assert.True(knownPackages.Contains(PackageId(key)), $"{name}: reference key belongs to an unknown package: {key}.");
        }
        foreach (var key in actual.Keys)
        {
            Assert.True(selected.Contains(PackageId(key)), $"{name}: output belongs to an unselected package: {key}.");
            Assert.True(golden.ContainsKey(key), $"{name}: no reference for {key}.");
        }
        foreach (var (key, expected) in golden)
        {
            if (!selected.Contains(PackageId(key)))
            {
                continue;
            }
            Assert.True(actual.TryGetValue(key, out var value), $"{name}: missing expected output {key}.");
            Assert.Equal(expected, value);
        }
    }

    /// <summary>Reads each JSON property explicitly so duplicate reference keys cannot silently replace earlier evidence.</summary>
    /// <param name="name">The diagnostic reference name.</param>
    /// <param name="json">The borrowed reference bytes.</param>
    /// <returns>An ordinal key map containing only distinct string properties.</returns>
    private static Dictionary<string, string> ReadGolden(string name, ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            Assert.Equal(JsonValueKind.String, property.Value.ValueKind);
            Assert.True(result.TryAdd(property.Name, property.Value.GetString()!),
                $"{name}: duplicate reference key {property.Name}.");
        }
        return result;
    }

    /// <summary>Extracts the original package identity without inferring package scope from which outputs were produced.</summary>
    /// <param name="key">A package key or package-relative output key.</param>
    /// <returns>The nonblank package prefix, compared ordinally by every caller.</returns>
    private static string PackageId(string key)
    {
        var slash = key.IndexOf('/');
        var package = slash < 0 ? key : key[..slash];
        Assert.False(string.IsNullOrWhiteSpace(package), "Reference and output keys require a package identity.");
        return package;
    }

    /// <summary>
    ///     Folds entries keyed <c>package/path</c> into one digest per package, for references that
    ///     would otherwise run to thousands of lines.
    /// </summary>
    /// <param name="entries">Existing package-relative keys and their canonical output hashes.</param>
    /// <returns>The unchanged ordinal per-package digest of relative keys and values.</returns>
    internal static Dictionary<string, string> DigestPerPackage(IEnumerable<KeyValuePair<string, string>> entries)
    {
        return entries
            .GroupBy(static entry => entry.Key[..entry.Key.IndexOf('/')], StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group =>
            {
                var lines = group.OrderBy(static entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => entry.Key[(group.Key.Length + 1)..] + "\t" + entry.Value);
                return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines))));
            }, StringComparer.Ordinal);
    }
}
