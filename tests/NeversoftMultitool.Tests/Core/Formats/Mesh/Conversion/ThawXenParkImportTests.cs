// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenParkImportTests(TestPaths paths)
{
    [CorpusFact]
    public void SantaMonicaBindsTheFirstDrawsDiffuseTextureAndRetainsAnUntexturedMaterial()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)");
        var zone = Path.Combine(install, "Compressed", "Worlds", "worldZones", "Z_SM");
        var scene = Path.Combine(zone, "z_sm.pak", "worlds", "worldzones", "z_sm", "z_sm_sfx_01D7F000.scn.mdl.xen");
        Assert.SkipUnless(File.Exists(scene) && File.Exists(Path.Combine(zone, "z_sm.pak.xen")),
            "Original Santa Monica main scene and its package are required.");

        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = Path.GetFileName(scene),
            OutputStem = "z_sm",
            Source = new FileSystemAssetSource(scene),
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.True(Assert.IsType<XbxSceneNativeSource>(model.NativeSource).IsThawXenPark);
        var bySource = model.Materials.ToDictionary(
            m => Assert.Single(m.NativeMetadata.OfType<ThawXenV3MaterialRenderMetadata>()).Checksum);
        var first = bySource[0x60C705DA];
        Assert.NotNull(first.TextureIndex);
        var texture = model.Textures[first.TextureIndex.Value];
        Assert.Equal(0x0C14CF72u, texture.NativeChecksum);
        Assert.NotEmpty(texture.PngBytes!);
        Assert.Null(bySource[0xC5E47523].TextureIndex);
        Assert.Contains(model.Meshes.SelectMany(m => m.Primitives), p => model.Materials[p.MaterialIndex] == first);
    }
}
