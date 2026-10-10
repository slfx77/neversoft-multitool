using System.Text.Json;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Checks corpus lookup identities using isolated directories, without reading private game inputs.</summary>
public sealed class MobileCorpusTests : IDisposable
{
    private const string PackageHash = "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a";
    private readonly string _root = Path.GetFullPath(Path.Combine("TestOutput", "mobile-corpus-test-" + Guid.NewGuid().ToString("N")));
    private readonly string _buildsRoot;

    /// <summary>Creates one independent catalog root so process-wide lookup caching cannot cross test cases.</summary>
    public MobileCorpusTests()
    {
        _buildsRoot = Directory.CreateDirectory(Path.Combine(_root, "workspace", "App", "Sample", "Builds")).FullName;
    }

    /// <summary>An unmapped package retains exactly its caller's historical directory, whether the catalog is absent or incomplete.</summary>
    /// <param name="catalogExists">Whether an unrelated package row exists in the catalog.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnmappedIdentityUsesOnlyItsExplicitLegacyDirectory(bool catalogExists)
    {
        if (catalogExists)
        {
            WriteCatalog("unrelated", "Another build");
        }

        var legacy = Path.Combine("Known title (J2ME - Variants)", "Variants", PackageHash);
        var expected = WritePackage(legacy, "original.jar");
        WritePackage(Path.Combine("Another title", "Variants", PackageHash), "original.jar");
        Assert.Equal(expected, MobileCorpus.Package(_buildsRoot, PackageHash, legacy));
        Assert.Equal(Path.Combine(_buildsRoot, legacy, "Contents"), MobileCorpus.Contents(_buildsRoot, PackageHash, legacy));
    }

    /// <summary>A catalog mapping owns source identity even when only the historical package is currently present.</summary>
    /// <param name="mappedPackageExists">Whether the selected catalog package has been staged.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CatalogMappingWinsOverAvailableLegacyInput(bool mappedPackageExists)
    {
        const string mapped = "Mapped build";
        var legacy = Path.Combine("Known title", "Variants", PackageHash);
        WriteCatalog(PackageHash, mapped);
        WritePackage(legacy, "original.jar");
        if (mappedPackageExists)
        {
            WritePackage(mapped, "original.jar");
        }

        var expected = Path.Combine(_buildsRoot, mapped, "original.jar");
        Assert.Equal(expected, MobileCorpus.Package(_buildsRoot, PackageHash, legacy));
        Assert.Equal(mappedPackageExists, File.Exists(expected));
        Assert.Equal(Path.Combine(_buildsRoot, mapped, "Contents"), MobileCorpus.Contents(_buildsRoot, PackageHash, legacy));
    }

    /// <summary>Existing callers without a historical identity keep the absent-package sentinel.</summary>
    [Fact]
    public void UnknownTwoArgumentLookupRetainsMissingPath()
    {
        var directory = Path.Combine(_buildsRoot, "missing-mobile-package", PackageHash);
        Assert.Equal(directory, MobileCorpus.BuildDirectory(_buildsRoot, PackageHash));
        Assert.Equal(Path.Combine(directory, "original.jar"), MobileCorpus.Package(_buildsRoot, PackageHash));
        Assert.Equal(Path.Combine(directory, "Contents"), MobileCorpus.Contents(_buildsRoot, PackageHash));
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>The supplied historical directory supports both package names used by the retired importer.</summary>
    /// <param name="fileName">The legacy package filename.</param>
    [Theory]
    [InlineData("original.jar")]
    [InlineData("original.zip")]
    public void LegacyFallbackRetainsSupportedPackageNames(string fileName)
    {
        var legacy = Path.Combine("Known title", "Variants", PackageHash);
        var expected = WritePackage(legacy, fileName);
        Assert.Equal(expected, MobileCorpus.Package(_buildsRoot, PackageHash, legacy));
    }

    /// <summary>The existing media layout selects exactly one package and preserves an absent result for zero or ambiguous packages.</summary>
    /// <param name="packageCount">The number of sibling media archives available for the selected build.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MappedMediaDirectoryRetainsUniquePackagePolicy(int packageCount)
    {
        const string mapped = "Mapped build";
        WriteCatalog(PackageHash, mapped);
        var media = Directory.CreateDirectory(Path.Combine(_root, "workspace", "Media", mapped)).FullName;
        for (var index = 0; index < packageCount; index++)
        {
            File.WriteAllText(Path.Combine(media, $"package-{index}.jar"), "fixture");
        }

        var expected = packageCount == 1
            ? Path.Combine(media, "package-0.jar")
            : Path.Combine(_buildsRoot, mapped, "original.jar");
        Assert.Equal(expected, MobileCorpus.Package(_buildsRoot, PackageHash, "unused legacy directory"));
        Assert.Equal(packageCount == 1, File.Exists(expected));
    }

    /// <summary>A malformed catalog stays observable instead of silently selecting a different historical package.</summary>
    [Fact]
    public void MalformedCatalogDoesNotEnableLegacyFallback()
    {
        var legacy = Path.Combine("Known title", "Variants", PackageHash);
        WritePackage(legacy, "original.jar");
        File.WriteAllText(Path.Combine(_buildsRoot, "mobile-catalog.json"), "{ invalid catalog");
        Assert.ThrowsAny<JsonException>(() => MobileCorpus.Package(_buildsRoot, PackageHash, legacy));
    }

    /// <summary>Writes one catalog identity without deriving it from production lookup output.</summary>
    /// <param name="hash">The independent package key.</param>
    /// <param name="relativeDirectory">The selected build path relative to this test's corpus root.</param>
    private void WriteCatalog(string hash, string relativeDirectory)
    {
        var catalog = new { variants = new[] { new { sha256 = hash, outputPath = relativeDirectory } } };
        File.WriteAllText(Path.Combine(_buildsRoot, "mobile-catalog.json"), JsonSerializer.Serialize(catalog));
    }

    /// <summary>Stages a named package and content directory without creating an actual game archive.</summary>
    /// <param name="relativeDirectory">The independently chosen path below this test's build root.</param>
    /// <param name="fileName">The package name whose path is being tested.</param>
    /// <returns>The absolute fixture package path.</returns>
    private string WritePackage(string relativeDirectory, string fileName)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_buildsRoot, relativeDirectory)).FullName;
        Directory.CreateDirectory(Path.Combine(directory, "Contents"));
        var file = Path.Combine(directory, fileName);
        File.WriteAllText(file, "fixture");
        return file;
    }

    /// <summary>Removes only this test's private temporary directory and its fixture files.</summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);
}
