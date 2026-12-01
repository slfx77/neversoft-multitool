// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3PropTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("RIGGER_PIECES", 0xE4F0D254u, "Small Kicker", 174, 2, 0x2C953A41u)]
    [InlineData("RIGGER_PIECES", 0x9080B154u, "Large Kicker", 526, 2, 0x2C953A41u)]
    [InlineData("RIGGER_PIECES", 0xDA3BE755u, "Boost Kicker", 182, 3, 0xDA6C8FE1u)]
    [InlineData("RIGGER_PIECES", 0x91559429u, "Funbox", 36, 2, 0x3FF52063u)]
    [InlineData("CRIB_OBJECTS", 0x4F126612u, "Bridge Barrier", 20, 3, 0x98A70145u)]
    [InlineData("CRIB_OBJECTS", 0xEB363566u, "Water Wood", 464, 1, 0x1A872ECAu)]
    [InlineData("CRIB_OBJECTS", 0xF98D6482u, "Girder", 42, 1, 0x6920045Au)]
    [InlineData("CRIB_OBJECTS", 0xA79FC35Fu, "QP Barrier", 38, 1, 0xC4F0AD90u)]
    [InlineData("CRIB_OBJECTS", 0xF30E2F0Fu, "PB Natas", 92, 2, 0x9B78A861u)]
    [InlineData("CRIB_OBJECTS", 0x2B960695u, "Slums Dumpster", 125, 5, 0xE3B68D83u)]
    [InlineData("RIGGER_PIECES", 0xD5E27019u, "Camera Stand", 285, 2, 0xD729D3B1u)]
    public void OriginalArchiveMemberUsesItsPairedGeometryAndTextures(string packageName, uint modelKey,
        string name, int triangleCount, int drawCount, uint diffuse)
    {
        var pak = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "PAK", packageName + ".PAK.PS3");
        Assert.SkipWhen(!File.Exists(pak), "Retail Proving Ground PS3 prop archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = ArchiveAssetBackend.TryOpen(pak);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, member => member.PakFullNameChecksum == modelKey);
        var sources = ProvingGroundPs3PropSource.FindModels(backend, token).ToArray();
        Assert.Equal(packageName == "CRIB_OBJECTS" ? 6 : 5, sources.Length);
        var source = Assert.Single(sources, candidate => ReferenceEquals(candidate.Entry, entry));

        var route = NextGenSceneAssetRouter.TryParse(source.EntryName, source.ReadBytes(), source, cancellationToken: token);
        Assert.NotNull(route);
        Assert.Equal(name, route.ProvingGroundPs3PropName);
        Assert.False(route.IsProvingGroundPs3Park);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = name,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var nativeSource = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(nativeSource.IsProvingGroundPs3Prop);
        if (modelKey == 0xF30E2F0F)
        {
            var layered = Assert.Single(nativeSource.Scene.Materials, material => material.Checksum == 0xA4D25AF3);
            Assert.Equal(0, layered.ProvingGroundDiffuseUv);
            Assert.Equal(1f, layered.ProvingGroundDiffuseTiling);
            Assert.Equal(0x9B78A861u, Assert.Single(layered.Passes).TextureChecksum);
            Assert.Contains(document.Textures, image => image.NativeChecksum == 0xD83A846Cu && image.PngBytes is { Length: > 0 });
        }
        Assert.True(document.PreserveVertexNormals);
        Assert.Equal(triangleCount, document.TriangleCount);
        Assert.False(BlendPackageManifest.FromDocument(document, "prop.blend").FrameParkOnOpen);
        Assert.Contains(document.Textures, image => image.NativeChecksum == diffuse && image.PngBytes is { Length: > 0 });
        Assert.True(ProvingGroundPs3ParkSceneAdapter.TryAdaptProp(document, source.DisplayName, out var native,
            out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(ProvingGroundPs3ParkSceneAdapter.PropSourceFormat, native.SourceFormat);
        var draws = native.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(drawCount, draws.Length);
        Assert.Equal(triangleCount, draws.Sum(draw => draw.Indices.Count / 3));
        Assert.All(draws, draw => Assert.NotNull(native.Materials[draw.MaterialIndex!.Value].Texture));
    }
}
