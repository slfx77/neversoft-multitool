// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Everything one replay owns, shared by the interpreter and its collaborators: the options and output size, the
///     audits, the register model, local memory, the caches and the counters.
/// </summary>
internal sealed class GsReplayState
{
    /// <summary>The options the replay was started with.</summary>
    internal GsGifInterpretOptions Options { get; }

    /// <summary>
    ///     The output picture's width in pixels: the drawable area and the row length of every depth buffer.
    /// </summary>
    internal int Width { get; }

    /// <summary>The output picture's height in pixels.</summary>
    internal int Height { get; }

    /// <summary>The factor from window coordinates to output pixels, horizontally.</summary>
    internal float ScaleX { get; }

    /// <summary>The factor from window coordinates to output pixels, vertically.</summary>
    internal float ScaleY { get; }

    /// <summary>The GIF stream audit: tags, register writes and vertex writes.</summary>
    internal GsGifAudit Gif { get; } = new();

    /// <summary>The render audit: draws, pixels, textures, transfers, frame buffers and the display.</summary>
    internal GsRenderAudit Render { get; } = new();

    /// <summary>The presented picture, four bytes a pixel: opaque black until the display part composes it.</summary>
    internal byte[] Output { get; }

    /// <summary>The busiest render target as it stood before presentation, or null until the replay ends.</summary>
    internal byte[]? DirectPixels { get; set; }

    /// <summary>The GS register model.</summary>
    internal GsRegisters Regs { get; } = new();

    /// <summary>The GS's local memory.</summary>
    internal Ps2GsVram Vram { get; } = new();

    /// <summary>What each frame buffer shows, kept apart by base, width and format.</summary>
    internal GsRenderTargetCache Targets { get; } = new();

    /// <summary>The vertices of the primitive being assembled.</summary>
    internal List<GsVertex> Queue { get; } = [];

    /// <summary>Decoded textures; a null value remembers that a texture could not be decoded.</summary>
    internal Dictionary<GsTextureKey, GsTexture?> Textures { get; } = [];

    /// <summary>The texture dumps already handed to the sink in this replay.</summary>
    internal HashSet<string> DumpedTextures { get; } = new(StringComparer.Ordinal);

    /// <summary>How often each TEX0 value was written.</summary>
    internal Dictionary<ulong, long> Tex0Writes { get; } = [];

    /// <summary>How many vertices were written while each TEX0 value was current; returned with the result.</summary>
    internal Dictionary<ulong, long> XyzByTex0 { get; } = [];

    /// <summary>One depth value for each output pixel, for each depth buffer a draw has used.</summary>
    internal Dictionary<ulong, float[]> DepthBuffers { get; } = [];

    /// <summary>The material buckets, by material key.</summary>
    internal Dictionary<string, GsMaterialTally> Materials { get; } = new(StringComparer.Ordinal);

    /// <summary>The missing-texture tallies, by TEX0 value and frame buffer key.</summary>
    internal Dictionary<string, GsMissingTextureTally> MissingTextures { get; } = new(StringComparer.Ordinal);

    /// <summary>The alpha-failure tallies, by TEX0 value, frame buffer key and failure outcome.</summary>
    internal Dictionary<string, GsAlphaFailureTally> AlphaFailures { get; } = new(StringComparer.Ordinal);

    /// <summary>The host-to-local transfer whose data is arriving, or null.</summary>
    internal GsImageTransfer? Transfer { get; set; }

    /// <summary>The number of vertical syncs seen so far.</summary>
    internal int Vsync { get; set; }

    /// <summary>Counts material draws; the first is 1.</summary>
    internal long DrawSequence { get; set; }

    /// <summary>
    ///     The target of the last render-target snapshot taken on a change of target; all ones before the first.
    /// </summary>
    internal ulong LastSavedTarget { get; set; } = ulong.MaxValue;

    /// <summary>Creates the state of one replay with the given options.</summary>
    internal GsReplayState(GsGifInterpretOptions options)
    {
        Options = options;
        Width = options.Width;
        Height = options.Height;
        ScaleX = options.CoordinateScaleX;
        ScaleY = options.CoordinateScaleY;
        Output = NewOpaqueBlackPicture(Width, Height);
        Render.Width = Width;
        Render.Height = Height;
        Render.CoordinateScaleX = ScaleX;
        Render.CoordinateScaleY = ScaleY;
    }

    /// <summary>A picture of the given size, every pixel black with alpha 255.</summary>
    internal static byte[] NewOpaqueBlackPicture(int width, int height)
    {
        var picture = new byte[width * height * 4];
        for (var alpha = 3; alpha < picture.Length; alpha += 4)
        {
            picture[alpha] = 255;
        }

        return picture;
    }

    /// <summary>
    ///     Decodes a context's SCISSOR register into output pixels, both ends included and limited to the output.
    ///     SCAX0 is bits 0 to 10, SCAX1 bits 16 to 26, SCAY0 bits 32 to 42 and SCAY1 bits 48 to 58. The first edge
    ///     is floor(start x scale) and the last ceil((end + 1) x scale) - 1. A register value of zero means the whole
    ///     output, kept from the earlier interpreter instead of the single pixel the hardware would allow.
    /// </summary>
    internal GsScissorRect ScissorRect(GsDrawingContext context)
    {
        var raw = context.Scissor;
        if (raw == 0)
        {
            return new GsScissorRect(0, 0, Width - 1, Height - 1);
        }

        var scax0 = GsBits.Field(raw, 0, 11);
        var scax1 = GsBits.Field(raw, 16, 11);
        var scay0 = GsBits.Field(raw, 32, 11);
        var scay1 = GsBits.Field(raw, 48, 11);
        var x0 = (int)MathF.Floor(scax0 * ScaleX);
        var y0 = (int)MathF.Floor(scay0 * ScaleY);
        var x1 = (int)MathF.Ceiling((scax1 + 1) * ScaleX) - 1;
        var y1 = (int)MathF.Ceiling((scay1 + 1) * ScaleY) - 1;
        return new GsScissorRect(
            LimitToOutput(x0, Width - 1),
            LimitToOutput(y0, Height - 1),
            LimitToOutput(x1, Width - 1),
            LimitToOutput(y1, Height - 1));
    }

    /// <summary>Limits a pixel coordinate to 0 .. <paramref name="last" />; 0 wins when the range is empty.</summary>
    private static int LimitToOutput(int value, int last)
    {
        if (value > last)
        {
            value = last;
        }

        return value < 0 ? 0 : value;
    }
}
