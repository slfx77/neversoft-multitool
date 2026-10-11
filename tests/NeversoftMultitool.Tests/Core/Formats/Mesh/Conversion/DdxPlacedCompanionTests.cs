using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks scoped placed-DDM lazy lookup against original read ordering, source ownership and actual preparation.</summary>
public sealed class DdxPlacedCompanionTests
{
    /// <summary>Catalog access stays payload-free; only requested first-wins arrays survive source replacement.</summary>
    [Fact]
    public void LookupMaterializesOnlyRequestedOriginalEntries()
    {
        byte[] first = [11, 12, 13];
        var bytes = DdxRetainedFixture.Build(("textures/[Shared].DDS", first),
            ("other/[shared].dds", new byte[] { 91 }), ("unused.dds", new byte[2 * 1024 * 1024]), ("zero.dds", []));
        var input = new DdxPlacedCompanionTestStream(bytes);
        using var cache = DdxCompanionTextureCache.Create(input, preserveCatalogReadOrder: true,
            TestContext.Current.CancellationToken);

        Assert.True(input.WasDisposed);
        Assert.InRange(input.MaximumRequestedRead, 1, 64 * 1024);
        Assert.Equal(3, cache.Count);
        Assert.Equal(["[Shared]", "unused", "zero"], cache.Keys);
        Assert.True(cache.ContainsKey("[SHARED]"));
        Assert.Equal(0, cache.MaterializedCount);
        Array.Clear(bytes);
        Assert.Equal(first, cache["[shared]"]);
        Assert.Same(cache["[shared]"], cache["[SHARED]"]);
        Assert.Empty(cache["ZERO"]);
        Assert.False(cache.TryGetValue("missing", out var missing));
        Assert.Null(missing);
        Assert.Equal(2, cache.MaterializedCount);
    }

    /// <summary>Loose capture uses original table order and never reads a historically ignored opaque tail.</summary>
    [Fact]
    public void LooseCaptureReadsTocOrderAndIgnoresOpaqueTail()
    {
        var original = DdxRetainedFixture.Build(("first.dds", new byte[] { 1, 2 }), ("second.dds", new byte[] { 3, 4 }));
        BinaryPrimitives.WriteUInt32LittleEndian(original.AsSpan(16, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(original.AsSpan(280, 4), 0);
        var bytes = new byte[original.Length + 8];
        original.CopyTo(bytes, 0);
        var input = new DdxPlacedCompanionTestStream(bytes)
        {
            FailureOffset = original.Length, ReadFailure = new IOException("Unread tail must remain unread.")
        };
        using var cache = DdxCompanionTextureCache.Create(input, preserveCatalogReadOrder: true,
            TestContext.Current.CancellationToken);

        const int dataStart = 544;
        Assert.Equal([(dataStart + 2L, 2), ((long)dataStart, 2)], input.ReadRanges.Where(range => range.Offset >= dataStart));
        Assert.Equal(original.Length, input.BytesRead);
        Assert.Equal(new byte[] { 3, 4 }, cache["first"]);
        Assert.Equal(new byte[] { 1, 2 }, cache["second"]);
    }

    /// <summary>Every original range is admitted before any payload, including discarded duplicate slots.</summary>
    [Fact]
    public void MalformedUnusedDuplicateFailsBeforePayloadReads()
    {
        var bytes = DdxRetainedFixture.Build(("one.dds", new byte[] { 1 }), ("ONE.dds", new byte[] { 2 }));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(284, 4), uint.MaxValue);
        var input = new DdxPlacedCompanionTestStream(bytes)
        {
            FailureOffset = 544, ReadFailure = new IOException("Payload must not be reached before catalog rejection.")
        };

        Assert.Throws<InvalidDataException>(() => DdxCompanionTextureCache.Create(input,
            preserveCatalogReadOrder: true, TestContext.Current.CancellationToken));

        Assert.True(input.WasDisposed);
        Assert.DoesNotContain(input.ReadRanges, range => range.Offset >= 544);
    }

    /// <summary>Ignored duplicate payloads are still read; original close failure takes precedence without losing the read failure.</summary>
    [Fact]
    public void DuplicateReadFailureIsNotHiddenByLazyLookupOrCleanup()
    {
        var bytes = DdxRetainedFixture.Build(("one.dds", new byte[] { 1 }), ("ONE.dds", new byte[] { 2 }));
        var readFailure = new IOException("Original discarded duplicate read failure.");
        var closeFailure = new IOException("Independent source close failure.");
        var input = new DdxPlacedCompanionTestStream(bytes)
        {
            FailureOffset = 545, ReadFailure = readFailure, DisposeFailure = closeFailure
        };

        var error = Assert.Throws<IOException>(() => DdxCompanionTextureCache.Create(input,
            preserveCatalogReadOrder: true, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, error);
        Assert.Same(readFailure, error.Data["DdxCompanionTextureCache.InputPreparationFailure"]);
        Assert.Contains(input, Assert.IsType<List<IDisposable>>(error.Data["DdxCompanionTextureCache.InputRetirement"]));
        Assert.True(input.WasDisposed);
        Assert.Equal(545, input.BytesRead);
    }

    /// <summary>Archive-style readiness still drains the entire input before malformed catalog parsing.</summary>
    [Fact]
    public void ArchiveCapturePreservesFullReadFailureBeforeCatalogFailure()
    {
        var bytes = DdxRetainedFixture.Build(("unused.dds", new byte[512]));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20, 4), uint.MaxValue);
        var expected = new IOException("Original whole-entry source failure.");
        var input = new DdxPlacedCompanionTestStream(bytes) { FailureOffset = 300, ReadFailure = expected };

        var error = Assert.Throws<IOException>(() => DdxCompanionTextureCache.Create(input,
            preserveCatalogReadOrder: false, TestContext.Current.CancellationToken));

        Assert.Same(expected, error);
        Assert.True(input.WasDisposed);
        Assert.Equal(300, input.BytesRead);
    }

    /// <summary>Cancellation inside an actual TOC read stops catalog preparation before payloads and retires the owned input.</summary>
    [Fact]
    public void CancellationDuringCatalogReadStopsBeforePayloads()
    {
        using var cancellation = new CancellationTokenSource();
        var bytes = DdxRetainedFixture.Build(("one.dds", new byte[] { 1 }), ("unused.dds", new byte[] { 2 }));
        DdxPlacedCompanionTestStream input = null!;
        input = new DdxPlacedCompanionTestStream(bytes)
        {
            AfterRead = () =>
            {
                if (input.BytesRead >= 20)
                {
                    cancellation.Cancel();
                }
            }
        };

        var error = Assert.Throws<OperationCanceledException>(() => DdxCompanionTextureCache.Create(input,
            preserveCatalogReadOrder: true, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(input.WasDisposed);
        Assert.Equal(20, input.BytesRead);
        Assert.DoesNotContain(input.ReadRanges, range => range.Offset >= 544);
    }

    /// <summary>Cancellation after an actual source read prevents dictionary publication and closes the owned cursor.</summary>
    [Fact]
    public void CancellationDuringCapturePreservesTokenAndRetiresInput()
    {
        using var cancellation = new CancellationTokenSource();
        var input = new DdxPlacedCompanionTestStream(DdxRetainedFixture.Build(("one.dds", new byte[100_000])))
        {
            AfterRead = cancellation.Cancel
        };

        var error = Assert.Throws<OperationCanceledException>(() => DdxCompanionTextureCache.Create(input,
            preserveCatalogReadOrder: false, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(input.WasDisposed);
        Assert.InRange(input.BytesRead, 1, 64 * 1024);
    }

    /// <summary>A callback exception is unchanged and no dictionary read remains admitted outside preparation.</summary>
    [Fact]
    public void CallbackFailureRetiresItsScopedSnapshot()
    {
        var cache = DdxCompanionTextureCache.Create(new MemoryStream(DdxRetainedFixture.Build(("one.dds", new byte[] { 1 }))),
            preserveCatalogReadOrder: false, TestContext.Current.CancellationToken);
        var expected = new InvalidDataException("Actual preparation failed.");

        Assert.Same(expected, Assert.Throws<InvalidDataException>(() => cache.Execute<int>(_ => throw expected)));
        Assert.Throws<ObjectDisposedException>(() => cache.ContainsKey("one"));
        cache.Dispose();
    }

    /// <summary>A post-preparation cancel retains the exact result diagnostically but closes further reads.</summary>
    [Fact]
    public void PostPreparationCancellationDoesNotPublishOrLeakOwner()
    {
        using var cancellation = new CancellationTokenSource();
        var cache = DdxCompanionTextureCache.Create(new MemoryStream(DdxRetainedFixture.Build(("one.dds", new byte[] { 1 }))),
            preserveCatalogReadOrder: false, cancellation.Token);
        var result = new object();

        var error = Assert.Throws<OperationCanceledException>(() => cache.Execute(_ => { cancellation.Cancel(); return result; }));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Same(result, error.Data["DdxCompanionTextureCache.OperationResult"]);
        Assert.Throws<ObjectDisposedException>(() => cache.ContainsKey("one"));
    }

    /// <summary>The original single-DDX lookup remains absent rather than falling through to a new alternate stem.</summary>
    [Fact]
    public void MissingCompanionPassesNullThroughExistingLookup()
    {
        var source = new DdxCompanionLookupProbe();

        Assert.True(MeshCompanionResolver.WithDdxCompanion(source, "sample", static textures => textures is null,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(["sample.ddx"], source.PathRequests);
        Assert.Equal(["sample.ddx"], source.ByteRequests);
    }

    /// <summary>An explicit file wins and its original handle closes before any material callback borrows the private snapshot.</summary>
    [Fact]
    public async Task ExplicitFileKeepsPrecedenceAndReleasesOriginalBeforePreparation()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"nmt-ddx-placed-{Guid.NewGuid():N}.ddx");
        try
        {
            await File.WriteAllBytesAsync(path, DdxRetainedFixture.Build(("selected.dds", new byte[] { 31, 32 })), token);
            var source = new DdxCompanionLookupProbe { ResolvedPath = "must-not-open.ddx", RejectByteReads = true };
            IReadOnlyDictionary<string, byte[]>? borrowed = null;

            var result = MeshCompanionResolver.WithDdxCompanion(source, "sample", textures =>
            {
                borrowed = textures;
                using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                released.SetLength(0);
                return textures!["selected"];
            }, path, token);

            Assert.Equal(new byte[] { 31, 32 }, result);
            Assert.Empty(source.PathRequests);
            Assert.Empty(source.ByteRequests);
            Assert.Throws<ObjectDisposedException>(() => borrowed!.ContainsKey("selected"));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Byte-only thumbnail observation still covers exact original DDX bytes, not packed snapshot bytes.</summary>
    [Fact]
    public void IdentityObservedCompanionKeepsSameReadFingerprint()
    {
        var bytes = DdxRetainedFixture.Build(("first.dds", new byte[] { 41 }));
        var source = new DdxCompanionLookupProbe { CompanionBytes = bytes, ResolvedPath = "must-not-open.ddx" };
        var first = ObserveKey(source);
        var changed = (byte[])bytes.Clone();
        changed[0] ^= 1; // Existing reserved field is ignored by parsing but remains part of original identity.
        source.CompanionBytes = changed;

        Assert.NotEqual(first, ObserveKey(source));
        Assert.Empty(source.PathRequests);
        Assert.Equal(["sample.ddx", "sample.ddx"], source.ByteRequests);
    }

    /// <summary>The actual placed parser requests its first-wins DDS and keeps placement, texture content and single-bank policy.</summary>
    [Fact]
    public void PlacedParserEmbedsRequestedTextureAndKeepsPlacement()
    {
        var source = new DdmObservedParserFixtureSource();
        var primary = source.ReadBytes();
        primary.AsSpan(220, 64).Clear();
        Encoding.ASCII.GetBytes("used").CopyTo(primary, 220);
        source.Reads.Clear();
        source.Companions.Add("sample.ddx", DdxRetainedFixture.Build(("used.dds", CreateDds()),
            ("USED.dds", new byte[] { 99 }), ("unused.dds", new byte[] { 0, 1, 2 })));
        source.Companions.Add("sample_o.ddx", new byte[15]);

        var document = ParsePlaced(source);

        Assert.Equal(ModelSourceKind.DdmPlacedLevel, document.SourceKind);
        Assert.Equal(new Vector3(-2, 0, -160), Assert.Single(document.Nodes).Transform.Translation);
        var texture = Assert.Single(document.Textures);
        using var image = Image.Load<Rgba32>(Assert.IsType<byte[]>(texture.PngBytes));
        Assert.Equal(new Rgba32(64, 128, 192, 255), image[0, 0]);
        Assert.DoesNotContain("sample_o.ddx", source.Reads);
        Assert.Equal(["primary", "sample.psx", "sample_o.ddm", "sample.ddx"], source.Reads.Take(4));
    }

    /// <summary>Malformed unused entries still fail placed preparation before optional trigger lookup starts.</summary>
    [Fact]
    public void PlacedParserRejectsUnusedRangeBeforeTriggerReads()
    {
        var source = new DdmObservedParserFixtureSource();
        var bytes = DdxRetainedFixture.Build(("unused.dds", new byte[] { 1 }));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20, 4), uint.MaxValue);
        source.Companions.Add("sample.ddx", bytes);

        Assert.Throws<InvalidDataException>(() => ParsePlaced(source));

        Assert.Equal(["primary", "sample.psx", "sample_o.ddm", "sample.ddx"], source.Reads);
    }

    /// <summary>Ordinary DDM still exposes its original eager, independently owned public native-source dictionary.</summary>
    [Fact]
    public void OrdinaryDdmKeepsEagerNativeMetadata()
    {
        var source = new DdmObservedParserFixtureSource();
        var bytes = DdxRetainedFixture.Build(("first.dds", new byte[] { 5 }), ("unused.dds", new byte[] { 6 }));
        source.Companions.Add("sample.ddx", bytes);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = "sample.ddm", OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            CancellationToken = TestContext.Current.CancellationToken, IncludeCollisionOverlay = false
        });

        var native = Assert.IsType<DdmNativeSource>(document.NativeSource);
        var eager = Assert.IsType<Dictionary<string, byte[]>>(native.DdxTextures);
        Array.Clear(bytes);
        Assert.Equal(new byte[] { 5 }, eager["first"]);
        Assert.Equal(new byte[] { 6 }, eager["unused"]);
    }

    /// <summary>Archive streaming preserves exact local occurrence selection and never takes ownership of the backend.</summary>
    [Fact]
    public void ArchiveCompanionUsesSameDirectoryAndRetainsBorrowedBackend()
    {
        var (path, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("remote/sample.ddx", DdxRetainedFixture.Build(("wrong.dds", new byte[] { 9 }))),
            ("local/sample.ddm", new byte[] { 7 }),
            ("local/sample.ddx", DdxRetainedFixture.Build(("right.dds", new byte[] { 8 }))));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
            var entry = Assert.IsType<NeversoftMultitool.Core.Formats.Archives.ArchiveEntry>(backend.FindByPath("local/sample.ddm"));
            var source = new ArchiveAssetSource(backend, entry);

            var payload = MeshCompanionResolver.WithDdxCompanion(source, "sample", textures => textures!["right"],
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(new byte[] { 8 }, payload);
            Assert.Equal(new byte[] { 7 }, source.ReadBytes());
        }
        finally
        {
            backend?.FileSystem.Dispose();
            TestDirectoryCleanup.Delete(directory, Path.GetTempPath(), "NsMultitool_Test_ArchiveSource_");
        }
    }

    /// <summary>Builds the existing same-read observer key using the new scoped callback without bypassing the observer.</summary>
    /// <param name="source">The original companion bytes and concealed physical descriptor.</param>
    /// <returns>The actual completed thumbnail identity.</returns>
    private static Slfx77.Multitool.Core.Caching.ThumbnailCacheKey ObserveKey(DdxCompanionLookupProbe source)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        Assert.Equal(1, MeshCompanionResolver.WithDdxCompanion(observed, "sample", textures => textures!.Count,
            cancellationToken: TestContext.Current.CancellationToken));
        return Assert.IsType<Slfx77.Multitool.Core.Caching.ThumbnailCacheKey>(observed.Complete(
            new AssetReference("source", "sample.ddm", "occurrence"), "recipe", 96));
    }

    /// <summary>Invokes the real placed parser while excluding unrelated collision companion discovery.</summary>
    /// <param name="source">The original synthetic DDM/PSX/DDX content supplied through existing source APIs.</param>
    /// <returns>The production material/geometry document.</returns>
    private static ModelDocument ParsePlaced(DdmObservedParserFixtureSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source, FileName = "sample.ddm", OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
        HasPlacedPsxCompanion = true, IncludeCollisionOverlay = false, CancellationToken = TestContext.Current.CancellationToken
    });

    /// <summary>Authors an independent standard 1x1 BGRA DDS surface consumed by the unchanged Pfim material decoder.</summary>
    /// <returns>The 128-byte DDS header followed by one opaque color pixel.</returns>
    private static byte[] CreateDds()
    {
        var bytes = new byte[132];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 0x20534444);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x100F);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 0x41);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(88), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(92), 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(104), 0xFF000000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(108), 0x1000);
        bytes[128] = 192; bytes[129] = 128; bytes[130] = 64; bytes[131] = 255;
        return bytes;
    }
}
