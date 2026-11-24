using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Verifies thumbnail identity against actual parser reads, content changes and exact nested occurrences.</summary>
public sealed class MeshThumbnailIdentitySourceTests
{
    /// <summary>The production DDM parser reads every current companion through the observer and finalization reopens nothing.</summary>
    [Fact]
    public void RealDdmPreparation_ObservesPrimaryAndAllCompanionsExactlyOnce()
    {
        var source = new MeshThumbnailIdentityFixtureSource { Primary = EmptyDdm() };
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = observed, FileName = source.EntryName, OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.IsType<DdmNativeSource>(document.NativeSource);
        var key = observed.Complete(new AssetReference("source", "sample.ddm", "nested:0/leaf:0"), "recipe", 96);
        Assert.NotNull(key);
        Assert.Equal(["primary", "sample.ddx", "sample.lit", "sample.psx"], source.Reads);
    }

    /// <summary>Changing any same-length input invalidates artwork without relying on timestamps or path changes.</summary>
    /// <param name="changed">Primary, DDX, LIT or PSX content to replace.</param>
    [Theory]
    [InlineData("primary")]
    [InlineData("ddx")]
    [InlineData("lit")]
    [InlineData("psx")]
    public void EveryConsumedPayload_ChangesPersistenceIdentity(string changed)
    {
        var source = new MeshThumbnailIdentityFixtureSource { Primary = [1], Ddx = [2], Lit = [3], Psx = [4] };
        var first = CreateKey(source);
        switch (changed)
        {
            case "primary": source.Primary = [9]; break;
            case "ddx": source.Ddx = [9]; break;
            case "lit": source.Lit = [9]; break;
            case "psx": source.Psx = [9]; break;
        }
        Assert.NotEqual(first, CreateKey(source));
    }

    /// <summary>Updating the idle or selecting another occurrence invalidates the thumbnail even if the skin stays identical.</summary>
    [Fact]
    public void IdleClipBytesAndLocationParticipateInTileIdentity()
    {
        ThumbnailCacheKey WithClip(string location, byte value)
        {
            using var clip = new DffThumbnailCompanionFixture { Name = location, Primary = [value] };
            using var observed = new MeshThumbnailIdentitySource(new MeshThumbnailIdentityFixtureSource(),
                TestContext.Current.CancellationToken);
            Assert.Equal(clip.Primary, observed.ReadAnimation(clip));
            observed.ReadBytes();
            return Assert.IsType<ThumbnailCacheKey>(observed.Complete(DefaultReference(), "skater idle", 96));
        }

        var initial = WithClip("anims.pre::anims/skater_m/skater_m_Idle.ska", 1);
        Assert.NotEqual(initial, WithClip("anims.pre::anims/skater_m/skater_m_Idle.ska", 2));
        Assert.NotEqual(initial, WithClip("other.pre::anims/skater_m/skater_m_Idle.ska", 1));
    }

    /// <summary>Absent and present-empty companions differ, allowing newly available companions to invalidate old artwork.</summary>
    /// <param name="companion">DDX, LIT or PSX companion whose availability changes.</param>
    [Theory]
    [InlineData("ddx")]
    [InlineData("lit")]
    [InlineData("psx")]
    public void MissingAndPresentCompanions_HaveDifferentIdentities(string companion)
    {
        var source = new MeshThumbnailIdentityFixtureSource();
        var absent = CreateKey(source);
        switch (companion)
        {
            case "ddx": source.Ddx = []; break;
            case "lit": source.Lit = []; break;
            case "psx": source.Psx = []; break;
        }
        Assert.NotEqual(absent, CreateKey(source));
    }

    /// <summary>Finalization uses previously returned arrays even when the source later supplies replacement bytes.</summary>
    [Fact]
    public void FinalizationDoesNotReopenInputs_AndPreservesSameReadArrays()
    {
        var source = new MeshThumbnailIdentityFixtureSource { Primary = [1], Ddx = [2], Lit = [3], Psx = [4] };
        var expected = CreateKey(source);
        source.Reads.Clear();
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        Assert.Same(source.Primary, observed.ReadBytes());
        Assert.Same(source.Ddx, observed.TryReadCompanion("sample.ddx"));
        Assert.Same(source.Lit, observed.TryReadCompanion("sample.lit"));
        Assert.Same(source.Psx, observed.TryReadCompanion("sample.psx"));
        source.Primary = [11];
        source.Ddx = [22];
        source.Lit = [33];
        source.Psx = [44];
        Assert.Equal(expected, observed.Complete(DefaultReference(), "recipe", 96));
        Assert.Equal(["primary", "sample.ddx", "sample.lit", "sample.psx"], source.Reads);
    }

    /// <summary>Source, nested ancestor/leaf occurrence, path, recipe and output extent independently identify artwork.</summary>
    [Fact]
    public void DuplicateNestedPathsAndRenderingChoices_DoNotAlias()
    {
        var source = new MeshThumbnailIdentityFixtureSource();
        var original = CreateKey(source);
        Assert.Equal(original, CreateKey(source));
        Assert.NotEqual(original, CreateKey(source, new AssetReference("other", "same/model.ddm", "nested:0/leaf:0")));
        Assert.NotEqual(original, CreateKey(source, new AssetReference("source", "same/model.ddm", "nested:1/leaf:0")));
        Assert.NotEqual(original, CreateKey(source, new AssetReference("source", "same/model.ddm", "nested:0/leaf:1")));
        Assert.NotEqual(original, CreateKey(source, new AssetReference("source", "other/model.ddm", "nested:0/leaf:0")));
        Assert.NotEqual(original, CreateKey(source, recipe: "other"));
        Assert.NotEqual(original, CreateKey(source, pixels: 192));
    }

    /// <summary>Cancellation and finalized identity stop further source reads instead of silently using untracked data.</summary>
    [Fact]
    public void CanceledOrFinalizedPreparation_CannotReadMorePayloads()
    {
        var source = new MeshThumbnailIdentityFixtureSource();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using (var canceled = new MeshThumbnailIdentitySource(source, cancellation.Token))
        {
            Assert.Throws<OperationCanceledException>(() => canceled.ReadBytes());
        }
        Assert.Empty(source.Reads);
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => observed.Complete(DefaultReference(), "recipe", 96));
        observed.ReadBytes();
        Assert.NotNull(observed.Complete(DefaultReference(), "recipe", 96));
        Assert.Throws<InvalidOperationException>(() => observed.TryReadCompanion("sample.ddx"));
        Assert.Equal(["primary"], source.Reads);
    }

    /// <summary>An optional parser's swallowed source failure must not publish an incomplete cache identity.</summary>
    [Fact]
    public void FailedOptionalTriggerRead_PreventsCachePublication()
    {
        var source = new MeshThumbnailIdentityFixtureSource();
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();

        Assert.Null(PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(observed, "sample"));

        Assert.Equal(["primary", "sample_t.trg"], source.Reads);
        Assert.Throws<InvalidOperationException>(() => observed.Complete(DefaultReference(), "recipe", 96));
    }

    /// <summary>Completes the actual DDM byte-read contract with the requested stable source and rendering choices.</summary>
    /// <param name="source">Mutable test source whose reads are observed once.</param>
    /// <param name="reference">Optional exact occurrence, otherwise the duplicate-path baseline.</param>
    /// <param name="recipe">Invariant renderer/adapter recipe.</param>
    /// <param name="pixels">Output extent.</param>
    /// <returns>The complete key after primary and all companion reads.</returns>
    private static ThumbnailCacheKey CreateKey(MeshThumbnailIdentityFixtureSource source,
        AssetReference? reference = null, string recipe = "recipe", int pixels = 96)
    {
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        observed.TryReadCompanion("sample.ddx");
        observed.TryReadCompanion("sample.lit");
        observed.TryReadCompanion("sample.psx");
        return Assert.IsType<ThumbnailCacheKey>(observed.Complete(reference ?? DefaultReference(), recipe, pixels));
    }

    /// <summary>Returns a stable duplicate-name occurrence without any session-generation identity.</summary>
    /// <returns>The original ancestor and leaf ordinals for the baseline model.</returns>
    private static AssetReference DefaultReference() => new("source", "same/model.ddm", "nested:0/leaf:0");

    /// <summary>Creates one valid empty DDM object to exercise production read routing without a corpus fixture.</summary>
    /// <returns>A complete DDM header, object table and empty object record.</returns>
    private static byte[] EmptyDdm()
    {
        var bytes = new byte[156];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 20);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 136);
        return bytes;
    }
}
