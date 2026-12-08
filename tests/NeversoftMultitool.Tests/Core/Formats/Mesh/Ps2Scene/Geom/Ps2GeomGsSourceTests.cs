using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2GeomGsSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteAdEnvelopeRetainsSourceOnlyWritesEvenWithoutPre(bool pre)
    {
        var data = Block(pre, 0x155, (0x1A, 0), (0x1B, 0x60), (0x4E, 0x100000000));
        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, data.Length);
        Assert.True(scan.HasValue);
        var context = scan.Value.MergeWith(default);

        Assert.True((context.Present & GsRegisterMask.Prmodecont) != 0);
        Assert.True((context.Present & GsRegisterMask.Prmode) != 0);
        Assert.True((context.Present & GsRegisterMask.Zbuf1) != 0);
        Assert.Equal(0UL, context.Prmodecont);
        Assert.Equal(0x60UL, context.Prmode);
        Assert.Equal(0x100000000UL, context.Zbuf1);
        Assert.Equal(pre, (context.Present & GsRegisterMask.Prim) != 0);
        Assert.Equal(pre ? 0x155UL : 0UL, context.Prim);

        var direct = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(data, 0, data.Length);
        Assert.Equal(context, direct);
    }

    [Fact]
    public void ExplicitPrimWriteOverridesGifPreAndZeroIsNotMissing()
    {
        var data = Block(true, 0x155, (0x00, 0), (0x4C, 0));
        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, data.Length);

        Assert.True(scan.HasValue);
        Assert.True((scan.Value.Present & GsRegisterMask.Prim) != 0);
        Assert.Equal(0UL, scan.Value.Context.Prim);
        Assert.True((scan.Value.Present & GsRegisterMask.Frame1) != 0);
        Assert.Equal(0UL, scan.Value.Context.Frame1);
    }

    [Fact]
    public void LaterTextureOnlySetupPreservesObservedPrimitiveAndDepthState()
    {
        var first = Block(true, 0x155, (0x4E, 0x100000001));
        var second = Block(false, 0, (0x06, 0xABC));
        var firstScan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(first, 0, first.Length);
        var secondScan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(second, 0, second.Length);
        Assert.True(firstScan.HasValue);
        Assert.True(secondScan.HasValue);
        var merged = secondScan.Value.MergeWith(firstScan.Value.MergeWith(default));

        Assert.Equal(0x155UL, merged.Prim);
        Assert.Equal(0x100000001UL, merged.Zbuf1);
        Assert.Equal(0xABCUL, merged.Tex0);
        Assert.Equal(GsRegisterMask.Prim | GsRegisterMask.Zbuf1 | GsRegisterMask.Tex0, merged.Present);
        Assert.Equal(GsRegisterMask.None, merged.Present & GsRegisterMask.Texa);
    }

    [Theory]
    [InlineData(0x000000030000000EUL, true)]
    [InlineData(0x000000020000000EUL, false)]
    [InlineData(0x000000030000001EUL, false)]
    [InlineData(0x800000030000000EUL, false)]
    public void RetailSetupDescriptorOnlyAllowsMatchingRepeatedCount(ulong descriptor, bool recognized)
    {
        var data = Block(false, 0, (0x06, 0xABC), (0x4E, 0x100000001), (0x45, 0));
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(12), descriptor);

        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, data.Length);
        Assert.True(scan.HasValue);
        var expected = GsRegisterMask.Tex0 | (recognized ? GsRegisterMask.Zbuf1 | GsRegisterMask.Dthe : GsRegisterMask.None);
        var context = scan.Value.MergeWith(default);
        Assert.Equal(expected, context.Present);
        Assert.Equal(0xABCUL, context.Tex0);
        Assert.Equal(recognized ? 0x100000001UL : 0UL, context.Zbuf1);
        Assert.Equal(0UL, context.Dthe);
        var direct = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(data, 0, data.Length);
        Assert.Equal(expected, direct.Present);
        Assert.Equal(0xABCUL, direct.Tex0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void UnrecognizedTagDoesNotTurnGeometryWordsIntoNewRegisterState(int corruption)
    {
        var data = Block(true, 0x155, (0x00, 0));
        var tag = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(4));
        switch (corruption)
        {
            case 0: tag ^= 1; break; // NLOOP disagrees with the complete block.
            case 1: tag |= 1UL << 58; break; // REGLIST is not packed A+D.
            default: data[12] = 0; break; // Not the A+D descriptor.
        }
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(4), tag);

        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, data.Length);

        Assert.True(scan.HasValue); // Retain the legacy empty-setup/inheritance distinction.
        Assert.False(scan.Value.HasRegisters);
        var direct = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(data, 0, data.Length);
        Assert.Equal(GsRegisterMask.None, direct.Present);
    }

    [Fact]
    public void StandalonePositionTripleWithZeroZDoesNotBecomePrim()
    {
        var data = new byte[16];
        data[2] = 1;
        data[3] = 0x68;
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), 100f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), 200f);

        Assert.Null(Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, data.Length));
    }

    [Fact]
    public void LegacyLookingWordDoesNotAuthorizeUnframedPrimitiveOrDepthWords()
    {
        var framed = Block(false, 0, (0x06, 0xABC), (0x00, 0x123), (0x4E, 0x456));
        var standalone = framed[20..];
        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(standalone, 0, standalone.Length);

        Assert.True(scan.HasValue);
        Assert.Equal(GsRegisterMask.Tex0, scan.Value.Present);
        Assert.Equal(0xABCUL, scan.Value.Context.Tex0);
        var merged = scan.Value.MergeWith(new Ps2GeomGsContext
        {
            Present = GsRegisterMask.Prim | GsRegisterMask.Zbuf1,
            Prim = 0x99,
            Zbuf1 = 0x88
        });
        Assert.Equal(0x99UL, merged.Prim);
        Assert.Equal(0x88UL, merged.Zbuf1);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(35)]
    public void NativePresenceCannotBorrowRegistersFromFollowingBatch(int batchEnd)
    {
        var data = Block(true, 0x155, (0x4C, 0x12345678));

        Assert.Null(Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, 0, batchEnd));
        var legacy = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(data, 0, batchEnd);
        Assert.Equal(GsRegisterMask.None, legacy.Present);
    }

    private static byte[] Block(bool pre, ulong prim, params (uint Register, ulong Value)[] writes)
    {
        var bytes = new byte[24 + writes.Length * 12];
        bytes[2] = 1;
        bytes[3] = 0x6C;
        var tag = (ulong)(uint)writes.Length | (1UL << 60);
        if (pre)
        {
            tag |= (1UL << 46) | (prim << 47);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(4), tag);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(12), 0xE);
        bytes[22] = checked((byte)writes.Length);
        bytes[23] = 0x68;
        for (var index = 0; index < writes.Length; index++)
        {
            var offset = 24 + index * 12;
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset), writes[index].Value);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 8), writes[index].Register);
        }
        return bytes;
    }
}
