using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;
using ModelRoot = SharpGLTF.Schema2.ModelRoot;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Verifies ordinary DDM preparation retains complete catalog names and independent output without retaining a DDX owner.</summary>
public sealed class DdxOrdinaryCompanionTests
{
    private static readonly string[] ExpectedNames = ["Used", "unused"];
    // Ordinary DDM preparation also asks for its optional PSX texture-state companion (c451c0aa).
    private static readonly string[] ExpectedReads = ["primary", "sample.ddx", "sample.lit", "sample.psx"];
    private static readonly string[] ExpectedFailureReads = ["primary", "sample.ddx"];
    private static readonly AssetReference Reference = new("fixture", "models/sample.ddm", "nested:1/leaf:3");

    /// <summary>Real loose preparation closes its original companion and exports retained pixels after both original files change.</summary>
    [Fact]
    public async Task LoosePreparation_RetainsFirstWinsCatalogPixelsAndExportAfterInputClosure()
    {
        using var directory = new VideoConversionTestDirectory();
        var ddmPath = Path.Combine(directory.Path, "sample.ddm");
        var ddxPath = Path.Combine(directory.Path, "sample.ddx");
        var dictionary = DdxOrdinaryCompanionFixture.CreateDictionary();
        await File.WriteAllBytesAsync(ddmPath, DdxOrdinaryCompanionFixture.CreateDdm(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(ddxPath, dictionary, TestContext.Current.CancellationToken);

        var document = Parse(new FileSystemAssetSource(ddmPath));

        AssertCatalog(document);
        using (var exclusive = File.Open(ddxPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(dictionary.Length, exclusive.Length);
        }
        await File.WriteAllBytesAsync(ddmPath, new byte[16], TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(ddxPath, new byte[16], TestContext.Current.CancellationToken);
        AssertPreparedPixel(document);
        var result = new GltfModelExporter().Export(document, new MeshExportRequest
        {
            OutputDirectory = directory.Path, OutputStem = "retained", CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.Equal(1, result.Triangles);
        var outputPath = Assert.Single(result.OutputPaths);
        var glb = ModelRoot.ParseGLB(await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
        AssertPixel(Assert.Single(glb.LogicalImages).Content.Content.ToArray());
        Assert.Single(glb.LogicalMaterials);
    }

    /// <summary>Actual archive sources retain same-directory selection and borrowed ownership while the returned document survives archive retirement.</summary>
    [Fact]
    public void ArchivePreparation_UsesLocalOccurrenceAndOutlivesCallerOwnedArchive()
    {
        var primary = DdxOrdinaryCompanionFixture.CreateDdm();
        ModelDocument document;
        using (var archive = DffThumbnailCompanionFixture.CreateArchive(
            ("sample.ddx", "remote", DdxOrdinaryCompanionFixture.CreateDictionary(17)),
            ("sample.ddm", "models", primary),
            ("sample.ddx", "models", DdxOrdinaryCompanionFixture.CreateDictionary())))
        {
            var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(archive));
            var source = new ArchiveAssetSource(backend, archive.Entries[1]);
            document = Parse(source);
            Assert.Equal(primary, source.ReadBytes());
            AssertCatalog(document);
            AssertPreparedPixel(document);
        }
        AssertPreparedPixel(document);
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(1, triangles);
        Assert.NotNull(bytes);
        var glb = ModelRoot.ParseGLB(bytes);
        AssertPixel(Assert.Single(glb.LogicalImages).Content.Content.ToArray());
    }

    /// <summary>Byte-only sources preserve original read order and all unique names while unused and duplicate DDS payloads need not decode.</summary>
    [Fact]
    public void CustomPreparation_RetainsNamesAndImagesAfterOriginalBytesAndSourceRetire()
    {
        var dictionary = DdxOrdinaryCompanionFixture.CreateDictionary();
        ModelDocument document;
        using (var source = new DdxOrdinaryCompanionFixture { DictionaryBytes = dictionary })
        {
            document = Parse(source);
            Assert.False(source.Disposed);
            Assert.Equal(ExpectedReads, source.Reads);
            AssertCatalog(document);
            Array.Clear(dictionary);
            Array.Clear(source.Primary);
        }
        AssertCatalog(document);
        AssertPreparedPixel(document);
    }

    /// <summary>Missing companion metadata remains null; an available empty catalog remains a distinct empty name list.</summary>
    [Fact]
    public void MissingAndEmptyCatalogs_RetainDistinctMetadataWithoutInventedTextures()
    {
        using var absent = new DdxOrdinaryCompanionFixture();
        var missing = Parse(absent);
        Assert.Null(Assert.IsType<DdmNativeSource>(missing.NativeSource).DdxTextureNames);
        Assert.Empty(missing.Textures);
        using var available = new DdxOrdinaryCompanionFixture { DictionaryBytes = DdxRetainedFixture.Build() };
        var empty = Parse(available);
        var names = Assert.IsType<DdmNativeSource>(empty.NativeSource).DdxTextureNames;
        Assert.NotNull(names);
        Assert.Empty(names);
        Assert.Empty(empty.Textures);
        Assert.Equal(ExpectedReads, absent.Reads);
        Assert.Equal(ExpectedReads, available.Reads);
    }

    /// <summary>An invalid unused catalog range and a genuine source read failure still precede optional LIT loading.</summary>
    [Fact]
    public void InvalidUnusedRangeAndSourceFailure_PrecedeLightingAndPreserveOriginalError()
    {
        var malformed = DdxOrdinaryCompanionFixture.CreateDictionary();
        BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(16 + 2 * 264 + 4, 4), uint.MaxValue);
        using var badCatalog = new DdxOrdinaryCompanionFixture { DictionaryBytes = malformed };
        Assert.Throws<InvalidDataException>(() => Parse(badCatalog));
        Assert.Equal(ExpectedFailureReads, badCatalog.Reads);
        Assert.False(badCatalog.Disposed);
        var original = new IOException("Original DDX companion read failed.");
        using var brokenSource = new DdxOrdinaryCompanionFixture
        {
            OnRead = name =>
            {
                if (name == "sample.ddx")
                {
                    throw original;
                }
            }
        };
        Assert.Same(original, Assert.Throws<IOException>(() => Parse(brokenSource)));
        Assert.Equal(ExpectedFailureReads, brokenSource.Reads);
        Assert.False(brokenSource.Disposed);
    }

    /// <summary>Cancellation from the original companion read stops before LIT or a document can publish.</summary>
    [Fact]
    public void CompanionCancellation_RetainsTokenAndDoesNotRetireBorrowedSource()
    {
        using var cancellation = new CancellationTokenSource();
        using var source = new DdxOrdinaryCompanionFixture
        {
            DictionaryBytes = DdxOrdinaryCompanionFixture.CreateDictionary(),
            OnRead = name =>
            {
                if (name == "sample.ddx")
                {
                    cancellation.Cancel(); // Synchronous source callback defines the exact cancellation boundary.
                }
            }
        };
        var error = Assert.Throws<OperationCanceledException>(() => Parse(source, null, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(ExpectedFailureReads, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Thumbnail identity includes complete original DDX bytes and availability, even for unused data, without path reopening.</summary>
    [Fact]
    public void ObservedPreparation_FingerprintsUnusedContentAndMissingVersusEmptyCatalog()
    {
        var dictionary = DdxOrdinaryCompanionFixture.CreateDictionary();
        using var source = new DdxOrdinaryCompanionFixture
        {
            DictionaryBytes = dictionary, CompanionPath = "must-not-open.ddx"
        };
        var (firstKey, first) = Observe(source);
        dictionary[^1] ^= 1; // Unused payload content changes without changing its catalog or length.
        var (secondKey, second) = Observe(source);
        Assert.NotEqual(firstKey, secondKey);
        AssertPreparedPixel(first);
        AssertPreparedPixel(second);
        AssertCatalog(second);
        source.DictionaryBytes = null;
        var (absent, missing) = Observe(source);
        source.DictionaryBytes = DdxRetainedFixture.Build();
        var (empty, available) = Observe(source);
        Assert.NotEqual(absent, empty);
        Assert.Null(Assert.IsType<DdmNativeSource>(missing.NativeSource).DdxTextureNames);
        Assert.Empty(Assert.IsType<DdmNativeSource>(available.NativeSource).DdxTextureNames!);
        Assert.Equal(0, source.PathRequests);
        Assert.Equal(4, source.Reads.Count(static value => value == "sample.ddx"));
        Assert.Equal(4, source.Reads.Count(static value => value == "sample.lit"));
        Assert.Equal(4, source.Reads.Count(static value => value == "sample.psx"));
    }

    /// <summary>An explicit loose override is closed before the original LIT read and continues to outrank automatic/byte companions.</summary>
    [Fact]
    public async Task ExplicitOverride_ClosesBeforeLightingAndPreservesPrecedence()
    {
        using var directory = new VideoConversionTestDirectory();
        var automatic = Path.Combine(directory.Path, "automatic.ddx");
        var selected = Path.Combine(directory.Path, "override.ddx");
        await File.WriteAllBytesAsync(automatic, DdxOrdinaryCompanionFixture.CreateDictionary(17), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(selected, DdxOrdinaryCompanionFixture.CreateDictionary(), TestContext.Current.CancellationToken);
        var lightingRead = false;
        using var source = new DdxOrdinaryCompanionFixture
        {
            CompanionPath = automatic,
            DictionaryBytes = new byte[15],
            OnRead = name =>
            {
                Assert.NotEqual("sample.ddx", name);
                if (name == "sample.lit")
                {
                    using var exclusive = File.Open(selected, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    Assert.True(exclusive.Length > 16);
                    lightingRead = true;
                }
            }
        };
        var document = Parse(source, selected, TestContext.Current.CancellationToken);
        Assert.True(lightingRead);
        Assert.Equal(["primary", "sample.lit", "sample.psx"], source.Reads);
        Assert.Equal(0, source.PathRequests);
        AssertCatalog(document);
        AssertPreparedPixel(document);
    }

    /// <summary>Runs the ordinary parser with original-source lookup and the current test lifetime.</summary>
    /// <param name="source">Borrowed original source.</param>
    /// <returns>The complete independently owned normalized document.</returns>
    private static ModelDocument Parse(AssetSource source) => Parse(source, null, TestContext.Current.CancellationToken);

    /// <summary>Runs the ordinary parser with an explicit generation token and optional original override.</summary>
    /// <param name="source">Borrowed original source.</param>
    /// <param name="ddxPath">Optional file override with existing precedence.</param>
    /// <param name="cancellationToken">The exact source-generation token.</param>
    /// <returns>The complete document after scoped companion retirement.</returns>
    private static ModelDocument Parse(AssetSource source, string? ddxPath, CancellationToken cancellationToken) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            DdxPath = ddxPath, IncludeCollisionOverlay = false, CancellationToken = cancellationToken
        });

    /// <summary>Checks complete first-wins original names after the scoped encoded dictionary has retired.</summary>
    /// <param name="document">The prepared ordinary DDM document.</param>
    private static void AssertCatalog(ModelDocument document)
    {
        var native = Assert.IsType<DdmNativeSource>(document.NativeSource);
        Assert.NotNull(native.DdxTextureNames);
        Assert.Equal(ExpectedNames, native.DdxTextureNames);
        Assert.Equal("sample", native.Name);
        Assert.Single(native.File.Objects);
    }

    /// <summary>Checks that the original material and referenced decoded pixel survive input retirement.</summary>
    /// <param name="document">The complete normalized document.</param>
    private static void AssertPreparedPixel(ModelDocument document)
    {
        Assert.Equal(1, document.TriangleCount);
        var material = Assert.Single(document.Materials);
        Assert.Equal("opaque", material.Name);
        Assert.Equal(0, material.TextureIndex);
        var texture = Assert.Single(document.Textures);
        Assert.Equal("Used", texture.Name);
        AssertPixel(Assert.IsType<byte[]>(texture.PngBytes));
    }

    /// <summary>Independently decodes the output PNG and checks the original first-wins DDS color.</summary>
    /// <param name="png">Owned normalized or exported image bytes.</param>
    private static void AssertPixel(byte[] png)
    {
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal(1, image.Width);
        Assert.Equal(1, image.Height);
        Assert.Equal(new Rgba32(64, 128, 192, 255), image[0, 0]);
    }

    /// <summary>Completes the ordinary parser's exact observed read transcript without an additional source lookup.</summary>
    /// <param name="source">Original byte-only source whose path must stay hidden.</param>
    /// <returns>The complete key and independently retained document.</returns>
    private static (ThumbnailCacheKey Key, ModelDocument Document) Observe(DdxOrdinaryCompanionFixture source)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        var document = Parse(observed);
        var readCount = source.Reads.Count;
        var key = Assert.IsType<ThumbnailCacheKey>(observed.Complete(Reference, "ordinary-ddm", 96));
        Assert.Equal(readCount, source.Reads.Count);
        return (key, document);
    }
}
