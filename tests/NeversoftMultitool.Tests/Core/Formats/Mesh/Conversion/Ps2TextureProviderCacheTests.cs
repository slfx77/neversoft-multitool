using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2TextureProviderCacheTests
{
    private const uint TextureChecksum = 0x89ABCDEF;

    [Fact]
    public void BuildPs2TextureProvider_CachesPngWithinOnlyItsDictionary()
    {
        var textureBytes = CreateOnePixelTexture();
        var firstProvider = MeshCompanionResolver.BuildPs2TextureProvider(textureBytes);
        var secondProvider = MeshCompanionResolver.BuildPs2TextureProvider(textureBytes);
        Assert.NotNull(firstProvider);
        Assert.NotNull(secondProvider);

        var first = firstProvider(TextureChecksum);
        Assert.NotNull(first);
        Assert.Same(first, firstProvider(TextureChecksum));

        var independent = secondProvider(TextureChecksum);
        Assert.NotNull(independent);
        Assert.NotSame(first, independent);
        Assert.Equal(first, independent);
        Assert.Null(firstProvider(0x01020304));
    }

    private static byte[] CreateOnePixelTexture()
    {
        var data = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 3); // version
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1); // group count
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1); // total texture count
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 0x12345678); // group checksum
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 1); // texture count
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), TextureChecksum);
        // TW=0, TH=0, PSMCT32, CPSM=0, MXL=0, and one transparent pixel remain zero.
        return data;
    }
}
