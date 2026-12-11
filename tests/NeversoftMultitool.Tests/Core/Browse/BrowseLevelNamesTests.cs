// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>Files rows of level files their disc's executable names read "In-game name (file)".</summary>
public sealed class BrowseLevelNamesTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string BankLevel = "Get to the Bank!";

    /// <summary>
    ///     A level file in the CD folder beside SYSTEM.CNF takes the in-game name, in the gallery, the tree and the
    ///     search label; the bank file, the executable, and a level file of a folder without an executable keep their
    ///     names.
    /// </summary>
    [Fact]
    public async Task ExtractedDiscFolderNamesItsLevelFiles()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(
        [
            .. Disc(), ("CD/l1a1_g.psx", [0]), ("CD/l1a1_o.psx", [0]), ("Other/l1a1_g.psx", [0])
        ]);
        await using var tree = await folder.LoadFolderTreeAsync(token);

        var level = tree.Find("CD/l1a1_g.psx")!;
        Assert.Equal(BankLevel, level.LevelName);
        Assert.Equal("Get to the Bank! (l1a1_g.psx)", level.DisplayName);
        Assert.Equal("l1a1_g.psx", level.Name);
        Assert.Null(tree.Find("CD/l1a1_o.psx")!.LevelName);
        Assert.Null(tree.Find("Other/l1a1_g.psx")!.LevelName);
        Assert.Equal("SLUS_008.75", tree.Find("SLUS_008.75")!.DisplayName);
        var source = new FilesTreeSource(tree.Root, "Root", tree.FileCount, false, () => tree.Root, null);
        Assert.Equal(level.DisplayName, source.Name(level));
    }

    [Fact]
    public async Task NestedDiscDataUsesTheExecutableNamedByTheRootBootConfiguration()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(
        [
            ("SYSTEM.CNF", "BOOT=cdrom:\\GAME\\BIN\\PLAY.EXE;1"u8.ToArray()),
            ("GAME/BIN/PLAY.EXE", Disc()[1].Data),
            ("GAME/CD/Regions/l1a1_g.psx", [0]),
            ("GAME/Other/l1a1_g.psx", [0])
        ]);
        await using var tree = await folder.LoadFolderTreeAsync(token);

        Assert.Equal("Get to the Bank! (l1a1_g.psx)", tree.Find("GAME/CD/Regions/l1a1_g.psx")!.DisplayName);
        Assert.Null(tree.Find("GAME/Other/l1a1_g.psx")!.LevelName);
        var archivePath = folder.PathOf("GAME/CD.WAD");
        var root = new BrowseNode("CD.WAD", "CD.WAD", BrowseClassification.Folder, null, null, FolderOrigin.Instance);
        var archiveLevel = Entry(root, "L1A1_G.PSX");
        BrowseLevelNames.NameDiscArchive(archivePath, [archiveLevel], token);
        Assert.Equal(BankLevel, archiveLevel.LevelName);
    }

    /// <summary>
    ///     Entering a disc's CD.WAD names the level files at its root, in any case; another archive beside the same
    ///     executable names none.
    /// </summary>
    [Fact]
    public async Task EnteredDiscArchiveNamesItsRootLevelFiles()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Disc());
        var archive = new BrowseNode("CD.WAD", "CD.WAD", BrowseClassification.Folder, null, null,
            FolderOrigin.Instance);
        var level = Entry(archive, "L1A1_G.PSX");
        var objects = Entry(archive, "l1a1_o.psx");
        var other = Entry(archive, "l1a1_g.psx");

        BrowseLevelNames.NameDiscArchive(folder.PathOf("CD.WAD"), [level, objects], token);
        BrowseLevelNames.NameDiscArchive(folder.PathOf("DATA.WAD"), [other], token);

        Assert.Equal(BankLevel, level.LevelName);
        Assert.Equal("Get to the Bank! (L1A1_G.PSX)", level.DisplayName);
        Assert.Null(objects.LevelName);
        Assert.Null(other.LevelName);
    }

    /// <summary>One file of an entered archive.</summary>
    /// <param name="archive">The archive node.</param>
    /// <param name="name">The file's name.</param>
    /// <returns>A node without bytes of its own.</returns>
    private static BrowseNode Entry(BrowseNode archive, string name) =>
        new(name, archive.Path + "/" + name, new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Model, false),
            1, archive, FolderOrigin.Instance);

    /// <summary>The retail Spider-Man disc's SYSTEM.CNF and executable, as they sit in the disc root.</summary>
    /// <returns>The two files' paths and bytes.</returns>
    private (string Path, byte[] Data)[] Disc()
    {
        var config = paths.FindSampleFile(SpiderMan, "SYSTEM.CNF");
        var executable = paths.FindSampleFile(SpiderMan, "SLUS_008.75");
        Assert.SkipWhen(config is null || executable is null, "The Spider-Man PlayStation disc is unavailable.");
        return [("SYSTEM.CNF", File.ReadAllBytes(config!)), ("SLUS_008.75", File.ReadAllBytes(executable!))];
    }
}
