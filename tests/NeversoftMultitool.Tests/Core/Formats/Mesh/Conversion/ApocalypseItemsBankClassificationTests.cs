// SPDX-License-Identifier: 0BSD

using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Distinguishes the engine's reusable pickup region from Apocalypse world geometry.</summary>
public sealed class ApocalypseItemsBankClassificationTests(TestPaths paths)
{
    private const uint PickupMarker = 0x350E968C;
    private const string OriginalHash = "22db52701e98aa21c474ab4570140606b7a79f4c6b87fc74a5a8f9a017d42243";

    /// <summary>Allows the original source-region name, including archive directories and case variation.</summary>
    /// <param name="name">The original entry name.</param>
    [Theory]
    [InlineData("items.psx")]
    [InlineData("ITEMS.PSX")]
    [InlineData("models/items.psx")]
    [InlineData(@"models\items.psx")]
    public void KnownPickupRegionIsAStandaloneBank(string name)
    {
        var file = Bank();
        Assert.True(PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank(name, file));
        var facts = Facts(name, file);
        Assert.False(MeshLevelPolicy.IsLevelContent(facts));
        Assert.Null(MeshLevelPolicy.ResolveWalkEyeHeight(facts, false));
    }

    /// <summary>Does not turn world geometry into a model merely because it contains a known pickup hash.</summary>
    /// <param name="name">An unrelated or renamed region.</param>
    [Theory]
    [InlineData("city_1.psx")]
    [InlineData("city_2.psx")]
    [InlineData("city_obj.psx")]
    [InlineData("renamed.psx")]
    [InlineData("items.psx.old")]
    public void RenamedAndWorldRegionsRetainTheExistingLevelVerdict(string name)
    {
        var file = Bank();
        Assert.False(PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank(name, file));
        Assert.True(MeshLevelPolicy.IsLevelContent(Facts(name, file)));
    }

    /// <summary>A name alone cannot supply missing identity or object bindings.</summary>
    /// <param name="defect">The source fact that prevents recognition.</param>
    [Theory]
    [InlineData("unknown")]
    [InlineData("wrong-version")]
    [InlineData("wrong-revision")]
    [InlineData("empty-objects")]
    [InlineData("empty-meshes")]
    [InlineData("bad-object")]
    [InlineData("missing-hash")]
    [InlineData("unused-marker")]
    public void UnprovenSourcesCannotAcquireTheBankException(string defect)
    {
        var file = Bank(defect);
        Assert.False(PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank("items.psx", file));
        if (defect is not ("wrong-version" or "wrong-revision"))
        {
            Assert.True(MeshLevelPolicy.IsLevelContent(Facts("items.psx", file)));
        }
    }

    /// <summary>Renderer refusals do not relabel a source model bank as world geometry.</summary>
    /// <param name="feature">A source feature requiring compatibility presentation.</param>
    /// <param name="reasonFragment">The corresponding native admission refusal.</param>
    [Theory]
    [InlineData("animated", "animations")]
    [InlineData("stitched", "Stitched")]
    [InlineData("lit-mesh", "lighting")]
    [InlineData("material", "neutral-white")]
    public void CompatibilityFeaturesKeepTheSourceBankRole(string feature, string reasonFragment)
    {
        var file = Bank(feature);
        Assert.True(PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank("items.psx", file));
        Assert.False(MeshLevelPolicy.IsLevelContent(Facts("items.psx", file)));
        var source = ModelDocument.CreateNative("items", ModelSourceKind.Psx,
            new PsxNativeSource(file, _ => null, null));
        if (feature == "material")
        {
            source.Materials.Add(new RenderMaterial { Name = "compatibility", Unlit = false });
        }
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, "items.psx", out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains(reasonFragment, reason, StringComparison.Ordinal);
        Assert.False(MeshLevelPolicy.IsLevelContent(Facts("items.psx", file)));
    }

    /// <summary>Every existing explicit level route remains authoritative over a recognized bank fact.</summary>
    [Fact]
    public void ExistingLevelSignalsStillWin()
    {
        var bank = Facts("items.psx", Bank());
        MeshLevelFacts[] levels =
        [
            bank with { HasSupportedLevelObjectCompanion = true },
            bank with { IsGbcLevel = true },
            bank with { IsNdsLevel = true },
            bank with { Ps2SubFormat = Ps2SceneSubFormat.PakWorldzone },
            bank with { FileName = "world.bsp" },
            bank with { FileName = "world.scn.xbx" },
            bank with { FileName = "world_g.psx" },
            bank with { IsPs2Geom = true, FilePath = "Levels/test/items.psx" }
        ];
        Assert.All(levels, static level => Assert.True(MeshLevelPolicy.IsLevelContent(level)));
    }

    /// <summary>Explicit level assembly remains authoritative even when the scan also recognizes a pickup region.</summary>
    [Fact]
    public void SupportedLevelCompanionsTakePrecedenceOverTheBankException()
    {
        var facts = Facts("items.psx", Bank()) with { HasSupportedLevelObjectCompanion = true };
        Assert.True(facts.PsxIsKnownItemsBank);
        Assert.True(MeshLevelPolicy.IsLevelContent(facts));
        Assert.Equal(MeshLevelPolicy.ApocalypseLevelWalkEyeHeight,
            MeshLevelPolicy.ResolveWalkEyeHeight(facts, true));
    }

    /// <summary>The unchanged exhaustive pre-move equivalence test continues to exercise a default-false bank fact.</summary>
    [Fact]
    public void UnspecifiedBankFactPreservesTheExistingApocalypseRule()
    {
        var facts = new MeshLevelFacts("items.psx", "items.psx", "items.psx", true, false, false, false,
            PsxMeshFormatRevision.ApocalypseV3, Ps2SceneSubFormat.None, false, false, 0, 6);
        Assert.False(facts.PsxIsKnownItemsBank);
        Assert.True(MeshLevelPolicy.IsLevelContent(facts));
    }

    /// <summary>Admits the unchanged original pickup library with every embedded image and authored node offset retained.</summary>
    [Fact]
    public void OriginalItemsBankKeepsItsLayoutAndAdmitsTheNativePacketProfile()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Apocalypse (1998-10-13, PSX - Final)", "CD", "items.psx") : null;
        Assert.SkipWhen(path is null || !File.Exists(path), "The fixed original Apocalypse items.psx fixture is unavailable.");
        Assert.Equal(OriginalHash, SourceHash(path));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path), FileName = "items.psx", OutputStem = "items",
            SourceKind = ModelSourceKind.Psx, CancellationToken = TestContext.Current.CancellationToken
        });
        var source = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        Assert.Equal(6, source.Objects.Count);
        Assert.Equal(6, source.Meshes.Count);
        Assert.Equal(8, source.TextureHashes.Length);
        Assert.True(PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank("items.psx", source));
        Assert.False(MeshLevelPolicy.IsLevelContent(Facts("items.psx", source)));
        Assert.Empty(document.Skeletons);
        Assert.Empty(document.Animations);
        var transforms = document.Nodes.Select(static node => node.Transform).ToArray();
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Equal(path, scene.SourceIdentity);
        Assert.Equal(8, scene.Images.Count);
        Assert.Equal(transforms, scene.Nodes.Select(static node => node.LocalTransform).ToArray());
        Assert.Equal(transforms, document.Nodes.Select(static node => node.Transform).ToArray());
        Assert.Equal(OriginalHash, SourceHash(path));
    }

    /// <summary>Projects the same source facts that the production scanner supplies to the application row.</summary>
    private static MeshLevelFacts Facts(string name, PsxMeshFile file) =>
        new(name, name, name, true, false, false, file.IsSuperModel, file.FormatRevision,
            Ps2SceneSubFormat.None, false, false, 0, file.Objects.Count,
            PsxIsKnownItemsBank: PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank(name, file));

    /// <summary>Constructs only the identity and object-map facts used for classification, without manufacturing rendered evidence.</summary>
    private static PsxMeshFile Bank(string defect = "") => new()
    {
        Version = defect == "wrong-version" ? (ushort)4 : (ushort)3,
        FormatRevision = defect == "wrong-revision" ? PsxMeshFormatRevision.NeversoftV3 : PsxMeshFormatRevision.ApocalypseV3,
        IsSuperModel = defect == "animated",
        HasStitchedReferences = defect == "stitched",
        Objects = defect == "empty-objects" ? [] : [new PsxMeshObject { MeshIndex = defect == "bad-object" ? (ushort)1 : (ushort)0 }],
        Meshes = defect == "empty-meshes" ? [] : [new PsxMesh { Flags = defect == "lit-mesh" ? 4u : 0u, Vertices = [], Normals = [], Faces = [] }],
        MeshNameHashes = defect switch
        {
            "unknown" => [0xDEADBEEF],
            "missing-hash" => [],
            "unused-marker" => [0xDEADBEEF, PickupMarker],
            _ => [PickupMarker]
        },
        TextureHashes = []
    };

    /// <summary>Reads the source identity without modifying or copying the original payload.</summary>
    private static string SourceHash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }
}
