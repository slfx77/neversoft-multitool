using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Perspective depth of the captured retail THPS3 PS2 Foundry WORLD camera.</summary>
internal sealed class RwBspGsDepth
{
    // RwCamera +0x8C/+0x90 in a retail Foundry save, with PSMZ16S and the scripted 12/20000 planes.
    // Use the stored results of SLUS_200.13's 0x22CD50–0x22CDC0 calculation to retain its rounding.
    private const float ReciprocalScale = 786734.6875f;
    private const float Offset = -32.779296875f;

    private RwBspGsDepth(Thps3Ps2ClipDistances clips) => Clips = clips;

    internal Thps3Ps2ClipDistances Clips { get; }

    internal static RwBspGsDepth? FromFoundryClipDistances(Thps3Ps2ClipDistances? clips) =>
        clips is { Near: 12f, Far: 20000f } foundry ? new RwBspGsDepth(foundry) : null;

    /// <summary>Projects a vertex after clipping. XYZF2 discards the four fractional bits emitted by VU FTOI4.</summary>
    internal uint ProjectVertex(float forwardDistance)
    {
        if (!(forwardDistance >= Clips.Near && forwardDistance <= Clips.Far))
            throw new ArgumentOutOfRangeException(nameof(forwardDistance));

        return (uint)(ReciprocalScale * (1f / forwardDistance) + Offset);
    }
}
