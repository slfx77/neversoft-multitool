using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks streaming loose DDX lookup while preserving eager texture ownership and byte-source identity.</summary>
public sealed class DdxLooseCompanionTests : IDisposable
{
    private static readonly byte[] ObservedPayload = [51, 52, 53];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded, uniquely owned synthetic fixture directory beneath ignored TestOutput.</summary>
    public DdxLooseCompanionTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "ddx-companion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Actual loose lookup preserves first-wins case-insensitive stems, empty payloads and independent owned arrays.</summary>
    [Fact]
    public async Task LooseCompanionKeepsEagerTextureSemanticsAndReleasesFile()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new byte[200_003];
        new Random(109).NextBytes(first);
        var original = DdxRetainedFixture.Build(("Textures/[Shared].DDS", first),
            ("other/[shared].dds", new byte[] { 91, 92, 93 }), ("zero.dds", []));
        var path = Path.Combine(_directory, "fixture.ddx");
        await File.WriteAllBytesAsync(path, original, token);
        var source = new FileSystemAssetSource(Path.Combine(_directory, "fixture.ddm"));

        var textures = Assert.IsType<Dictionary<string, byte[]>>(
            MeshCompanionResolver.LoadDdxCompanion(source, "fixture"));

        Assert.Equal(2, textures.Count);
        Assert.Equal(first, textures["[SHARED]"]);
        Assert.Empty(textures["ZERO"]);
        Assert.Collection(textures.Keys,
            static key => Assert.Equal("[Shared]", key), static key => Assert.Equal("zero", key));
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
        using (var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            released.SetLength(0);
        }
        Assert.Equal(first, textures["[shared]"]);
        Assert.Empty(textures["zero"]);
    }

    /// <summary>A path-capable source reads the existing DDX entry ranges without requesting a complete container array.</summary>
    [Fact]
    public async Task AvailablePathBypassesWholeContainerRead()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] payload = [11, 12, 13, 14];
        var original = DdxRetainedFixture.Build(("one.dds", payload));
        var path = Path.Combine(_directory, "fixture.ddx");
        await File.WriteAllBytesAsync(path, original, token);
        var source = new DdxCompanionLookupProbe { ResolvedPath = path, RejectByteReads = true };

        var textures = Assert.IsType<Dictionary<string, byte[]>>(
            MeshCompanionResolver.LoadDdxCompanion(source, "fixture"));

        Assert.Equal(payload, textures["one"]);
        Assert.Equal("fixture.ddx", Assert.Single(source.PathRequests));
        Assert.Empty(source.ByteRequests);
        using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, released.Length);
    }

    /// <summary>Explicit files still win before either implicit path resolution or byte-source fallback.</summary>
    [Fact]
    public async Task ExplicitOverrideKeepsPrecedence()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] payload = [31, 32, 33];
        var explicitPath = Path.Combine(_directory, "selected.ddx");
        await File.WriteAllBytesAsync(explicitPath, DdxRetainedFixture.Build(("selected.dds", payload)), token);
        var source = new DdxCompanionLookupProbe
        {
            ResolvedPath = Path.Combine(_directory, "must-not-open.ddx"),
            RejectByteReads = true
        };

        var textures = Assert.IsType<Dictionary<string, byte[]>>(
            MeshCompanionResolver.LoadDdxCompanion(source, "fixture", explicitPath));

        Assert.Equal(payload, textures["selected"]);
        Assert.Empty(source.PathRequests);
        Assert.Empty(source.ByteRequests);
        using var released = File.Open(explicitPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(released.Length > 0);
    }

    /// <summary>Malformed real-file companions propagate the same parser failure without switching to a different byte payload.</summary>
    [Fact]
    public async Task MalformedResolvedFileFailsAndClosesInsteadOfFallingBack()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_directory, "fixture.ddx");
        await File.WriteAllBytesAsync(path, new byte[15], token);
        var source = new DdxCompanionLookupProbe
        {
            ResolvedPath = path,
            CompanionBytes = DdxRetainedFixture.Build(("fallback.dds", new byte[] { 1 }))
        };

        var error = Assert.Throws<InvalidDataException>(() => MeshCompanionResolver.LoadDdxCompanion(source, "fixture"));

        Assert.Equal("DDX header is truncated (15 bytes, expected at least 16)", error.Message);
        Assert.Equal("fixture.ddx", Assert.Single(source.PathRequests));
        Assert.Empty(source.ByteRequests);
        using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(15, released.Length);
    }

    /// <summary>Byte-only sources retain their existing fallback and case-insensitive eager result ownership.</summary>
    [Fact]
    public void ByteOnlyCompanionKeepsCompatibilityFallback()
    {
        byte[] first = [41, 42, 43];
        var original = DdxRetainedFixture.Build(("first.dds", first), ("FIRST.dds", new byte[] { 99 }));
        var source = new DdxCompanionLookupProbe { CompanionBytes = original };

        var textures = Assert.IsType<Dictionary<string, byte[]>>(
            MeshCompanionResolver.LoadDdxCompanion(source, "fixture"));

        Assert.Equal(first, Assert.Single(textures).Value);
        Assert.Equal("fixture.ddx", Assert.Single(source.PathRequests));
        Assert.Equal("fixture.ddx", Assert.Single(source.ByteRequests));
        Assert.Equal(first, textures["FIRST"]);
        Array.Clear(original);
        Assert.Equal(first, textures["first"]);
    }

    /// <summary>The thumbnail observer still fingerprints exact companion bytes and cannot expose an unobserved file shortcut.</summary>
    [Fact]
    public async Task ThumbnailObserverRetainsSameReadCompanionIdentity()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_directory, "fixture.ddx");
        var original = DdxRetainedFixture.Build(("first.dds", ObservedPayload));
        await File.WriteAllBytesAsync(path, original, token);
        var source = new DdxCompanionLookupProbe { ResolvedPath = path, CompanionBytes = original };
        var firstKey = ObservedKey(source);
        var changed = (byte[])original.Clone();
        changed[0] ^= 1;
        source.CompanionBytes = changed;

        var secondKey = ObservedKey(source);

        Assert.NotEqual(firstKey, secondKey);
        Assert.Empty(source.PathRequests);
        Assert.Collection(source.ByteRequests,
            static name => Assert.Equal("fixture.ddx", name), static name => Assert.Equal("fixture.ddx", name));
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
    }

    /// <summary>Runs the actual DDX companion resolver beneath the existing same-read thumbnail observer.</summary>
    /// <param name="source">The retained original source and current complete companion payload.</param>
    /// <returns>The finalized key covering the exact observed primary and DDX bytes.</returns>
    private static ThumbnailCacheKey ObservedKey(DdxCompanionLookupProbe source)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        var textures = Assert.IsType<Dictionary<string, byte[]>>(
            MeshCompanionResolver.LoadDdxCompanion(observed, "fixture"));
        Assert.Equal(ObservedPayload, textures["first"]);
        return Assert.IsType<ThumbnailCacheKey>(observed.Complete(
            new AssetReference("source", "fixture.ddm", "occurrence"), "recipe", 96));
    }

    /// <summary>Removes only this test's path-checked synthetic fixture subtree.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "ddx-companion-");
}
