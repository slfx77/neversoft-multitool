using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneDepthTagTests(TestPaths paths)
{
    [CorpusFact]
    public void SantaMonicaPlanterAndShadowRetainTheFiveOriginalDrawTemplateDepths()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(path, "z_sm.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Night, 1, token: TestContext.Current.CancellationToken);

        Check(1230, 0x02C04DA5, 0);
        Check(2245, 0x02C04DA5, 0x3F800412);
        Check(2279, 0x8F4E6EB0, 0x40000412);
        Check(2370, 0xE6BE2F91, 0x40400412);
        Check(484, 0xD46820AE, 0x40800412);

        void Check(int leaf, uint texture, uint depthWord)
        {
            var draw = Assert.Single(scene.Draws, item => item.Id.MdlName == "003A11E0" && item.Id.LeafIndex == leaf);
            Assert.Equal(texture, draw.TextureResolution.Checksum);
            Assert.Equal(BitConverter.UInt32BitsToSingle(depthWord), draw.DepthTag);
        }
    }
}
