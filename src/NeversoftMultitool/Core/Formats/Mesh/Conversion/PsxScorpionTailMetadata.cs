// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Marks Scorpion's tail, the four-sided tube his code builds every frame (final scorpion.bin 0x8012650C and
///     0x80126FD4). The tail is drawn; the semi-transparent trail his code draws behind it only while he attacks
///     (0x80127894, while obj+0x43C is set) is not, and the native view names it.
/// </summary>
internal sealed record PsxScorpionTailMetadata() : NativeRenderMetadata("psx-scorpion-tail")
{
    /// <summary>The native view's Not drawn line for the attack trail.</summary>
    internal const string TrailNotDrawn = "Scorpion's tail trail (drawn only while he attacks)";
}
