// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     A vertex as a drawing kick sees it: its position in output pixels, its depth and the attributes latched
///     when it was written.
/// </summary>
/// <param name="X">Horizontal position in output pixels, after the offset and the output scale.</param>
/// <param name="Y">Vertical position in output pixels, after the offset and the output scale.</param>
/// <param name="Z">Depth, the register's unsigned value as a single.</param>
/// <param name="R">Red, 0 to 255.</param>
/// <param name="G">Green, 0 to 255.</param>
/// <param name="B">Blue, 0 to 255.</param>
/// <param name="A">Alpha in GS units, 128 meaning one.</param>
/// <param name="U">Normalised U for fixed coordinates, else S as written.</param>
/// <param name="V">Normalised V for fixed coordinates, else T as written.</param>
/// <param name="Q">1 for fixed coordinates, else the latched Q.</param>
/// <param name="Fog">The fog coefficient, 255 meaning no fog.</param>
/// <param name="NoKick">True when this vertex completes no primitive.</param>
internal readonly record struct GsVertex(
    float X,
    float Y,
    float Z,
    byte R,
    byte G,
    byte B,
    byte A,
    float U,
    float V,
    float Q,
    byte Fog,
    bool NoKick);

/// <summary>A decoded texture: four bytes a texel (red, green, blue, alpha in GS units), row 0 first.</summary>
/// <param name="Width">Texels in a row.</param>
/// <param name="Height">Rows.</param>
/// <param name="Rgba">The texels.</param>
internal sealed record GsTexture(int Width, int Height, byte[] Rgba)
{
    /// <summary>Original successive levels, beginning with level one, when supplied by the texture owner.</summary>
    internal IReadOnlyList<GsTexture> Mipmaps { get; init; } = [];
}

/// <summary>The frame buffer a draw writes.</summary>
/// <param name="Fbp">Its first block.</param>
/// <param name="Fbw">Its width in units of 64 pixels.</param>
/// <param name="Psm">Its pixel storage format.</param>
/// <param name="Fbmsk">The stored bits a draw must keep.</param>
internal readonly record struct GsFrameTarget(uint Fbp, uint Fbw, uint Psm, uint Fbmsk);

/// <summary>What the alpha test decided for a pixel.</summary>
internal enum GsAlphaOutcome
{
    /// <summary>The pixel passed: colour and depth are written.</summary>
    Pass,

    /// <summary>Failed, nothing is written.</summary>
    FailKeep,

    /// <summary>Failed, only the frame buffer is written.</summary>
    FailFramebufferOnly,

    /// <summary>Failed, only the depth buffer is written.</summary>
    FailZBufferOnly,

    /// <summary>Failed, only red, green and blue are written.</summary>
    FailRgbOnly
}

/// <summary>The scissor test's rectangle in output pixels, both ends included, already limited to the output.</summary>
/// <param name="X0">Leftmost column.</param>
/// <param name="Y0">Topmost row.</param>
/// <param name="X1">Rightmost column.</param>
/// <param name="Y1">Bottom row.</param>
internal readonly record struct GsScissorRect(int X0, int Y0, int X1, int Y1)
{
    /// <summary>True when no pixel can pass.</summary>
    public bool IsEmpty => X0 > X1 || Y0 > Y1;
}

/// <summary>The identity of a decoded texture in the interpreter's cache.</summary>
/// <param name="Tex0">The whole TEX0 value.</param>
/// <param name="Texa">TEXA when the texture's alpha depends on it, else 0.</param>
/// <param name="ClutGeneration">The look-up table snapshot's number when the texture uses it, else 0.</param>
internal readonly record struct GsTextureKey(ulong Tex0, ulong Texa, uint ClutGeneration);

/// <summary>What identifies a host-to-local image transfer.</summary>
/// <param name="Dbp">Destination base pointer, in blocks.</param>
/// <param name="Dbw">Destination buffer width, in units of 64 pixels.</param>
/// <param name="Dpsm">Destination pixel storage format.</param>
/// <param name="Width">Width of the rectangle in pixels.</param>
/// <param name="Height">Height of the rectangle in pixels.</param>
/// <param name="Dsax">Left edge of the rectangle in the destination buffer.</param>
/// <param name="Dsay">Top edge of the rectangle in the destination buffer.</param>
/// <param name="ExpectedBytes">The bytes the transfer carries.</param>
internal readonly record struct GsImageTransferShape(
    uint Dbp,
    uint Dbw,
    uint Dpsm,
    int Width,
    int Height,
    int Dsax,
    int Dsay,
    int ExpectedBytes);

/// <summary>A host-to-local transfer whose data is still arriving.</summary>
/// <param name="shape">What the transfer writes and how many bytes it carries.</param>
internal sealed class GsImageTransfer(GsImageTransferShape shape)
{
    /// <summary>What the transfer writes.</summary>
    public GsImageTransferShape Shape { get; } = shape;

    /// <summary>The transfer's data, zero where nothing has arrived.</summary>
    public byte[] Buffer { get; } = new byte[shape.ExpectedBytes];

    /// <summary>The bytes that have arrived.</summary>
    public int Received { get; set; }
}
