// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the wibble sine gate and the default item light from PS-X EXE images, and the default light alone from
///     console port executables: hand-assembled routines and tables first, then the shipped executables of every
///     PlayStation build and port on hand, directly and through the resolver from a model file on the disc. The
///     shipped executables' sprite expansion is part of their profile; its reading is tested by
///     <see cref="PsxSpriteExpansionReaderTests" />.
/// </summary>
public sealed class PsxEngineProfileTests(TestPaths paths)
{
    private const int HeaderSize = 0x800;
    private const uint Nop = 0;

    /// <summary><c>srl v0,v0,4</c>: one corner's amplitude nibble.</summary>
    private const uint ShiftNibble = 0x00021102;

    /// <summary><c>sltiu v0,v0,0</c>; the gate is added as the immediate.</summary>
    private const uint CompareBelow = 0x2C420000;

    /// <summary><c>bnez v0,+2</c>: below the gate, skip the store.</summary>
    private const uint BranchIfBelow = 0x14400002;

    /// <summary><c>sb zero,0xE(a0)</c>: clears the item's ZeroUAmplitudes byte.</summary>
    private const uint ClearZeroU = 0xA080000E;

    /// <summary><c>sb zero,0xF(a0)</c>: clears the item's ZeroVAmplitudes byte.</summary>
    private const uint ClearZeroV = 0xA080000F;

    /// <summary>The eight tests of the routine share the gate the build draws a sine from.</summary>
    /// <param name="gate">The routine's immediate.</param>
    [Theory]
    [InlineData(6)]
    [InlineData(2)]
    public void ReadsTheGateTheEightTestsShare(int gate)
    {
        var profile = PsxEngineProfile.Read(Image(Routine(Enumerable.Repeat(gate, 8))));

        Assert.Equal(new PsxEngineProfile(gate, false), profile);
    }

    /// <summary>A group needs four tests to be the routine; fewer is some other code.</summary>
    /// <param name="tests">How many tests the group holds.</param>
    /// <param name="expected">The gate read, or null.</param>
    [Theory]
    [InlineData(1, null)]
    [InlineData(3, null)]
    [InlineData(4, 6)]
    public void FewerThanFourTestsAreNotTheRoutine(int tests, int? expected)
    {
        var profile = PsxEngineProfile.Read(Image(Routine(Enumerable.Repeat(6, tests))));

        Assert.Equal(expected, profile.WibbleSineGate);
    }

    /// <summary>Tests that compare against different limits give no gate.</summary>
    [Fact]
    public void TestsThatDisagreeGiveNoGate()
    {
        var profile = PsxEngineProfile.Read(Image(Routine([6, 6, 6, 6, 6, 6, 6, 5])));

        Assert.Null(profile.WibbleSineGate);
    }

    /// <summary>Two separate groups that each look like the routine give no gate, even when they agree.</summary>
    [Fact]
    public void TwoRoutinesGiveNoGate()
    {
        var code = Routine(Enumerable.Repeat(6, 8))
            .Concat(Enumerable.Repeat(Nop, 64))
            .Concat(Routine(Enumerable.Repeat(6, 8)));

        Assert.Null(PsxEngineProfile.Read(Image(code)).WibbleSineGate);
    }

    /// <summary>A test whose store clears some other byte of the item is not one of the routine's.</summary>
    [Fact]
    public void ATestMustClearAZeroAmplitudeByte()
    {
        var code = Routine(Enumerable.Repeat(6, 8))
            .Select(static word => word is ClearZeroU or ClearZeroV ? 0xA0800010u : word);

        Assert.Null(PsxEngineProfile.Read(Image(code)).WibbleSineGate);
    }

    /// <summary>The default item light is found as the executables store it, and not when one byte differs.</summary>
    [Fact]
    public void FindsTheDefaultItemLightTable()
    {
        Assert.True(PsxEngineProfile.Read(Image([], DefaultItemLight())).HasDefaultItemLight);
        Assert.False(PsxEngineProfile.Read(Image([])).HasDefaultItemLight);

        var changed = DefaultItemLight();
        changed[^4] = 0x01; // the third ambient word, 512 -> 513
        Assert.False(PsxEngineProfile.Read(Image([], changed)).HasDefaultItemLight);

        var profile = PsxEngineProfile.Read(Image(Routine(Enumerable.Repeat(2, 8)), DefaultItemLight()));
        Assert.Equal(new PsxEngineProfile(2, true), profile);
    }

    /// <summary>An image without the PS-X EXE magic, or with nothing past its header, is not read.</summary>
    [Fact]
    public void AnImageThatIsNotAPlayStationExecutableIsUnknown()
    {
        var code = Routine(Enumerable.Repeat(6, 8)).ToArray();

        Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfile.Read(Image(code, DefaultItemLight(), "MZ")));
        Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfile.Read(Image(code, DefaultItemLight(), "PS-X EXF")));
        Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfile.Read(Image(code, DefaultItemLight())[..HeaderSize]));
        Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfile.Read([]));
    }

    /// <summary>
    ///     A port's executable is read for the default light alone, anywhere in the file and whatever its header. A
    ///     group of tests that looks like the wibble routine gives no gate, because the ports' routines were not read.
    /// </summary>
    [Fact]
    public void APortImageGivesTheDefaultLightAlone()
    {
        var code = Routine(Enumerable.Repeat(6, 8)).ToArray();

        Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfile.ReadPort(Image(code, DefaultItemLight(), "XBEH")));
        Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfile.ReadPort(DefaultItemLight()));
        Assert.Equal(new PsxEngineProfile(null, false), PsxEngineProfile.ReadPort(Image(code, magic: "XBEH")));
        Assert.Equal(new PsxEngineProfile(null, false), PsxEngineProfile.ReadPort([]));

        var changed = DefaultItemLight();
        changed[^4] = 0x01; // the third ambient word, 512 -> 513
        Assert.Equal(new PsxEngineProfile(null, false), PsxEngineProfile.ReadPort(changed));
    }

    /// <summary>
    ///     With no PlayStation executable in the folders searched, the resolver reads a Dreamcast 1ST_READ.BIN or an
    ///     Xbox default.xbe, whatever the case of its name, for the default light alone. Any other executable name is
    ///     not read, even when its image carries the light.
    /// </summary>
    /// <param name="name">The executable's file name.</param>
    /// <param name="read">Whether the resolver reads it.</param>
    [Theory]
    [InlineData("1ST_READ.BIN", true)]
    [InlineData("1st_read.bin", true)]
    [InlineData("default.xbe", true)]
    [InlineData("DEFAULT.XBE", true)]
    [InlineData("SpideyPC.exe", false)]
    [InlineData("tonyhawk.exe", false)]
    [InlineData("GAME.BIN", false)]
    public void ResolverReadsTheLightAloneFromAPortExecutable(string name, bool read)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-psx-engine-profile-").FullName;
        try
        {
            var model = new FileSystemAssetSource(Model(root, "item.psx", "LEVEL"));
            var executable = Path.Combine(root, name);
            // The image also holds a routine with gate 2, which a port's executable must not give.
            File.WriteAllBytes(executable, Image(Routine(Enumerable.Repeat(2, 8)), DefaultItemLight(), "XBEH"));
            if (!read)
            {
                Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(model, token));
                return;
            }

            Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfileResolver.Resolve(model, token));
            // A member of an archive beside the executable starts from the executable's folder.
            Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfileResolver.ResolveFromFolder(root, token));

            // A longer image without the light, so the change is seen whatever the file system's time resolution.
            File.WriteAllBytes(executable,
                Image(Routine(Enumerable.Repeat(2, 8)).Concat(Enumerable.Repeat(Nop, 32)), magic: "XBEH"));
            Assert.Equal(new PsxEngineProfile(null, false), PsxEngineProfileResolver.Resolve(model, token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     A PlayStation executable anywhere in the search wins over a nearer port executable, so no PlayStation build
    ///     changes. Among port executables the nearest folder decides, two there give unknown, and one more than four
    ///     levels up is not found.
    /// </summary>
    [Fact]
    public void ResolverPrefersAPlayStationExecutableThenTheNearestPortExecutable()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-psx-engine-profile-").FullName;
        try
        {
            var outer = Path.Combine(root, "1ST_READ.BIN");
            File.WriteAllBytes(outer, Image([], magic: "XBEH"));
            var model = new FileSystemAssetSource(Model(root, "item.psx", "PORT", "LEVEL"));
            var port = Path.Combine(root, "PORT");
            File.WriteAllBytes(Path.Combine(port, "default.xbe"), Image([], DefaultItemLight(), "XBEH"));

            // The nearer default.xbe decides, not the outer 1ST_READ.BIN without the light.
            Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfileResolver.Resolve(model, token));

            // The outer executable, now with the light, is found from four levels down but not from five.
            File.WriteAllBytes(outer, Image([], DefaultItemLight(), "XBEH"));
            var deep = new FileSystemAssetSource(Model(root, "deep.psx", "a", "b", "c", "d"));
            var tooDeep = new FileSystemAssetSource(Model(root, "too_deep.psx", "a", "b", "c", "d", "e"));
            Assert.Equal(new PsxEngineProfile(null, true), PsxEngineProfileResolver.Resolve(deep, token));
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(tooDeep, token));

            var second = Path.Combine(port, "1ST_READ.BIN");
            File.WriteAllBytes(second, Image([], DefaultItemLight(), "XBEH"));
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(model, token));

            File.Delete(second);
            File.WriteAllBytes(Path.Combine(root, "PSX.EXE"), Image(Routine(Enumerable.Repeat(2, 8))));
            Assert.Equal(new PsxEngineProfile(2, false), PsxEngineProfileResolver.Resolve(model, token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     The resolver reads the executable of the folder holding the model or of a parent up to four levels up,
    ///     and reads it again when the file changes. A model further down, or with no executable above it, is
    ///     unknown.
    /// </summary>
    [Fact]
    public void ResolverReadsTheDiscExecutableAboveTheModel()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-psx-engine-profile-").FullName;
        try
        {
            var executable = Path.Combine(root, "PSX.EXE");
            File.WriteAllBytes(executable, Image(Routine(Enumerable.Repeat(2, 8)), DefaultItemLight()));
            var near = Model(root, "near.psx", "CD");
            var deep = Model(root, "deep.psx", "a", "b", "c", "d");
            var tooDeep = Model(root, "too_deep.psx", "a", "b", "c", "d", "e");

            Assert.Equal(new PsxEngineProfile(2, true), PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(near), token));
            Assert.Equal(new PsxEngineProfile(2, true), PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(deep), token));
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(tooDeep), token));

            // A longer image, so the change is seen whatever the file system's time resolution.
            File.WriteAllBytes(executable, Image(Routine(Enumerable.Repeat(6, 8)).Concat(Enumerable.Repeat(Nop, 16))));
            Assert.Equal(new PsxEngineProfile(6, false), PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(near), token));

            File.Delete(executable);
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(near), token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     A game in its own folder of another disc, with its own archive pair, reads the executable that names
    ///     that archive: first in the game's folder, then above it. Two such executables in the nearest folder, or
    ///     none at all, give unknown. The disc's boot executable is never read for that game.
    /// </summary>
    [Fact]
    public void ResolverReadsTheExecutableOfAGameNestedInAnotherDisc()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-psx-engine-profile-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "PSX.EXE"), Image(Routine(Enumerable.Repeat(6, 8)), DefaultItemLight()));
            var model = Model(root, "level.psx", "GAME", "CD");
            var game = Path.Combine(root, "GAME");
            File.WriteAllBytes(Path.Combine(game, "CD.HED"), [0]);
            File.WriteAllBytes(Path.Combine(game, "CD.WAD"), [0]);
            var engine = Path.Combine(root, "HARNESS.EXE");
            File.WriteAllBytes(engine, Image(Routine(Enumerable.Repeat(2, 8)), NamingArchive(DefaultItemLight(), "\\game\\cd.wad;1")));
            var source = new FileSystemAssetSource(model);

            Assert.Equal(new PsxEngineProfile(2, true), PsxEngineProfileResolver.Resolve(source, token));
            // A member of the game's archive starts from the folder that holds the archive.
            Assert.Equal(new PsxEngineProfile(2, true), PsxEngineProfileResolver.ResolveFromFolder(game, token));

            var loader = Path.Combine(game, "LOADER.EXE");
            File.WriteAllBytes(loader, Image(Routine(Enumerable.Repeat(2, 8)), NamingArchive([], "\\GAME\\CD.WAD;1")));
            Assert.Equal(new PsxEngineProfile(2, false), PsxEngineProfileResolver.Resolve(source, token));

            File.Delete(loader);
            File.WriteAllBytes(Path.Combine(root, "OTHER.EXE"), Image([], NamingArchive([], "\\GAME\\CD.WAD;1")));
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(source, token));

            File.Delete(Path.Combine(root, "OTHER.EXE"));
            File.Delete(engine);
            Assert.Same(PsxEngineProfile.Unknown, PsxEngineProfileResolver.Resolve(source, token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     A game in its own folder of another disc reads the executable that names its archive, not the disc's
    ///     boot file: Spider-Man's HARNESS.EXE on the 2000-2-4 demo disc, whose boot file SCED_026.36 is the disc's
    ///     launcher, and the BMX demo's loader X.EXE on THPS2 final, whose boot file SLUS_010.66 has gate 2. The
    ///     BMX engine is an overlay without a PS-X EXE header, so nothing is proven for it.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="bootExecutable">The disc's boot executable, which locates the disc root.</param>
    /// <param name="model">The model's path below the disc root.</param>
    /// <param name="gate">The expected wibble sine gate, or null for none.</param>
    /// <param name="light">Whether the game's executable carries the default item light.</param>
    [CorpusTheory]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", "SPIDEY/CD/l1a1_g.psx", null, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", "BMX/BMXCD/items.psx", null, false)]
    public void AGameNestedInAnotherDiscReadsItsOwnExecutable(string build, string bootExecutable, string model,
        int? gate, bool light)
    {
        var boot = paths.FindSampleFile(build, bootExecutable);
        Assert.SkipWhen(boot is null, $"{build} {bootExecutable} is not available.");
        var path = Path.Combine([Path.GetDirectoryName(boot)!, .. model.Split('/')]);
        Assert.SkipWhen(!File.Exists(path), $"{build} {model} is not available.");
        var expected = new PsxEngineProfile(gate, light);
        var token = TestContext.Current.CancellationToken;

        // The surface-effect facts are pinned by PsxSurfaceEffectReaderTests, the ordering by PsxOrderingTableReaderTests.
        Assert.Equal(expected, PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(path), token) with
            { SurfaceEffects = null, OrderingTable = null });
        // A member of the game's archive starts from the folder that holds the archive.
        Assert.Equal(expected, PsxEngineProfileResolver.ResolveFromFolder(Path.GetDirectoryName(Path.GetDirectoryName(path))!,
            token) with { SurfaceEffects = null, OrderingTable = null });
    }

    /// <summary>
    ///     Every PlayStation build on hand: the gate, light and sprite expansion read from its executable, and the same
    ///     profile resolved for a model in the disc's CD folder when the build has one. Every sprite expansion read has
    ///     R11 10485; a build with SetResolution stretches row 0 by PixelAspectY / 4096 and Apocalypse by 8/5
    ///     (<see cref="PsxSpriteExpansionReaderTests" /> covers the refusals).
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's file name in that build.</param>
    /// <param name="gate">The expected wibble sine gate, or null for none.</param>
    /// <param name="light">Whether the executable carries the default item light.</param>
    /// <param name="spriteNumerator">The expected sprite expansion's row-0 stretch numerator, or null for no expansion.</param>
    /// <param name="spriteDenominator">The expected row-0 stretch denominator.</param>
    [CorpusTheory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", null, false, 8, 5)]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", null, true, 6553, 4096)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", null, false, null, 4096)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", null, true, null, 4096)]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", 6, true, 6553, 4096)]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", 6, true, 6553, 4096)]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75", 6, true, 6553, 4096)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", 6, true, 6553, 4096)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", 6, true, 6144, 4096)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", 6, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", null, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", null, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", 6, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", 2, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", 6, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 2, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 2, true, 6553, 4096)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", 2, true, 6553, 4096)]
    public void ShippedExecutablesGiveTheirBuildsProfile(string build, string executable, int? gate, bool light,
        int? spriteNumerator, int spriteDenominator)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var expected = new PsxEngineProfile(gate, light,
            spriteNumerator is { } numerator ? new PsxSpriteExpansion(10485, numerator, spriteDenominator) : null);

        var read = PsxEngineProfile.Read(File.ReadAllBytes(path));
        // The ordering facts are pinned per build by PsxOrderingTableReaderTests.
        Assert.Equal(expected, read with { SurfaceEffects = null, OrderingTable = null });

        var cd = Path.Combine(Path.GetDirectoryName(path)!, "CD");
        var model = Directory.Exists(cd) ? Directory.EnumerateFiles(cd, "*.psx").FirstOrDefault() : null;
        if (model is not null)
        {
            Assert.Equal(read,
                PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(model), TestContext.Current.CancellationToken));
        }
    }

    /// <summary>
    ///     Every port on hand with PlayStation-format models: THPS2 for Dreamcast (1ST_READ.BIN, the block at
    ///     0x1C7708) and THPS2X for Xbox (default.xbe, at 0x27A2B4) carry the default item light, so a model beside
    ///     the executable keeps it. The Spider-Man Dreamcast prototype's 1ST_READ.BIN and Spider-Man for Windows
    ///     (SpideyPC.exe, a name the resolver does not read) carry neither of its matrices, so their models get none.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The port's main executable.</param>
    /// <param name="model">A model's path below the executable's folder.</param>
    /// <param name="light">Whether the executable carries the default item light.</param>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-10-11, DC - Final)", "1ST_READ.BIN", "BARREL.PSX", true)]
    [InlineData("Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)", "default.xbe", "Cab.PSX", true)]
    [InlineData("Spider-Man (2001-1-16, DC - Prototype)", "1ST_READ.BIN", "BITS.PSX", false)]
    [InlineData("Spider-Man (2001-8-20, PC - Final)", "SpideyPC.exe", "data/data/Bc2.psx", false)]
    public void PortExecutablesGiveTheDefaultLightTheyCarry(string build, string executable, string model, bool light)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var folder = Path.GetDirectoryName(path)!;
        var modelPath = Path.Combine([folder, .. model.Split('/')]);
        Assert.SkipWhen(!File.Exists(modelPath), $"{build} {model} is not available.");
        var expected = new PsxEngineProfile(null, light);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(expected, PsxEngineProfile.ReadPort(File.ReadAllBytes(path)));
        Assert.Equal(expected, PsxEngineProfileResolver.Resolve(new FileSystemAssetSource(modelPath), token));
        // A member of an archive beside the executable starts from the executable's folder.
        Assert.Equal(expected, PsxEngineProfileResolver.ResolveFromFolder(folder, token));
    }

    /// <summary>The routine as the executables lay it out: one test per corner byte, six words apart.</summary>
    /// <param name="gates">Each test's immediate.</param>
    /// <returns>The code words, after four leading no-ops.</returns>
    private static IEnumerable<uint> Routine(IEnumerable<int> gates)
    {
        var words = new List<uint> { Nop, Nop, Nop, Nop };
        var index = 0;
        foreach (var gate in gates)
        {
            words.AddRange([
                ShiftNibble, CompareBelow | (ushort)gate, BranchIfBelow, Nop,
                index++ % 2 == 0 ? ClearZeroU : ClearZeroV, Nop
            ]);
        }

        return words;
    }

    /// <summary>A PS-X EXE image: the magic, a zero header, the code words, then the optional table and padding.</summary>
    /// <param name="code">The words that start the image after the header.</param>
    /// <param name="table">Bytes placed after the code, or none.</param>
    /// <param name="magic">The first bytes of the header.</param>
    /// <returns>The whole file.</returns>
    private static byte[] Image(IEnumerable<uint> code, byte[]? table = null, string magic = "PS-X EXE")
    {
        var words = code.ToArray();
        table ??= [];
        var image = new byte[HeaderSize + words.Length * 4 + 8 + table.Length + 16];
        Encoding.ASCII.GetBytes(magic).CopyTo(image, 0);
        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), words[index]);
        }

        table.CopyTo(image, HeaderSize + words.Length * 4 + 8);
        return image;
    }

    /// <summary>
    ///     M3d_DefaultLight as the executables store it: the light rows (0,4096,0), (0,-4096,0), (0,0,4096) and a
    ///     zero pad, the colour rows (4096,2304,2048), (2048,3328,2048), (512,4096,2048) and a zero pad, then the
    ///     ambient 512 three times as 32-bit words.
    /// </summary>
    /// <returns>The 52 bytes.</returns>
    private static byte[] DefaultItemLight()
    {
        short[] halves =
        [
            0, 4096, 0, 0, -4096, 0, 0, 0, 4096, 0,
            4096, 2304, 2048, 2048, 3328, 2048, 512, 4096, 2048, 0
        ];
        var table = new byte[halves.Length * 2 + 3 * 4];
        for (var index = 0; index < halves.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(table.AsSpan(index * 2), halves[index]);
        }

        for (var channel = 0; channel < 3; channel++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(halves.Length * 2 + channel * 4), 512);
        }

        return table;
    }

    /// <summary>Bytes placed after the code: a table, then a path the executable names.</summary>
    /// <param name="table">The table, or none.</param>
    /// <param name="path">The path as the disc names it, such as <c>\GAME\CD.WAD;1</c>.</param>
    /// <returns>The table followed by the path's ASCII bytes.</returns>
    private static byte[] NamingArchive(byte[] table, string path) => [.. table, .. Encoding.ASCII.GetBytes(path)];

    /// <summary>Creates an empty model file in a folder below the root.</summary>
    /// <param name="root">The disc folder.</param>
    /// <param name="name">The model's file name.</param>
    /// <param name="folders">The folders between the root and the model.</param>
    /// <returns>The model's path.</returns>
    private static string Model(string root, string name, params string[] folders)
    {
        var folder = Path.Combine([root, .. folders]);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [0]);
        return path;
    }
}
