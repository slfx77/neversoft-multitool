// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.NextGen;

public sealed class Ps3SwizzledArgbTextureTests
{
    [Theory]
    [InlineData(0xAAE4, 1, 2, 3, 0)]
    [InlineData(0xAA1B, 2, 1, 0, 3)]
    public void Parse_UsesMortonAddressingAndAppliesDescriptorRemap(int remap, int r, int g, int b, int a)
    {
        const int table = 0x28;
        const int descriptor = table + 48;
        byte[] payload = Enumerable.Range(0, 16)
            .SelectMany(index => new byte[] { (byte)(19 + index), (byte)(51 + index), (byte)(97 + index), (byte)(171 + index) })
            .ToArray();
        var dictionary = NextGenTexFileTests.BuildSinglePs3ArgbDictionary();
        BinaryPrimitives.WriteUInt16BigEndian(dictionary.AsSpan(table + 8), 4);
        BinaryPrimitives.WriteUInt16BigEndian(dictionary.AsSpan(table + 10), 4);
        BinaryPrimitives.WriteUInt32BigEndian(dictionary.AsSpan(table + 32), (uint)payload.Length);
        dictionary[descriptor + 1] = 1;
        dictionary[descriptor + 2] = 2;
        BinaryPrimitives.WriteUInt32BigEndian(dictionary.AsSpan(descriptor + 4), (uint)remap);
        BinaryPrimitives.WriteUInt16BigEndian(dictionary.AsSpan(descriptor + 8), 4);
        BinaryPrimitives.WriteUInt16BigEndian(dictionary.AsSpan(descriptor + 10), 4);
        BinaryPrimitives.WriteUInt16BigEndian(dictionary.AsSpan(descriptor + 12), 1);

        var parsed = NextGenTexFile.Parse(dictionary, payload);
        Assert.True(parsed.Success, parsed.ErrorMessage);
        var texture = Assert.Single(parsed.Textures);
        int[] pixelsInDisplayOrder =
        [
            10, 11, 14, 15,
            8, 9, 12, 13,
            2, 3, 6, 7,
            0, 1, 4, 5
        ];
        var expected = pixelsInDisplayOrder
            .SelectMany(index => new byte[] { payload[4 * index + r], payload[4 * index + g],
                payload[4 * index + b], payload[4 * index + a] })
            .ToArray();
        Assert.Equal(expected, texture.Pixels);
    }
}
