using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>
///     Typed view of a SetVisibilityInBox command (0x8D) and of its Spider-Man
///     variants SetBaddyVisibilityInBox (0xC0) and SetVisibilityInBoxSM (0xD1):
///     the visible flag, the in flag, and the boxes the command applies to.
/// </summary>
/// <param name="Visible">The visible flag: nonzero shows, zero hides.</param>
/// <param name="In">
///     The in flag: nonzero selects what lies inside the boxes, zero what lies
///     outside them on all three axes. Null when the command carries only the
///     visible flag, as the Apocalypse and THPS1 1999-1-4 executables wrote it.
///     In such an old file a zero here can also be the alignment padding before
///     the first box, because both readings consume the same bytes when the
///     halfword after the visible flag sits two bytes short of a 4-byte boundary.
/// </param>
/// <param name="Boxes">The boxes, in file order.</param>
public sealed record TrgVisibilityInBox(ushort Visible, ushort? In, IReadOnlyList<TrgBox> Boxes)
{
    /// <summary>
    ///     Reads a 0x8D, 0xC0 or 0xD1 command. Returns false for any other opcode
    ///     and for arguments that do not hold a visible flag followed by whole boxes.
    /// </summary>
    public static bool TryRead(TrgCommand command, [NotNullWhen(true)] out TrgVisibilityInBox? visibility)
    {
        ArgumentNullException.ThrowIfNull(command);
        visibility = null;
        if (command.Opcode is not (0x8D or 0xC0 or 0xD1) || command.Args is not [ushort visible, ..] args)
        {
            return false;
        }

        ushort? inFlag = args.Count > 1 && args[1] is ushort flag ? flag : null;
        var boxStart = inFlag.HasValue ? 2 : 1;
        if (!TrgBox.TryReadRun(args, boxStart, out var boxes))
        {
            return false;
        }

        visibility = new TrgVisibilityInBox(visible, inFlag, boxes);
        return true;
    }
}
