using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2Scene.ZoneTex;

public sealed class ThawZoneTexHeaderDataSupportTests
{
    [Fact]
    public void DecodeFromHeaderDataSlot_OneByOnePsmt4_InferredPixelBytesUseCeiling()
    {
        AssertOneByOnePsmt4Decodes(0);
    }

    [Fact]
    public void DecodeFromHeaderDataSlot_OneByOnePsmt4_ExplicitPixelBytesStillDecode()
    {
        AssertOneByOnePsmt4Decodes(1);
    }

    private static void AssertOneByOnePsmt4Decodes(uint basePixelBytes)
    {
        var data = new byte[65];
        data[4] = 10;
        data[5] = 20;
        data[6] = 30;
        data[7] = 128;
        data[64] = 0x01;

        var entry = new ThawZoneTexFile.ZoneTexHeaderEntry(
            0x12345678,
            (ulong)Ps2TexPixelDecoder.PSMT4 << 20,
            1,
            0,
            64,
            0,
            BasePixelBytes: basePixelBytes);

        var texture = ThawZoneTexHeaderDataSupport.DecodeFromHeaderDataSlot(
            data,
            0,
            0,
            entry);

        Assert.NotNull(texture);
        Assert.Equal(1, texture.Width);
        Assert.Equal(1, texture.Height);
        Assert.Equal([10, 20, 30, 255], texture.Pixels);
    }
}