using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks placed-DDM parser parity when source observation deliberately conceals filesystem paths.</summary>
public sealed class DdmObservedSourceParserTests
{
    /// <summary>Virtual primary and object-bank layouts keep exact placements while every content read passes through its source.</summary>
    [Fact]
    public void VirtualSourceRetainsLayoutsAndRecordsPresentAndAbsentCompanions()
    {
        var source = new DdmObservedParserFixtureSource();
        source.Companions.Add("sample_o.ddm", DdmObservedParserFixtureSource.CreateDdm("objects"));
        source.Companions.Add("sample_o.psx", DdmObservedParserFixtureSource.CreatePsx("objects", -16384, 12288, 20480));
        source.Companions.Add("sample.ddx", DdmObservedParserFixtureSource.CreateEmptyDdx());

        var document = Parse(source);

        Assert.Equal(ModelSourceKind.DdmPlacedLevel, document.SourceKind);
        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(new Vector3(-2, 0, -160), document.Nodes[0].Transform.Translation);
        Assert.Equal(new Vector3(4, -3, 5), document.Nodes[1].Transform.Translation);
        Assert.Equal(["primary", "sample.psx", "sample_o.ddm", "sample_o.psx", "sample.ddx",
            "sample_t.trg", "sample_T.trg", "sample_t.TRG", "sample_T.TRG", "sample_t.trg", "SAMPLE_T.TRG", "sample_o.ddx"], source.Reads);
        var native = Assert.IsType<DdmPlacedLevelNativeSource>(document.NativeSource);
        Assert.Equal(source.DisplayName, native.LevelDdmPath);
        Assert.Equal(source.DisplayName + "::companion:sample.psx", native.LevelPsxPath);
        Assert.Equal(source.DisplayName + "::companion:sample_o.ddm", native.ObjectsDdmPath);
        Assert.Equal(source.DisplayName + "::companion:sample_o.psx", native.ObjectsPsxPath);
        Assert.Null(native.DdxPath);
    }

    /// <summary>Physical descriptors remain exact metadata without reopening them instead of the observed bytes.</summary>
    [Fact]
    public void PhysicalSourceDescriptorsDoNotBypassObservedReads()
    {
        var source = new DdmObservedParserFixtureSource { PhysicalPrimary = Path.Combine(Path.GetTempPath(), "unopened-ddm", "sample.ddm") };
        source.CompanionPaths.Add("sample.psx", Path.Combine(Path.GetTempPath(), "unopened-ddm", "sample.psx"));

        var document = Parse(source);

        Assert.Equal(new Vector3(-2, 0, -160), Assert.Single(document.Nodes).Transform.Translation);
        Assert.Equal(["primary", "sample.psx", "sample_o.ddm", "sample.ddx",
            "sample_t.trg", "sample_T.trg", "sample_t.TRG", "sample_T.TRG", "sample_t.trg", "SAMPLE_T.TRG"], source.Reads);
        var native = Assert.IsType<DdmPlacedLevelNativeSource>(document.NativeSource);
        Assert.Equal(source.PhysicalPrimary, native.LevelDdmPath);
        Assert.Equal(source.CompanionPaths["sample.psx"], native.LevelPsxPath);
        Assert.Equal(Path.GetDirectoryName(source.PhysicalPrimary), native.DdxPath);
        Assert.Null(native.ObjectsDdmPath);
        Assert.Null(native.ObjectsPsxPath);
    }

    /// <summary>A missing or invalid claimed layout is explicit instead of publishing rigid geometry at the origin.</summary>
    /// <param name="present">Whether an invalid companion payload exists instead of being absent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClaimedPlacementWithoutReadableLayoutIsRejected(bool present)
    {
        var source = new DdmObservedParserFixtureSource();
        source.Companions.Remove("sample.psx");
        if (present)
        {
            source.Companions.Add("sample.psx", [6, 0, 2, 0]);
        }

        Assert.Throws<InvalidDataException>(() => Parse(source));

        Assert.Equal(["primary", "sample.psx"], source.Reads);
    }

    /// <summary>The existing explicit CLI PSX selection takes priority over the source's same-stem companion.</summary>
    [Fact]
    public void ExplicitPsxOverrideRetainsPrecedence()
    {
        var source = new DdmObservedParserFixtureSource();
        var path = Path.Combine(Path.GetTempPath(), $"nmt-placed-layout-{Guid.NewGuid():N}.psx");
        try
        {
            File.WriteAllBytes(path, DdmObservedParserFixtureSource.CreatePsx("sample", 4096, 8192, 12288));

            var document = Parse(source, path);

            Assert.Equal(new Vector3(-1, -2, 3), Assert.Single(document.Nodes).Transform.Translation);
            Assert.DoesNotContain("sample.psx", source.Reads);
            Assert.Equal(path, Assert.IsType<DdmPlacedLevelNativeSource>(document.NativeSource).LevelPsxPath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Source cancellation during a primary read stops companion work and preserves the caller's cancellation token.</summary>
    [Fact]
    public void CancellationAfterPrimaryReadStopsBeforeCompanions()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new DdmObservedParserFixtureSource { AfterPrimaryRead = cancellation.Cancel };

        var error = Assert.Throws<OperationCanceledException>(() => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = "sample.ddm", OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            HasPlacedPsxCompanion = true, CancellationToken = cancellation.Token
        }));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(["primary"], source.Reads);
    }

    /// <summary>The actual observer's payload budget refuses parsing and cache publication before companion reads or hashing.</summary>
    [Fact]
    public void OverBudgetPrimaryCannotParseOrPublishThumbnailIdentity()
    {
        var source = new MeshThumbnailIdentityFixtureSource
        {
            Primary = GC.AllocateUninitializedArray<byte>(MeshThumbnailIdentitySource.MaximumPayloadBytes + 1)
        };
        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);

        Assert.Throws<NotSupportedException>(() => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = observed, FileName = "sample.ddm", OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            HasPlacedPsxCompanion = true, CancellationToken = TestContext.Current.CancellationToken
        }));

        Assert.Equal(["primary"], source.Reads);
        Assert.Throws<InvalidOperationException>(() => observed.Complete(new AssetReference("source", "sample.ddm"), "recipe", 96));
    }

    /// <summary>Invokes the production parser with the same source-based placed-DDM request used by thumbnails.</summary>
    /// <param name="source">The independently authored observed bytes and optional physical descriptors.</param>
    /// <param name="explicitPsx">An existing CLI-selected layout override, when checking override compatibility.</param>
    /// <returns>The full production placed document.</returns>
    private static ModelDocument Parse(DdmObservedParserFixtureSource source, string? explicitPsx = null) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = "sample.ddm", OutputStem = "sample", SourceKind = ModelSourceKind.Ddm,
            HasPlacedPsxCompanion = true, PsxPath = explicitPsx, CancellationToken = TestContext.Current.CancellationToken
        });
}
