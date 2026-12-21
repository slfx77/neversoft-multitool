// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>Selects the startup command lists in their original TRG node order.</summary>
internal static class TrgBootNodeSelection
{
    /// <summary>
    ///     Trig_InitialParseTRGFile selects AUTOEXEC2 outright in two-player mode when it exists.
    ///     Otherwise it executes AUTOEXEC. The caller supplies any platform-specific mode exception.
    /// </summary>
    internal static List<TrgNode> Select(TrgFile trigger, bool twoPlayer)
    {
        if (twoPlayer)
        {
            var autoexec2 = trigger.Nodes
                .Where(static node => node.TypeId == TrgNodeMetadata.TypeAutoexec2)
                .ToList();
            if (autoexec2.Count > 0)
            {
                return autoexec2;
            }
        }

        return trigger.Nodes
            .Where(static node => node.TypeId == TrgNodeMetadata.TypeAutoexec)
            .ToList();
    }
}
