// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     The state one point or triangle draws with, and the pixels it has written so far with their bounds.
/// </summary>
internal sealed class GsDrawPass(
    GsDrawingContext context,
    GsFrameTarget target,
    GsTexture? texture,
    float[] depth,
    string probeLabel,
    bool textureEnabled,
    bool fogEnabled,
    bool blendEnabled,
    bool fixedCoordinates)
{
    /// <summary>The drawing context PRIM selected when the draw started.</summary>
    public GsDrawingContext Context { get; } = context;

    /// <summary>The frame buffer the draw writes.</summary>
    public GsFrameTarget Target { get; } = target;

    /// <summary>The resolved texture, or null when texturing is off.</summary>
    public GsTexture? Texture { get; } = texture;

    /// <summary>The screen-space depth buffer of the context's ZBUF.</summary>
    public float[] Depth { get; } = depth;

    /// <summary>The primitive label a pixel probe reports: "POINT" or "TRIANGLE".</summary>
    public string ProbeLabel { get; } = probeLabel;

    /// <summary>PRIM.IIP: true to interpolate vertex colour.</summary>
    public bool GouraudShading { get; init; }

    /// <summary>PRIM.TME.</summary>
    public bool TextureEnabled { get; } = textureEnabled;

    /// <summary>PRIM.FGE.</summary>
    public bool FogEnabled { get; } = fogEnabled;

    /// <summary>PRIM.ABE.</summary>
    public bool BlendEnabled { get; } = blendEnabled;

    /// <summary>PRIM.FST: true for UV coordinates, false for S, T and Q.</summary>
    public bool FixedCoordinates { get; } = fixedCoordinates;

    /// <summary>The context's TEX0.</summary>
    public ulong Tex0 => Context.Tex0;

    /// <summary>Pixels that reached the colour write stage.</summary>
    public long Pixels { get; private set; }

    /// <summary>Leftmost written column.</summary>
    public int MinX { get; private set; } = int.MaxValue;

    /// <summary>Topmost written row.</summary>
    public int MinY { get; private set; } = int.MaxValue;

    /// <summary>Rightmost written column.</summary>
    public int MaxX { get; private set; } = int.MinValue;

    /// <summary>Bottom written row.</summary>
    public int MaxY { get; private set; } = int.MinValue;

    /// <summary>Counts a pixel that reached the colour write stage and widens the bounds to include it.</summary>
    public void AddPixel(int x, int y)
    {
        Pixels++;
        MinX = Math.Min(MinX, x);
        MinY = Math.Min(MinY, y);
        MaxX = Math.Max(MaxX, x);
        MaxY = Math.Max(MaxY, y);
    }
}
