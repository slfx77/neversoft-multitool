using System.Text;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8CanvasMetricsTests
{
    [Fact]
    public void CanonicalBackdropArgumentsIdentifyViewport()
    {
        Assert.Equal((128, 160, 12000), P8CanvasMetrics.Read(ClassFile([0x11, 0, 128], [0x11, 0, 128])));
    }

    [Fact]
    public void ArithmeticCannotTurnAnUnrelatedLiteralIntoViewportWidth()
    {
        // First fill's real width is 128, while its last literal is 64.
        // A last-literal scan incorrectly accepts the second fill's width 64.
        Assert.Throws<InvalidDataException>(() => P8CanvasMetrics.Read(
            ClassFile([0x10, 64, 0x10, 64, 0x60], [0x10, 64])));
    }

    [Fact]
    public void BranchInsertedIntoFillArgumentsRejectsUnsupportedBytecode()
    {
        Assert.Throws<InvalidDataException>(() => P8CanvasMetrics.Read(
            ClassFile([0x11, 0, 128, 0xa7, 0, 3], [0x11, 0, 128])));
    }

    [Fact]
    public void DifferentWidthsAndTruncatedClassAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => P8CanvasMetrics.Read(ClassFile([0x11, 0, 128], [0x11, 0, 176])));
        Assert.Throws<InvalidDataException>(() =>
            P8CanvasMetrics.Read(ClassFile([0x11, 0, 128], [0x11, 0, 128])[..^1]));
    }

    [Fact]
    public void WideConstantRequiresItsFollowingReservedPoolSlot()
    {
        Assert.Throws<InvalidDataException>(() => P8CanvasMetrics.Read(
            [0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 45, 0, 2, 5, 0, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void ProjectionArithmeticCannotReplaceTheLiteralDivisor()
    {
        var data = ClassFile([0x11, 0, 128], [0x11, 0, 128]);
        var index = data.AsSpan().IndexOf(new byte[] { 0x11, 0x2e, 0xe0, 0x2a, 0xb4 });
        Assert.True(index > 0);
        data[index] = 0x10;
        data[index + 1] = 120;
        data[index + 2] = 0x60; // bipush 120; iadd
        Assert.Throws<InvalidDataException>(() => P8CanvasMetrics.Read(data));
    }

    internal static byte[] ClassFile(byte[] firstWidth, byte[] secondWidth)
    {
        using var stream = new MemoryStream();

        void U16(int value)
        {
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        void U32(int value)
        {
            U16(value >> 16);
            U16(value);
        }

        void Utf8(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            stream.WriteByte(1);
            U16(bytes.Length);
            stream.Write(bytes);
        }

        void Pair(int tag, int first, int second)
        {
            stream.WriteByte((byte)tag);
            U16(first);
            U16(second);
        }

        stream.Write([0xca, 0xfe, 0xba, 0xbe]);
        U16(0);
        U16(45);
        U16(19);
        Utf8("javax/microedition/lcdui/Graphics"); // 1
        stream.WriteByte(7);
        U16(1); // 2
        Utf8("fillRect");
        Utf8("(IIII)V"); // 3,4
        Pair(12, 3, 4);
        Pair(10, 2, 5); // 5,6
        Utf8("render");
        Utf8("(Ljavax/microedition/lcdui/Graphics;IIII)V");
        Utf8("Code"); // 7,8,9
        Utf8("inset");
        Utf8("I");
        Pair(12, 10, 11);
        Pair(9, 15, 12); // 10..13
        Utf8("Test");
        stream.WriteByte(7);
        U16(14); // 14,15
        Utf8("[S");
        Pair(12, 10, 16);
        Pair(9, 15, 17); // 16..18
        U16(0);
        U16(15);
        U16(0);
        U16(0);
        U16(0);
        U16(1); // header, interfaces, fields, methods
        U16(0);
        U16(7);
        U16(8);
        U16(1);
        U16(9);
        byte[] code =
        [
            0x03, 0x11, 0x2e, 0xe0, 0x2a, 0xb4, 0, 18, 0x04, 0x35, 0x68, 0x10, 8, 0x7a, 0x6c, 0x57,
            0x2b, 3, 3, .. firstWidth, 0x15, 9, 0x2a, 0xb4, 0, 13, 0x64, 0xb6, 0, 6,
            0x2b, 3, 0x15, 9, .. secondWidth, 0x11, 0, 160, 0x15, 9, 0x64, 0xb6, 0, 6, 0xb1
        ];
        U32(12 + code.Length);
        U16(8);
        U16(10);
        U32(code.Length);
        stream.Write(code);
        U16(0);
        U16(0);
        U16(0);
        return stream.ToArray();
    }
}