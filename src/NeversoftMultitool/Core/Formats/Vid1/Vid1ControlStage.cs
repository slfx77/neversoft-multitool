using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>
///     Macroblock "stage" decoded by the control-prefix probe.
///     Maps to the Python <c>CallerControlProbe.stage</c> strings.
/// </summary>
internal enum Vid1ControlStage
{
    Special,
    SpriteWarp,
    Motion,
    A878,
    [SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the independent Python CallerControlProbe.stage vocabulary, which includes other.")]
    Other
}
