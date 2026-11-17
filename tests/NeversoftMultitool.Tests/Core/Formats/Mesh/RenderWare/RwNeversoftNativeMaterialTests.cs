using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Checks the original variable AF01 file layout independently of runtime slot stride or blend guesses.</summary>
public sealed class RwNeversoftNativeMaterialTests
{
    private static readonly byte[] PassHeader = [1, 1, 0x18, 0];
    /// <summary>Whole register bits, both slots and disabled source parameters survive without borrowing source bytes.</summary>
    [Fact]
    public void CompleteVariableSlotsRetainEveryDeclaredField()
    {
        var bytes = Payload(secondTexture: true);
        Assert.True(RwNeversoftMaterialPayload.TryReadNative(bytes, 0x310, out var value, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.NotNull(value);
        Assert.Null(reason);
        Assert.Equal(4000u, value.Header0);
        Assert.Equal(17u, value.Header1);
        Assert.Equal(18u, value.Header2);
        Assert.Equal(19u, value.Header3);
        Assert.Equal((byte)0x18, value.PassHeader2);
        Assert.Equal(0xFEDCBA9876543210UL, value.Slot0.GsAlpha);
        Assert.Equal(0x0123456789ABCDEFUL, value.Slot1.GsAlpha);
        Assert.Equal(0xFFC8B080u, value.Slot0.Color0);
        Assert.Equal(0xDDCCBBAAu, value.Slot0.Color1);
        Assert.Equal(0x87654321u, value.Slot0.Color2);
        Assert.Equal(0x12345678u, value.Slot0.Color3);
        Assert.NotNull(value.Slot0.Texture);
        Assert.NotNull(value.Slot1.Texture);
        Assert.Equal("first.png", value.Slot0.Texture.Name);
        Assert.Equal("second.png", value.Slot1.Texture.Name);
        Assert.Equal(0x1122u, value.Slot0.Texture.Sampler.RawWord);
        Assert.Equal(new Vector4(1, 2, 3, 4), value.Slot0.Texture.Parameters0);
        Assert.Equal(new Vector4(5, 6, 7, 8), value.Slot0.Texture.Parameters1);
        Assert.Equal(0x30303030u, value.Slot0.Texture.Plugin!.Word0);
        Array.Fill(bytes, (byte)0);
        Assert.Equal("first.png", value.Slot0.Texture.Name);
        Assert.Equal(0xFEDCBA9876543210UL, value.Slot0.GsAlpha);
    }

    /// <summary>An absent second texture still retains its complete color and alpha declaration.</summary>
    [Fact]
    public void UntexturedSecondSlotIsNotInventedAsAnActivePass()
    {
        Assert.True(RwNeversoftMaterialPayload.TryReadNative(Payload(), 0x310, out var value, out _,
            TestContext.Current.CancellationToken));
        Assert.NotNull(value);
        Assert.Null(value.Slot1.Texture);
        Assert.Equal(0u, value.Slot1.Color0);
        Assert.Equal(0x0123456789ABCDEFUL, value.Slot1.GsAlpha);
    }

    /// <summary>Every physically truncated prefix refuses without partial metadata publication.</summary>
    [Fact]
    public void EveryTruncatedPrefixRefuses()
    {
        var bytes = Payload(secondTexture: true);
        for (var size = 0; size < bytes.Length; size++)
        {
            Assert.False(RwNeversoftMaterialPayload.TryReadNative(bytes.AsSpan(0, size), 0x310,
                out var value, out var reason, TestContext.Current.CancellationToken));
            Assert.Null(value);
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    /// <summary>Unknown library, missing pass object, animation table and trailing fields remain explicit refusals.</summary>
    /// <param name="variant">The independently mutated declaration.</param>
    [Theory]
    [InlineData("library")]
    [InlineData("presence")]
    [InlineData("animation-table")]
    [InlineData("trailing")]
    [InlineData("texture-size")]
    [InlineData("texture-type")]
    [InlineData("texture-library")]
    public void UnknownOrMalformedDeclarationsRefuse(string variant)
    {
        var bytes = Payload();
        if (variant == "presence")
        {
            bytes[16] = 0;
        }
        else if (variant == "animation-table")
        {
            bytes[^1] = 1;
        }
        else if (variant == "trailing")
        {
            bytes = [.. bytes, 0];
        }
        else if (variant == "texture-size")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), uint.MaxValue);
        }
        else if (variant == "texture-type")
        {
            bytes[48] = 7;
        }
        else if (variant == "texture-library")
        {
            bytes[56] = 0;
        }
        Assert.False(RwNeversoftMaterialPayload.TryReadNative(bytes, variant == "library" ? 0x34000u : 0x310u,
            out var value, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(value);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Caller cancellation is not reclassified as a supported or malformed material.</summary>
    [Fact]
    public void CancellationEscapesBeforePublication()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            RwNeversoftMaterialPayload.TryReadNative(Payload(), 0x310, out _, out _, cancellation.Token));
    }

    /// <summary>Authors file fields directly, not a copy of the parser or runtime80-byte slot layout.</summary>
    private static byte[] Payload(bool secondTexture = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(4000u); writer.Write(17u); writer.Write(18u); writer.Write(19u);
        writer.Write((byte)1);
        writer.Write(PassHeader);
        Pass(writer, 0xFEDCBA9876543210UL, "first.png");
        Pass(writer, 0x0123456789ABCDEFUL, secondTexture ? "second.png" : null);
        writer.Write((byte)0);
        return stream.ToArray();
    }

    /// <summary>Writes all original slot fields and an optional bounded texture branch.</summary>
    private static void Pass(BinaryWriter writer, ulong alpha, string? name)
    {
        writer.Write(name is null ? 0u : 0xFFC8B080u);
        writer.Write(0xDDCCBBAAu); writer.Write(0x87654321u); writer.Write(0x12345678u);
        writer.Write(alpha);
        writer.Write((byte)(name is null ? 0 : 1));
        if (name is null)
        {
            return;
        }
        writer.Write((byte)0); writer.Write((byte)0);
        var words = new byte[28];
        words.AsSpan(0, 12).Fill((byte)'0');
        var texture = Chunk(6, [.. Chunk(1, [0x22, 0x11, 0, 0]),
            .. Chunk(2, Encoding.ASCII.GetBytes(name + '\0')), .. Chunk(2, [0]),
            .. Chunk(3, Chunk(0x0294AF01, words))]);
        writer.Write(texture);
        writer.Write((byte)0);
        for (var value = 1; value <= 8; value++)
        {
            writer.Write((float)value);
        }
    }

    /// <summary>Frames independently authored bytes with a known-library RW chunk header.</summary>
    private static byte[] Chunk(uint type, byte[] payload)
    {
        var result = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, type);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0x310);
        payload.CopyTo(result, 12);
        return result;
    }
}
