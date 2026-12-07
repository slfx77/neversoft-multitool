// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the main-menu table, the character-viewer table and the viewer's lit-face rule from Spider-Man shell.bin
///     files: built images first, then the shipped overlays beside the models of every build on hand.
/// </summary>
public sealed class PsxSpiderManShellTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The word of <see cref="LitFaceRoutine" /> holding <c>andi v0,v1,0x4</c>.</summary>
    private const int TestWord = 18;

    /// <summary>The word of <see cref="LitFaceRoutine" /> holding <c>lui v0,0x0</c>, the light pointer's high half.</summary>
    private const int LightHighWord = 32;

    /// <summary>The word of <see cref="LitFaceRoutine" /> holding <c>sw v0,56(s1)</c>.</summary>
    private const int LightStoreWord = 35;

    /// <summary>The word of <see cref="LitFaceRoutine" /> holding <c>ori v1,v1,0x480</c>.</summary>
    private const int RaiseFlagsWord = 36;

    /// <summary>The final's main menu, shell+0x196F4; every build with the table holds the same values.</summary>
    private static readonly PsxSpiderManMenuRecord[] FinalMenu =
    [
        new(0, "continue", 2, "items", 5, 0, 0, 0, 0),
        new(1, "new game", 1, "items", 5, 0, 0, 20, 512),
        new(2, "memory", 3, "icons", 0, 3840, 176, -12, 700),
        new(3, "options", 4, "control", 0, -512, 0, 0, 1024),
        new(4, "training", 5, "items", 5, 0, 0, -30, 512),
        new(5, "records", 6, "icons", 2, 0, 0, 0, 700),
        new(6, "special", 13, "icons", 3, 0, 0, -4, 490),
        new(7, "gallery", 7, "icons", 1, 0, 256, -16, 700)
    ];

    /// <summary>The words at +0 and +4 of the final's menu records, which the reader does not expose.</summary>
    private static readonly (int X, int Y)[] FinalMenuScreenWords =
        [(105, 46), (86, 98), (86, 145), (120, 202), (400, 46), (430, 98), (430, 153), (400, 202)];

    /// <summary>
    ///     Four of the final's viewer rows (shell+0x1AC70, 0x1ACB4, 0x1AD3C, 0x1AB60), then a built row whose last four
    ///     list pointers are null, which no shipped row has.
    /// </summary>
    private static readonly (string Name, string Model, int Type, int[]?[] Lists)[] BuiltRows =
    [
        ("Henchman", "henchman", 312,
            [[0, 0, 21, 22], [0, 2, 1, 1, 7, 8, 8, 8, 9, 10, 11, 12, 3], [0, 4, 5, 5, 5, 6, 0], [19, 20], [21, 22]]),
        ("Bank Thug", "thug", 304,
            [[3, 10, 11, 11, 11, 11, 12, 3], [3, 8, 4, 4, 6, 6, 7, 7, 6, 7, 6, 7, 9], [3, 8, 4, 4, 19, 20, 20, 21, 9],
                [14, 15, 8, 10], [32]]),
        ("Scorpion", "scorpion", 310, [[15, 0, 0, 0, 0, 15, 14], [0, 5, 6, 29, 0], [0, 8, 9, 0], [1, 2, 2, 2, 3], [29]]),
        ("Peter Parker", "parker", 700, [[0], [0], [0], [], []]),
        ("No Lists", "nolists", 1, [[0], null, null, null, null])
    ];

    /// <summary>
    ///     The final's lit-face routine, shell+0x5340-0x53D4, with its light pointer moved from shell+0x19834
    ///     (<c>lui v0,0x2; addiu v0,v0,-0x67CC</c>) to 0x400 so that a small image holds it.
    /// </summary>
    private static readonly uint[] LitFaceRoutine =
    [
        0x00000000, 0x8C89FFFC, 0x8C840000, 0x1920001B, // nop; lw t1,-4(a0); lw a0,0(a0); blez t1
        0x00003821, 0x00003021, 0x94820002, 0x94830004, // a3 = 0; a2 = 0; lhu v0,2(a0); lhu v1,4(a0)
        0x000210C0, 0x2442001C, 0x00821021, 0x000318C0, // sll v0,3; addiu v0,v0,28; addu v0,a0,v0; sll v1,3
        0x94840006, 0x00000000, 0x1080000C, 0x00432821, // lhu a0,6(a0); nop; beq a0,zero; addu a1,v0,v1
        0x8CA30000, 0x00000000, 0x30620004, 0x10400002, // lw v1,0(a1); nop; andi v0,v1,0x4; beq v0,zero,+2
        0x00031482, 0x24070001, 0x00021080, 0x24C60001, // srl v0,v1,18; addiu a3,zero,1; sll v0,2; a2++
        0x00C4182A, 0x1460FFF6, 0x00A22821, 0x25080001, // slt; bne (next face); addu a1,a1,v0; t0++
        0x0109102A, 0x1440FFE7, 0x00A02021, 0x10E00006, // slt; bne (next mesh); addu a0,a1,zero; beq a3,zero,+6
        0x3C020000, 0x96230000, 0x24420400, 0xAE220038, // lui v0,0x0; lhu v1,0(s1); addiu v0,v0,0x400; sw v0,56(s1)
        0x34630480, 0xA6230000 //                          ori v1,v1,0x480; sh v1,0(s1)
    ];

    /// <summary>The final's menu: eight records, of which four show an icons.psx model.</summary>
    [CorpusFact]
    public void ReadsTheMainMenuTable()
    {
        var shell = ReadBeside(SpiderMan, "icons.psx");

        Assert.Equal(FinalMenu, shell.MenuRecords);
        (int Index, string Label, int Model)[] icons =
            [(2, "memory", 0), (5, "records", 2), (6, "special", 3), (7, "gallery", 1)];
        Assert.Equal(icons, shell.MenuRecords.Where(static record => record.File == "icons")
            .Select(static record => (record.Index, record.Label, record.Model)));
    }

    /// <summary>The final's viewer: 27 rows; the first clip of each of the first three lists of three figures.</summary>
    [CorpusFact]
    public void ReadsTheViewerRows()
    {
        var shell = ReadBeside(SpiderMan, "henchman.psx");

        Assert.Equal(Enumerable.Range(0, 27), shell.ViewerRows.Select(static row => row.Index));
        AssertOpenings(shell, "henchman", "Henchman", 312, [0, 0, 0]);
        AssertOpenings(shell, "THUG", "Bank Thug", 304, [3, 3, 3]);
        AssertOpenings(shell, "scorpion", "Scorpion", 310, [15, 0, 0]);
        // Peter Parker's last two lists are empty lists, not null pointers.
        var parker = shell.FindViewerRow("parker");
        Assert.NotNull(parker);
        Assert.All(parker.OpeningLists.Skip(3), static list => Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<int>>(list)));
        Assert.Null(shell.FindViewerRow("hostagef"));
        Assert.True(shell.ViewerLightsOnlyFiguresWithALitFace);
    }

    /// <summary>The tables are found wherever they sit in the file.</summary>
    /// <param name="padding">The bytes before the first name.</param>
    [Theory]
    [InlineData(0x40)]
    [InlineData(0x1236)]
    public void FindsTheTablesByStructure(int padding)
    {
        var shell = PsxSpiderManShell.Read(Shell(padding));

        Assert.NotNull(shell);
        Assert.Equal(FinalMenu, shell.MenuRecords);
        Assert.Equal(BuiltRows.Length, shell.ViewerRows.Count);
        for (var index = 0; index < BuiltRows.Length; index++)
        {
            var (name, model, type, lists) = BuiltRows[index];
            var row = shell.ViewerRows[index];
            Assert.Equal((index, name, model, type), (row.Index, row.Name, row.Model, row.Type));
            Assert.Equal(lists.Length, row.OpeningLists.Count);
            for (var list = 0; list < lists.Length; list++)
            {
                if (lists[list] is { } clips)
                {
                    Assert.Equal(clips, Assert.IsAssignableFrom<IReadOnlyList<int>>(row.OpeningLists[list]));
                }
                else
                {
                    Assert.Null(row.OpeningLists[list]);
                }
            }
        }

        Assert.Same(shell.ViewerRows[1], shell.FindViewerRow("Thug"));
        Assert.False(shell.ViewerLightsOnlyFiguresWithALitFace);
    }

    /// <summary>
    ///     No table, three records in a row, or each table twice give nothing; so does a folder without shell.bin. A
    ///     shell.bin beside a loose model is read, kept while it is unchanged, read again when it changes, and read
    ///     through a thumbnail's observing source.
    /// </summary>
    [Fact]
    public void AFileWithoutTheTablesGivesNothing()
    {
        Assert.Null(PsxSpiderManShell.Read([]));
        Assert.Null(PsxSpiderManShell.Read(new byte[4096]));
        Assert.Null(PsxSpiderManShell.Read(Shell(0x40, menuRecords: 3, viewerRows: 0)));
        var once = Shell(0x40);
        Assert.Null(PsxSpiderManShell.Read([.. once, .. once]));

        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-psx-spiderman-shell-").FullName;
        try
        {
            var model = Path.Combine(root, "henchman.psx");
            File.WriteAllBytes(model, [0]);
            var source = new FileSystemAssetSource(model);
            Assert.Null(PsxSpiderManShell.TryRead(source, token));

            var shellPath = Path.Combine(root, "shell.bin");
            File.WriteAllBytes(shellPath, once);
            var shell = PsxSpiderManShell.TryRead(source, token);
            Assert.NotNull(shell);
            Assert.Equal(FinalMenu, shell.MenuRecords);
            Assert.Same(shell, PsxSpiderManShell.TryRead(source, token));

            // A longer file without the tables, so the change is seen whatever the file system's time resolution.
            File.WriteAllBytes(shellPath, new byte[once.Length + 64]);
            Assert.Null(PsxSpiderManShell.TryRead(source, token));

            File.WriteAllBytes(shellPath, once);
            using var observed = new MeshThumbnailIdentitySource(source, token);
            Assert.Equal(FinalMenu, PsxSpiderManShell.TryRead(observed, token)?.MenuRecords);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     The routine is found by its shape and only once; another face bit, the light stored at +0x3C (the 2000-4-29
    ///     prototype's item layout), other flags or a light pointer outside the file are not the rule.
    /// </summary>
    [Fact]
    public void TheViewerLightRuleIsFoundByShape()
    {
        Assert.True(PsxSpiderManViewerLightRule.IsPresent(Code(LitFaceRoutine)));
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code([])));
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code(Replace(TestWord, 0x30620008)))); // andi v0,v1,0x8
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code(Replace(LightStoreWord, 0xAE22003C)))); // sw v0,60(s1)
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code(Replace(RaiseFlagsWord, 0x34630080)))); // ori v1,v1,0x80
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code(Replace(LightHighWord, 0x3C020002)))); // lui v0,0x2
        Assert.False(PsxSpiderManViewerLightRule.IsPresent(Code([.. LitFaceRoutine, .. LitFaceRoutine])));

        var shell = PsxSpiderManShell.Read(Shell(0x40, routine: LitFaceRoutine));
        Assert.NotNull(shell);
        Assert.True(shell.ViewerLightsOnlyFiguresWithALitFace);
    }

    /// <summary>
    ///     Every build with a shell.bin and the tables: the same menu, its viewer's row count and the lit-face rule. The
    ///     2000-4-29 prototype (64-byte menu records, no viewer table) and the 2000-2-4 demo (no shell.bin) give nothing.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="viewerRows">The viewer's row count, or 0 when the build gives no tables.</param>
    [CorpusTheory]
    [InlineData(SpiderMan, 27)]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", 27)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", 20)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", 20)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", 20)]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", 0)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", 0)]
    public void EachBuildGivesItsTablesAndViewerLightRule(string build, int viewerRows)
    {
        var path = paths.FindSampleFile(build, "henchman.psx");
        Assert.SkipWhen(path is null, $"The original {build} disc files are unavailable.");
        var shell = PsxSpiderManShell.TryRead(new FileSystemAssetSource(path), TestContext.Current.CancellationToken);
        if (viewerRows == 0)
        {
            Assert.Null(shell);
            return;
        }

        Assert.NotNull(shell);
        Assert.Equal(FinalMenu, shell.MenuRecords);
        Assert.Equal(viewerRows, shell.ViewerRows.Count);
        Assert.True(shell.ViewerLightsOnlyFiguresWithALitFace);
    }

    /// <summary>
    ///     The figure types each viewer lights whatever their faces: none in the first game, whose type switch has no
    ///     such case; 334, the mercenary, in Enter Electro, whose case sets flags 0x480 with no test.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="types">The types in ascending order.</param>
    [CorpusTheory]
    [InlineData(SpiderMan, new int[0])]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", new int[0])]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", new[] { 334 })]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", new[] { 334 })]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", new[] { 334 })]
    public void EachBuildGivesTheTypesItsViewerAlwaysLights(string build, int[] types)
    {
        // symbi_02.psx ships in all five builds.
        var shell = ReadBeside(build, "symbi_02.psx");

        Assert.Equal(types, shell.ViewerAlwaysLitTypes);
    }

    /// <summary>A member of the final's CD.WAD reads the shell.bin in the same archive, once per archive folder.</summary>
    [CorpusFact]
    public void AMemberOfTheDiscArchiveReadsTheShellInTheSameArchive()
    {
        var wad = paths.FindSampleFile(SpiderMan, "CD.WAD");
        Assert.SkipWhen(wad is null, $"The original {SpiderMan} CD.WAD is unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var henchman = backend.FindEntry("henchman.psx");
        var thug = backend.FindEntry("thug.psx");
        Assert.NotNull(henchman);
        Assert.NotNull(thug);
        var token = TestContext.Current.CancellationToken;

        var shell = PsxSpiderManShell.TryRead(new ArchiveAssetSource(backend, henchman), token);

        Assert.NotNull(shell);
        Assert.Equal(FinalMenu, shell.MenuRecords);
        Assert.Equal(27, shell.ViewerRows.Count);
        Assert.True(shell.ViewerLightsOnlyFiguresWithALitFace);
        Assert.Same(shell, PsxSpiderManShell.TryRead(new ArchiveAssetSource(backend, thug), token));
    }

    private PsxSpiderManShell ReadBeside(string build, string model)
    {
        var path = paths.FindSampleFile(build, model);
        Assert.SkipWhen(path is null, $"The original {build} disc files are unavailable.");
        var shell = PsxSpiderManShell.TryRead(new FileSystemAssetSource(path), TestContext.Current.CancellationToken);
        Assert.NotNull(shell);
        return shell;
    }

    private static void AssertOpenings(PsxSpiderManShell shell, string model, string name, int type, int[] firstClips)
    {
        var row = shell.FindViewerRow(model);
        Assert.NotNull(row);
        Assert.Equal((name, type, 5), (row.Name, row.Type, row.OpeningLists.Count));
        Assert.Equal(firstClips,
            row.OpeningLists.Take(3).Select(static list => Assert.IsAssignableFrom<IReadOnlyList<int>>(list)[0]));
    }

    /// <summary>The routine with one word replaced.</summary>
    private static uint[] Replace(int word, uint instruction)
    {
        var routine = LitFaceRoutine.ToArray();
        routine[word] = instruction;
        return routine;
    }

    /// <summary>A 4 KB image holding code words from 0x100.</summary>
    private static byte[] Code(IReadOnlyList<uint> words)
    {
        var image = new byte[4096];
        for (var index = 0; index < words.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x100 + index * 4), words[index]);
        }

        return image;
    }

    /// <summary>
    ///     A shell.bin laid out as the overlays are: optional code, then names and clip lists at file offsets, then the
    ///     menu table, a zero gap and the viewer table, then zeros.
    /// </summary>
    private static byte[] Shell(int padding, int menuRecords = 8, int viewerRows = 5, uint[]? routine = null)
    {
        var image = new ShellImage(padding);
        image.Code(routine ?? []);
        var menuNames = FinalMenu.Take(menuRecords)
            .Select(record => (Label: image.Name(record.Label), File: image.Name(record.File))).ToArray();
        var rowNames = BuiltRows.Take(viewerRows)
            .Select(row => (Name: image.Name(row.Name), Model: image.Name(row.Model), Lists: row.Lists.Select(image.Clips).ToArray()))
            .ToArray();
        for (var index = 0; index < menuNames.Length; index++)
        {
            var record = FinalMenu[index];
            var (x, y) = FinalMenuScreenWords[index];
            image.Words(x, y, menuNames[index].Label, record.Id, menuNames[index].File, record.Model, record.AngleX,
                record.AngleZ, record.PositionY, record.PositionZ);
        }

        image.Words(new int[10]);
        for (var index = 0; index < rowNames.Length; index++)
        {
            var (name, model, lists) = rowNames[index];
            image.Words([name, model, BuiltRows[index].Type, 0, 454, 305, 800, 10, -8, 0, .. lists, 0, 0]);
        }

        return image.ToArray();
    }

    /// <summary>Lays out a built shell.bin, keeping names at 4-byte and clip lists at 2-byte offsets.</summary>
    private sealed class ShellImage(int padding)
    {
        private readonly List<byte> _bytes = [.. new byte[padding]];

        internal int Name(string text)
        {
            Align(4);
            var offset = _bytes.Count;
            _bytes.AddRange(Encoding.ASCII.GetBytes(text));
            _bytes.Add(0);
            return offset;
        }

        /// <summary>Adds a clip list ended by 0xFFFF.</summary>
        /// <returns>Its offset, or 0 (a null pointer) for no list.</returns>
        internal int Clips(int[]? clips)
        {
            if (clips is null)
            {
                return 0;
            }

            Align(2);
            var offset = _bytes.Count;
            foreach (var clip in clips)
            {
                AddUInt16((ushort)clip);
            }

            AddUInt16(0xFFFF);
            return offset;
        }

        internal void Words(params int[] words)
        {
            Align(4);
            foreach (var word in words)
            {
                var bytes = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(bytes, word);
                _bytes.AddRange(bytes);
            }
        }

        internal void Code(uint[] words)
        {
            Align(4);
            foreach (var word in words)
            {
                var bytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, word);
                _bytes.AddRange(bytes);
            }
        }

        internal byte[] ToArray() => [.. _bytes, .. new byte[64]];

        private void Align(int alignment)
        {
            while (_bytes.Count % alignment != 0)
            {
                _bytes.Add(0);
            }
        }

        private void AddUInt16(ushort value)
        {
            var bytes = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
            _bytes.AddRange(bytes);
        }
    }
}
