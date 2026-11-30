using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

public sealed class NestedJamdatArchiveTests
{
    [Theory]
    [InlineData("complete")]
    [InlineData("missing")]
    [InlineData("alias")]
    [InlineData("short")]
    public void NestedChildReadsOnlyExactSiblingChunks(string variant)
    {
        const int stride = 4096;
        var bytes = JamdatArchiveFixture.Build(stride, 6000);
        using var container = new MemoryStream();
        using (var zip = new ZipArchive(container, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n"u8);
            // Deliberately publish companions out of order, alongside an unrelated same-basename file.
            Add("a/game.2", bytes.AsSpan(stride * 2));
            Add("b/game.1", bytes.AsSpan(stride, stride));
            if (variant != "missing")
                Add("a/game.1", bytes.AsSpan(stride, variant == "short" ? stride - 1 : stride));
            if (variant == "alias")
                Add("a/game.01", bytes.AsSpan(stride, stride));
            Add("a/game.0", bytes.AsSpan(0, stride));

            void Add(string name, ReadOnlySpan<byte> content)
            {
                using var member = zip.CreateEntry(name).Open();
                member.Write(content);
            }
        }
        using var jar = ArchiveFileSystem.TryOpen(container.ToArray(), "thaw.jar", "thaw.jar");
        Assert.NotNull(jar);
        var first = Assert.IsType<ArchiveEntry>(jar.FindByPath("a/game.0"));
        Assert.True(ArchiveTypeDetector.CanNest(first.Name));
        Assert.False(ArchiveTypeDetector.CanNest("other.0"));
        using var cancel = new CancellationTokenSource();
        using var bundle = jar.TryOpenNested(first, cancel.Token);
        if (variant != "complete")
        {
            Assert.Null(bundle);
            return;
        }
        Assert.NotNull(bundle);
        Assert.Equal(ArchiveAssetType.Jamdat, bundle.Type);
        Assert.Same(jar, bundle.Parent);
        Assert.Equal("thaw.jar::a/game.0", bundle.DisplayPath);
        Assert.Equal(["member_000.bin", "member_001.bin"], bundle.Entries.Select(member => member.Name));
        cancel.Cancel();
        jar.Dispose();
        Assert.Equal(bytes.AsSpan(JamdatArchiveFixture.HeaderLength, 6000).ToArray(), bundle.ReadEntry(bundle.Entries[0]));
        using var cursor = bundle.OpenRead(bundle.Entries[1], TestContext.Current.CancellationToken);
        bundle.Dispose();
        var delivered = new byte[6000];
        cursor.ReadExactly(delivered);
        Assert.Equal(bytes.AsSpan(JamdatArchiveFixture.HeaderLength + 6000).ToArray(), delivered);
    }
}
