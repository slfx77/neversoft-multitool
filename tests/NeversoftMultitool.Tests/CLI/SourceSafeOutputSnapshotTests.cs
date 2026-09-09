using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class SourceSafeOutputSnapshotTests
{
    [Fact]
    public void PreparedSources_ProtectDirectPathsAndRetainConservativeIdenticalContentPolicy()
    {
        using var fixture = new Fixture();
        var source = fixture.File("source.bin", "protected source");
        var independentCopy = fixture.File("copy.bin", "protected source");
        var sources = SourceSafeOutputFile.PrepareSources([source], TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => sources.RejectAliases(source));
        // Matching content is conservatively rejected by the existing helper,
        // even when this is a separate copy rather than a filesystem alias.
        Assert.Throws<InvalidDataException>(() => sources.RejectAliases(independentCopy));
        Assert.Throws<InvalidDataException>(() => SourceSafeOutputFile.WriteTransactionally(independentCopy, sources, temporary => File.WriteAllText(temporary, "replacement"), TestContext.Current.CancellationToken));
        Assert.Equal("protected source", File.ReadAllText(source));
        Assert.Equal("protected source", File.ReadAllText(independentCopy));
    }

    [Fact]
    public void PreparedSources_EnumeratesFixedBatchOnceAcrossMultipleWrites()
    {
        using var fixture = new Fixture();
        var source = fixture.File("source.bin", "protected source");
        var enumerationCount = 0;
        var sources = SourceSafeOutputFile.PrepareSources(EnumerateSources(), TestContext.Current.CancellationToken);
        for (var index = 0; index < 3; index++)
        {
            var output = Path.Combine(fixture.Root, $"output{index}.bin");
            SourceSafeOutputFile.WriteTransactionally(output, sources, temporary => File.WriteAllText(temporary, "exported content"), TestContext.Current.CancellationToken);
            Assert.Equal("exported content", File.ReadAllText(output));
        }

        Assert.Equal(1, enumerationCount);

        IEnumerable<string> EnumerateSources()
        {
            enumerationCount++;
            yield return source;
        }
    }

    [Fact]
    public void PreparedSources_RechecksDestinationAfterStagingAndPreservesSource()
    {
        using var fixture = new Fixture();
        var source = fixture.File("source.bin", "protected source");
        var output = Path.Combine(fixture.Root, "output.bin");
        var sources = SourceSafeOutputFile.PrepareSources([source], TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => SourceSafeOutputFile.WriteTransactionally(output, sources, temporary =>
            {
                File.WriteAllText(temporary, "replacement");
                File.Copy(source, output);
            }, TestContext.Current.CancellationToken));
        Assert.Equal("protected source", File.ReadAllText(source));
        Assert.Equal("protected source", File.ReadAllText(output));
        Assert.Empty(Directory.GetFiles(fixture.Root, ".*.tmp"));
    }

    [Fact]
    public void PreparedSources_RejectsDirectoryAndFileSymbolicLinkAliases()
    {
        using var fixture = new Fixture();
        var source = fixture.File("source.bin", "protected source");
        var directoryAlias = fixture.Root + "-link";
        var fileAlias = Path.Combine(fixture.Root, "alias.bin");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(directoryAlias, fixture.Root);
                File.CreateSymbolicLink(fileAlias, source);
            }
            catch (Exception ex) when
                (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                Assert.Skip("Symbolic-link creation is unavailable: " + ex.Message);
            }

            var sources = SourceSafeOutputFile.PrepareSources([source], TestContext.Current.CancellationToken);
            Assert.Throws<InvalidDataException>(() =>
                sources.RejectAliases(Path.Combine(directoryAlias, "source.bin")));
            Assert.Throws<InvalidDataException>(() => sources.RejectAliases(fileAlias));
            Assert.Equal("protected source", File.ReadAllText(source));
        }
        finally
        {
            if (File.Exists(fileAlias))
            {
                File.Delete(fileAlias);
            }

            if (Directory.Exists(directoryAlias))
            {
                Directory.Delete(directoryAlias);
            }
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal Fixture()
        {
            Directory.CreateDirectory(Root);
        }

        internal string Root { get; } =
            Path.Combine(Path.GetTempPath(), "NsMultitool_SourceSnapshot_" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            Directory.Delete(Root, true);
        }

        internal string File(string name, string content)
        {
            var path = Path.Combine(Root, name);
            System.IO.File.WriteAllText(path, content);
            return path;
        }
    }
}