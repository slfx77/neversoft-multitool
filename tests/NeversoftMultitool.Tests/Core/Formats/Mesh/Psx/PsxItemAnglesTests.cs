// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     The object record's angles: three signed halfwords at +16, +18 and +20, read in place of the bytes the reader
///     used to skip, so the mesh index at +22 and everything after it is read as before.
/// </summary>
public sealed class PsxItemAnglesTests
{
    /// <summary>
    ///     The offset of the object record in <see cref="PsxModelSourceReaderTests.FlatQuad" />, after the version,
    ///     the metadata offset and the object count.
    /// </summary>
    private const int ObjectRecord = 12;

    /// <summary>Each angle comes from its own halfword, signed, and the others stay zero.</summary>
    /// <param name="field">The angle's offset in the record.</param>
    /// <param name="value">The value stored there.</param>
    [Theory]
    [InlineData(16, 1)]
    [InlineData(18, 1)]
    [InlineData(20, 1)]
    [InlineData(20, -1024)]
    public void ReadsEachAngleFromItsHalfword(int field, int value)
    {
        var data = PsxModelSourceReaderTests.FlatQuad();
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(ObjectRecord + field), (short)value);

        var file = PsxMeshFile.Parse(data);

        Assert.NotNull(file);
        var item = Assert.Single(file.Objects);
        var expected = new PsxItemAngles(
            field == 16 ? (short)value : (short)0,
            field == 18 ? (short)value : (short)0,
            field == 20 ? (short)value : (short)0);
        Assert.Equal(expected, item.Angles);
        Assert.False(item.Angles.IsZero);
        Assert.Equal(0, item.MeshIndex);
        Assert.Single(file.Meshes);
    }

    /// <summary>A record with zero angles reads as zero, the only angles the block path draws.</summary>
    [Fact]
    public void ZeroAnglesAreZero()
    {
        var file = PsxMeshFile.Parse(PsxModelSourceReaderTests.FlatQuad());

        Assert.NotNull(file);
        var item = Assert.Single(file.Objects);
        Assert.Equal(new PsxItemAngles(0, 0, 0), item.Angles);
        Assert.True(item.Angles.IsZero);
    }

    /// <summary>The header-only parse reads the same angles.</summary>
    [Fact]
    public void TheHeaderOnlyParseReadsTheAngles()
    {
        var data = PsxModelSourceReaderTests.FlatQuad();
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(ObjectRecord + 18), -7);

        var file = PsxMeshFile.ParseHeaderOnly(data);

        Assert.NotNull(file);
        Assert.Equal(new PsxItemAngles(0, -7, 0), Assert.Single(file.Objects).Angles);
    }
}
