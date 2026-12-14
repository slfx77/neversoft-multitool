// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The PlayStation park editors' tables and the parks each build ships.</summary>
public sealed class ThpsParkTests(TestPaths paths)
{
    private const string Prototype = "Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)";
    private const string Demo = "Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
    private const string Thps4 = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";
    private const string Editor = "CD/edmod.bin";

    private static readonly (int Width, int Height)[] RetailSizes = [(16, 16), (24, 24), (30, 30), (30, 18), (60, 6)];

    public static TheoryData<string, string, int, int, int, string> Catalogs => new()
    {
        { Prototype, "SLUS_900.86", 150, 17, 144, "Risers" },
        { Demo, Editor, 157, 14, 150, "Restarts" },
        { Thps2, Editor, 151, 18, 206, "Starts" },
        { Thps3, Editor, 151, 18, 206, "Starts" },
        { Thps4, Editor, 151, 18, 206, "Starts" },
    };

    public static TheoryData<string, string, int, string?> ShippedParks => new()
    {
        { Prototype, "SLUS_900.86", 10, null },
        { Demo, "PSX.EXE", 10, null },
        { Thps2, "SLUS_010.66", 50, "Up. Down. Repeat." },
        { Thps3, "SLUS_014.19", 50, "Up. Down. Repeat." },
        { Thps4, "SLUS_014.85", 50, "Up. Down. Repeat." },
    };

    /// <summary>Each editor's piece, category and save tables are found once, with every category and save entry naming a piece.</summary>
    [Theory]
    [MemberData(nameof(Catalogs))]
    public void CatalogsAreFoundOnce(string build, string file, int pieces, int categories, int saveNumbers,
        string firstCategory)
    {
        var catalog = Assert.IsType<ThpsParkCatalog>(ThpsParkCatalog.Read(Read(build, file)));
        Assert.Equal(pieces, catalog.Pieces.Count);
        Assert.Equal(categories, catalog.Categories.Count);
        Assert.Equal(saveNumbers, catalog.SaveMap.Count);
        Assert.Equal(firstCategory, catalog.Categories[0].Name);
        Assert.Equal(file != Editor || build == Demo, catalog.Pieces.All(static piece => piece.Icon is not null));
    }

    /// <summary>The retail main executable holds no editor tables: they live in the overlay.</summary>
    [Fact]
    public void RetailExecutableHoldsNoCatalog() => Assert.Null(ThpsParkCatalog.Read(Read(Thps2, "SLUS_010.66")));

    /// <summary>
    ///     The size table the editor overlay addresses is found once in each executable that has one, and the
    ///     prototype, whose editor saves a fixed grid, has none.
    /// </summary>
    [Theory]
    [InlineData(Prototype, "SLUS_900.86", false)]
    [InlineData(Demo, "PSX.EXE", true)]
    [InlineData(Thps2, "SLUS_010.66", true)]
    [InlineData(Thps3, "SLUS_014.19", true)]
    [InlineData(Thps4, "SLUS_014.85", true)]
    public void SizeTablesAreTheOnesTheEditorAddresses(string build, string executable, bool hasTable)
    {
        var editor = build == Prototype ? [] : Read(build, Editor);
        var sizes = ThpsParkSizes.Read(Read(build, executable), editor);
        Assert.Equal(hasTable ? RetailSizes : [], sizes);
    }

    /// <summary>
    ///     Every park a build ships reads at its exact length, and every piece number in it names a piece of that
    ///     build's editor.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShippedParks))]
    public void ShippedParksReadAndEveryPieceResolves(string build, string executable, int count, string? firstName)
    {
        var tables = build == Prototype ? Read(build, executable) : Read(build, Editor);
        var catalog = Assert.IsType<ThpsParkCatalog>(ThpsParkCatalog.Read(tables));
        var sizes = build == Prototype ? [] : ThpsParkSizes.Read(Read(build, executable), Read(build, Editor));
        var folder = Path.Combine(Root(build), "CD");
        var files = Directory.GetFiles(folder, "park*.prk");
        Assert.Equal(count, files.Length);

        var gaps = 0;
        foreach (var file in files)
        {
            var park = Assert.IsType<ThpsPark>(ThpsParkFile.Read(File.ReadAllBytes(file), sizes));
            Assert.Equal(park.Width * park.Height, park.Cells.Count);
            Assert.All(park.Cells.SelectMany(static cell => cell.Pieces).Where(static piece => piece >= 0),
                piece => Assert.NotNull(catalog.FromSave(piece)));
            Assert.All(park.Gaps, gap => Assert.True(gap.Name.Length > 0 && gap.Start.X < park.Width &&
                                                     gap.End.X < park.Width && gap.Start.Z < park.Height &&
                                                     gap.End.Z < park.Height));
            gaps += park.Gaps.Count;
        }

        Assert.Equal(build is Thps2 or Thps3 or Thps4, gaps > 0);
        var names = Path.Combine(folder, "cdparks.txt");
        Assert.Equal(firstName, File.Exists(names) ? ThpsParkFile.ReadNames(File.ReadAllText(names))[0] : null);
    }

    /// <summary>THPS2's first shipped park opens with its named gaps, read from the record layout the editor saves.</summary>
    [Fact]
    public void RetailGapsKeepTheirNamesAndEnds()
    {
        var sizes = ThpsParkSizes.Read(Read(Thps2, "SLUS_010.66"), Read(Thps2, Editor));
        var park = Assert.IsType<ThpsPark>(ThpsParkFile.Read(Read(Thps2, "CD/park0.prk"), sizes));
        Assert.Equal((ThpsParkFile.RetailVersion, 0, 16, 16), (park.Version, park.SizeClass!.Value, park.Width, park.Height));
        var gap = park.Gaps[0];
        Assert.Equal("YOU'RE ALL OVER THE MALL", gap.Name);
        Assert.Equal((2, 4, 14), (gap.Start.X, gap.Start.Slot, gap.Start.Z));
        Assert.Equal((10, 4, 14), (gap.End.X, gap.End.Slot, gap.End.Z));
    }

    private string Root(string build)
    {
        var root = paths.SampleBuildsDir is { } builds ? Path.Combine(builds, paths.ResolveBuildName(build)) : null;
        Assert.SkipWhen(root is null || !Directory.Exists(root), $"{build} is unavailable.");
        return root!;
    }

    private byte[] Read(string build, string file) => File.ReadAllBytes(Path.Combine(Root(build), file));
}
