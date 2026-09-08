namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     One joint: which animation channel kinds drive it, and the display-list
///     matrix operands the runtime scatters each frame's pose into.
///     The engine has no skeleton at runtime — no parent table, no matrix slots per
///     joint. The hierarchy is compiled into the display list as
///     PUSH / MULT_4x3 / POP nesting, the shipped operand values ARE the bind pose,
///     and animating means OVERWRITING those operands in RAM before the list is
///     DMA'd (Sk8land ITCM <c>0x01FFDA6C</c>, the joint-record scatter). Per flags
///     bit, a target takes: rotation — 9 words (a 4.12 3x3) at target+0;
///     translation — 3 words at target+0x24 when the joint also rotates (row 3 of
///     the same MULT_4x3), else at target+0; scale — 3 words after the rotation
///     block (the following MTX_SCALE's operands).
///     Corpus-verified: every target of every Sk8land joint record resolves to a
///     matrix operand under these rules — flags 1/3/7 onto MULT_4x3/MULT_3x3
///     rotation blocks (1,655), flags 2/6 onto MTX_TRANS operands (184) or MULT_4x3
///     row 3 (1,033).
/// </summary>
public sealed record NdsJointRecord(int Flags, int[] Targets)
{
    public bool HasRotation => (Flags & 1) != 0;
    public bool HasTranslation => (Flags & 2) != 0;
    public bool HasScale => (Flags & 4) != 0;
}
