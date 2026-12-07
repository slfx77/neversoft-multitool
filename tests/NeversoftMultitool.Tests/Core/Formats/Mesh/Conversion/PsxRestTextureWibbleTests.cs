// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks a PlayStation texture wibble evaluated at clock zero, one axis of a face's four record corners.</summary>
public sealed class PsxRestTextureWibbleTests
{
    /// <summary>The window Spool_LoadTexturesToVRAM stores gives the wibble routine the texture side as its tile.</summary>
    [Theory]
    [InlineData(8, 8)]
    [InlineData(16, 16)]
    [InlineData(32, 32)]
    [InlineData(64, 64)]
    [InlineData(128, 128)]
    [InlineData(256, 0)]
    public void TheWindowTileIsTheTextureSide(int side, int tile)
    {
        Assert.Equal(tile, PsxRestTextureWibble.TileSize(side));
    }

    /// <summary>A record the loader zeroed keeps its stored texels, whatever amplitudes its corners hold.</summary>
    [Fact]
    public void ALoaderZeroedRecordKeepsItsStoredTexels()
    {
        var texels = new int[4];
        PsxRestTextureWibble.EvaluateAxisAtRest([10, 20, 250, 255], [0x5C, 0x13, 0x00, 0x57], true, 64, texels);
        Assert.Equal(new[] { 10, 20, 250, 255 }, texels);
    }

    /// <summary>
    ///     A wave is the amplitude row's sample at the corner's phase, (sine × amplitude) >> 4 in 1/256 texel, floored to
    ///     a whole texel: 6 at phase 2 is 1086 (+4.24), 5 at phase 9 is -490 (-1.91), 15 at phase 4 is 3840 (+15).
    /// </summary>
    [Fact]
    public void AWaveIsTheAmplitudeRowSampleAtThePhaseFlooredToATexel()
    {
        var texels = new int[4];
        PsxRestTextureWibble.EvaluateAxisAtRest([100, 100, 100, 100], [0x62, 0x59, 0xF4, 0x70], false, 128, texels);
        Assert.Equal(new[] { 104, 98, 115, 100 }, texels);
    }

    /// <summary>
    ///     A corner moved seven texels below zero disagrees with the others on texel bit 8, so all four move up one
    ///     64-texel tile together and keep their spacing.
    /// </summary>
    [Fact]
    public void CornersStraddlingTexelBitEightMoveTogetherByOneTile()
    {
        var texels = new int[4];
        PsxRestTextureWibble.EvaluateAxisAtRest([0, 10, 20, 30], [0x7C, 0x00, 0x00, 0x00], false, 64, texels);
        Assert.Equal(new[] { 57, 74, 84, 94 }, texels);
    }

    /// <summary>A 256-texel side gives no tile, so the corners stay apart and each texel wraps at 256.</summary>
    [Fact]
    public void WithoutAWrappingWindowEachTexelWrapsAt256()
    {
        var texels = new int[4];
        PsxRestTextureWibble.EvaluateAxisAtRest([0, 10, 20, 30], [0x7C, 0x00, 0x00, 0x00], false, 0, texels);
        Assert.Equal(new[] { 249, 10, 20, 30 }, texels);
    }
}
