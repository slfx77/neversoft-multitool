// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS local-memory code. The geometry is that of
// Sony's GS User's Manual v6.0, chapter 8 (pp. 162-171). The block and column maps come from
// Ps2GsVramTables and from Shared's Ps2Gs16Addressing, both authored from the same chapter.

using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Finds the local-memory word, and for a 16-bit format the half of it, that stores one pixel.</summary>
/// <remarks>
///     A buffer starts at a block pointer (one block is 64 words) and is a whole number of 64-pixel units wide. It
///     is laid out in pages of 32 blocks. A page of a 32- or 24-bit format is 64 by 32 pixels in blocks of 8 by 8;
///     a page of a 16-bit format is 64 by 64 pixels in blocks of 16 by 8. The depth formats use the same pages
///     with the blocks in another order. Nothing here checks that the address lies inside the memory: the caller
///     owns the memory and decides what an address outside it means.
/// </remarks>
internal static class Ps2GsPixelAddress
{
    private const int WordsPerBlock = 64;
    private const int BlocksPerPage = 32;

    // The manual's depth-page diagrams hold, at every position, the block number of the colour diagram with its
    // two high bits inverted: blocks 0 to 7 change places with 24 to 31, and 8 to 15 with 16 to 23.
    private const int DepthBlockBits = 0b11000;

    private static readonly int[] Depth32Blocks = InDepthOrder(Ps2GsVramTables.Block32);
    private static readonly int[] Depth16Blocks = InDepthOrder(Ps2GsVramTables.Block16);
    private static readonly int[] Depth16SBlocks = InDepthOrder(Ps2GsVramTables.Block16S);

    /// <summary>The word that stores a 32- or 24-bit pixel.</summary>
    /// <param name="basePointer">The buffer's first block.</param>
    /// <param name="bufferWidth">The buffer's width in units of 64 pixels.</param>
    /// <param name="x">The pixel's column in the buffer.</param>
    /// <param name="y">The pixel's row in the buffer.</param>
    /// <param name="depth">True for the depth formats' block order.</param>
    /// <returns>The word's index in local memory.</returns>
    internal static int Word(uint basePointer, uint bufferWidth, int x, int y, bool depth)
    {
        var page = x / 64 + y / 32 * (int)bufferWidth;
        var blocks = depth ? Depth32Blocks : Ps2GsVramTables.Block32;
        var block = blocks[y % 32 / 8 * 8 + x % 64 / 8];
        return (int)(basePointer * WordsPerBlock) + (page * BlocksPerPage + block) * WordsPerBlock +
               Ps2GsVramTables.ColumnOffset32[y % 8, x % 8];
    }

    /// <summary>The word that stores a 16-bit pixel, and which half of the word the pixel uses.</summary>
    /// <param name="basePointer">The buffer's first block.</param>
    /// <param name="bufferWidth">The buffer's width in units of 64 pixels.</param>
    /// <param name="x">The pixel's column in the buffer.</param>
    /// <param name="y">The pixel's row in the buffer.</param>
    /// <param name="signedOrder">True for the block order of PSMCT16S and PSMZ16S.</param>
    /// <param name="depth">True for the depth formats' block order.</param>
    /// <returns>The word's index in local memory and 0 for its low half or 1 for its high half.</returns>
    internal static (int Word, int Half) HalfWord(uint basePointer, uint bufferWidth, int x, int y, bool signedOrder,
        bool depth)
    {
        var blocks = depth
            ? signedOrder ? Depth16SBlocks : Depth16Blocks
            : signedOrder ? Ps2GsVramTables.Block16S : Ps2GsVramTables.Block16;
        return Ps2Gs16Addressing.GetWordAddress(basePointer, bufferWidth, x, y, blocks);
    }

    private static int[] InDepthOrder(int[] colourBlocks)
    {
        var depthBlocks = new int[colourBlocks.Length];
        for (var position = 0; position < depthBlocks.Length; position++)
        {
            depthBlocks[position] = colourBlocks[position] ^ DepthBlockBits;
        }

        return depthBlocks;
    }
}
