// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;

public sealed class PvrVqAllocationTests
{
    /// <summary>Measures decoder allocations separately from fixture setup and pixel assertions.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodingAllocatesSurfacesAndFixedWorkspaceRatherThanOneArrayPerBlock(bool allMips)
    {
        const int dimension = 256;
        var data = UniformData(dimension, allMips);
        var header = Header(dimension, allMips, data.Length);
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);

        // Warm the exact path before measuring only its synchronous decoder work.
        if (allMips)
        {
            _ = PvrTextureDecoder.Extract16BitTextureWithMips(reader, header);
        }
        else
        {
            _ = PvrTextureDecoder.Extract16BitTexture(reader, header);
        }
        stream.Position = 0;

        PvrMipChain? chain = null;
        ushort[]? surface = null;
        var before = GC.GetAllocatedBytesForCurrentThread();
        if (allMips)
        {
            chain = PvrTextureDecoder.Extract16BitTextureWithMips(reader, header);
        }
        else
        {
            surface = PvrTextureDecoder.Extract16BitTexture(reader, header);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        long surfaceWords = dimension * dimension;
        if (allMips)
        {
            surfaceWords = 0;
            Assert.NotNull(chain);
            foreach (var level in chain.Levels)
            {
                surfaceWords += level.Length;
                Assert.All(level, value => Assert.Equal((ushort)0x8001, value));
            }
            Assert.Equal(8, chain.MipCount);
        }
        else
        {
            Assert.NotNull(surface);
            Assert.Equal(dimension * dimension, surface.Length);
            Assert.All(surface, value => Assert.Equal((ushort)0x8001, value));
        }
        // Includes array headers, the mip-list/result and one 2 KiB codebook.
        // The old per-block arrays and jagged codebook exceed this bound.
        Assert.InRange(allocated, surfaceWords * sizeof(ushort), surfaceWords * sizeof(ushort) + 4096);
        Assert.Equal(data.Length, stream.Position);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"PVR VQ allocation: allMips={allMips}; outputBytes={surfaceWords * sizeof(ushort)}; " +
            $"allocatedBytes={allocated}; overheadBytes={allocated - surfaceWords * sizeof(ushort)}");
    }

    /// <summary>Checks literal palette words, full mip ordering and the borrowed reader's final cursor.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastCodebookEntryKeepsColumnFirstWordsAndBorrowedCursor(bool allMips)
    {
        const int prefix = 19;
        var payload = UniformData(4, allMips);
        ushort[] colors = [0x1234, 0x2345, 0x3456, 0x4567];
        for (var i = 0; i < colors.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(255 * 8 + i * 2), colors[i]);
        }
        payload.AsSpan(0x800).Fill(255);
        var data = new byte[prefix + payload.Length];
        payload.CopyTo(data, prefix);
        var header = Header(4, allMips, payload.Length);
        header.TextureOffset = prefix;
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        stream.Position = prefix;

        PvrMipChain? chain = null;
        ushort[]? pixels;
        if (allMips)
        {
            chain = PvrTextureDecoder.Extract16BitTextureWithMips(reader, header);
            Assert.NotNull(chain);
            pixels = chain.MainSurface;
        }
        else
        {
            pixels = PvrTextureDecoder.Extract16BitTexture(reader, header);
        }

        Assert.NotNull(pixels);
        Assert.Equal<ushort>(
        [
            0x1234, 0x3456, 0x1234, 0x3456,
            0x2345, 0x4567, 0x2345, 0x4567,
            0x1234, 0x3456, 0x1234, 0x3456,
            0x2345, 0x4567, 0x2345, 0x4567
        ], pixels);
        if (chain is not null)
        {
            Assert.Equal<ushort>([0x1234, 0x3456, 0x2345, 0x4567], chain.Levels[1]);
        }
        Assert.True(stream.CanRead);
        Assert.Equal(data.Length, stream.Position);
    }

    /// <summary>Retains the original short-index failure and cursor without retiring the borrowed input.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingIndexPreservesEndOfStreamAndFailurePosition(bool allMips)
    {
        using var stream = new MemoryStream(new byte[0x800], false);
        using var reader = new BinaryReader(stream);
        var header = Header(2, allMips, 0x800);

        if (allMips)
        {
            Assert.Throws<EndOfStreamException>(() => PvrTextureDecoder.Extract16BitTextureWithMips(reader, header));
        }
        else
        {
            Assert.Throws<EndOfStreamException>(() => PvrTextureDecoder.Extract16BitTexture(reader, header));
        }

        Assert.Equal(allMips ? 0x801 : 0x800, stream.Position);
        Assert.True(stream.CanRead);
    }

    /// <summary>Describes an independently authored base or mipmapped VQ payload.</summary>
    private static PsxTextureHeader Header(int dimension, bool allMips, int bytes) => new()
    {
        Width = dimension, Height = dimension, PixelFormat = allMips ? 0x400u : 0x300u,
        TextureOffset = 0, Size = (uint)bytes
    };

    /// <summary>Authors constant literal codebook words and the exact fixed index region for each path.</summary>
    private static byte[] UniformData(int dimension, bool allMips)
    {
        var indices = allMips ? 1 : dimension * dimension / 4;
        if (allMips)
        {
            for (var size = 2; size <= dimension; size *= 2)
            {
                indices += size * size / 4;
            }
        }
        var data = new byte[0x800 + indices];
        for (var offset = 0; offset < 0x800; offset += sizeof(ushort))
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), 0x8001);
        }
        return data;
    }
}
