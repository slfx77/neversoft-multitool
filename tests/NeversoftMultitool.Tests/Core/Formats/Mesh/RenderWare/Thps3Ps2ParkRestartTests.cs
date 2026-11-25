// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Script;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3Ps2ParkRestartTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private const string Main = "Levels/Foun/Foun.bsp";
    private const string Nodes = "Levels/Foun/Foun.qb";

    [CorpusFact]
    public void OriginalFoundryWadAndExpandedPackagesResolveTheSamePlayerOnePositionAndAngles()
    {
        var token = TestContext.Current.CancellationToken;
        var bsp = Retail("SKATE3/pre/FounBSP/" + Main);
        Assert.True(Thps3Ps2LevelManifest.TryResolve(bsp, out var expanded));
        Assert.NotNull(expanded);
        var loose = Thps3Ps2ParkRestart.ReadExpanded(expanded, token);
        Assert.NotNull(loose);
        Assert.Equal("TRG_Restart_1P", loose.Name);
        Assert.Equal(Key.HashLower(loose.Name), loose.NameChecksum);
        Assert.Equal(new Vector3(-4060.667f, 131.99933f, -4604.3794f), loose.Position);
        Assert.Equal(new Vector3(0f, -3.141593f, 0f), loose.AnglesRadians);

        var disc = ArchiveAssetBackend.TryOpen(Retail("SKATE3.WAD"));
        Assert.NotNull(disc);
        using var discOwner = disc.FileSystem;
        var main = disc.TryOpenNested(Assert.Single(disc.FindAllByName("FounBSP.pre")), token);
        Assert.NotNull(main);
        using var mainOwner = main.FileSystem;
        var input = new ArchiveAssetSource(main, Assert.Single(main.FindAllByName("Foun.bsp")));
        Thps3Ps2ParkRestart? packed = null;
        var entry = Thps3Ps2LevelPackages.Read(input, _ => Assert.Fail("Foundry has no sky."), token, node => packed = node);
        Assert.Equal(Nodes, entry?.NodeArrayAssetPath, ignoreCase: true);
        Assert.Equal(loose, packed);
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingMalformedAndAmbiguousNodeMembersPreserveThePark(bool packaged)
    {
        var token = TestContext.Current.CancellationToken;
        var manifest = await File.ReadAllBytesAsync(Retail("SKATE3/Scripts/levels.qb"), token);
        var nodeBytes = await File.ReadAllBytesAsync(Retail("SKATE3/pre/Foun/" + Nodes), token);
        const string prefix = "nmt-thps3-restart-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            await WriteFile("SKATE3/Scripts/levels.qb", manifest);
            var main = await Write("Scene", Main, [1]);
            await Write("Unrelated", "Levels/Other/Foun.qb", nodeBytes);
            Assert.Null(Read(main));
            await Write("Nodes", Nodes, [3]);
            Assert.Null(Read(main));
            await Write("Nodes", Nodes, nodeBytes);
            Assert.Equal("TRG_Restart_1P", Read(main)?.Name);
            await Write("Duplicate", Nodes, nodeBytes);
            Assert.Null(Read(main));
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }

        async Task<string> WriteFile(string relative, byte[] data)
        {
            var path = Path.GetFullPath(relative, directory.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, data, token);
            return path;
        }

        Task<string> Write(string package, string member, byte[] data) => packaged
            ? WriteFile($"SKATE3/pre/{package}.pre", ScriptSourceScannerFixture.BuildPre((member, data)))
            : WriteFile($"SKATE3/pre/{package}/{member}", data);

        Thps3Ps2ParkRestart? Read(string main)
        {
            if (!packaged)
            {
                Assert.True(Thps3Ps2LevelManifest.TryResolve(main, out var expanded));
                Assert.NotNull(expanded);
                return Thps3Ps2ParkRestart.ReadExpanded(expanded, token);
            }
            var archive = ArchiveAssetBackend.TryOpen(main);
            Assert.NotNull(archive);
            using var owner = archive.FileSystem;
            var source = new ArchiveAssetSource(archive, Assert.Single(archive.Entries));
            Thps3Ps2ParkRestart? restart = null;
            var entry = Thps3Ps2LevelPackages.Read(source, _ => Assert.Fail("Foundry has no sky."), token,
                node => restart = node);
            Assert.Equal("Foundry", entry?.DisplayName);
            return restart;
        }
    }

    private string Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail disc is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(path), $"The retail source {relative} is unavailable.");
        return path;
    }
}
