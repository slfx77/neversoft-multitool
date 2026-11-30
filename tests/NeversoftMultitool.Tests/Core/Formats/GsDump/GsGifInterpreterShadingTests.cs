using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GsDump;

namespace NeversoftMultitool.Tests.Core.Formats.GsDump;

public sealed class GsGifInterpreterShadingTests
{
    [Fact]
    public void Interpret_PrmodeChange_ContinuesStripWithFlatColor()
    {
        var result = Interpret(
            (0x1A, 0), // Source primitive attributes from PRMODE.
            (0x00, 4), // Triangle strip.
            (0x1B, 8), // Gouraud color.
            (0x01, 0x80000000), (0x05, Xyz(0, 0)),
            (0x01, 0x80008000), (0x05, Xyz(4, 0)),
            (0x01, 0x80000080), (0x05, Xyz(0, 4)),
            (0x1B, 0), // Flat color.
            (0x01, 0x4038220C), (0x05, Xyz(4, 4)));

        Assert.Equal(new byte[] { 16, 16, 0, 128 }, result.DirectPixels[..4]);
        Assert.Equal(new byte[] { 12, 34, 56, 64 }, result.DirectPixels[60..64]);
    }

    [Fact]
    public void Interpret_FlatSprite_UsesSecondVertexColorForBothHalves()
    {
        var result = Interpret(
            (0x00, 6), // Sprite with flat color.
            (0x01, 0x80000080), (0x05, Xyz(0, 0)),
            (0x01, 0x4038220C), (0x05, Xyz(4, 4)));

        Assert.Equal(new byte[] { 12, 34, 56, 64 }, result.DirectPixels[..4]);
        Assert.Equal(new byte[] { 12, 34, 56, 64 }, result.DirectPixels[60..64]);
    }

    private static GsGifInterpretation Interpret(params (int Address, ulong Value)[] writes)
    {
        const int headerLength = 8 + 8192;
        const int transferHeaderLength = 6;
        var gifLength = (writes.Length + 2) * 16;
        var dump = new byte[headerLength + transferHeaderLength + gifLength];
        dump[headerLength + 1] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(dump.AsSpan(headerLength + 2), gifLength);

        var gif = dump.AsSpan(headerLength + transferHeaderLength);
        BinaryPrimitives.WriteUInt64LittleEndian(gif, (ulong)(writes.Length + 1) | (1UL << 60));
        BinaryPrimitives.WriteUInt64LittleEndian(gif[8..], 0x0E); // Packed A+D.
        WriteRegister(gif[16..], 0x4C, 1UL << 16); // FRAME_1, 64-pixel pitch, PSMCT32.
        for (var index = 0; index < writes.Length; index++)
        {
            var (address, value) = writes[index];
            WriteRegister(gif[((index + 2) * 16)..], address, value);
        }

        return GsGifInterpreter.Interpret(GsDumpFile.Parse(dump), new GsGifInterpretOptions { Width = 4, Height = 4 });
    }

    private static void WriteRegister(Span<byte> qword, int address, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(qword, value);
        BinaryPrimitives.WriteUInt64LittleEndian(qword[8..], (ulong)address);
    }

    private static ulong Xyz(int x, int y)
    {
        return (ulong)(uint)(x * 16) | ((ulong)(uint)(y * 16) << 16) | (10UL << 32);
    }
}
