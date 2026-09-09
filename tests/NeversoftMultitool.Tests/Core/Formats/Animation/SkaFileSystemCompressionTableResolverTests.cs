using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaFileSystemCompressionTableResolverTests
{
    [Fact]
    public void MissingPair_IsRetriedAfterFilesAreAdded()
    {
        using var fixture = new ResolverFixture();

        Assert.Null(SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath));

        ResolverFixture.WritePair(fixture.NearTableDirectory, 123, 456);
        var table = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);

        Assert.NotNull(table);
        Assert.Equal(123, table.Q48[0].X);
        Assert.Equal(456, table.T48[0].X);
    }

    [Fact]
    public void PartialNearOwner_BlocksAncestorPairAndIsRetriedAfterRepair()
    {
        using var fixture = new ResolverFixture();
        ResolverFixture.WritePair(fixture.FarTableDirectory, 11, 22);
        ResolverFixture.WriteTable(fixture.NearTableDirectory, "standardkeyQ.bin", 33);

        Assert.Null(SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath));

        ResolverFixture.WriteTable(fixture.NearTableDirectory, "standardkeyT.bin", 44);
        var repaired = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);

        Assert.NotNull(repaired);
        Assert.Equal(33, repaired.Q48[0].X);
        Assert.Equal(44, repaired.T48[0].X);
    }

    [Fact]
    public void SuccessfulPair_IsReloadedWhenContentChangesButMetadataDoesNot()
    {
        using var fixture = new ResolverFixture();
        ResolverFixture.WritePair(fixture.NearTableDirectory, 10, 20);

        var first = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);
        Assert.NotNull(first);

        var originalWriteTime = File.GetLastWriteTimeUtc(Path.Combine(
            fixture.NearTableDirectory,
            "standardkeyQ.bin"));
        var qPath = ResolverFixture.WriteTable(
            fixture.NearTableDirectory,
            "standardkeyQ.bin",
            30);
        File.SetLastWriteTimeUtc(qPath, originalWriteTime);

        var changed = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);
        Assert.NotNull(changed);
        Assert.NotSame(first, changed);
        Assert.Equal(30, changed.Q48[0].X);
    }

    private sealed class ResolverFixture : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "NsMultitool_Test_SkaFsTable_" + Guid.NewGuid().ToString("N"));

        internal ResolverFixture()
        {
            var assetDirectory = Path.Combine(_root, "outer", "build", "archives");
            Directory.CreateDirectory(assetDirectory);
            AssetPath = Path.Combine(assetDirectory, "clips.wad");
            File.WriteAllBytes(AssetPath, []);
            NearTableDirectory = Path.Combine(_root, "outer", "build", "data", "anims");
            FarTableDirectory = Path.Combine(_root, "outer", "data", "anims");
        }

        internal string AssetPath { get; }
        internal string NearTableDirectory { get; }
        internal string FarTableDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        internal static void WritePair(string directory, short qValue, short tValue)
        {
            WriteTable(directory, "standardkeyQ.bin", qValue);
            WriteTable(directory, "standardkeyT.bin", tValue);
        }

        internal static string WriteTable(string directory, string name, short value)
        {
            Directory.CreateDirectory(directory);
            var data = new byte[2048];
            BinaryPrimitives.WriteInt16LittleEndian(data, value);
            var path = Path.Combine(directory, name);
            File.WriteAllBytes(path, data);
            return path;
        }
    }
}