// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Core.Formats.Script;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thug2XbxPackedParkCatalogTests(TestPaths paths)
{
    private static readonly string[] MenuScripts = ["scripts/game/Levels.qb", "scripts/game/menu/gamemenu_levelselect.qb"];
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private const string ScratchPrefix = "nmt-thug2-packed-parks-";
    private static readonly string[] RetailStems = ["TR", "BO", "BA", "BE", "AU", "NO", "ST", "SE", "SE2", "SC", "PH", "DJ", "LA", "CA", "AP"];

    [CorpusFact]
    public void RetailMenuSelectsFifteenPackagesAndBindsOnlyTheOriginalOccurrence()
    {
        var (root, scripts) = RetailScripts();
        var token = TestContext.Current.CancellationToken;
        var pre = Path.GetDirectoryName(scripts)!;
        var data = Directory.GetParent(pre)!.FullName;
        foreach (var input in new[] { root, data, pre, scripts, Path.Combine(root, "default.xbe") })
        {
            Assert.Equal(scripts, Thug2XbxPackedParkCatalog.FindScriptPackage(input));
        }
        var parks = Thug2XbxPackedParkCatalog.Read(root, token);
        Assert.Equal(RetailStems, parks.Select(park => park.LevelStem));
        Assert.Equal(Enumerable.Range(0, 15), parks.Select(park => park.MenuIndex));
        Assert.All(parks, park =>
        {
            Assert.False(park.IsNetworkVariant);
            Assert.Equal(park.LevelStem + "scn.prx", Path.GetFileName(park.ScenePackagePath), ignoreCase: true);
            Assert.Equal(park.LevelStem + "col.prx", Path.GetFileName(park.CollisionPackagePath), ignoreCase: true);
            Assert.NotNull(park.ArtworkPath);
        });
        var dj = parks[11];
        Assert.Equal("Downhill Jam", dj.Name);
        Assert.Equal("loadscrn_downhill.img.xbx", Path.GetFileName(dj.ArtworkPath), ignoreCase: true);
        Assert.Equal(dj, Assert.Single(Thug2XbxPackedParkCatalog.Read(dj.ScenePackagePath, token)));
        var alreadyPresent = RetailStems.Where(stem => stem != "DJ").ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(dj, Assert.Single(Thug2XbxPackedParkCatalog.Read(scripts, alreadyPresent, token)));

        var owner = ArchiveAssetBackend.TryOpen(dj.ScenePackagePath);
        Assert.NotNull(owner);
        using var sceneLease = owner.FileSystem;
        var main = Thug2XbxPackedParkCatalog.FindMain(dj, owner, token);
        Assert.NotNull(main);
        Assert.True(Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(main, token));
        Assert.True(Thug2XbxPackedParkCatalog.TryResolve(main, out var resolved, token));
        Assert.NotNull(resolved);
        Assert.Equal(dj, resolved.Park);
        Assert.Same(main, resolved.LevelSource);
        Assert.Same(owner, resolved.SkySource.Backend);
        Assert.Same(owner, resolved.LevelTextureSource.Backend);
        Assert.Same(owner, resolved.SkyTextureSource.Backend);
        Assert.Equal("levels/DJ_sky/DJ_sky.scn.xbx", resolved.SkySource.Entry.FullName, ignoreCase: true);
        Assert.Equal(519104, main.Entry.Size);
        Assert.Equal(7750, resolved.SkySource.Entry.Size);
        Assert.False(Thug2XbxPackedParkCatalog.TryResolve(resolved.SkySource, out _, token));
        var forged = new ArchiveAssetSource(owner, new ArchiveEntry { Directory = main.Entry.Directory, Name = main.Entry.Name });
        Assert.False(Thug2XbxPackedParkCatalog.TryResolve(forged, out _, token));
        Assert.Null(Thug2XbxPackedParkCatalog.FindCollision(dj, owner, token));

        var collision = ArchiveAssetBackend.TryOpen(dj.CollisionPackagePath!);
        Assert.NotNull(collision);
        using var collisionLease = collision.FileSystem;
        Assert.Null(Thug2XbxPackedParkCatalog.FindMain(dj, collision, token));
        var member = Thug2XbxPackedParkCatalog.FindCollision(dj, collision, token);
        Assert.NotNull(member);
        Assert.Equal(170072, member.Entry.Size);
    }

    [CorpusFact]
    public void BareRepackedScriptsKeepOnlyCompleteUniqueSceneOwnersAndReleaseAllListHandles()
    {
        var (root, original) = RetailScripts();
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory(ScratchPrefix);
        try
        {
            var pre = temp.CreateSubdirectory("Data/pre").FullName;
            var scripts = Path.Combine(pre, "qb_scripts.prx");
            WriteOriginalScripts(original, scripts);
            Assert.NotEqual(new FileInfo(original).Length, new FileInfo(scripts).Length);
            var training = Path.Combine(pre, "TRscn.prx");
            var boston = Path.Combine(pre, "BOscn.prx");
            File.WriteAllBytes(training, ScriptSourceScannerFixture.BuildPre(SceneMembers("TR")));
            var bo = SceneMembers("BO");
            File.WriteAllBytes(boston, ScriptSourceScannerFixture.BuildPre([.. bo, bo[0]]));
            File.WriteAllBytes(Path.Combine(pre, "BAscn.prx"), [1, 2, 3]);
            var rows = Thug2XbxPackedParkCatalog.Read(temp.FullName, token);
            var park = Assert.Single(rows);
            Assert.Equal("Training", park.Name);
            Assert.Null(park.ArtworkPath);
            Assert.Null(park.CollisionPackagePath);
            foreach (var path in new[] { scripts, training, boston })
            {
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.True(exclusive.Length > 0);
            }
            var backend = ArchiveAssetBackend.TryOpen(training);
            Assert.NotNull(backend);
            using var owner = backend.FileSystem;
            var main = Thug2XbxPackedParkCatalog.FindMain(park, backend, token);
            Assert.NotNull(main);
            Assert.True(Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(main, token));
            File.WriteAllBytes(scripts, ScriptSourceScannerFixture.BuildPre(("scripts/game/Levels.qb", new byte[] { 0 })));
            File.WriteAllBytes(Path.Combine(temp.FullName, "default.xbe"), [1, 2, 3]);
            Assert.False(Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(main, token));
            Assert.False(Thug2XbxPackedParkCatalog.TryResolve(main, out _, token));
            Assert.Empty(Thug2XbxPackedParkCatalog.Read(temp.FullName, token));
            var header = new byte[0x200];
            using (var xbe = File.OpenRead(Path.Combine(root, "default.xbe"))) { xbe.ReadExactly(header); }
            File.WriteAllBytes(Path.Combine(temp.FullName, "default.xbe"), header);
            Assert.True(Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(main, token));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), ScratchPrefix);
        }
    }

    [Fact]
    public void CancelledListingRejectsEvenAnUnrecognizedSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => Thug2XbxPackedParkCatalog.Read("unrecognized", cancellation.Token));
    }

    private static (string, byte[])[] SceneMembers(string stem) =>
    [
        ($"levels/{stem}/{stem}.scn.xbx", [1]), ($"levels/{stem}/{stem}.tex.xbx", [2]),
        ($"levels/{stem}_sky/{stem}_sky.scn.xbx", [3]), ($"levels/{stem}_sky/{stem}_sky.tex.xbx", [4])
    ];

    private static void WriteOriginalScripts(string original, string destination)
    {
        var backend = ArchiveAssetBackend.TryOpen(original);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var members = MenuScripts
            .Select(path => (path, backend.ReadEntryBytes(Assert.Single(backend.Entries,
                entry => entry.FullName.Equals(path, StringComparison.OrdinalIgnoreCase))))).ToArray();
        File.WriteAllBytes(destination, ScriptSourceScannerFixture.BuildPre(members));
    }

    private (string Root, string Scripts) RetailScripts()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Xbox THUG2 retail packages unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Xbox));
        var scripts = FileSystemAssetSource.FindRelativeFile(root, "data/pre/qb_scripts.prx");
        Assert.SkipWhen(scripts is null, "Original Xbox THUG2 script package unavailable.");
        return (root, scripts);
    }
}
