using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class SourceSafeOutputFileTests
{
    [Fact]
    public void WriteTransactionally_ThrowingStagePreservesDestinationAndCleansTemporaryFile()
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        const string sentinel = "existing destination";
        File.WriteAllText(output, sentinel);

        Assert.Throws<InvalidDataException>(() => SourceSafeOutputFile.WriteTransactionally(
            output,
            [],
            temporaryPath =>
            {
                File.WriteAllText(temporaryPath, "partial replacement");
                throw new InvalidDataException("injected staging failure");
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(sentinel, File.ReadAllText(output));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void WriteTransactionally_CancellationAfterStagePreservesDestinationAndCleansTemporaryFile()
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        const string sentinel = "existing destination";
        File.WriteAllText(output, sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);

        Assert.Throws<OperationCanceledException>(() => SourceSafeOutputFile.WriteTransactionally(
            output,
            [],
            temporaryPath =>
            {
                File.WriteAllText(temporaryPath, "complete staged replacement");
                cancellation.Cancel();
            },
            cancellation.Token));

        Assert.Equal(sentinel, File.ReadAllText(output));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void WriteAllTextTransactionally_ReplacesDestinationAndCleansTemporaryFile()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.bin");
        var output = Path.Combine(temp.Path, "manifest.json");
        File.WriteAllText(source, "protected source");
        File.WriteAllText(output, "old destination");

        SourceSafeOutputFile.WriteAllTextTransactionally(
            output,
            "new destination",
            [source],
            TestContext.Current.CancellationToken);

        Assert.Equal("protected source", File.ReadAllText(source));
        Assert.Equal("new destination", File.ReadAllText(output));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void RejectSourceAliases_ConservativelyRejectsIndependentByteIdenticalFile()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.bin");
        var output = Path.Combine(temp.Path, "independent-copy.bin");
        File.WriteAllText(source, "identical bytes");
        File.Copy(source, output);

        Assert.Throws<InvalidDataException>(() =>
            SourceSafeOutputFile.RejectSourceAliases(output, source));

        Assert.Equal("identical bytes", File.ReadAllText(source));
        Assert.Equal("identical bytes", File.ReadAllText(output));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-source-safe-output-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}