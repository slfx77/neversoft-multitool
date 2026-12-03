// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzonePavementShadowTests(TestPaths paths)
{
    [CorpusFact]
    public void SantaMonicaConcreteShadowCoversAdjacentPavingScanlines()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm_net.pak.ps2");
        Assert.SkipWhen(path is null, "Retail Santa Monica multiplayer park is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var scene = new Ps2WorldzoneNativeSource(new FileSystemAssetSource(path))
            .Prepare(WorldzoneTimeOfDay.Day, 1, token: token);
        var camera = new ThawWorldzonePerspective(
            new Vector3(-10121.3f, -164.574f, 16950.64f),
            new Vector3(-10390.09557f, -626.32261f, 16105.33700f), 45, 1237, 1105);
        var frame = ThawWorldzoneRasterizer.Render(scene, camera.Width, 0, 0, token, camera);
        var rgba = frame.ReadDisplay();

        // These are two continuous shadowed patches in the reported view. A failed depth test
        // used to uncover one whole scanline in each, roughly doubling its red and green.
        CheckShadow(772, 1022);
        CheckShadow(879, 1087);

        var trace = ThawWorldzoneRasterizer.TracePixel(scene, camera.Width, 0, 0, 879, 1087, token, camera);
        var displayPixel = BinaryPrimitives.ReadUInt32LittleEndian(rgba.AsSpan(4 * (1087 * frame.Width + 879)));
        var tracedRgb = trace.FinalRgba & 0x00FF_FFFFu;
        Assert.Equal(displayPixel & 0x00FF_FFFFu, tracedRgb);
        Assert.Equal(0x0024_262Au, tracedRgb);
        Assert.Contains(trace.Samples, sample => sample.DrawId.LeafIndex == 1566 &&
            sample.State.TextureChecksum == 0x4A7F5C17u && (sample.Writes & WorldzoneWrites.Rgb) != 0);

        void CheckShadow(int x, int y)
        {
            var pixel = 4 * (y * frame.Width + x);
            var row = 4 * frame.Width;
            Assert.Equal(255, rgba[pixel + 3]);
            for (var channel = 0; channel < 3; channel++)
            {
                var center = rgba[pixel + channel];
                Assert.InRange(Math.Abs(center - rgba[pixel + channel - row]), 0, 6);
                Assert.InRange(Math.Abs(center - rgba[pixel + channel + row]), 0, 6);
            }
            var sunlitPavement = 4 * (y * frame.Width + 525);
            Assert.True(rgba[pixel] < rgba[sunlitPavement]);
        }
    }

    [CorpusFact]
    public void SantaMonicaMudReadsTheOrderedFramebufferAlpha()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm_net.pak.ps2");
        Assert.SkipWhen(path is null, "Retail Santa Monica multiplayer park is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var scene = new Ps2WorldzoneNativeSource(new FileSystemAssetSource(path))
            .Prepare(WorldzoneTimeOfDay.Day, 1, token: token);
        var camera = new ThawWorldzonePerspective(
            new Vector3(-12373.79f, 417.5575f, 15750.3f),
            new Vector3(-12373.6624791f, -582.4409769f, 15748.5593365f), 45, 1237, 1105);
        var trace = ThawWorldzoneRasterizer.TracePixel(scene, camera.Width, 0, 0, 618, 552, token, camera);
        const WorldzoneWrites colorAndDepth = WorldzoneWrites.Rgb | WorldzoneWrites.Alpha | WorldzoneWrites.Depth;

        var passes = trace.Samples.Where(sample => sample.DrawId.MdlName == "0031D570" &&
            sample.DrawId.LeafIndex is 2797 or 1683);
        Assert.Collection(passes,
            grass =>
            {
                Assert.Equal(2797, grass.DrawId.LeafIndex);
                Assert.Equal(colorAndDepth, grass.Writes);
                Assert.Equal(0x7B59_789Bu, grass.ResultRgba);
                Assert.Equal(grass.Depth, grass.ResultDepth);
            },
            mud =>
            {
                Assert.Equal(1683, mud.DrawId.LeafIndex);
                Assert.Equal(0x54UL, mud.State.Alpha);
                Assert.Equal(colorAndDepth, mud.Writes);
                // An intervening draw updates destination alpha before the mud uses it.
                Assert.Equal(0x7C06_0A0Cu, mud.PreviousRgba);
                Assert.Equal(0x8038_6B6Au, mud.SourceRgba);
                Assert.Equal(0x8036_6767u, mud.ResultRgba);
                Assert.Equal(mud.Depth, mud.ResultDepth);
            });
        Assert.Equal(0x0036_6767u, trace.FinalRgba);
        Assert.Equal(0x0080_4D23u, trace.FinalDepth);
    }
}
