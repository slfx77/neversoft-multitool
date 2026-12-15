// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>What a save holds. THUG source, Sk/Scripting/mcfuncs.cpp and menu/memcard.q.</summary>
internal enum NeversoftSaveKind
{
    /// <summary>The story, the settings and the player's own skater.</summary>
    Progress,

    /// <summary>A skater on its own.</summary>
    Skater,

    /// <summary>A park with its rails and goals.</summary>
    Park,

    /// <summary>A recorded run.</summary>
    Replay,

    /// <summary>The settings for online play.</summary>
    Network,

    /// <summary>A trick the player made.</summary>
    Trick,

    /// <summary>Goals the player made.</summary>
    Goals,

    /// <summary>A graphic the player made.</summary>
    Graphic
}

/// <summary>Tells the kinds of saves apart by what they hold.</summary>
internal static class NeversoftSaveKinds
{
    private static readonly (string Field, NeversoftSaveKind Kind)[] Signs =
    [
        // A save of the whole game also holds a skater and a graphic, so it is asked for first.
        ("globalinfo", NeversoftSaveKind.Progress),
        ("goalmanagerparams", NeversoftSaveKind.Progress),
        (ThugPark.MapField, NeversoftSaveKind.Park),
        ("animation_info", NeversoftSaveKind.Trick),
        ("goals", NeversoftSaveKind.Goals),
        ("custom", NeversoftSaveKind.Skater),
        (CreatedGraphic.LayersField, NeversoftSaveKind.Graphic)
    ];

    /// <summary>The kind of a save, or null when its data is of none that is known.</summary>
    internal static NeversoftSaveKind? Of(IReadOnlyList<QbStructBuffer.Component> data)
    {
        var fields = data.Select(field => field.NameChecksum).ToHashSet();
        foreach (var (field, kind) in Signs)
        {
            if (fields.Contains(QbChecksum.HashLower(field)))
            {
                return kind;
            }
        }

        return null;
    }
}
