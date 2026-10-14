using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Checks the application's salvage, admission and ownership policies around Shared's raw readers.</summary>
public sealed class RwSharedReaderCompatibilityTests
{
    /// <summary>An overdeclared parent and payload still admit an available header for the existing salvage paths.</summary>
    [Fact]
    public void HeaderOnlyAdapterPreservesPhysicalEofSalvage()
    {
        var bytes = Words(1, uint.MaxValue, 0x1803FFFF);
        var offset = 0;
        Assert.True(RwChunkReader.TryReadStruct(bytes, ref offset, int.MaxValue, out var type, out var size));
        Assert.Equal(1u, type);
        Assert.Equal(uint.MaxValue, size);
        Assert.Equal(12, offset);
    }

    /// <summary>Strict Shared storage decoding does not relax the application's signed and topology admission.</summary>
    /// <param name="flags">The raw topology flags.</param>
    /// <param name="total">The declared number of indices.</param>
    /// <param name="material">The raw material index.</param>
    /// <param name="lastIndex">The final vertex index.</param>
    [Theory]
    [InlineData(2u, 3u, 0u, 2u)]
    [InlineData(0u, 4u, 0u, 2u)]
    [InlineData(0u, 3u, uint.MaxValue, 2u)]
    [InlineData(0u, 3u, 0u, uint.MaxValue)]
    public void RawValuesDoNotBypassNativeAdmission(uint flags, uint total, uint material, uint lastIndex)
    {
        var bytes = Words(flags, 1, total, 3, material, 0, 1, lastIndex);
        Assert.False(RwBinMeshParser.TryParse(bytes, out var result, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(result);
        Assert.Equal("An incomplete or unsupported DFF BinMesh plugin retains the compatibility viewer.", reason);
    }

    /// <summary>A complete two-index list remains unsupported while the same strip declaration is retained.</summary>
    [Fact]
    public void ListTripletsRemainAnApplicationRule()
    {
        var bytes = Words(0, 1, 2, 2, 0, 0, 1);
        Assert.False(RwBinMeshParser.TryParse(bytes, out _, out _, TestContext.Current.CancellationToken));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 1);
        Assert.True(RwBinMeshParser.TryParse(bytes, out var strip, out _, TestContext.Current.CancellationToken));
        Assert.Collection(strip.Meshes[0].Indices, value => Assert.Equal(0, value), value => Assert.Equal(1, value));
    }

    /// <summary>The public application result owns its arrays even though structural parsing borrows the source.</summary>
    [Fact]
    public void PublishedTopologyIsIndependentOfBorrowedSource()
    {
        var bytes = Words(0, 2, 6, 3, 7, 2, 1, 0, 3, 7, 4, 5, 6);
        Assert.True(RwBinMeshParser.TryParse(bytes, out var result, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(reason);
        Array.Clear(bytes);
        Assert.Equal(6, result.TotalIndexCount);
        Assert.Equal(2, result.Meshes.Count);
        Assert.Equal(7, result.Meshes[0].MaterialIndex);
        Assert.Collection(result.Meshes[0].Indices, value => Assert.Equal(2, value),
            value => Assert.Equal(1, value), value => Assert.Equal(0, value));
        Assert.Collection(result.Meshes[1].Indices, value => Assert.Equal(4, value),
            value => Assert.Equal(5, value), value => Assert.Equal(6, value));
    }

    /// <summary>Cancellation remains an exception and publishes no independently owned topology.</summary>
    [Fact]
    public void CancellationDoesNotBecomeCompatibilityRefusal()
    {
        var cancellation = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() =>
            RwBinMeshParser.TryParse(Words(0, 0, 0), out _, out _, cancellation));
    }

    /// <summary>Creates an exact little-endian payload with no parser-derived expected values.</summary>
    /// <param name="words">The ordered header, batch and index words.</param>
    /// <returns>The authored byte payload.</returns>
    private static byte[] Words(params uint[] words)
    {
        var bytes = new byte[words.Length * 4];
        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), words[index]);
        }
        return bytes;
    }
}
