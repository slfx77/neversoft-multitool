// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.NextGen;

public sealed class XenosLayoutAdapterTests
{
    [Fact]
    public void DictionaryBiasWrapAndWordSwapStayInTheAdapter()
    {
        Assert.Equal(32 * 8, XenosTiling.GetSurfaceByteOffset(16, 16, 8));
        Assert.Equal(0, XenosTiling.GetSurfaceByteOffset(32, 32, 8));
        var source = new byte[128 * 8];
        for (var i = 0; i < 128; i++)
        {
            source.AsSpan(i * 8, 8).Fill((byte)i);
            source[i * 8 + 1] = 0xEF;
        }

        // Known 4x4 DXT1 element layout with a 96-element base wrapping in 128 elements.
        int[] expected = [96, 97, 100, 101, 98, 99, 102, 103, 32, 33, 36, 37, 34, 35, 38, 39];
        var linear = XenosTiling.UntileUnits(source, 4, 4, 8, 2, 96 * 8, true);
        XenosTiling.ValidateUnitMapping(source.Length, 4, 4, 8, 96 * 8, true);

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal((byte)0xEF, linear[i * 8]);
            Assert.Equal((byte)expected[i], linear[i * 8 + 1]);
            Assert.All(linear[(i * 8 + 2)..(i * 8 + 8)], value => Assert.Equal((byte)expected[i], value));
        }
    }

    [Fact]
    public void DictionaryStillRejectsWrappedAliasesAndUnwrappedTruncation()
    {
        Assert.Throws<InvalidDataException>(() => XenosTiling.UntileUnits(new byte[64 * 8], 4, 4, 8, 0, 32 * 8, true));
        Assert.Throws<InvalidDataException>(() => XenosTiling.ValidateUnitMapping(64 * 8, 4, 4, 8, 32 * 8, true));
        Assert.Throws<InvalidDataException>(() => XenosTiling.UntileUnits(new byte[16 * 8], 4, 4, 8, 0));
    }
}
