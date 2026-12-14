// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The pre-made Create-A-Skaters in THPS2's editor overlay, resolved against cretex.bin.</summary>
public sealed class ThpsCreatePremadesTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>THPS2 ships 24 skaters, three of them with heads the game adds in code.</summary>
    [Fact]
    public void Thps2ShipsTwentyFourPremades()
    {
        var (parts, premades) = Read(Thps2);

        Assert.Equal(
        [
            "Jeremy Andersen", "Aaron Cammarata", "The Pouncer", "Ralph D'amato", "Edwin Fong", "Noel Hines",
            "Gary Jesdanun", "Joel Jewett", "Ryan McMahon", "Nolan Nelson", "Nggdynln", "Johnny Ow", "Scott Pease",
            "Silvio", "Chris Rausch", "Junki Saita", "Kage", "Aaron Skillman", "Darren Thorne", "Jason Uyeda",
            "Mick West", "Connor Jewett", "Hudson", "Robert Earl"
        ], premades.Select(static skater => skater.Name));

        Assert.Equal(
            new ThpsCreatePremade("Jeremy Andersen", "Iowa City IA", 27, ThpsPsxSkaterStyle.Vert,
                ThpsPsxSkaterStance.Goofy, 105, 16, 3, 3, 8, 46, null, 203, 207, 5, 0, 0, 0), premades[0]);
        Assert.Equal(
            ("Andersen", "shirtless", "Tattoo D", "Black Pads", "No Socks", "Adio Hawk 900"),
            (parts.Heads[46].Label, parts.UpperBodies[203].Label, parts.UpperBodies[207].Label,
                parts.LowerBodies[5].Label, parts.Socks[0].Label, parts.Shoes[0].Label));
        Assert.Equal(
            new ThpsCreatePremade("Aaron Cammarata", "Teaneck NJ", 28, ThpsPsxSkaterStyle.AllAround,
                ThpsPsxSkaterStance.Goofy, 120, 16, 24, 24, 6, 47, null, 152, null, 1, 1, 1, 0), premades[1]);

        Assert.Equal(
            new ThpsCreatePremade("Connor Jewett", "Newbury Park CA", 6, ThpsPsxSkaterStyle.AllAround,
                ThpsPsxSkaterStance.Regular, 70, 16, 0, 0, 14, null, 0, 198, null, 15, 3, 20, 1), premades[21]);
        Assert.Equal(new int?[] { 0, 1, 2 }, premades.Skip(21).Select(static skater => skater.CodeHead));
        Assert.Equal(21, premades.Count(static skater => skater.Head is not null));
        Assert.Equal(158, premades[22].Logo);
    }

    /// <summary>THPS3 and THPS4 carry THPS2's table, which their own part lists do not fit.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)")]
    public void LaterGamesReadNoPremades(string build)
    {
        var (_, premades) = Read(build);
        Assert.Empty(premades);
    }

    /// <summary>A table needs eight fitting records ending at a zero byte, and only one table may exist.</summary>
    [Fact]
    public void SyntheticTablesReadOnlyWhenWholeAndUnique()
    {
        var parts = new ThpsCreateParts(
            [new ThpsCreateHead("afro", "fceafro1.bmp", null, "Afro guy", false, 1)],
            [
                new ThpsCreateUpperBody("default", null, "t", "b", null, "h", "T shirt"),
                new ThpsCreateUpperBody("default", 0, "l", "b", null, "h", "Logo")
            ],
            [new ThpsCreateLowerGeometry("default", true)],
            [new ThpsCreateLowerBody("default", "s", "shorts")],
            [new ThpsCreateTexture("k", "No Socks")],
            [new ThpsCreateTexture("o", "Shoe")]);
        var table = Table(8, [0, 1, 2, -1, 3, 4, 5]);

        var premades = ThpsCreatePremades.Read(table, parts);
        Assert.Equal(8, premades.Count);
        Assert.Equal(
            new ThpsCreatePremade("Skater", "Town", 20, ThpsPsxSkaterStyle.Street, ThpsPsxSkaterStance.Regular, 100,
                1, 2, 3, 4, 0, null, 0, 1, 0, 0, 0, 0), premades[0]);
        Assert.Equal(2, ThpsCreatePremades.Read(Table(8, [8, 1, 1, -1, 3, 4, 5]), parts)[0].CodeHead);

        Assert.Empty(ThpsCreatePremades.Read(Table(7, [0, 1, 2, -1, 3, 4, 5]), parts));
        Assert.Empty(ThpsCreatePremades.Read(Table(8, [0, 2, 2, -1, 3, 4, 5]), parts));
        Assert.Empty(ThpsCreatePremades.Read(Table(8, [9, 1, 1, -1, 3, 4, 5]), parts));
        Assert.Empty(ThpsCreatePremades.Read([.. table, .. table], parts));
        table[0x54] = 1;
        Assert.Equal(1, ThpsCreatePremades.Read(table, parts)[0].BuildMode);
        table[0x54] = 3;
        Assert.Empty(ThpsCreatePremades.Read(table, parts));
        table[0x54] = 0;
        table[0x20] = 56;
        Assert.Empty(ThpsCreatePremades.Read(table, parts));
    }

    private static byte[] Table(int count, int[] ids)
    {
        var table = new byte[(count + 1) * 128];
        for (var index = 0; index < count; index++)
        {
            var record = table.AsSpan(index * 128, 128);
            "Skater"u8.CopyTo(record);
            "Town"u8.CopyTo(record[16..]);
            record[0x20] = 20;
            record[0x23] = 100;
            record[0x24] = 1;
            record[0x26] = 1;
            record[0x27] = 1;
            record[0x28] = 2;
            record[0x29] = 3;
            record[0x2A] = 4;
            for (var slot = 0; slot < ids.Length; slot++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(record[(0x64 + (slot * 4))..], ids[slot]);
            }
        }

        return table;
    }

    private (ThpsCreateParts Parts, IReadOnlyList<ThpsCreatePremade> Premades) Read(string build)
    {
        var partsPath = paths.FindSampleFile(build, ThpsCreatePartsFile.FileName);
        var overlayPath = paths.FindSampleFile(build, ThpsCreatePremades.FileName);
        Assert.SkipWhen(partsPath is null || overlayPath is null, $"{build} is unavailable.");
        var parts = Assert.IsType<ThpsCreateParts>(ThpsCreatePartsFile.Read(File.ReadAllBytes(partsPath!)));
        return (parts, ThpsCreatePremades.Read(File.ReadAllBytes(overlayPath!), parts));
    }
}
