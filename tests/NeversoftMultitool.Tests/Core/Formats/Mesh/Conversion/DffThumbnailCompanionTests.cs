using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises same-read DFF companion identity through real preparation and original loose/archive lookup rules.</summary>
public sealed class DffThumbnailCompanionTests
{
    private static readonly string[] TextureExtensions = [".tex"];
    private static readonly string[] TextureDirectories = ["TEX", "Textures"];
    private static readonly string[] ExpectedDirectReads = ["primary", "sample"];
    private static readonly string[] ExpectedLodReads = ["primary", "sample_LOD00", "sample"];
    private static readonly AssetReference Reference = new("fixture", "models/sample.dff", "nested:1/leaf:2");

    /// <summary>Actual DFF parsing resolves and decodes a TXD once, then produces an admitted scene with its original sampler.</summary>
    [Fact]
    public void ParserResolverAndNativeAdapter_UseSameReadTextureBytes()
    {
        var dictionary = DffThumbnailCompanionFixture.BuildTxd();
        var originalDictionary = dictionary.ToArray();
        using var source = new DffThumbnailCompanionFixture { Search = (_, _, _) => dictionary };
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            var document = Parse(observed);
            Assert.IsType<RenderWareDffNativeSource>(document.NativeSource);
            Assert.True(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(document, "fixture-occurrence",
                out var scene, out var reason, TestContext.Current.CancellationToken), reason);
            Assert.NotNull(scene);
            var image = Assert.Single(scene.Images);
            using var pixels = Image.Load<Rgba32>(image.CopyContent());
            Assert.Equal(1, pixels.Width);
            Assert.Equal(1, pixels.Height);
            Assert.Equal(new Rgba32(17, 34, 51, 255), pixels[0, 0]);
            Assert.Equal(new Shared.SceneSampler(Shared.SceneTextureWrap.Repeat, Shared.SceneTextureWrap.Repeat,
                Shared.SceneTextureFilter.Linear, Shared.SceneTextureFilter.Linear), Assert.Single(scene.Samplers));
            Assert.Equal(new Shared.SceneTextureBinding(0, 0), Assert.Single(scene.Materials).Texture);
            Assert.Equal(ExpectedDirectReads, source.Reads);
            source.Search = (_, _, _) => throw new IOException("Finalization must not reopen the dictionary.");
            Assert.NotNull(Finish(observed));
            Assert.Equal(ExpectedDirectReads, source.Reads);
        }
        Assert.False(source.Disposed);
        Assert.Equal(originalDictionary, dictionary);
        Assert.Same(source.Primary, source.ReadBytes());
    }

    /// <summary>Missing LOD dictionaries fall back to the base stem, and later direct availability changes identity even for equal pixels.</summary>
    [Fact]
    public void LodFallback_RecordsAbsentSearchBeforeBaseDictionary()
    {
        var dictionary = DffThumbnailCompanionFixture.BuildTxd();
        using var source = new DffThumbnailCompanionFixture
        {
            Name = "sample_LOD00.dff", Search = (stem, _, _) => stem == "sample" ? dictionary : null
        };
        ThumbnailCacheKey fallback;
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            Assert.Single(Parse(observed).Textures);
            fallback = Finish(observed);
        }
        Assert.Equal(ExpectedLodReads, source.Reads);
        source.Reads.Clear();
        source.Search = (_, _, _) => dictionary;
        using var direct = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        Assert.Single(Parse(direct).Textures);
        Assert.NotEqual(fallback, Finish(direct));
        Assert.Equal(["primary", "sample_LOD00"], source.Reads);
    }

    /// <summary>Absent, empty and same-length changed bytes cannot reuse one persistence entry.</summary>
    [Fact]
    public void AvailabilityAndSameLengthContent_InvalidateIdentityWithoutRereading()
    {
        byte[]? selected = null;
        using var source = new DffThumbnailCompanionFixture { Search = (_, _, _) => selected };
        var absent = SearchKey(source);
        selected = [];
        var empty = SearchKey(source);
        selected = [1, 2, 3];
        var first = SearchKey(source);
        selected = [4, 5, 6];
        var changed = SearchKey(source);
        Assert.Equal(4, new HashSet<ThumbnailCacheKey> { absent, empty, first, changed }.Count);
        Assert.Equal(changed, SearchKey(source));
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        Assert.Same(selected, observed.TryReadCompanion("sample", TextureExtensions, TextureDirectories));
        var readCount = source.Reads.Count;
        selected[0] = 99;
        Assert.Equal(changed, Finish(observed));
        Assert.Equal(readCount, source.Reads.Count);
    }

    /// <summary>Search ordering and null directory policy are part of identity; caller-list mutation cannot change an admitted query.</summary>
    [Fact]
    public void OrderedArguments_AreFrozenAndDistinguishOtherwiseEqualResults()
    {
        byte[] bytes = [7];
        string[] suffixes = [".tex", ".other"];
        string[] directories = ["TEX", "Textures"];
        using var source = new DffThumbnailCompanionFixture { Search = (_, _, _) => bytes };
        var baseline = SearchKey(source, suffixes, directories);
        source.Search = (_, actualSuffixes, actualDirectories) =>
        {
            suffixes[0] = ".changed";
            directories[0] = "Changed";
            Assert.Equal(".tex", actualSuffixes[0]);
            Assert.NotNull(actualDirectories);
            Assert.Equal("TEX", actualDirectories[0]);
            return bytes;
        };
        Assert.Equal(baseline, SearchKey(source, suffixes, directories));
        source.Search = (_, _, _) => bytes;
        Assert.NotEqual(baseline, SearchKey(source, suffixes, directories));
        Assert.NotEqual(baseline, SearchKey(source, [".other", ".tex"], TextureDirectories));
        Assert.NotEqual(SearchKey(source, TextureExtensions, null), SearchKey(source, TextureExtensions, []));
    }

    /// <summary>Original read errors and cancellation prevent a partial transcript from being published and never retire its source.</summary>
    [Fact]
    public void ReadFailureAndCancellation_FenceIdentityAndPreserveCallerOwnership()
    {
        var failure = new IOException("original companion failure");
        using var source = new DffThumbnailCompanionFixture { Search = (_, _, _) => throw failure };
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            observed.ReadBytes();
            Assert.Same(failure, Assert.Throws<IOException>(() =>
                observed.TryReadCompanion("sample", TextureExtensions, TextureDirectories)));
            Assert.Throws<InvalidOperationException>(() => Finish(observed));
        }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var before = source.Reads.Count;
        using (var observed = new MeshThumbnailIdentitySource(source, canceled.Token))
        {
            var error = Assert.Throws<OperationCanceledException>(() =>
                observed.TryReadCompanion("sample", TextureExtensions, TextureDirectories));
            Assert.Equal(canceled.Token, error.CancellationToken);
        }
        Assert.Equal(before, source.Reads.Count);
        using var duringRead = new CancellationTokenSource();
        source.Search = (_, _, _) =>
        {
            duringRead.Cancel(); // Deliberately cancels synchronously within the admitted source read.
            return [1];
        };
        using (var observed = new MeshThumbnailIdentitySource(source, duringRead.Token))
        {
            observed.ReadBytes();
            var error = Assert.Throws<OperationCanceledException>(() =>
                observed.TryReadCompanion("sample", TextureExtensions, TextureDirectories));
            Assert.Equal(duringRead.Token, error.CancellationToken);
            Assert.Throws<InvalidOperationException>(() => Finish(observed));
        }
        Assert.False(source.Disposed);
    }

    /// <summary>Oversized field lists and accumulated UTF-8 request metadata fail before any companion read.</summary>
    [Fact]
    public void SearchMetadataBudgets_RejectBeforeDiscoveryAndPoisonFinalization()
    {
        string[][] invalidQueries =
        [
            Enumerable.Repeat(".tex", 257).ToArray(),
            [new string('x', 65_537)],
            Enumerable.Repeat(new string('x', 300), 220).ToArray()
        ];
        using var source = new DffThumbnailCompanionFixture();
        foreach (var query in invalidQueries)
        {
            using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
            observed.ReadBytes();
            var before = source.Reads.Count;
            Assert.Throws<NotSupportedException>(() => observed.TryReadCompanion("sample", query, TextureDirectories));
            Assert.Equal(before, source.Reads.Count);
            Assert.Throws<InvalidOperationException>(() => Finish(observed));
        }
    }

    /// <summary>Explicit files and cross-build searches cannot silently bypass the observed source; existence probes remain unsupported.</summary>
    [Fact]
    public void UnobservedRoutes_RejectBeforeLookupAndCannotFinalize()
    {
        using var source = new DffThumbnailCompanionFixture();
        foreach (var explicitPath in new string?[] { "missing-explicit.tex", null })
        {
            using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
            observed.ReadBytes();
            Assert.Throws<NotSupportedException>(() => MeshCompanionResolver.ReadTextureCompanion(observed,
                "sample", TextureExtensions, TextureDirectories, explicitPath, searchBuildTree: explicitPath is null));
            Assert.Throws<InvalidOperationException>(() => Finish(observed));
        }
        using var existence = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        existence.ReadBytes();
        Assert.Throws<NotSupportedException>(() => existence.CompanionExists("sample.tex"));
        Assert.Throws<InvalidOperationException>(() => Finish(existence));
        Assert.All(source.Reads, static read => Assert.Equal("primary", read));
        Assert.Null(existence.FileSystemPath);
        Assert.Null(existence.TryResolveCompanionPath("sample.tex"));
    }

    /// <summary>Loose discovery retains direct-file, TEX and Textures precedence through the original source rather than reimplementing search.</summary>
    [Fact]
    public async Task LooseCompanions_PreserveOriginalDirectoryPrecedence()
    {
        using var directory = new VideoConversionTestDirectory();
        var modelDirectory = Path.Combine(directory.Path, "models");
        var texDirectory = Path.Combine(directory.Path, "TEX");
        var texturesDirectory = Path.Combine(directory.Path, "Textures");
        string[] directories = [modelDirectory, texDirectory, texturesDirectory];
        try
        {
            foreach (var path in directories)
            {
                Directory.CreateDirectory(path);
            }
            var sourcePath = Path.Combine(modelDirectory, "sample.dff");
            await File.WriteAllBytesAsync(sourcePath, DffThumbnailCompanionFixture.BuildDff(), TestContext.Current.CancellationToken);
            for (var index = 0; index < directories.Length; index++)
            {
                await File.WriteAllBytesAsync(Path.Combine(directories[index], "sample.tex"),
                    DffThumbnailCompanionFixture.BuildTxd((byte)(index + 1)), TestContext.Current.CancellationToken);
            }
            var source = new FileSystemAssetSource(sourcePath);
            var identities = new HashSet<ThumbnailCacheKey>();
            for (var index = 0; index < directories.Length; index++)
            {
                var expected = DffThumbnailCompanionFixture.BuildTxd((byte)(index + 1));
                Assert.Equal(expected, Resolve(source));
                using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
                observed.ReadBytes();
                Assert.Equal(expected, Resolve(observed));
                Assert.True(identities.Add(Finish(observed)));
                File.Delete(Path.Combine(directories[index], "sample.tex"));
            }
        }
        finally
        {
            foreach (var path in directories)
            {
                if (Directory.Exists(path))
                {
                    TestDirectoryCleanup.Delete(path, directory.Path, Path.GetFileName(path));
                }
            }
        }
    }

    /// <summary>Observed archives retain directory-local ownership and duplicate ambiguity without disposing the original archive.</summary>
    [Fact]
    public void ArchiveCompanions_PreserveLocalPrecedenceAndAmbiguity()
    {
        byte[] primary = [9];
        byte[] local = [2];
        using var archive = DffThumbnailCompanionFixture.CreateArchive(
            ("sample.tex", "remote", [1]), ("sample.dff", "models", primary), ("sample.tex", "models", local));
        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(archive));
        var source = new ArchiveAssetSource(backend, archive.Entries[1]);
        Assert.Equal(local, Resolve(source));
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            observed.ReadBytes();
            Assert.Equal(local, Resolve(observed));
            Assert.NotNull(Finish(observed));
        }
        Assert.Equal(primary, source.ReadBytes());
        using var duplicate = DffThumbnailCompanionFixture.CreateArchive(
            ("sample.tex", "models", [1]), ("sample.dff", "models", primary), ("sample.tex", "models", local));
        var duplicateBackend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(duplicate));
        var ambiguous = new ArchiveAssetSource(duplicateBackend, duplicate.Entries[1]);
        Assert.Null(Resolve(ambiguous));
        using var ambiguousObserver = new MeshThumbnailIdentitySource(ambiguous, TestContext.Current.CancellationToken);
        ambiguousObserver.ReadBytes();
        Assert.Null(Resolve(ambiguousObserver));
        Assert.NotNull(Finish(ambiguousObserver));
    }

    /// <summary>Anonymous PAK entries use the same closest preceding texture, excluding later or other-directory occurrences.</summary>
    [Fact]
    public void ArchiveFallback_RetainsOriginalSourceTypeAndExactSelectedBytes()
    {
        byte[] selected = [2, 3];
        using var archive = DffThumbnailCompanionFixture.CreateArchive(
            ("00000010.tex", "models", [1]), ("00000020.tex", "models", selected),
            ("00000030.tex", "other", [4]), ("00000040.dff", "models", [9]),
            ("00000050.tex", "models", [5]));
        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(archive));
        var source = new ArchiveAssetSource(backend, archive.Entries[3]);
        Assert.Equal(selected, Resolve(source, "00000040"));
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            observed.ReadBytes();
            Assert.Equal(selected, Resolve(observed, "00000040"));
            Assert.NotNull(Finish(observed));
        }
        Assert.Equal(selected, archive.ReadEntry(archive.Entries[1]));
    }

    /// <summary>Runs the real model parser without substituting a normalized document or texture-provider callback.</summary>
    /// <param name="source">Observed primary/companion source.</param>
    /// <returns>The original normalized DFF document.</returns>
    private static ModelDocument Parse(AssetSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source, FileName = source.EntryName, OutputStem = "sample", SourceKind = ModelSourceKind.RenderWareDff,
        CancellationToken = TestContext.Current.CancellationToken
    });

    /// <summary>Calls the production resolver with the existing RenderWare search order.</summary>
    /// <param name="source">Original or observed source.</param>
    /// <param name="stem">Original lookup stem.</param>
    /// <returns>The selected dictionary bytes or null.</returns>
    private static byte[]? Resolve(AssetSource source, string stem = "sample") =>
        MeshCompanionResolver.ReadTextureCompanion(source, stem, TextureExtensions, TextureDirectories);

    /// <summary>Finishes an observed preparation without making any additional source reads.</summary>
    /// <param name="source">The completed same-read observer.</param>
    /// <returns>A persistence identity for one fixed source occurrence and rendering recipe.</returns>
    private static ThumbnailCacheKey Finish(MeshThumbnailIdentitySource source) =>
        Assert.IsType<ThumbnailCacheKey>(source.Complete(Reference, "fixture-dff-declaration-v2", 96));

    /// <summary>Reads one primary and one ordered search to compare independent persistence identities.</summary>
    /// <param name="source">Borrowed mutable fixture.</param>
    /// <returns>The key for the default RenderWare query.</returns>
    private static ThumbnailCacheKey SearchKey(DffThumbnailCompanionFixture source) =>
        SearchKey(source, TextureExtensions, TextureDirectories);

    /// <summary>Reads one primary and one explicitly ordered query without retaining its source or payload.</summary>
    /// <param name="source">Borrowed mutable fixture.</param>
    /// <param name="extensions">Ordered suffixes.</param>
    /// <param name="directories">Ordered directories, preserving null versus empty.</param>
    /// <returns>The complete same-read key.</returns>
    private static ThumbnailCacheKey SearchKey(DffThumbnailCompanionFixture source, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? directories)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        observed.TryReadCompanion("sample", extensions, directories);
        return Finish(observed);
    }
}
