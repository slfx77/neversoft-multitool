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

        fixture.WritePair(fixture.NearTableDirectory, qValue: 123, tValue: 456);
        var table = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);

        Assert.NotNull(table);
        Assert.Equal(123, table.Q48[0].X);
        Assert.Equal(456, table.T48[0].X);
    }

    [Fact]
    public void PartialNearOwner_BlocksAncestorPairAndIsRetriedAfterRepair()
    {
        using var fixture = new ResolverFixture();
        fixture.WritePair(fixture.FarTableDirectory, qValue: 11, tValue: 22);
        fixture.WriteTable(fixture.NearTableDirectory, "standardkeyQ.bin", value: 33);

        Assert.Null(SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath));

        fixture.WriteTable(fixture.NearTableDirectory, "standardkeyT.bin", value: 44);
        var repaired = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);

        Assert.NotNull(repaired);
        Assert.Equal(33, repaired.Q48[0].X);
        Assert.Equal(44, repaired.T48[0].X);
    }

    [Fact]
    public void SuccessfulPair_IsReloadedWhenContentChangesButMetadataDoesNot()
    {
        using var fixture = new ResolverFixture();
        fixture.WritePair(fixture.NearTableDirectory, qValue: 10, tValue: 20);

        var first = SkaFileSystemCompressionTableResolver.TryResolve(fixture.AssetPath);
        Assert.NotNull(first);

        var originalWriteTime = File.GetLastWriteTimeUtc(Path.Combine(
            fixture.NearTableDirectory,
            "standardkeyQ.bin"));
        var qPath = fixture.WriteTable(
            fixture.NearTableDirectory,
            "standardkeyQ.bin",
            value: 30);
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

        internal void WritePair(string directory, short qValue, short tValue)
        {
            WriteTable(directory, "standardkeyQ.bin", qValue);
            WriteTable(directory, "standardkeyT.bin", tValue);
        }

        internal string WriteTable(string directory, string name, short value)
        {
            Directory.CreateDirectory(directory);
            var data = new byte[2048];
            BinaryPrimitives.WriteInt16LittleEndian(data, value);
            var path = Path.Combine(directory, name);
            File.WriteAllBytes(path, data);
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
