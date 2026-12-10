// SPDX-License-Identifier: 0BSD

using System.Text;
using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The character and costume sheets of the Spider-Man character viewer.</summary>
public sealed class SpiderManPsxBiosTests(TestPaths paths)
{
    private const string Label = "\u0002ii\0";
    private const string Value = "\u0002DDd";

    /// <summary>The final's 27 character sheets and 10 costume sheets, Doc Ock's in full.</summary>
    [Fact]
    public void SpiderManFinalHasItsCharacterAndCostumeSheets()
    {
        var sheets = SpiderManPsxBios.Read(Read("Spider-Man (2000-9-1, PSX - Final)"));

        Assert.Equal(37, sheets.Count);
        Assert.Equal(27, sheets.Count(static sheet => !sheet.Costume));
        Assert.Equal("spider-man", sheets.First(static sheet => sheet.Costume).Id);
        var ock = Assert.Single(sheets, static sheet => sheet.Id == "docock");
        Assert.Equal(["Name", "Bio", "First Appearance"], ock.Fields.Select(static field => field.Label));
        Assert.Equal(["Doctor Octopus"], ock.Fields[0].Lines);
        Assert.Equal(
        [
            "When four robot", "arms were fused", "to his body - the", "resulting insanity", "gave birth to",
            "Doctor Octopus!"
        ], ock.Fields[1].Lines);
        Assert.Equal(["Amazing SM 3"], ock.Fields[2].Lines);
        // Black Cat's sheet stacks a second style before its last label.
        var cat = Assert.Single(sheets, static sheet => sheet.Id == "blackcat");
        Assert.Equal(["Amazing SM 194"], cat.Fields[2].Lines);
        var symbiote = Assert.Single(sheets, static sheet => sheet.Id == "Symbiote spider-man");
        Assert.True(symbiote.Costume);
        Assert.Equal(["Special Costume", "Game Powers", "Comments"], symbiote.Fields.Select(static f => f.Label));
        Assert.Equal(["Unlimited webbing"], symbiote.Fields[1].Lines);
    }

    /// <summary>Enter Electro's 20 character sheets and 19 costume sheets.</summary>
    [Fact]
    public void SpiderMan2HasItsCharacterAndCostumeSheets()
    {
        var sheets = SpiderManPsxBios.Read(Read("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)"));

        Assert.Equal(39, sheets.Count);
        Assert.Equal(20, sheets.Count(static sheet => !sheet.Costume));
        var shocker = Assert.Single(sheets, static sheet => sheet.Id == "shocker");
        Assert.Equal(["ID", "Bio", "First Appearance"], shocker.Fields.Select(static field => field.Label));
        Assert.Equal(["Shocker"], shocker.Fields[0].Lines);
        Assert.Equal("Battle Damaged", sheets[^1].Id);
    }

    /// <summary>A value line with no label before it, or a label with no value, breaks the file.</summary>
    [Fact]
    public void MalformedSheetsReadAsNothing()
    {
        const string sheet = "\u0001spidey\0" + Label + "Name:\0" + Value + "Spider-Man\0";
        Assert.Single(SpiderManPsxBios.Read(Encode(sheet)));
        Assert.Empty(SpiderManPsxBios.Read(Encode("\u0001spidey\0" + Value + "Spider-Man\0")));
        Assert.Empty(SpiderManPsxBios.Read(Encode("\u0001spidey\0" + Label + "Name:\0")));
        Assert.Empty(SpiderManPsxBios.Read([.. Encode(sheet), 0]));
    }

    private static byte[] Encode(string content) => [.. Encoding.ASCII.GetBytes(content), 0xFF];

    private byte[] Read(string build)
    {
        var path = paths.FindSampleFile(build, SpiderManPsxBios.FileName);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        return File.ReadAllBytes(path!);
    }
}
