// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A flat face's colour word keeps its fourth byte as the packet's command byte, and the tag writer ORs in the
///     command the face flags select (and the ABE bit for a semi-transparent face). A byte with no bit outside that
///     command draws the selected command; a bit outside it changes the primitive and is refused.
/// </summary>
public sealed class PsxFlatCommandByteTests
{
    private const ushort TexturedQuad = PsxFaceFlags.TexturePayload;
    private const ushort SemiTransparentTexturedQuad = PsxFaceFlags.TexturePayload | PsxFaceFlags.SemiTransparent;
    private const ushort UntexturedTriangle = PsxFaceFlags.TriangleBit;

    /// <summary>An opaque flat textured quad selects 0x2C.</summary>
    /// <param name="mode">The colour word's fourth byte.</param>
    /// <param name="supported">Whether the byte ORed with 0x2C still draws 0x2C.</param>
    [Theory]
    // THPS1 skvans_t stores zero on every face.
    [InlineData(0x00, true)]
    [InlineData(0x2C, true)]
    [InlineData(0x24, true)]
    [InlineData(0x08, true)]
    // The raw-texture bit would skip the colour modulation.
    [InlineData(0x2D, false)]
    // The ABE bit would blend a face the flags draw opaque.
    [InlineData(0x2E, false)]
    [InlineData(0x40, false)]
    public void AnOpaqueTexturedQuadDrawsItsCommandWhenTheByteAddsNoOtherBit(byte mode, bool supported)
    {
        var face = Face(TexturedQuad, quad: true, textured: true, semiTransparent: false, mode);

        Assert.Equal(supported, PsxV3PacketAttributes.HasSupportedSourcePacket(face, null));
    }

    /// <summary>A semi-transparent face selects 0x2E; it may store its command with or without the ABE bit.</summary>
    /// <param name="mode">The colour word's fourth byte.</param>
    /// <param name="supported">Whether the byte ORed with 0x2E still draws 0x2E.</param>
    [Theory]
    [InlineData(0x00, true)]
    [InlineData(0x2C, true)]
    [InlineData(0x2E, true)]
    [InlineData(0x2F, false)]
    public void ASemiTransparentTexturedQuadMayStoreTheAbeBit(byte mode, bool supported)
    {
        var face = Face(SemiTransparentTexturedQuad, quad: true, textured: true, semiTransparent: true, mode);

        Assert.Equal(supported, PsxV3PacketAttributes.HasSupportedSourcePacket(face, null));
    }

    /// <summary>An untextured triangle selects 0x20; a quad or texture bit would draw another primitive.</summary>
    /// <param name="mode">The colour word's fourth byte.</param>
    /// <param name="supported">Whether the byte ORed with 0x20 still draws 0x20.</param>
    [Theory]
    [InlineData(0x00, true)]
    [InlineData(0x20, true)]
    [InlineData(0x28, false)]
    [InlineData(0x24, false)]
    public void AnUntexturedTriangleRefusesABytePickingAnotherPrimitive(byte mode, bool supported)
    {
        var face = Face(UntexturedTriangle, quad: false, textured: false, semiTransparent: false, mode);

        Assert.Equal(supported, PsxV3PacketAttributes.HasSupportedSourcePacket(face, null));
    }

    private static PsxFace Face(ushort flags, bool quad, bool textured, bool semiTransparent, byte mode) => new()
    {
        Flags = flags,
        IsQuad = quad,
        IsTextured = textured,
        IsGouraud = false,
        IsSemiTransparent = semiTransparent,
        Index0 = 0,
        Index1 = 1,
        Index2 = 2,
        Index3 = quad ? 3u : 0u,
        R = 128,
        G = 128,
        B = 128,
        Mode = mode
    };
}
