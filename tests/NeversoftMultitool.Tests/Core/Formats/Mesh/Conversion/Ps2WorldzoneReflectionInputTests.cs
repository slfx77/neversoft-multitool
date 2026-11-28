using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneReflectionInputTests(TestPaths paths)
{
    [CorpusFact]
    public void SantaMonicaFacadeRetainsItsNormalUploadAndOriginalNodeScales()
    {
        var file = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(file is null, "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(file);
        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(file, "z_sm.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Day, 1, token: TestContext.Current.CancellationToken);
        var facade = Assert.Single(scene.Draws, d => d.Id.MdlName == "003A11E0" && d.Id.LeafIndex == 2299);
        Assert.Equal(0x3566E2E7u, facade.TextureResolution.Checksum);
        Assert.Equal(62, facade.DrawDispatch);
        Assert.Equal(0x4183u, facade.NodeFlags);
        var reflection = facade.Reflection;
        Assert.NotNull(reflection);
        Assert.Equal(0x03000300u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x6554D4)));
        Assert.Equal((short)768, reflection.UScale);
        Assert.Equal((short)768, reflection.VScale);
        Assert.Equal(new Vector3(-10020, 361.09375f, 16620), reflection.Center);

        const int unpack = 0x58493C;
        Assert.Equal(0x69108007u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(unpack)));
        Assert.Equal(16, reflection.Normals.Length);
        Assert.Equal(16, facade.Vertices.Length);
        for (var i = 0; i < reflection.Normals.Length; i++)
        {
            var raw = bytes.AsSpan(unpack + 4 + i * 6, 6);
            var expected = i < 12 ? new Vector3(0, 0, 32766) : new Vector3(1, 0, -32766);
            Assert.Equal(expected, new Vector3(BinaryPrimitives.ReadInt16LittleEndian(raw),
                BinaryPrimitives.ReadInt16LittleEndian(raw[2..]), BinaryPrimitives.ReadInt16LittleEndian(raw[4..])));
            Assert.Equal(expected / 32768f, reflection.Normals.Span[i]);
            Assert.Equal(expected.X / 4096f, facade.Vertices.Span[i].U);
            Assert.Equal(0f, facade.Vertices.Span[i].V);
        }
        foreach (var index in new[] { 187, 2860, 2373 })
        {
            var sibling = Assert.Single(scene.Draws, d => d.Id.MdlName == "003A11E0" && d.Id.LeafIndex == index);
            Assert.Null(sibling.Reflection);
        }
    }
}
