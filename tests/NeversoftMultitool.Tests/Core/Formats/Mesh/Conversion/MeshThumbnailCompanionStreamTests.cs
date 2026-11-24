using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using ObservedInput = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.ObservedInput;
using StreamingParent = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.StreamingParent;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises full-companion thumbnail identity through actual physical/archive resolution and existing DDX capture ownership.</summary>
public sealed class MeshThumbnailCompanionStreamTests
{
    private static readonly AssetReference Reference = new("same-source", "models/sample.ddm", "ancestor:0/leaf:1");
    private const string Recipe = "ordinary-ddm-companion-parity";

    /// <summary>Full file/archive capture matches the array transcript and invalidates unchanged visible pixels when unused/gap/tail bytes change.</summary>
    /// <param name="archive">Uses the real archive resolver and an OpenRead-only parent instead of physical files.</param>
    /// <param name="changed">The independently encoded nonmaterial byte to mutate.</param>
    /// <returns>Completion after small synthetic file IO and both preparations have retired.</returns>
    [Theory]
    [InlineData(false, "unused")]
    [InlineData(false, "gap")]
    [InlineData(false, "tail")]
    [InlineData(true, "unused")]
    [InlineData(true, "gap")]
    [InlineData(true, "tail")]
    public async Task CompleteCompanionMatchesArrayIdentityIncludingOpaqueBytes(bool archive, string changed)
    {
        using var directory = new VideoConversionTestDirectory();
        var primaryPath = Path.Combine(directory.Path, "sample.ddm");
        var companionPath = Path.Combine(directory.Path, "sample.ddx");
        await File.WriteAllBytesAsync(primaryPath, DdxOrdinaryCompanionFixture.CreateDdm(), TestContext.Current.CancellationToken);
        var (original, unused, gap, tail) = DictionaryWithOpaqueBytes();
        var replacement = (byte[])original.Clone();
        var offset = changed switch { "unused" => unused, "gap" => gap, _ => tail };
        replacement[offset] ^= 1;
        ThumbnailCacheKey? first = null;
        foreach (var bytes in new[] { original, replacement })
        {
            ThumbnailCacheKey key;
            if (archive)
            {
                var model = new ArchiveEntry { Name = "sample.ddm", Directory = "models", Size = 1 };
                var remote = new ArchiveEntry { Name = "sample.ddx", Directory = "other", Size = 1 };
                var selected = new ArchiveEntry { Name = "sample.ddx", Directory = "models", Size = bytes.Length };
                using var input = new ObservedInput(bytes);
                using var parent = new StreamingParent([remote, model, selected], entry =>
                {
                    Assert.Same(selected, entry);
                    return input;
                });
                var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(parent));
                var originalSource = new ArchiveAssetSource(backend, model);
                var source = new MeshThumbnailCompanionFixtureSource(originalSource.TryOpenCompanion);
                key = PrepareKey(source);
                Assert.Equal(1, parent.OpenCalls);
                Assert.Equal(1, source.OpenCalls);
                Assert.Equal(bytes.Length, input.BytesRead);
                Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
                Assert.Equal(1, input.ReleaseAttempts);
                Assert.False(input.CanRead);
                Assert.False(parent.WasDisposed);
            }
            else
            {
                await File.WriteAllBytesAsync(companionPath, bytes, TestContext.Current.CancellationToken);
                key = PrepareKey(new FileSystemAssetSource(primaryPath));
                using var exclusive = File.Open(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.Equal(bytes.Length, exclusive.Length);
            }
            Assert.Equal(ArrayKey(bytes, includeParserCompanions: true), key);
            if (first is null)
            {
                first = key;
            }
            else
            {
                Assert.NotEqual(first, key);
            }
        }
    }

    /// <summary>A real archive resolver rejects both caller and thumbnail ceilings before any backend cursor or whole-entry decoder starts.</summary>
    /// <param name="thumbnailCeiling">Uses the actual individual thumbnail ceiling instead of a small caller-supplied ceiling.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedArchiveCompanionIsRejectedBeforeBackendDecode(bool thumbnailCeiling)
    {
        var model = new ArchiveEntry { Name = "sample.ddm", Directory = "models", Size = 1 };
        var companion = new ArchiveEntry
        {
            Name = "sample.ddx", Directory = "models",
            Size = thumbnailCeiling ? MeshThumbnailIdentitySource.MaximumPayloadBytes + 1L : 8
        };
        using var parent = new StreamingParent([model, companion], _ =>
            throw new InvalidOperationException("Known oversized input reached backend decoding."));
        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(parent));
        var original = new ArchiveAssetSource(backend, model);
        var source = new MeshThumbnailCompanionFixtureSource(original.TryOpenCompanion);
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        var requested = thumbnailCeiling ? long.MaxValue : 7;

        Assert.Throws<NotSupportedException>(() => observed.TryOpenCompanion("sample.ddx", requested,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, parent.OpenCalls);
        Assert.Equal(1, source.OpenCalls);
        Assert.Equal(thumbnailCeiling ? MeshThumbnailIdentitySource.MaximumPayloadBytes : requested,
            source.LastMaximumBytes);
        Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Physical extent rejection retires the actual opened handle without publishing an identity or leaving an exclusive-open conflict.</summary>
    /// <returns>Completion after tiny synthetic inputs have been written.</returns>
    [Fact]
    public async Task PhysicalExtentRejectionClosesTheOriginalHandle()
    {
        using var directory = new VideoConversionTestDirectory();
        var primary = Path.Combine(directory.Path, "sample.ddm");
        var companion = Path.Combine(directory.Path, "sample.ddx");
        await File.WriteAllBytesAsync(primary, DdxOrdinaryCompanionFixture.CreateDdm(), TestContext.Current.CancellationToken);
        var bytes = DdxOrdinaryCompanionFixture.CreateDictionary();
        await File.WriteAllBytesAsync(companion, bytes, TestContext.Current.CancellationToken);
        using var observed = new MeshThumbnailIdentitySource(new FileSystemAssetSource(primary), TestContext.Current.CancellationToken);
        observed.ReadBytes();

        var failure = Assert.Throws<NotSupportedException>(() => observed.TryOpenCompanion("sample.ddx", bytes.Length - 1,
            TestContext.Current.CancellationToken));

        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
        using var exclusive = File.Open(companion, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    /// <summary>Cancellation before opening or inside a fragmented original read prevents material/identity publication and retains the original token.</summary>
    /// <param name="duringRead">Cancels synchronously at a genuine capture read instead of before admission.</param>
    /// <returns>Completion after precancellation is requested when applicable.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationNeverPublishesPartialCompanionIdentity(bool duringRead)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = DdxOrdinaryCompanionFixture.CreateDictionary();
        using var input = new ObservedInput(bytes)
        {
            // The read fixture requires synchronous cancellation at this exact original-source boundary.
            AfterRead = duringRead ? cancellation.Cancel : null
        };
        var source = new MeshThumbnailCompanionFixtureSource((_, _, _) => input);
        using var observed = new MeshThumbnailIdentitySource(source, cancellation.Token);
        observed.ReadBytes();
        if (!duringRead)
        {
            await cancellation.CancelAsync();
        }
        var published = false;

        var failure = Assert.Throws<OperationCanceledException>(() => MeshCompanionResolver.WithDdxCompanion(observed,
            "sample", _ => { published = true; return 0; }, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(published);
        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Equal(duringRead ? 1 : 0, source.OpenCalls);
        Assert.Equal(duringRead ? 1 : 0, input.ReleaseAttempts);
        if (duringRead)
        {
            Assert.InRange(input.BytesRead, 1, bytes.Length - 1);
            Assert.False(input.CanRead);
            Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
        }
        else
        {
            Assert.Throws<OperationCanceledException>(() => observed.Complete(Reference, Recipe, 96));
        }
    }

    /// <summary>Failed original close stays behind the existing owner; explicit retries after hash disposal precede actual parent/source retirement.</summary>
    /// <returns>Completion after the configured failed close and successful ordered retry.</returns>
    [Fact]
    public async Task FailedCloseRetainsExactCursorAndCannotPublishAfterObserverDisposal()
    {
        var bytes = DdxOrdinaryCompanionFixture.CreateDictionary();
        using var input = new ObservedInput(bytes) { CloseFailures = 2 };
        var model = new ArchiveEntry { Name = "sample.ddm", Directory = "models", Size = 1 };
        var companion = new ArchiveEntry { Name = "sample.ddx", Directory = "models", Size = bytes.Length };
        using var parent = new StreamingParent([model, companion], entry =>
        {
            Assert.Same(companion, entry);
            return input;
        });
        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(parent));
        var source = new MeshThumbnailCompanionFixtureSource(new ArchiveAssetSource(backend, model).TryOpenCompanion);
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        var published = false;
        var failure = Assert.Throws<IOException>(() => MeshCompanionResolver.WithDdxCompanion(observed, "sample",
            _ => { published = true; return 0; }, cancellationToken: TestContext.Current.CancellationToken));
        var pending = Assert.IsAssignableFrom<IAsyncDisposable>(DdxCompanionTextureCache.GetRetirement(failure));
        var ordered = new MediaInputOwner(pending, new ExploreArchiveOwner(parent));
        try
        {
            Assert.Same(input.CloseFailure, failure);
            Assert.False(published);
            Assert.Equal(bytes.Length, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.True(input.CanRead);
            Assert.False(parent.WasDisposed);
            Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
            observed.Dispose();

            var retryFailure = await Assert.ThrowsAsync<IOException>(() => RetireAsync(ordered));
            Assert.Same(input.CloseFailure, retryFailure);
            Assert.Equal(2, input.ReleaseAttempts);
            Assert.False(parent.WasDisposed);
            await RetireAsync(ordered);

            Assert.Equal(3, input.ReleaseAttempts);
            Assert.False(input.CanRead);
            Assert.True(parent.WasDisposed);
            Assert.Equal(1, parent.OpenCalls);
        }
        finally
        {
            input.CloseFailures = 0;
            await RetireAsync(ordered);
        }
    }

    /// <summary>Identity requires complete consumption and successful close; simply owning or partially reading a stream is insufficient.</summary>
    /// <param name="complete">Whether capture consumes all original bytes before close.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActiveOrIncompleteCursorCannotPublishIdentity(bool complete)
    {
        byte[] bytes = [3, 17, 29];
        using var input = new ObservedInput(bytes);
        var source = new MeshThumbnailCompanionFixtureSource((_, _, _) => input);
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        using var cursor = observed.TryOpenCompanion("sample.ddx", bytes.Length, TestContext.Current.CancellationToken);
        Assert.NotNull(cursor);
        Assert.Equal(bytes[0], cursor.ReadByte());
        Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
        if (complete)
        {
            cursor.CopyTo(Stream.Null);
        }
        cursor.Dispose();
        if (complete)
        {
            Assert.Equal(ArrayKey(bytes, includeParserCompanions: false), observed.Complete(Reference, Recipe, 96));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => observed.Complete(Reference, Recipe, 96));
        }
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>Runs actual ordinary-DDM preparation and checks the independently encoded original pixel after every input retired.</summary>
    /// <param name="source">Original physical or archive-resolved companion source.</param><returns>The complete observed key.</returns>
    private static ThumbnailCacheKey PrepareKey(AssetSource source)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = observed, FileName = source.EntryName, OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            IncludeCollisionOverlay = false, CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.Equal(1, document.TriangleCount);
        var texture = Assert.Single(document.Textures);
        using var image = Image.Load<Rgba32>(Assert.IsType<byte[]>(texture.PngBytes));
        Assert.Equal(new Rgba32(64, 128, 192, 255), image[0, 0]);
        return Assert.IsType<ThumbnailCacheKey>(observed.Complete(Reference, Recipe, 96));
    }

    /// <summary>Uses the existing array companion API as the independent read-shape oracle for the same complete transcript.</summary>
    /// <param name="bytes">Complete original companion bytes.</param>
    /// <param name="includeParserCompanions">Includes the parser's ordinary absent-LIT and absent-PSX requests.</param>
    /// <returns>The original array-route key for the same primary, request order, reference and recipe.</returns>
    private static ThumbnailCacheKey ArrayKey(byte[] bytes, bool includeParserCompanions)
    {
        using var source = new DdxOrdinaryCompanionFixture { DictionaryBytes = bytes };
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        observed.TryReadCompanion("sample.ddx");
        if (includeParserCompanions)
        {
            observed.TryReadCompanion("sample.lit");
            // The parser asks for the optional PSX texture-state companion after lighting (c451c0aa).
            observed.TryReadCompanion("sample.psx");
        }
        return Assert.IsType<ThumbnailCacheKey>(observed.Complete(Reference, Recipe, 96));
    }

    /// <summary>Inserts independently marked opaque bytes around original DDX payloads without changing relative entry offsets or visible materials.</summary>
    /// <returns>The encoded dictionary and independent byte indices for unused payload, pre-payload gap and trailing data.</returns>
    private static (byte[] Bytes, int Unused, int Gap, int Tail) DictionaryWithOpaqueBytes()
    {
        var original = DdxOrdinaryCompanionFixture.CreateDictionary();
        var dataStart = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(8)));
        const int gapLength = 17;
        const int tailLength = 19;
        var result = new byte[original.Length + gapLength + tailLength];
        original.AsSpan(0, dataStart).CopyTo(result);
        result.AsSpan(dataStart, gapLength).Fill(0xA5);
        original.AsSpan(dataStart).CopyTo(result.AsSpan(dataStart + gapLength));
        result.AsSpan(original.Length + gapLength, tailLength).Fill(0x5A);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), checked((uint)(dataStart + gapLength)));
        return (result, original.Length + gapLength - 1, dataStart + 5, result.Length - 1);
    }

    /// <summary>Awaits exactly one fresh explicit retry from the existing ordered owner.</summary>
    /// <param name="owner">The same owner retained across cleanup failures.</param><returns>The current attempt's completion.</returns>
    private static async Task RetireAsync(MediaInputOwner owner) => await owner.DisposeAsync();
}
