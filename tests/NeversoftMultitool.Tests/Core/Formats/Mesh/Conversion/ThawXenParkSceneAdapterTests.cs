// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SceneAlphaMode = Slfx77.Multitool.Core.Models.SceneAlphaMode;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenParkSceneAdapterTests
{
    private const uint Texture = 0x10203040;
    private const string Identity = "z_sm.pak.xen::worlds/worldzones/z_sm/main.scn.mdl.xen";

    [Theory]
    [InlineData(0u)]
    [InlineData(Texture)]
    public void AdmitsSourceBaseAndImplicitTerrainScene(uint checksum)
    {
        var source = Create(checksum);
        Assert.True(BlendPackageManifest.FromDocument(source, "park.blend").FrameParkOnOpen);
        Assert.True(ThawXenParkSceneAdapter.TryAdapt(source, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(ThawXenParkSceneAdapter.SourceFormat, scene.SourceFormat);
        Assert.Equal(Identity, scene.SourceIdentity);
        var draw = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        var original = Assert.Single(Assert.Single(source.Meshes).Primitives);
        Assert.Equal(original.Indices, draw.Indices);
        Assert.Equal(original.Vertices.Select(static v => v.TexCoord), draw.Vertices.Select(static v => v.TexCoord));
        Assert.Equal(checksum != 0, Assert.Single(scene.Materials).Texture.HasValue);
        Assert.Equal(checksum == 0 ? 0 : 1, scene.Images.Count);
    }

    [Theory]
    [InlineData(ModelAlphaMode.Mask, SceneAlphaMode.Mask)]
    [InlineData(ModelAlphaMode.Blend, SceneAlphaMode.Blend)]
    public void PreviewAndDirectBlendRetainProjectedAlpha(ModelAlphaMode mode, SceneAlphaMode expected)
    {
        var source = Create(Texture);
        var material = Assert.Single(source.Materials);
        material.AlphaMode = mode;
        material.AlphaCutoff = 96f / 255f;
        Assert.True(ThawXenParkSceneAdapter.TryAdapt(source, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var preview = Assert.Single(scene.Materials);
        Assert.Equal(expected, preview.AlphaMode);
        Assert.Equal(material.AlphaCutoff, preview.AlphaCutoff);
        var saved = Assert.Single(BlendPackageManifest.FromDocument(source, "park.blend").Materials);
        Assert.Equal(mode.ToString(), saved.AlphaMode);
        Assert.Equal(material.AlphaCutoff, saved.AlphaCutoff);
        Assert.Equal("thaw_xen_v3_material", Assert.Single(saved.NativeMetadata)["kind"]);
    }

    [Theory]
    [InlineData(false, Texture, "owner")]
    [InlineData(true, Texture, "missing")]
    [InlineData(true, Texture, "foreign")]
    [InlineData(true, 0u, "unexpected")]
    public void DeclinesUnqualifiedSourcesAndIncorrectBaseImages(bool qualified, uint checksum, string defect)
    {
        var source = Create(checksum, qualified);
        Assert.Equal(qualified, BlendPackageManifest.FromDocument(source, "park.blend").FrameParkOnOpen);
        if (defect == "missing")
        {
            source.Materials[0].TextureIndex = null;
        }
        else if (defect == "foreign")
        {
            source.Textures[0] = new ModelTexture { Name = "foreign", NativeChecksum = 7, PngBytes = [1] };
        }
        else if (defect == "unexpected")
        {
            source.Textures.Add(new ModelTexture { Name = "foreign", NativeChecksum = 7, PngBytes = [1] });
            source.Materials[0].TextureIndex = 0;
        }
        Assert.False(ThawXenParkSceneAdapter.TryAdapt(source, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    private static ModelDocument Create(uint checksum, bool qualified = true)
    {
        var raw = new ParsedScene
        {
            Links = [],
            Materials = [new XbxMaterial
            {
                Checksum = 1, NumPasses = 1, Passes = [new XbxPass { TextureChecksum = checksum }],
                ThawXenV3 = new ThawXenV3MaterialInfo(3, 32, 0, 0, 0, 0,
                    [new ThawXenV3PassInfo(0, 0, checksum, 0, 0, 0, 0, 0, 0)])
            }],
            Sectors = [new XbxSector
            {
                Meshes = [new XbxMesh
                {
                    MaterialChecksum = 1, IsPreTriangulated = true, FaceIndices = [0, 1, 2],
                    Vertices = [new() { Position = Vector3.Zero }, new() { Position = Vector3.UnitX },
                        new() { Position = Vector3.UnitY, TexCoord = new Vector2(5, -3) }]
                }]
            }]
        };
        var source = ModelDocument.CreateNative("Santa Monica", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(raw, null) { IsThawXenPark = qualified });
        using var image = new Image<Rgba32>(1, 1);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        MeshModelParser.AppendXbxMaterials(source, raw);
        XbxGeometryWriter.PopulateXbxScene(source, raw, _ => stream.ToArray());
        return source;
    }
}
