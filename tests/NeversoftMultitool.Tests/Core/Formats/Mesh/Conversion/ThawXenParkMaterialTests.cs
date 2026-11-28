// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenParkMaterialTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";
    private static readonly byte[] Card = ImageWriter.WritePngToMemory(2, 1, [255, 255, 255, 0, 255, 255, 255, 255]);

    [CorpusFact]
    public void SantaMonicaWheelAndTreeMaterialsRetainDistinctBasePasses()
    {
        var materials = ParkMaterials("Z_SM", "z_sm_sfx_01D7F000.scn.mdl.xen");
        // The two eye passes in the main park share the very same original base image.
        Check(materials[0x887CF43E], 0x1A51DA02, ModelAlphaMode.Mask, 60);
        var eye = materials[0xB11F8075];
        Check(eye, 0x1A51DA02, ModelAlphaMode.Blend);
        var overlay = Assert.Single(eye.ThawXenV3!.SourcePasses, pass => pass.SourceIndex == 1);
        Assert.Equal(0xA351C354u, overlay.TextureChecksum);
        Assert.Equal(12u, overlay.RawBlendWord);
        Check(materials[0x217321B2], 0xEEB496E5, ModelAlphaMode.Opaque);

        Check(materials[0x1087F1EC], 0x67A14960, ModelAlphaMode.Mask, 40);
        Check(materials[0xCBD2365B], 0x67A14960, ModelAlphaMode.Mask, 40);
        Check(materials[0x71AA7536], 0x1CB5DC6E, ModelAlphaMode.Opaque);
        Check(materials[0xC1C97D5A], 0xB5E39470, ModelAlphaMode.Blend);
    }

    [CorpusFact]
    public void BeverlyHillsPalmHasTheWindowsEquivalentCutoff()
    {
        var materials = ParkMaterials("Z_BH", "z_bh_sfx_0225B000.scn.mdl.xen");
        Check(materials[0x660B0508], 0xDCE9CBB9, ModelAlphaMode.Mask, 45);
    }

    [Theory]
    [InlineData(0x32000005u, 8, true, ModelAlphaMode.Blend)]
    [InlineData(0x32000000u, 20, true, ModelAlphaMode.Mask)]
    [InlineData(0u, 8, true, ModelAlphaMode.Opaque)]
    [InlineData(0u, 21, true, ModelAlphaMode.Opaque)]
    [InlineData(0u, 0, true, ModelAlphaMode.Opaque)]
    [InlineData(0x0000000Cu, 20, true, ModelAlphaMode.Opaque)]
    [InlineData(0x00010025u, 20, true, ModelAlphaMode.Opaque)]
    [InlineData(0x00000001u, 20, true, ModelAlphaMode.Opaque)]
    [InlineData(0x00000005u, 20, false, ModelAlphaMode.Opaque)]
    [InlineData(0x00000000u, 20, false, ModelAlphaMode.Opaque)]
    public void UsesTheOriginalBasePassOnlyOnAQualifiedPark(uint word, byte cutoff, bool park, ModelAlphaMode expected)
    {
        const uint texture = 0x1234;
        var material = new XbxMaterial
        {
            Passes = [new XbxPass { TextureChecksum = texture }],
            ThawXenV3 = new ThawXenV3MaterialInfo(3, 16, 0, 0, (uint)cutoff << 24, 0,
            [
                new ThawXenV3PassInfo(0, 0, texture, 0, 0, 0, 0, word, 0),
                new ThawXenV3PassInfo(1, 0, 0x5678, 0, 0, 0, 0, 5, 0)
            ])
        };
        Check(material, texture, expected, cutoff / 2, park);
    }

    private Dictionary<uint, XbxMaterial> ParkMaterials(string zone, string name)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds unavailable");
        var stem = zone.ToLowerInvariant();
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "Compressed", "Worlds",
            "worldZones", zone, stem + ".pak", "worlds", "worldzones", stem, name);
        Assert.SkipWhen(!File.Exists(path), "Original Xbox 360 park materials unavailable");
        return ThawXenV3MaterialTable.Read(File.ReadAllBytes(path), allowTableExtensions: true)
            .ToDictionary(static material => material.Checksum);
    }

    private static void Check(XbxMaterial material, uint texture, ModelAlphaMode expected,
        int windowsCutoff = 0, bool park = true)
    {
        var scene = new ParsedScene { Materials = [material], Sectors = [], Links = [] };
        var document = ModelDocument.CreateNative("source", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(scene, null) { IsThawXenPark = park });
        var render = new RenderMaterial { Name = "surface" };
        XbxSceneMaterials.Apply(document, render, material, requested =>
        {
            Assert.Equal(texture, requested);
            return Card;
        }, null);
        Assert.Equal(expected, render.AlphaMode);
        Assert.Equal(expected == ModelAlphaMode.Mask ? windowsCutoff / 255f : 0.5f, render.AlphaCutoff);
        var registered = Assert.Single(document.Textures);
        Assert.Equal(texture, registered.NativeChecksum);
        Assert.Same(Card, registered.PngBytes);
    }
}
