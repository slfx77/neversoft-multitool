// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>What the name of a PlayStation 2 save says: the game's serial number and the kind of save.</summary>
/// <param name="Serial">The serial number, such as SLUS-20731.</param>
/// <param name="Kind">The kind, or null when the last letter names none.</param>
/// <remarks>
///     The console wants <c>B</c>, a letter for the region and the serial number. The game adds seven letters made from the
///     title the player gave and one for the kind. THUG source, Sk/Scripting/mcfuncs.cpp.
/// </remarks>
internal sealed record NeversoftSaveName(string Serial, NeversoftSaveKind? Kind)
{
    private const int RegionEnd = 2;
    private const int PublisherLetters = 4;
    private const int SerialDash = RegionEnd + PublisherLetters;
    private const int SerialEnd = SerialDash + 6;
    private const int NameLength = SerialEnd + 8;

    private static readonly Dictionary<string, string> Games = new(StringComparer.Ordinal)
    {
        ["SLUS-20013"] = "Tony Hawk's Pro Skater 3",
        ["SLUS-20504"] = "Tony Hawk's Pro Skater 4",
        ["SLUS-20731"] = "Tony Hawk's Underground",
        ["SLUS-20965"] = "Tony Hawk's Underground 2",
        ["SLUS-21208"] = "Tony Hawk's American Wasteland",
        ["SLUS-21295"] = "Tony Hawk's American Wasteland",
        ["SLUS-21616"] = "Tony Hawk's Proving Ground"
    };

    /// <summary>The game's title, or null for a serial number that is not in the list.</summary>
    internal string? Game => Games.GetValueOrDefault(Serial);

    /// <summary>Reads the name of a save's file or folder.</summary>
    /// <returns>What it says, or null when it is not such a name.</returns>
    internal static NeversoftSaveName? TryRead(string name)
    {
        if (name.Length != NameLength || name[0] != 'B' || !Letters(name, 1, RegionEnd + PublisherLetters, 'A', 'Z')
            || name[SerialDash] != '-' || !Letters(name, SerialDash + 1, SerialEnd, '0', '9')
            || !Letters(name, SerialEnd, NameLength, 'a', 'z'))
        {
            return null;
        }

        NeversoftSaveKind? kind = name[^1] switch
        {
            'a' => NeversoftSaveKind.Progress,
            'b' => NeversoftSaveKind.Skater,
            'c' => NeversoftSaveKind.Park,
            'd' => NeversoftSaveKind.Replay,
            'e' => NeversoftSaveKind.Network,
            'f' => NeversoftSaveKind.Trick,
            'g' => NeversoftSaveKind.Goals,
            'h' => NeversoftSaveKind.Graphic,
            _ => null
        };
        return new NeversoftSaveName(name[RegionEnd..SerialEnd], kind);
    }

    private static bool Letters(string name, int start, int end, char first, char last) =>
        name.AsSpan(start, end - start).IndexOfAnyExceptInRange(first, last) < 0;
}
