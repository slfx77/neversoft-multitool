// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Script;
using NeversoftMultitool.Tests.Helpers;
using Catalog = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3Ps2ParkCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private static readonly string[] Names = ["Foundry", "Canada", "Rio", "Suburbia", "Airport", "Skater Island",
        "Los Angeles", "Tokyo", "Cruise Ship", "Warehouse", "Burnside", "Roswell", "Tutorials"];
    private static readonly string[] Images = ["foundry", "can", "rio", "sub", "ap", "si", "la", "tok", "ship",
        "warehouse", "burnside", "roswell", "tutorials"];

    [CorpusFact]
    public void OriginalWadAndExpandedMenuKeepTheSameOrderDefaultArtworkAndSkyOwners()
    {
        var root = Retail();
        var token = TestContext.Current.CancellationToken;
        var loose = Catalog.ReadLoose(root, out var total, token);
        Assert.Equal(13, total);
        var disc = Catalog.FindDisc(root);
        Assert.NotNull(disc);
        Assert.Null(Catalog.FindLooseSource(disc));
        Assert.Null(Catalog.FindDisc(Path.Combine(root, "SKATE3")));
        var wad = ArchiveAssetBackend.TryOpen(disc);
        Assert.NotNull(wad);
        using var owner = wad.FileSystem;
        var packed = Catalog.ReadArchive(wad, token);
        Assert.Equal(Names, loose.Select(park => park.Name));
        Assert.Equal(Names, packed.Select(park => park.Name));
        Assert.Equal(Enumerable.Range(0, 13), packed.Select(park => park.MenuIndex));
        for (var i = 0; i < loose.Count; i++)
        {
            var file = loose[i];
            var original = packed[i];
            Assert.Equal(file.ClipDistances, original.ClipDistances);
            Assert.True(file.HasTextureDictionaries);
            Assert.True(original.HasTextureDictionaries);
            Assert.Equal(i == 0, file.Main.HasStartupObjectFiles);
            Assert.Equal(i == 0, original.Main.HasStartupObjectFiles);
            Assert.Null(file.Main.MemberPath);
            Assert.NotNull(file.AlternativeMain);
            Assert.Equal(original.Main.MemberPath, file.AlternativeMain.MemberPath, ignoreCase: true);
            Assert.NotNull(original.Artwork);
            Assert.NotNull(file.Artwork);
            Assert.Equal("images/loadscrn_" + Images[i] + ".png", original.Artwork.MemberPath, ignoreCase: true);
            Assert.Equal(Path.GetFileName(original.Artwork.MemberPath), Path.GetFileName(file.Artwork.OwnerPath), ignoreCase: true);
            Assert.Equal(i is 0 or 9, original.Sky is null);
        }
        var foundry = packed[0];
        Assert.Equal(new Thps3Ps2ClipDistances(12, 20000), foundry.ClipDistances);
        Assert.Null(packed[9].ClipDistances); // Warehouse's load script does not set clipping distances.
        Assert.Equal("pre/FounBSP.pre", foundry.Main.PackageMember, ignoreCase: true);
        Assert.Equal("Levels/Foun/Foun.bsp", foundry.Main.MemberPath, ignoreCase: true);
        var tutorialSky = packed[^1].Sky;
        Assert.NotNull(tutorialSky);
        Assert.Equal("pre/Sk3Ed_Bch.pre", tutorialSky.PackageMember, ignoreCase: true);
        Assert.Equal("Levels/Sk3Ed_Bch_Sky/Sk3Ed_Bch_Sky.bsp", tutorialSky.MemberPath, ignoreCase: true);
        var discSky = Catalog.FindDirectCounterpart(tutorialSky);
        Assert.NotNull(discSky);
        Assert.Equal(new Catalog.Asset(disc, null, tutorialSky.MemberPath), discSky);
        Assert.IsType<ArchiveAssetSource>(Catalog.Resolve(discSky, wad, NoNested, token));
        Assert.Null(Catalog.FindDirectCounterpart(discSky));
        var looseSky = Catalog.FindDirectCounterpart(loose[^1].Sky!);
        Assert.NotNull(looseSky);
        Assert.Equal(tutorialSky.MemberPath,
            Path.GetRelativePath(Path.Combine(root, "SKATE3"), looseSky.OwnerPath).Replace('\\', '/'), ignoreCase: true);
        Assert.Equal(looseSky, Catalog.FindDirectCounterpart(loose[^1].AlternativeSky!));
        Assert.Null(Catalog.FindDirectCounterpart(looseSky));
        Assert.Equal(loose[0].Main.OwnerPath, Catalog.FindExpandedCounterpart(foundry.Main)?.OwnerPath);
        var picture = Catalog.Resolve(foundry.Artwork!, wad, NoNested, token);
        Assert.NotNull(picture);
        using var png = picture.OpenRead(token);
        Span<byte> signature = stackalloc byte[8];
        png.ReadExactly(signature);
        Assert.True(signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
    }

    [CorpusFact]
    public async Task MissingLooseDictionarySelectsThePackagedPairAndExplicitInputsStayLocal()
    {
        var original = Catalog.FindLooseSource(Retail());
        Assert.NotNull(original);
        var token = TestContext.Current.CancellationToken;
        const string prefix = "nmt-ps2-park-catalog-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var qb = await File.ReadAllBytesAsync(original, token);
            var manifest = await Write("SKATE3/Scripts/levels.qb", qb);
            var main = await Write("SKATE3/pre/FoundrySource/Levels/Foun/Foun.bsp", [4]);
            const string path = "Levels/Foun/Foun.bsp";
            var pre = await Write("SKATE3/pre/FoundryRuntime.pre", ScriptSourceScannerFixture.BuildPre((path, [1]), ("Levels/Foun/Foun.tex", [2])));
            await Write("SKATE3/pre/FoundrySource/Levels/Foun/Foun.dff", [3]);
            await Write("SKATE3/pre/FoundryNodes/Levels/Foun/Foun.qb", [4]);
            await Write("SKATE3/Levels/Editor/Foun.bsp", [1]);
            await Write("Other/SKATE3/Levels/Foun/Foun.bsp", [1]);
            var chosen = Assert.Single(Catalog.ReadLoose(manifest, out var count, token));
            Assert.Equal(13, count);
            Assert.Equal(pre, chosen.Main.OwnerPath);
            Assert.Equal(main, chosen.AlternativeMain?.OwnerPath);
            Assert.Null(Catalog.FindDirectCounterpart(chosen.Main));
            var editor = await Write("SKATE3/Levels/Foun/Foun.bsp", [9]);
            Assert.Equal(editor, Catalog.FindDirectCounterpart(chosen.Main)?.OwnerPath);
            Assert.Equal(editor, Catalog.FindDirectCounterpart(chosen.AlternativeMain!)?.OwnerPath);
            Assert.True(chosen.HasTextureDictionaries);
            Assert.False(chosen.Main.HasStartupObjectFiles);
            Assert.True(chosen.AlternativeMain!.HasStartupObjectFiles);
            Assert.Null(chosen.Artwork);
            Assert.Equal(main, Assert.Single(Catalog.ReadLoose(main, token)).Main.OwnerPath);
            Assert.Equal(pre, Assert.Single(Catalog.ReadLoose(pre, token)).Main.OwnerPath);
            File.Delete(pre);
            var remaining = Assert.Single(Catalog.ReadLoose(manifest, token));
            Assert.Equal(main, remaining.Main.OwnerPath);
            Assert.False(remaining.HasTextureDictionaries);
            Assert.True(remaining.Main.HasStartupObjectFiles);
            await Write("SKATE3/pre/SecondNodeOwner/Levels/Foun/Foun.qb", [5]);
            Assert.False(Assert.Single(Catalog.ReadLoose(manifest, token)).Main.HasStartupObjectFiles);
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }

        async Task<string> Write(string relative, byte[] data)
        {
            var destination = Path.GetFullPath(relative, directory.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllBytesAsync(destination, data, token);
            return destination;
        }
    }

    [Fact]
    public async Task ResolveRejectsOtherPhysicalOwnersAndDuplicateMemberOccurrences()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        const string member = "Levels/Foun/Foun.bsp";
        var path = await fixture.WriteFileAsync("source.pre", ScriptSourceScannerFixture.BuildPre((member, [1]), (member, [2])), token);
        var other = await fixture.WriteFileAsync("other.pre", ScriptSourceScannerFixture.BuildPre((member, [3])), token);
        var pre = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(pre);
        using var owner = pre.FileSystem;
        Assert.Null(Catalog.Resolve(new Catalog.Asset(path, null, member), pre, NoNested, token));
        Assert.Null(Catalog.Resolve(new Catalog.Asset(other, null, member), pre, NoNested, token));
        Assert.Null(Catalog.Resolve(new Catalog.Asset(other, null, null), pre, NoNested, token));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        await stop.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => Catalog.ReadArchive(pre, stop.Token));
    }

    private static ArchiveAssetBackend? NoNested(ArchiveAssetBackend parent, ArchiveEntry entry, CancellationToken token) =>
        throw new InvalidOperationException("The exact source does not need a nested archive.");

    private string Retail()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The original THPS3 PS2 disc is unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Build));
        Assert.SkipUnless(File.Exists(Path.Combine(root, "SKATE3.WAD")), "The original THPS3 PS2 WAD is unavailable.");
        return root;
    }
}
