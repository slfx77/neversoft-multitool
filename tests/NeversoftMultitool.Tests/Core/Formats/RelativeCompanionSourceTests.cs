using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>Exercises exact owner-relative reads independently of the DDM parser and legacy basename fallbacks.</summary>
public sealed class RelativeCompanionSourceTests
{
    /// <summary>Loose files resolve each exact child segment case-insensitively without falling back to the owner's basename.</summary>
    [Fact]
    public void FileSystemRelativeRead_UsesOnlyTheUniqueAuthoredChildPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Nmt_RelativeSource_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "DETAIL"));
        try
        {
            var source = new FileSystemAssetSource(Path.Combine(directory, "map.ddm"));
            File.WriteAllBytes(Path.Combine(directory, "DETAIL", "WOOD.DDS"), [1, 2]);
            File.WriteAllBytes(Path.Combine(directory, "wood.dds"), [9]);
            Assert.Equal(new byte[] { 1, 2 }, source.TryReadRelativeCompanion("detail/wood.dds"));
            Assert.Equal(new byte[] { 1, 2 }, source.TryReadRelativeCompanion("DETAIL\\WOOD.DDS"));
            Assert.Null(source.TryReadRelativeCompanion("other/wood.dds"));
            Assert.Null(source.TryReadRelativeCompanion("detail/missing.dds"));
            if (!OperatingSystem.IsWindows())
            {
                File.WriteAllBytes(Path.Combine(directory, "DETAIL", "wood.dds"), [3]);
                Assert.Null(source.TryReadRelativeCompanion("detail/WOOD.DDS"));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Archive paths retain the selected owner's directory and do not inherit unique remote basename fallback.</summary>
    [Fact]
    public void ArchiveRelativeRead_UsesOnlyTheSelectedOwnerAndDeclaredChild()
    {
        var (wadPath, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("levels/a/map.ddm", [1]), ("levels/a/detail/wood.dds", [2]),
            ("levels/a/wood.dds", [3]), ("levels/b/detail/wood.dds", [4]),
            ("levels/b/detail/remote.dds", [5]));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(wadPath));
            var source = new ArchiveAssetSource(backend, Assert.IsType<ArchiveEntry>(backend.FindByPath("levels/a/map.ddm")));
            Assert.Equal(new byte[] { 2 }, source.TryReadRelativeCompanion("DETAIL\\WOOD.DDS"));
            Assert.Null(source.TryReadRelativeCompanion("detail/remote.dds"));
            Assert.Equal(new byte[] { 5 }, source.TryReadCompanion("remote.dds"));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Two case-folded occurrences of the declared archive path remain ambiguous even when one spelling matches exactly.</summary>
    [Fact]
    public void ArchiveRelativeRead_RefusesCaseFoldedDuplicateOccurrences()
    {
        var (wadPath, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("levels/a/map.ddm", [1]), ("levels/a/detail/wood.dds", [2]), ("levels/a/DETAIL/WOOD.DDS", [3]));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(wadPath));
            var source = new ArchiveAssetSource(backend, Assert.IsType<ArchiveEntry>(backend.FindByPath("levels/a/map.ddm")));
            Assert.Null(source.TryReadRelativeCompanion("detail/wood.dds"));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Rooted, traversal, empty and filesystem-alias paths are rejected before either source can resolve them.</summary>
    /// <param name="path">An invalid owner-relative request.</param>
    [Theory]
    [InlineData("")]
    [InlineData("../wood.dds")]
    [InlineData("detail/../wood.dds")]
    [InlineData("detail/./wood.dds")]
    [InlineData("detail//wood.dds")]
    [InlineData("/detail/wood.dds")]
    [InlineData("C:\\detail\\wood.dds")]
    [InlineData("\\\\server\\detail\\wood.dds")]
    [InlineData("detail/wood.dds:stream")]
    [InlineData("detail /wood.dds")]
    [InlineData("detail./wood.dds")]
    [InlineData("detail/*.dds")]
    public void RelativeRead_RefusesPathsOutsideItsDeclaredChildNamespace(string path)
    {
        Assert.Null(AssetSource.NormalizeRelativeCompanionPath(path));
        Assert.Null(new FileSystemAssetSource(Path.Combine(Path.GetTempPath(), "map.ddm")).TryReadRelativeCompanion(path));
        var (wadPath, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(("levels/a/map.ddm", [1]));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(wadPath));
            var source = new ArchiveAssetSource(backend, Assert.IsType<ArchiveEntry>(backend.FindByPath("levels/a/map.ddm")));
            Assert.Null(source.TryReadRelativeCompanion(path));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(directory, true);
        }
    }

    /// <summary>A source that implements only legacy basename lookup must explicitly opt into exact owner-relative reads.</summary>
    [Fact]
    public void CustomSource_DefaultRelativeReadDoesNotInvokeBasenameFallback()
    {
        var source = new BasenameSource();
        Assert.Null(source.TryReadRelativeCompanion("detail/wood.dds"));
        Assert.Equal(0, source.Reads);
    }

    private sealed class BasenameSource : AssetSource
    {
        internal int Reads { get; private set; }
        public override string DisplayName => "unqualified::map.ddm";
        public override string EntryName => "map.ddm";
        public override byte[] ReadBytes() => [];
        public override bool CompanionExists(string nameWithExtension) => false;
        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            Reads++;
            return [1];
        }
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => TryReadCompanion(stem);
    }
}
