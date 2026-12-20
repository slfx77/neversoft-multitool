using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Checks corpus lookup identities using isolated directories, without reading private game inputs.</summary>
public sealed class MobileCorpusTests : IDisposable
{
    private static readonly byte[] ToneBytes = [0x10, 0x20, 0x30];
    private static readonly byte[] OtherBytes = [0x99];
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinkedSampleUsesCorpusMediaAndKeepsLegacyPackagePriority(bool legacyPackageExists)
    {
        const string mapped = "Mapped build";
        var original = WriteOriginalPackage("folder/tone.ott", ToneBytes);
        WriteCatalog(original.Hash, mapped);
        var media = Directory.CreateDirectory(Path.Combine(_root, "workspace", "Media", mapped)).FullName;
        var mediaPackage = Path.Combine(media, "catalog-package.jar");
        File.Copy(original.Path, mediaPackage);
        var legacy = Path.Combine(mapped, "original.jar");
        if (legacyPackageExists)
        {
            Directory.CreateDirectory(Path.Combine(_buildsRoot, mapped));
            File.Copy(original.Path, Path.Combine(_buildsRoot, legacy));
        }

        var rehearsal = Directory.CreateDirectory(Path.Combine(_root, "isolated", "App")).FullName;
        var sampleLink = Path.Combine(rehearsal, "Sample");
        try
        {
            Directory.CreateSymbolicLink(sampleLink, Path.GetDirectoryName(_buildsRoot)!);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() &&
                                  ex is (UnauthorizedAccessException or IOException or PlatformNotSupportedException))
        {
            Assert.Skip("Symbolic-link creation is unavailable: " + ex.Message);
        }

        var linkedBuilds = Path.Combine(sampleLink, "Builds");
        Assert.False(Directory.Exists(Path.Combine(_root, "isolated", "Media")));
        var resolved = MobileCorpus.Package(linkedBuilds, original.Hash);
        Assert.Equal(legacyPackageExists ? Path.Combine(linkedBuilds, legacy) : mediaPackage, resolved);
        Assert.Equal(File.ReadAllBytes(original.Path), File.ReadAllBytes(resolved));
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

    /// <summary>An excluded original is usable only when its whole archive still has the requested package hash.</summary>
    /// <param name="unchanged">Whether the original archive still matches its catalog identity.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnmappedOriginalSourceRequiresExactPackageIdentity(bool unchanged)
    {
        var original = WriteOriginalPackage("folder/tone.ott", ToneBytes);
        WriteSourceCatalog(original.Hash, original.Path, null);
        if (!unchanged)
        {
            File.AppendAllText(original.Path, "different archive bytes");
            Assert.Throws<InvalidDataException>(() => MobileCorpus.Package(_buildsRoot, original.Hash, "Absent legacy"));
            return;
        }

        Assert.Equal(original.Path, MobileCorpus.Package(_buildsRoot, original.Hash, "Absent legacy"));
        Assert.False(Directory.Exists(Path.Combine(_buildsRoot, "Absent legacy")));
    }

    /// <summary>A mapped missing package cannot silently use the exact source archive held outside the corpus.</summary>
    [Fact]
    public void MappedMissingPackageDoesNotUseRecordedOriginal()
    {
        var original = WriteOriginalPackage("folder/tone.ott", ToneBytes);
        WriteSourceCatalog(original.Hash, original.Path, "Mapped build");
        var expected = Path.Combine(_buildsRoot, "Mapped build", "original.jar");
        Assert.Equal(expected, MobileCorpus.Package(_buildsRoot, original.Hash, "Absent legacy"));
        Assert.False(File.Exists(expected));
    }

    /// <summary>Historical member paths select their exact mapped content or read the exact excluded original without extraction.</summary>
    /// <param name="mapped">Whether the package has a current build-directory mapping.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyContentUsesExactCatalogMemberOrOriginal(bool mapped)
    {
        var expected = ToneBytes;
        var original = WriteOriginalPackage("folder/tone.ott", expected);
        WriteSourceCatalog(original.Hash, original.Path, mapped ? "Mapped build" : null);
        var legacy = $"Known title/Variants/{original.Hash}/Contents/folder/tone.ott";
        if (mapped)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_buildsRoot, "Mapped build", "Contents", "folder"));
            File.WriteAllBytes(Path.Combine(directory.FullName, "tone.ott"), expected);
            var old = Path.Combine(_buildsRoot, legacy.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllBytes(old, OtherBytes);
        }

        Assert.Equal(expected, MobileCorpus.ReadLegacyContent(_buildsRoot, legacy));
        Assert.False(Directory.Exists(Path.Combine(_buildsRoot, "missing-mobile-package")));
        if (!mapped)
        {
            Assert.False(Directory.Exists(Path.Combine(_buildsRoot, "Known title")));
        }
    }

    /// <summary>A mapped absent member remains a failure even when both its old loose file and exact original are available.</summary>
    [Fact]
    public void MappedMissingContentDoesNotReadOriginalOrLegacyFile()
    {
        var original = WriteOriginalPackage("folder/tone.ott", ToneBytes);
        WriteSourceCatalog(original.Hash, original.Path, "Mapped build");
        var legacy = $"Known title/Variants/{original.Hash}/Contents/folder/tone.ott";
        var old = Path.Combine(_buildsRoot, legacy.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllBytes(old, ToneBytes);
        Assert.Throws<DirectoryNotFoundException>(() => MobileCorpus.ReadLegacyContent(_buildsRoot, legacy));
    }

    /// <summary>Creates a tiny original archive and computes its identity independently of the locator.</summary>
    /// <param name="member">The fixture archive entry name.</param>
    /// <param name="content">The literal entry bytes.</param>
    /// <returns>The whole archive hash and original file path.</returns>
    private (string Hash, string Path) WriteOriginalPackage(string member, byte[] content)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "original sources"));
        var path = Path.Combine(directory.FullName, "original.jar");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var entry = archive.CreateEntry(member).Open();
            entry.Write(content);
        }

        using var input = File.OpenRead(path);
        return (Convert.ToHexStringLower(SHA256.HashData(input)), path);
    }

    /// <summary>Writes explicit original-source metadata for this isolated catalog root.</summary>
    /// <param name="hash">The independently computed whole package identity.</param>
    /// <param name="originalPath">The exact original archive path.</param>
    /// <param name="outputPath">The optional current build-directory mapping.</param>
    private void WriteSourceCatalog(string hash, string originalPath, string? outputPath)
    {
        var catalog = new
        {
            sourceRoot = Path.GetDirectoryName(originalPath),
            variants = new[]
            {
                new
                {
                    sha256 = hash, outputPath, status = outputPath == null ? "excluded" : "imported",
                    sources = new[] { Path.GetFileName(originalPath) }
                }
            }
        };
        File.WriteAllText(Path.Combine(_buildsRoot, "mobile-catalog.json"), JsonSerializer.Serialize(catalog));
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
