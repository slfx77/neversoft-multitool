// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class Thps2PsxRosterTests(TestPaths paths)
{
    private const string Install = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    [CorpusFact]
    public void OriginalRecordsSelectTheNamedStockBodiesAndTheirFirstDecks()
    {
        var path = paths.FindSampleFile(Install, ThpsPsxRoster.Thps2ExecutableName);
        Assert.SkipWhen(path is null, "The US THPS2 PlayStation executable is unavailable.");
        var bytes = File.ReadAllBytes(path);
        var roster = ThpsPsxRoster.Read(bytes);
        Assert.All(roster, row => Assert.Equal(ThpsPsxRoster.Release.Thps2, row.Game));
        Assert.Empty(ThpsPsxRoster.Read(bytes, ThpsPsxRoster.Thps3ExecutableName));
        Assert.Equal(["Tony Hawk", "Bob Burnquist", "Steve Caballero", "Kareem Campbell", "Rune Glifberg",
            "Eric Koston", "Bucky Lasek", "Rodney Mullen", "Chad Muska", "Andrew Reynolds", "Geoff Rowley",
            "Elissa Steamer", "Jamie Thomas", "Officer Dick", "Private Carrera", "Spider-Man"], roster.Select(r => r.Name));
        Assert.Equal(Enumerable.Range(0, 13).Concat([17, 18, 19]), roster.Select(r => r.Index));
        var tony = roster[0];
        Assert.Equal(0xA7034, tony.RecordOffset);
        Assert.Equal("hawk2.psx", tony.GameplayFile);
        Assert.Equal("hawk2_L.psx", tony.LowDetailFile);
        Assert.Equal("hawk2b.psx", tony.AlternateFile);
        Assert.Equal("s2dBi01a.bmp", tony.DeckMenuImage);
        Assert.Equal("s2gBi01a.bmp", tony.DefaultDeckTexture);
        Assert.Equal((0, 49), (tony.SelectSlot, tony.SelectFrames));
        Assert.Equal((1, 46), (roster[11].SelectSlot, roster[11].SelectFrames));
        Assert.Equal((2, 50), (roster[^1].SelectSlot, roster[^1].SelectFrames));
        Assert.Equal("steam2.psx", roster[11].GameplayFile);
        Assert.Equal("secret3.psx", roster[^1].GameplayFile);

        // A damaged pointer cannot cross the declared image or become a loose path.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(roster[1].RecordOffset), uint.MaxValue);
        Assert.Empty(ThpsPsxRoster.Read(bytes));
        Assert.Empty(ThpsPsxRoster.Read(bytes.AsSpan(0, tony.RecordOffset)));
    }
}
