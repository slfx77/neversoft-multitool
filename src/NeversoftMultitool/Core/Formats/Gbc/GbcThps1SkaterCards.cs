// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

internal static class GbcThps1SkaterCards
{
    // The original names are artwork. 06:50A4 draws bank-one tiles using the selected C504 and
    // the (first tile, count) table at 06:51F2. These are transcriptions in that table's order.
    private static readonly string[] Names =
    [
        "Tony Hawk", "Bob Burnquist", "Geoff Rowley", "Bucky Lasek", "Chad Muska",
        "Kareem Campbell", "Andrew Reynolds", "Rune Glifberg", "Jamie Thomas", "Elissa Steamer"
    ];

    private const int PortraitSize = 32;
    private const int CursorTable = 0x191DE;

    internal static IReadOnlyList<GbcSkaterCards.Actor> Read(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        var screens = GbcThps1ScreenCatalog.TryLoad(rom, token);
        if (screens is null)
        {
            return [];
        }

        // 06:514D loads map 24. Its original background holds the faces; the cursor is a separate OBJ.
        var screen = screens.Render(24, token);
        var actors = new GbcSkaterCards.Actor[Names.Length];
        for (var index = 0; index < actors.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            // 06:51AC resolves the 4x3 selection grid via 06:51D2, then indexes this (Y, X) pair
            // by C504. Relative to each portrait's upper-left tile the cursor coordinates are (+4,+8).
            var y = rom[CursorTable + index * 2] - 8;
            var x = rom[CursorTable + index * 2 + 1] - 4;
            var rgba = new byte[PortraitSize * PortraitSize * 4];
            for (var row = 0; row < PortraitSize; row++)
            {
                var start = ((y + row) * screen.Width + x) * 4;
                screen.Pixels.Span.Slice(start, PortraitSize * 4).CopyTo(rgba.AsSpan(row * PortraitSize * 4));
            }

            var name = Names[index];
            var id = name[(name.LastIndexOf(' ') + 1)..].ToLowerInvariant();
            actors[index] = new GbcSkaterCards.Actor(id, name, new DecodedImage(PortraitSize, PortraitSize, rgba));
        }

        return Array.AsReadOnly(actors);
    }
}
