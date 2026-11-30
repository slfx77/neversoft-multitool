using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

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

        var shadow = Assert.Single(scene.Draws, draw => draw.Id.MdlName == "003A11E0" && draw.Id.LeafIndex == 484);
        Assert.Equal(72, shadow.DrawDispatch);
        var sibling = Assert.Single(scene.Draws, draw => draw.Id.MdlName == "003A11E0" && draw.Id.LeafIndex == 485);
        var motion = Assert.IsType<Ps2WorldzoneUvMotion>(shadow.UvMotion);
        Assert.Equal(motion, sibling.UvMotion);
        Assert.Equal(Vector2.Zero, motion.Velocity);
        Assert.Equal(new Vector2(1, .5f), motion.Frequency);
        Assert.Equal(new Vector2(.01f, .01f), motion.Amplitude);
        Assert.Equal(new Vector2(.5f, .005f), motion.Phase);
        // VF27 in the final May 7 capture also contains (+19,0). Its absolute game clock is unknown.
        Assert.Equal(new Vector2(19, 0), motion.Sample(0) * 4096);
        Assert.Equal(new Vector2(40, 19), motion.Sample(1000) * 4096);
        // The retail table interpolation produces 31 here; taking a smooth sine instead yields 32.
        Assert.Equal(31f, motion.Sample(1745).X * 4096);
        Assert.Equal(new Vector2(-36, -39), motion.Sample(10000) * 4096);
        Assert.Null(Assert.Single(scene.Draws, draw => draw.Id.MdlName == "003A11E0" && draw.Id.LeafIndex == 1230).UvMotion);
        var bounds = Assert.IsType<Ps2WorldzoneLeafBounds>(shadow.Bounds);
        Assert.Equal(new Vector3(-10886.65625f, -162.78125f, 12304.28125f), bounds.Leaf.Center);
        Assert.Equal(new Vector3(777.34375f, 34.96875f, 1008.03125f), bounds.Leaf.HalfExtents);
        Assert.Equal(1269.1268310546875f, bounds.Leaf.Radius);
        var fog = new Ps2WorldzoneFog(0x161005, 680, 63f / 128);
        // Original 23:40:26 and 23:41:26 views select different kernels on these same source leaves.
        CheckVolume(new(-13711.149f, 493.179f, 13618.162f), new(.797887f, .061862f, .599625f),
            new(-.016130f, .996553f, -.081379f), new(.602592f, -.055260f, -.796134f), true);
        CheckVolume(new(-11220.390f, 470.242f, 13960.757f), new(.982157f, -.001994f, .188050f),
            new(.096627f, .863166f, -.495587f), new(.161330f, -.504916f, -.847958f), false);

        void CheckVolume(Vector3 eye, Vector3 right, Vector3 up, Vector3 forward, bool expectedFast)
        {
            var mode = ThawWorldzoneFogProjection.Create(fog, shadow, eye, right, up, forward,
                .96872f, .54492f, 1, 100000);
            Assert.True(mode.HasValue);
            Assert.Equal(expectedFast, mode.Value.Fast);
        }

        void Check(int leaf, uint texture, uint depthWord)
        {
            var draw = Assert.Single(scene.Draws, item => item.Id.MdlName == "003A11E0" && item.Id.LeafIndex == leaf);
            Assert.Equal(texture, draw.TextureResolution.Checksum);
            Assert.Equal(BitConverter.UInt32BitsToSingle(depthWord), draw.DepthTag);
        }
    }
}
