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

    [Theory]
    [InlineData(0, 44, 212)]
    [InlineData(1, 255, 0)]
    public void Interpret_ColorClampSelectsSignedWrapOrSaturation(int clamp, byte red, byte green)
    {
        var result = Interpret([
            .. Sprite(6, Rgba(20, 220, 40, 128), 0, 4),
            (0x46, (ulong)clamp),
            (0x42, 0xC0_0000_00A4UL), // (Cs - Cd) * (192 / 128).
            .. Sprite(0x46, Rgba(220, 20, 80, 128), 0, 4)
        ]);

        Assert.Equal(new byte[] { red, green, 60, 128 }, result.DirectPixels[..4]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Interpret_PerPixelBlendTestsSourceAlphaBeforeFba(bool fromSnapshot)
    {
        var state = fromSnapshot ? new byte[425] : [];
        if (fromSnapshot)
        {
            state[12] = 1; // PRMODECONT.
            state[68] = 1; // COLCLAMP.
            state[76] = 1; // PABE.
        }

        (int, ulong)[] pabe = fromSnapshot ? [] : [(0x49, 1UL)];
        var result = InterpretWithState(state, 9, [
            .. Sprite(6, Rgba(20, 220, 40, 128), 0, 4),
            .. pabe,
            (0x42, 0x40), // (Cs - Cs) * As + Cd.
            (0x4A, 1), // FBA.
            .. Sprite(0x46, Rgba(220, 20, 80, 127), 0, 2),
            .. Sprite(0x46, Rgba(220, 20, 80, 128), 2, 4)
        ]);

        Assert.Equal(new byte[] { 220, 20, 80, 255 }, result.DirectPixels[..4]);
        Assert.Equal(new byte[] { 20, 220, 40, 128 }, result.DirectPixels[8..12]);
    }

    [Theory]
    [InlineData(9, 425, 8)]
    [InlineData(9, 424, 0)]
    [InlineData(8, 425, 0)]
    public void Interpret_RestoresDitherOnlyFromAnAdmittedSnapshot(int version, int stateSize, byte firstBlue)
    {
        var state = new byte[stateSize];
        state[12] = 1; // PRMODECONT.
        state[52] = 1; // DIMX adds one at (0,0).
        state[60] = 1; // DTHE.
        var result = InterpretWithState(state, version, [
            (0x4C, (1UL << 16) | (2UL << 24)), // PSMCT16.
            .. Sprite(6, Rgba(255, 0, 7, 128), 0, 4)
        ]);

        // With COLCLAMP=0, the +1 dither wraps red from 255 to 0 and brings blue to the next 5-bit step.
        Assert.Equal(firstBlue == 0 ? (byte)255 : (byte)0, result.DirectPixels[0]);
        Assert.Equal(firstBlue, result.DirectPixels[2]);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(2, 0, true)]
    [InlineData(2, 1, false)]
    [InlineData(10, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, false)]
    public void Interpret_DestinationAlphaControlsBothColorAndDepth(int psm, int datm, bool leftPasses)
    {
        var rightPasses = psm != 1 && datm == 1;
        var result = Interpret([
            (0x4C, (1UL << 16) | ((ulong)psm << 24)),
            (0x4E, 1UL << 32), // Mask depth during destination setup.
            (0x00, 0), // Point.
            (0x01, Rgba(16, 0, 0, 127)), (0x05, Xyz(0, 0)),
            (0x01, Rgba(16, 0, 0, 128)), (0x05, Xyz(2, 0)),
            (0x3B, 0x0000_0000_0000_00FFUL), // TEXA reverses the two expansion values.
            (0x4E, 32UL), // Give depth its own VRAM page and enable writes.
            (0x47, 0x3_4000UL | ((ulong)datm << 15)),
            (0x01, Rgba(24, 0, 0, 64)), (0x05, Xyz(0, 0)), (0x05, Xyz(2, 0))
        ]);

        Assert.Equal(leftPasses ? (byte)24 : (byte)16, result.DirectPixels[0]);
        Assert.Equal(rightPasses ? (byte)24 : (byte)16, result.DirectPixels[8]);
        Assert.Equal(psm == 1 ? 2L : 1L, result.Render.DestinationAlphaRejectedPixels);
        Assert.Equal(psm == 1 ? 0L : 1L, result.Render.DepthVramWrites);
    }

    [Theory]
    [InlineData(1, 0, 32)]
    [InlineData(2, 0, 0)]
    [InlineData(2, 128, 33)]
    [InlineData(10, 128, 33)]
    public void Interpret_DestinationBlendUsesStoredFormatInsteadOfTextureAlpha(int psm, byte alpha, byte expectedRed)
    {
        var result = Interpret([
            (0x4C, (1UL << 16) | ((ulong)psm << 24)),
            (0x4E, 1UL << 32),
            .. Sprite(6, Rgba(80, 0, 0, alpha), 0, 4),
            (0x3B, 0x0000_0000_0000_00FFUL),
            (0x42, 0x94), // (Cs - Cd) * Ad/128 + 0.
            .. Sprite(0x46, Rgba(112, 0, 0, 255), 0, 4)
        ]);

        Assert.Equal(expectedRed, result.DirectPixels[0]);
    }

    private static GsGifInterpretation Interpret(params (int Address, ulong Value)[] writes)
        => InterpretWithState([], 0, writes);

    private static GsGifInterpretation InterpretWithState(byte[] state, int stateVersion,
        (int Address, ulong Value)[] writes)
    {
        const int currentHeaderSize = 36;
        const int transferHeaderLength = 6;
        var headerLength = 8 + (state.Length == 0 ? 0 : currentHeaderSize + state.Length) + 8192;
        var gifLength = (writes.Length + 2) * 16;
        var dump = new byte[headerLength + transferHeaderLength + gifLength];
        if (state.Length != 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(dump, uint.MaxValue);
            BinaryPrimitives.WriteInt32LittleEndian(dump.AsSpan(4), currentHeaderSize);
            BinaryPrimitives.WriteInt32LittleEndian(dump.AsSpan(8), stateVersion);
            BinaryPrimitives.WriteInt32LittleEndian(dump.AsSpan(12), state.Length);
            state.CopyTo(dump, 8 + currentHeaderSize);
        }
        dump[headerLength + 1] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(dump.AsSpan(headerLength + 2), gifLength);

        var gif = dump.AsSpan(headerLength + transferHeaderLength);
        BinaryPrimitives.WriteUInt64LittleEndian(gif, (uint)(writes.Length + 1) | (1UL << 60));
        BinaryPrimitives.WriteUInt64LittleEndian(gif[8..], 0x0E); // Packed A+D.
        WriteRegister(gif[16..], 0x4C, 1UL << 16); // FRAME_1, 64-pixel pitch, PSMCT32.
        for (var index = 0; index < writes.Length; index++)
        {
            var (address, value) = writes[index];
            WriteRegister(gif[((index + 2) * 16)..], address, value);
        }

        return GsGifInterpreter.Interpret(GsDumpFile.Parse(dump), new GsGifInterpretOptions { Width = 4, Height = 4 });
    }

    private static (int, ulong)[] Sprite(ulong prim, ulong rgba, int left, int right)
        => [(0x00, prim), (0x01, rgba), (0x05, Xyz(left, 0)), (0x05, Xyz(right, 4))];

    private static ulong Rgba(byte r, byte g, byte b, byte a)
        => r | ((ulong)g << 8) | ((ulong)b << 16) | ((ulong)a << 24);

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
