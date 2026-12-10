// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The Create-A-Skater part lists of THPS2, THPS3 and THPS4, read from cretex.bin.</summary>
public sealed class ThpsCreatePartsFileTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>THPS2's faces, including the 18 the menu skips, and its shirts with their logo variants.</summary>
    [Fact]
    public void Thps2PartsIncludeItsHiddenStaffFaces()
    {
        var parts = Read(Thps2);

        Assert.Equal(82, parts.Heads.Count);
        Assert.Equal(new ThpsCreateHead("afro", "fceafro1.bmp", null, "Afro guy", false, 1), parts.Heads[0]);
        Assert.Equal(new ThpsCreateHead("caphelmet", "fcehlmt1.bmp", "helmet_0.bmp", "Helmet", false, 1),
            parts.Heads.First(static head => head.Geometry == "caphelmet"));
        Assert.Equal(new ThpsCreateHead("capforward", "jason__3.bmp", "cap____0.bmp", "Uyeda", true, 3),
            parts.Heads[^1]);
        Assert.Equal(18, parts.Heads.Count(static head => head.Hidden));
        Assert.Equal([1, 2, 3], parts.Heads.Select(static head => head.Tone).Distinct().Order());

        Assert.Equal(237, parts.UpperBodies.Count);
        Assert.Equal(208, parts.UpperBodies.Count(static shirt => shirt.LogoOf is not null));
        Assert.Equal(
            new ThpsCreateUpperBody("default", null, "tshirt_0.bmp", "shtslve0.bmp", "forearm1.bmp", "handopn1.bmp",
                "T shirt"), parts.UpperBodies[0]);
        Assert.Equal(
            new ThpsCreateUpperBody("longsleve", 76, "tlogoa_0.bmp", "lngslve0.bmp", null, "handopn1.bmp", "Adio"),
            parts.UpperBodies[77]);

        Assert.Equal(
        [
            new ThpsCreateLowerGeometry("default", true), new ThpsCreateLowerGeometry("longpants", false),
            new ThpsCreateLowerGeometry("kneepad", true), new ThpsCreateLowerGeometry("baggypants", false),
            new ThpsCreateLowerGeometry("tiedpant", true)
        ], parts.LowerGeometries);
        Assert.Equal(new ThpsCreateLowerBody("default", "shorts_0.bmp", "shorts"), parts.LowerBodies[0]);
        Assert.Equal(20, parts.LowerBodies.Count);
        Assert.Equal(new ThpsCreateTexture("shinnkd1.bmp", "No Socks"), parts.Socks[0]);
        Assert.Equal(5, parts.Socks.Count);
        Assert.Equal(new ThpsCreateTexture("shoel1a0.bmp", "Adio Hawk 900"), parts.Shoes[0]);
        Assert.Equal(22, parts.Shoes.Count);
    }

    /// <summary>THPS3 and THPS4 keep the grammar with their own lists and no hidden faces.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", 237, 208)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", 52, 23)]
    public void LaterGamesKeepTheGrammar(string build, int shirts, int logos)
    {
        var parts = Read(build);

        Assert.Equal(68, parts.Heads.Count);
        Assert.DoesNotContain(parts.Heads, static head => head.Hidden);
        Assert.Equal(new ThpsCreateHead("dreads", "fcersta3.bmp", null, "Rasta Mon", false, 3), parts.Heads[^1]);
        Assert.Equal(shirts, parts.UpperBodies.Count);
        Assert.Equal(logos, parts.UpperBodies.Count(static shirt => shirt.LogoOf is not null));
        Assert.Equal((20, 5, 15), (parts.LowerBodies.Count, parts.Socks.Count, parts.Shoes.Count));
    }

    /// <summary>The Dreamcast and Xbox ports ship THPS2's file; the May demo's older layout is not read.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-10-11, DC - Final)", true)]
    [InlineData("Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)", true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", false)]
    public void OtherCopiesReadOnlyInTheShippedLayout(string build, bool readable)
    {
        var path = paths.FindSampleFile(build, ThpsCreatePartsFile.FileName);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");

        Assert.Equal(readable, ThpsCreatePartsFile.Read(File.ReadAllBytes(path!)) is not null);
    }

    /// <summary>A logo shirt before any plain shirt, or text past the end, breaks the file.</summary>
    [Fact]
    public void MalformedFilesReadAsNothing()
    {
        byte[] head = [.. "afro\0fceafro1.bmp\0\0Afro guy\0"u8, 0, 0];
        byte[] shirt = [.. "default\0"u8, 1, .. "t\0b\0f\0h\0T shirt\0"u8, 0];
        byte[] rest = [.. "default\0"u8, 1, 0, .. "default\0s\0shorts\0"u8, 0, 0, 0];
        Assert.Null(ThpsCreatePartsFile.Read([.. head, .. shirt, .. rest]));
        byte[] plain = [.. "default\0"u8, 0, .. "t\0b\0f\0h\0T shirt\0"u8, 0];
        Assert.NotNull(ThpsCreatePartsFile.Read([.. head, .. plain, .. rest]));
        Assert.Null(ThpsCreatePartsFile.Read([.. head, .. plain, .. rest, (byte)'x']));
    }

    private ThpsCreateParts Read(string build)
    {
        var path = paths.FindSampleFile(build, ThpsCreatePartsFile.FileName);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        return Assert.IsType<ThpsCreateParts>(ThpsCreatePartsFile.Read(File.ReadAllBytes(path!)));
    }
}
