// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class P8SkaterCatalogScopeTests(TestPaths paths)
{
    [Fact]
    public void OriginalProvingGroundDoesNotBecomeAProject8RosterDespiteMatchingPackageNames()
    {
        var root = Original("Tony Hawk's Proving Ground (2007-8-30, X360 - Final)");
        var profile = P8SkaterCatalog.FindProfilePath(root, TestContext.Current.CancellationToken);
        Assert.SkipWhen(profile is null, "Original Proving Ground QB package unavailable.");

        Assert.Null(P8SkaterCatalog.Find(root, TestContext.Current.CancellationToken));
        Assert.Null(P8SkaterCatalog.Find(profile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void OriginalThawPackageDoesNotBecomeAProject8Roster()
    {
        var root = Original("Tony Hawk's American Wasteland (2005-10-29, X360 - Final)");
        var profile = FileSystemAssetSource.FindRelativeFile(root, "Compressed/Pak/qb.pak.xen");
        Assert.SkipWhen(profile is null, "Original THAW Xbox QB package unavailable.");

        Assert.Null(P8SkaterCatalog.Find(root, TestContext.Current.CancellationToken));
        Assert.Null(P8SkaterCatalog.Find(profile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Project8ScriptOwnershipKeepsIncompleteRosterInspectableWithoutPhysicalActors()
    {
        var root = Original("Tony Hawk's Project 8 (2006-11-7, X360 - Final)");
        var profile = P8SkaterCatalog.FindProfilePath(root, TestContext.Current.CancellationToken);
        Assert.SkipWhen(profile is null, "Original Project 8 Xbox QB package unavailable.");
        var owner = Path.GetDirectoryName(profile)!;
        var companions = new[] { "qb.pak.xen", "qb.pab.xen", "cas.pak.xen" }
            .Select(name => FileSystemAssetSource.FindRelativeFile(owner, name)).ToArray();
        Assert.SkipWhen(companions.Any(static path => path is null), "Original Project 8 roster/CAS pair unavailable.");
        var fixture = Directory.CreateTempSubdirectory("nmt-p8-xen-roster-");
        try
        {
            var pak = fixture.CreateSubdirectory("DATA/COMPRESSED/PAK");
            foreach (var source in companions)
            {
                File.Copy(source!, Path.Combine(pak.FullName, Path.GetFileName(source!)));
            }

            var catalog = Assert.IsType<P8SkaterCatalog>(P8SkaterCatalog.Find(fixture.FullName,
                TestContext.Current.CancellationToken));

            Assert.True(catalog.IsXbox360);
            Assert.Equal(32, catalog.Profiles.Count);
            Assert.NotNull(catalog.FindProfile("Tony Hawk"));
            Assert.Empty(catalog.Entries);
        }
        finally
        {
            fixture.Delete(true);
        }
    }

    private string Original(string title)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, title);
        Assert.SkipWhen(!Directory.Exists(root), "Original Xbox build unavailable.");
        return root;
    }
}
