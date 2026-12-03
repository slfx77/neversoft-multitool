// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3Ps2ParkPropSourcesTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private const string Main = "Levels/Foun/Foun.bsp";
    private const string Props = "Levels/Foun/Foun.dff";
    private const string Nodes = "Levels/Foun/Foun.qb";
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly byte[] PropBytes = [7, 19, 31];
    private static readonly Thps3Ps2LevelManifest.Entry Level = new("Foundry", "Load_Foundry", Main, null, null, null);

    [CorpusFact]
    public void OriginalExpandedPreAndWadShareNodesLightingAndExactAdjacentDff()
    {
        var expandedMain = new FileSystemAssetSource(Retail("SKATE3/pre/FounBSP/" + Main));
        Assert.True(Thps3Ps2LevelManifest.TryResolve(expandedMain.FileSystemPath, out var expanded));
        Assert.NotNull(expanded);
        var script = Thps3Ps2ParkRestart.ReadExpandedScript(expanded, Token);
        Assert.NotNull(script);
        var restart = Thps3Ps2ParkRestart.Read(script, Token);
        Assert.NotNull(restart);
        Assert.Equal(Thps3Ps2ParkRestart.ReadExpanded(expanded, Token), restart);
        var lighting = Thps3Ps2LevelPackages.ReadExpandedLighting(expanded, Token);
        Assert.NotNull(lighting);
        Assert.Equal(((byte)51, (byte)47, (byte)44), (lighting.Ambient.R, lighting.Ambient.G, lighting.Ambient.B));
        Assert.Equal(0.1f, lighting.AmbientModulation);
        Assert.Equal([(90f, 140f, 0.4f, true), (310f, 0f, 1f, true), (45f, 0f, 0.1f, true)],
            lighting.Directions.Select(direction => (direction.Pitch, direction.Heading, direction.Modulation, direction.Active)));
        var loose = Thps3Ps2ParkPropSources.Find(expandedMain, expanded.ManifestEntry, Token);
        Assert.NotNull(loose);
        var expected = loose.ReadBytes();
        Assert.Equal(440_418, expected.Length);

        var physical = ArchiveAssetBackend.TryOpen(Retail("SKATE3/pre/FounBSP.pre"));
        Assert.NotNull(physical);
        using (physical.FileSystem)
        {
            Check(physical);
        }
        var wad = ArchiveAssetBackend.TryOpen(Retail("SKATE3.WAD"));
        Assert.NotNull(wad);
        using var wadOwner = wad.FileSystem;
        var nested = wad.TryOpenNested(Assert.Single(wad.FindAllByName("FounBSP.pre")), Token);
        Assert.NotNull(nested);
        using var nestedOwner = nested.FileSystem;
        Check(nested);

        void Check(ArchiveAssetBackend backend)
        {
            var source = new ArchiveAssetSource(backend, Thps3Ps2LevelPackages.FindUnique(backend.Entries, Main)!);
            QbFile? observed = null;
            Thps3Ps2ParkRestart? observedRestart = null;
            Thps3Ps2ParkLighting? observedLighting = null;
            var calls = 0;
            var entry = Thps3Ps2LevelPackages.Read(source, _ => Assert.Fail("Foundry has no sky."), Token,
                value => observedRestart = value, value => { observed = value; calls++; },
                value => observedLighting = value);
            Assert.NotNull(entry);
            Assert.NotNull(observed);
            Assert.Equal(1, calls);
            Assert.Equal(script.Tokens.Count, observed.Tokens.Count);
            Assert.Equal(restart, observedRestart);
            Assert.Equal(observedRestart, Thps3Ps2ParkRestart.Read(observed, Token));
            Assert.NotNull(observedLighting);
            Assert.Equal(lighting.Ambient, observedLighting.Ambient);
            Assert.Equal(lighting.AmbientModulation, observedLighting.AmbientModulation);
            Assert.Equal(lighting.Directions.ToArray(), observedLighting.Directions.ToArray());
            var props = Assert.IsType<ArchiveAssetSource>(Thps3Ps2ParkPropSources.Find(source, entry, Token));
            Assert.Same(backend, props.Backend);
            Assert.Equal(Props, props.Entry.FullName, ignoreCase: true);
            Assert.Equal(expected, props.ReadBytes());
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
            Assert.Throws<OperationCanceledException>(() => Thps3Ps2LevelPackages.Read(source,
                _ => Assert.Fail("Foundry has no sky."), cancelled.Token, readNodes: _ => cancelled.Cancel()));
            using var cursor = source.OpenRead(Token);
            Assert.True(cursor.ReadByte() >= 0);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BorrowedPreNeverUsesAnotherPathOrAnAmbiguousOccurrence(bool nested)
    {
        using var fixture = new ScriptSourceScannerFixture();
        foreach (var copies in new[] { 1, 0, 2 })
        {
            var members = new List<(string Name, byte[] Data)> { (Main, [1]), ("Unrelated/Foun.dff", [99]) };
            for (var index = 0; index < copies; index++)
            {
                members.Add((Props, PropBytes));
            }
            var bytes = ScriptSourceScannerFixture.BuildPre(members.ToArray());
            var path = nested ? await WriteWad(fixture, ("pre/FounBSP.pre", bytes))
                : await fixture.WriteFileAsync("SKATE3/pre/FounBSP.pre", bytes, Token);
            var root = ArchiveAssetBackend.TryOpen(path);
            Assert.NotNull(root);
            using var rootOwner = root.FileSystem;
            var child = nested ? root.TryOpenNested(Assert.Single(root.Entries), Token) : null;
            using var childOwner = child?.FileSystem;
            var backend = child ?? root;
            var mainEntry = Assert.Single(backend.FindAllByName("Foun.bsp"));
            var main = new ArchiveAssetSource(backend, mainEntry);
            var actual = Thps3Ps2ParkPropSources.Find(main, Level, Token);
            if (copies == 1)
            {
                var archived = Assert.IsType<ArchiveAssetSource>(actual);
                Assert.Same(backend, archived.Backend);
                Assert.Equal(PropBytes, archived.ReadBytes());
            }
            else
            {
                Assert.Null(actual);
            }
            var fabricated = new ArchiveAssetSource(backend, new ArchiveEntry
            {
                Name = mainEntry.Name,
                Directory = mainEntry.Directory,
                Size = mainEntry.Size,
                Offset = mainEntry.Offset
            });
            Assert.Null(Thps3Ps2ParkPropSources.Find(fabricated, Level, Token));
            Assert.Null(Thps3Ps2ParkPropSources.Find(main, Level with { LevelAssetPath = "Levels/Other/Foun.bsp" }, Token));
            using var retained = main.OpenRead(Token);
            Assert.Equal(1, retained.ReadByte());
        }
    }

    [Fact]
    public async Task ExpandedLookupStaysInsideItsSelectedRuntimePackage()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var mainPath = await fixture.WriteFileAsync("SKATE3/pre/Selected/" + Main, [1], Token);
        await fixture.WriteFileAsync("SKATE3/pre/Other/" + Props, [99], Token);
        await fixture.WriteFileAsync("SKATE3/" + Props, [88], Token);
        var main = new FileSystemAssetSource(mainPath);
        Assert.Null(Thps3Ps2ParkPropSources.Find(main, Level, Token));
        var adjacent = await fixture.WriteFileAsync("SKATE3/pre/Selected/" + Props, PropBytes, Token);
        var found = Assert.IsType<FileSystemAssetSource>(Thps3Ps2ParkPropSources.Find(main, Level, Token));
        Assert.Equal(adjacent, found.FileSystemPath);
        Assert.Equal(PropBytes, found.ReadBytes());
        var unrelated = await fixture.WriteFileAsync("Other/Levels/Foun/Foun.bsp", [1], Token);
        await fixture.WriteFileAsync("Other/Levels/Foun/Foun.dff", PropBytes, Token);
        Assert.Null(Thps3Ps2ParkPropSources.Find(new FileSystemAssetSource(unrelated), Level, Token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => Thps3Ps2ParkPropSources.Find(main, Level, cancelled.Token));
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptionalNodeFailuresDoNotWithdrawMainAndDoNotPublishParsedNodes(bool packaged)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var manifest = await File.ReadAllBytesAsync(Retail("SKATE3/Scripts/levels.qb"), Token);
        var nodes = await File.ReadAllBytesAsync(Retail("SKATE3/pre/Foun/" + Nodes), Token);
        await fixture.WriteFileAsync("SKATE3/Scripts/levels.qb", manifest, Token);
        var main = await Write("Scene", Main, [1]);
        Assert.Null(Read());
        await Write("Nodes", Nodes, [3]);
        Assert.Null(Read());
        await Write("Nodes", Nodes, nodes);
        Assert.NotNull(Read());
        await Write("Duplicate", Nodes, nodes);
        Assert.Null(Read());

        Task<string> Write(string package, string member, byte[] bytes) => packaged
            ? fixture.WriteFileAsync($"SKATE3/pre/{package}.pre", ScriptSourceScannerFixture.BuildPre((member, bytes)), Token)
            : fixture.WriteFileAsync($"SKATE3/pre/{package}/{member}", bytes, Token);

        QbFile? Read()
        {
            if (!packaged)
            {
                Assert.True(Thps3Ps2LevelManifest.TryResolve(main, out var level));
                Assert.NotNull(level);
                return Thps3Ps2ParkRestart.ReadExpandedScript(level, Token);
            }
            var archive = ArchiveAssetBackend.TryOpen(main);
            Assert.NotNull(archive);
            using var owner = archive.FileSystem;
            QbFile? parsed = null;
            var input = new ArchiveAssetSource(archive, Assert.Single(archive.Entries));
            var entry = Thps3Ps2LevelPackages.Read(input, _ => Assert.Fail("Foundry has no sky."), Token,
                readNodes: value => parsed = value);
            Assert.Equal("Foundry", entry?.DisplayName);
            return parsed;
        }
    }

    [CorpusFact]
    public async Task DuplicateNodePackageOwnerDeclinesOnlyOptionalNodes()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var manifest = await File.ReadAllBytesAsync(Retail("SKATE3/Scripts/levels.qb"), Token);
        var nodes = await File.ReadAllBytesAsync(Retail("SKATE3/pre/Foun/" + Nodes), Token);
        var path = await WriteWad(fixture,
            ("Scripts/levels.qb", manifest),
            ("pre/FounBSP.pre", ScriptSourceScannerFixture.BuildPre((Main, [1]))),
            ("pre/Nodes.pre", ScriptSourceScannerFixture.BuildPre((Nodes, nodes))),
            ("pre/nodes.pre", ScriptSourceScannerFixture.BuildPre(("Unrelated/Foun.qb", nodes))));
        var wad = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(wad);
        using var wadOwner = wad.FileSystem;
        var main = wad.TryOpenNested(Assert.Single(wad.FindAllByName("FounBSP.pre")), Token);
        Assert.NotNull(main);
        using var mainOwner = main.FileSystem;
        var source = new ArchiveAssetSource(main, Assert.Single(main.Entries));
        var entry = Thps3Ps2LevelPackages.Read(source, _ => Assert.Fail("Foundry has no sky."), Token,
            _ => Assert.Fail("Ambiguous package cannot supply a restart."),
            _ => Assert.Fail("Ambiguous package cannot supply parsed nodes."));
        Assert.Equal("Foundry", entry?.DisplayName);
        using var retained = source.OpenRead(Token);
        Assert.Equal(1, retained.ReadByte());
    }

    private static async Task<string> WriteWad(ScriptSourceScannerFixture fixture, params (string Name, byte[] Bytes)[] entries)
    {
        using var index = new MemoryStream();
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(index, Encoding.ASCII, true))
        {
            foreach (var entry in entries)
            {
                writer.Write(Encoding.ASCII.GetBytes(entry.Name + "\0"));
                writer.Write(new byte[(4 - index.Position % 4) % 4]);
                writer.Write(checked((uint)data.Position));
                writer.Write(checked((uint)entry.Bytes.Length));
                data.Write(entry.Bytes);
            }
            writer.Write((byte)0xFF);
        }
        await fixture.WriteFileAsync("SKATE3.HED", index.ToArray(), Token);
        return await fixture.WriteFileAsync("SKATE3.WAD", data.ToArray(), Token);
    }

    private string Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail disc is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(path), $"The retail source {relative} is unavailable.");
        return path;
    }
}
