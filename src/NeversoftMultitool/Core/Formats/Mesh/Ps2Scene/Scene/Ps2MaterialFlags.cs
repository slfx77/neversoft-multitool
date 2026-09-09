using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

/// <summary>
///     Material flags from THUG source material.h.
/// </summary>
[Flags]
public enum Ps2MaterialFlags : uint
{
    UvWibble = 1 << 0,
    VcWibble = 1 << 1,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the Textured bit from THUG material.h; material records retain the raw uint flag word.")]
    Textured = 1 << 2,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the Environment bit from THUG material.h; material records retain the raw uint flag word.")]
    Environment = 1 << 3,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the Decal bit from THUG material.h; material records retain the raw uint flag word.")]
    Decal = 1 << 4,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the Smooth bit from THUG material.h; material records retain the raw uint flag word.")]
    Smooth = 1 << 5,
    Transparent = 1 << 6,
    AnimatedTexture = 1 << 11,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the IgnoreVertexAlpha bit from THUG material.h; material records retain the raw uint flag word.")]
    IgnoreVertexAlpha = 1 << 12
}
