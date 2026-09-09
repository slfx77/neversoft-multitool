using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaOcclusionChainTests
{
    [Fact]
    public void FinalChainIncludesObjectsAfterTheGreatestMapStart()
    {
        byte[] objects =
        [
            0, 0, 32, 32, 1, 0, 0, 0, 0, 0, 0, 0,
            32, 0, 64, 32, 1, 1, 0, 0, 2, 0, 0, 0
        ];
        var (rom, level) = Fixture([0], objects, [0, 1], [0, 0, 0, 0, 1, 0, 0, 0]);
        var mask = GbaLaterLevelArt.RenderOcclusionMask(rom, level);
        Assert.NotNull(mask);
        Assert.False(Covered(mask.Value, 0, 0));
        Assert.True(Covered(mask.Value, 32, 0));
    }

    [Fact]
    public void AliasedMapStartsRepeatOnlyTheirTerminatedChain()
    {
        byte[] objects =
        [
            0, 0, 32, 32, 1, 1, 0, 0, 0, 0, 0, 0,
            32, 0, 64, 32, 1, 1, 0, 0, 0, 0, 0, 0
        ];
        var (rom, level) = Fixture([0, 0], objects, [0], [1, 0, 0, 0]);
        var mask = GbaLaterLevelArt.RenderOcclusionMask(rom, level);
        Assert.NotNull(mask);
        Assert.True(Covered(mask.Value, 0, 0));
        Assert.True(Covered(mask.Value, 64, 0));
        Assert.False(Covered(mask.Value, 32, 0));
        Assert.False(Covered(mask.Value, 96, 0));
    }

    [Fact]
    public void GridUsesExplicitRowStrideAndZeroElementRemainsBlank()
    {
        byte[] objects = [0, 0, 32, 64, 2, 1, 0, 0, 0, 0, 0, 0];
        var (rom, level) = Fixture([0], objects, [0, 1, 2], [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0]);
        var mask = GbaLaterLevelArt.RenderOcclusionMask(rom, level);
        Assert.NotNull(mask);
        Assert.False(Covered(mask.Value, 0, 0));
        Assert.True(Covered(mask.Value, 0, 32));
        Assert.False(Covered(mask.Value, 32, 32));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnterminatedChainIsRejectedBeforeTheNextPool(bool compressed)
    {
        var objects = new byte[36];
        objects[2] = 32;
        objects[3] = 32;
        objects[4] = 1;
        var (rom, level) = Fixture([0], objects, [0, 0, 0x0100, 0, 0, 0], [1, 0, 0, 0], compressed);
        Assert.Null(GbaLaterLevelArt.RenderOcclusionMask(rom, level));
    }

    [Fact]
    public void NegativeMapValuesAreEmptyButInvalidPositiveStartsAreRejected()
    {
        byte[] objects = [0, 0, 32, 32, 1, 1, 0, 0, 0, 0, 0, 0];
        var (rom, level) = Fixture([0x8000, 0], objects, [0], [1, 0, 0, 0]);
        var mask = GbaLaterLevelArt.RenderOcclusionMask(rom, level);
        Assert.NotNull(mask);
        Assert.False(Covered(mask.Value, 0, 0));
        Assert.True(Covered(mask.Value, 64, 0));
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(28), 7);
        Assert.Null(GbaLaterLevelArt.RenderOcclusionMask(rom, level));
        Assert.Null(GbaLaterLevelArt.RenderOcclusionMask(rom, level with { MapWidth = int.MaxValue }));
    }

    private static bool Covered(GbaLevelImages.GbaLevelRender mask, int x, int y)
    {
        return mask.Rgba[(y * mask.Width + x) * 4] == 0xE6;
    }

    private static (byte[] Rom, GbaLaterLevelArt.LaterLevel Level) Fixture(
        ushort[] map, byte[] objects, ushort[] grids, ushort[] metatiles, bool compressedObjects = false)
    {
        using var output = new MemoryStream();
        output.Write(new byte[28]);
        var offsets = new int[5];
        var elements = new byte[64];
        Array.Fill(elements, (byte)255, 0, 32); // backing data must not redefine semantic blank zero
        elements[32] = 1;
        byte[][] fields =
        [
            Words(map), compressedObjects ? LiteralLz(objects) : objects,
            Words(grids), Words(metatiles), LiteralLz(elements)
        ];
        for (var index = 0; index < fields.Length; index++)
        {
            offsets[index] = (int)output.Position;
            output.Write(fields[index]);
        }

        var rom = output.ToArray();
        for (var index = 0; index < offsets.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(index * 4), (uint)(0x08000000 + offsets[index]));
        }

        rom[25] = compressedObjects ? (byte)1 : (byte)0;
        return (rom, new GbaLaterLevelArt.LaterLevel(0, 0, 0, map.Length * 64, 64, map.Length, 1, 27));
    }

    private static byte[] Words(ushort[] values)
    {
        var result = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(index * 2), values[index]);
        }

        return result;
    }

    private static byte[] LiteralLz(byte[] bytes)
    {
        using var output = new MemoryStream();
        output.Write([0x10, (byte)bytes.Length, (byte)(bytes.Length >> 8), (byte)(bytes.Length >> 16)]);
        for (var index = 0; index < bytes.Length; index += 8)
        {
            output.WriteByte(0);
            output.Write(bytes.AsSpan(index, Math.Min(8, bytes.Length - index)));
        }

        return output.ToArray();
    }
}