// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The two surface-effect routines a build may run on one region.</summary>
[Flags]
internal enum PsxSurfaceEffectKinds
{
    /// <summary>Neither routine.</summary>
    None = 0,

    /// <summary>The colour-pulse routine (M3d_PreprocessPulsingColours in the THPS2 prototype).</summary>
    Pulses = 1,

    /// <summary>The texture-wibble routine (M3d_PreprocessWibblyTextures in the THPS2 prototype).</summary>
    Wibbles = 2
}
