using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2GeomDrawTagTests
{
    [Theory]
    [InlineData(80)]
    [InlineData(82)]
    [InlineData(84)]
    public void CompleteBillboardDrawOverridesSetupWithItsPreservedPre(int dispatch)
    {
        var bytes = Draw(dispatch);
        var context = new Ps2GeomGsContext { Present = GsRegisterMask.Prim | GsRegisterMask.Tex0, Prim = 0, Tex0 = 0xABC };
        Ps2GeomDrawTag.Apply(ref context, bytes, 0, bytes.Length);
        Assert.Equal(0x7CUL, context.Prim);
        Assert.Equal(0x7CUL, context.DrawPrimTemplate);
        Assert.True((context.Present & GsRegisterMask.Prim) != 0);
        Assert.Equal(0xABCUL, context.Tex0);
        Assert.Equal(dispatch, context.DrawDispatch);
        Assert.Null(context.DrawSingleSided);

        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(bytes, 0, bytes.Length);
        Assert.True(scan.HasValue);
        Assert.Equal(0x7CUL, scan.Value.Context.Prim);
        var direct = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(bytes, 0, bytes.Length);
        Assert.Equal(scan.Value.Context, direct);
    }

    [Theory]
    [InlineData(58)]
    [InlineData(60)]
    [InlineData(62)]
    [InlineData(70)]
    [InlineData(72)]
    public void RuntimeDependentProjectionRetainsTemplateAndWithdrawsPriorEffectivePrim(int dispatch)
    {
        var bytes = Draw(dispatch);
        var scan = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(bytes, 0, bytes.Length);
        Assert.True(scan.HasValue);
        Assert.True(scan.Value.HasRegisters);
        var merged = scan.Value.MergeWith(new Ps2GeomGsContext
        {
            Present = GsRegisterMask.Prim | GsRegisterMask.Tex0,
            Prim = 0x7C,
            Tex0 = 0xABC,
            DrawPrimTemplate = 0x7C,
            DrawSingleSided = true
        });
        Assert.Equal(0x7CUL, merged.DrawPrimTemplate);
        Assert.Equal(GsRegisterMask.Tex0, merged.Present);
        Assert.Equal(0UL, merged.Prim);
        Assert.Equal(0xABCUL, merged.Tex0);
        Assert.Equal(dispatch == 60 ? false : (bool?)null, merged.DrawSingleSided);
        Assert.Equal(dispatch, merged.DrawDispatch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Slot60RetainsExactSingleSidedFlagAndIgnoresUnusedRegisterNibbles(bool singleSided)
    {
        var bytes = Draw(60, singleSided: singleSided);
        // NREG=3 consumes only the low 12 bits; source packets use the remaining word as data.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 0x3F800412);
        var context = default(Ps2GeomGsContext);
        Ps2GeomDrawTag.Apply(ref context, bytes, 0, bytes.Length);
        Assert.Equal(0x7CUL, context.DrawPrimTemplate);
        Assert.Equal(singleSided, context.DrawSingleSided);
        Assert.Equal(GsRegisterMask.None, context.Present);
    }

    [Fact]
    public void AttributesAfterMscalCannotCompleteThePreviousTemplate()
    {
        var bytes = Draw(80);
        // The last attribute is V4_32 NUM4. Close the MSCAL before its upload.
        var geometry = FindCommand(bytes, 0x6C, 4);
        var split = bytes[..geometry].Concat(new byte[] { 8, 0, 0, 0x14 }).Concat(bytes[geometry..]).ToArray();
        var context = default(Ps2GeomGsContext);
        Ps2GeomDrawTag.Apply(ref context, split, 0, split.Length);
        Assert.Null(context.DrawPrimTemplate);
        Assert.False(context.InvalidatesPrim);
        Assert.Equal(GsRegisterMask.None, context.Present);
    }

    [Theory]
    [InlineData(0x14, 0x60)]
    [InlineData(0x15, 8)]
    [InlineData(0x17, 0)]
    public void ForeignMicroprogramEntryCannotClaimTheAuditedKick(int command, int immediate)
    {
        var bytes = Draw(80);
        bytes[^4] = (byte)immediate;
        bytes[^1] = (byte)command;
        var context = default(Ps2GeomGsContext);
        Ps2GeomDrawTag.Apply(ref context, bytes, 0, bytes.Length);
        Assert.Null(context.DrawPrimTemplate);
        Assert.Equal(GsRegisterMask.None, context.Present);
    }

    [Fact]
    public void UnclassifiedFollowingDrawWithdrawsAnEarlierBillboardPrim()
    {
        var first = Draw(80);
        var second = Draw(80);
        var tag = BinaryPrimitives.ReadUInt32LittleEndian(second.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(12), (tag & ~0x7FFu) | 90u);
        var combined = first.Concat(second).ToArray();
        var context = default(Ps2GeomGsContext);
        Ps2GeomDrawTag.Apply(ref context, combined, 0, combined.Length);
        Assert.Null(context.DrawPrimTemplate);
        Assert.Null(context.DrawSingleSided);
        Assert.True(context.InvalidatesPrim);
        Assert.Null(context.DrawDispatch);
        Assert.Equal(GsRegisterMask.None, context.Present & GsRegisterMask.Prim);
    }

    [Fact]
    public void GeometryPayloadResemblingATagCannotPublishPrimitiveState()
    {
        var bytes = Draw(80);
        var payload = bytes.AsSpan(8, 16).ToArray();
        var fake = new byte[76];
        fake[0] = 3;
        fake[1] = 1;
        fake[3] = 1; // STCYCL(3,1)
        fake[4] = 6;
        fake[5] = 0xC0;
        fake[6] = 4; // Four positions, not a NUM1 tag upload.
        fake[7] = 0x6C;
        payload.CopyTo(fake, 8);
        fake[72] = 8;
        fake[75] = 0x14;
        var context = default(Ps2GeomGsContext);
        Ps2GeomDrawTag.Apply(ref context, fake, 0, fake.Length);
        Assert.Null(context.DrawPrimTemplate);
        Assert.Equal(GsRegisterMask.None, context.Present);
    }

    [Fact]
    public void LaterOrdinaryMscalCannotInheritABillboardEffectivePrim()
    {
        var billboard = Draw(84);
        var ordinary = Draw(60);
        var first = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(billboard, 0, billboard.Length);
        var second = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(ordinary, 0, ordinary.Length);
        Assert.True(first.HasValue);
        Assert.True(second.HasValue);
        var merged = second.Value.MergeWith(first.Value.MergeWith(default));
        Assert.Equal(GsRegisterMask.None, merged.Present & GsRegisterMask.Prim);
        Assert.Equal(0x7CUL, merged.DrawPrimTemplate);

        var combined = billboard.Concat(ordinary).ToArray();
        var direct = Ps2GeomVifVertexDecoder.ExtractGsContextFromVif(combined, 0, combined.Length);
        Assert.Equal(GsRegisterMask.None, direct.Present & GsRegisterMask.Prim);
        Assert.Null(direct.DrawSingleSided);
    }

    private static int FindCommand(byte[] data, byte command, byte count)
    {
        for (var offset = 0; offset < data.Length; offset = Ps2GeomVifVertexDecoder.VifNextCode(data, offset, data.Length))
        {
            if (data[offset + 3] == command && data[offset + 2] == count)
            {
                return offset;
            }
        }
        throw new InvalidOperationException("Fixture command not found.");
    }

    private static byte[] Draw(int dispatch, bool singleSided = false)
    {
        var registers = dispatch switch { 58 => 2, 70 => 4, _ => 3 };
        var billboard = dispatch is 80 or 82 or 84;
        var bytes = new List<byte>();
        Code(1, (ushort)(0x100 | registers));
        Code(0x6C, 0xC006, 1);
        Word(0x34C08004);
        Word(((uint)registers << 28) | (0x7Cu << 15) | 0x4000u | (uint)dispatch | (singleSided ? 0x800u : 0));
        Word(registers switch { 2 => 0x41u, 4 => 0x41F2u, _ when billboard => 0x512u, _ => 0x412u });
        Word((uint)(4 * registers));
        for (var lane = 1; lane <= registers; lane++)
        {
            byte command;
            var size = 0;
            if (lane == registers)
            {
                if (!billboard)
                {
                    Code(5, 1);
                }
                command = billboard ? (byte)0x6C : (byte)0x6D;
                size = billboard ? 64 : 32;
            }
            else if (registers >= 3 && lane == 1)
            {
                command = 0x64;
                size = 32;
            }
            else if (registers == 4 && lane == 2)
            {
                command = 0x69;
                size = 24;
            }
            else
            {
                command = 0x6E;
                size = 16;
            }
            Code(command, (ushort)(0x8006 + lane), 4);
            bytes.AddRange(new byte[size]);
        }
        Code(5, 0);
        Code(0x14, 8);
        return bytes.ToArray();

        void Code(byte command, ushort immediate, byte count = 0)
        {
            bytes.Add((byte)immediate);
            bytes.Add((byte)(immediate >> 8));
            bytes.Add(count);
            bytes.Add(command);
        }
        void Word(uint value) => bytes.AddRange(BitConverter.GetBytes(value));
    }
}
