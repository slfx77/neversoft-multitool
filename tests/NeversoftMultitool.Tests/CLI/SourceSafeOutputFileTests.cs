using System.Text;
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

    /// <summary>Complete text preserves independently specified UTF-8 bytes, including chunk boundaries and empty output.</summary>
    /// <param name="empty">Whether the complete document has no encoded bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteAllTextTransactionally_PreservesStrictUtf8WithoutBom(bool empty)
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        File.WriteAllBytes(output, [1, 2, 3]);
        var contents = empty ? string.Empty : string.Concat(Enumerable.Repeat("René 日本語\r\n", 1025));
        byte[] literal = [0x52, 0x65, 0x6E, 0xC3, 0xA9, 0x20, 0xE6, 0x97, 0xA5,
            0xE6, 0x9C, 0xAC, 0xE8, 0xAA, 0x9E, 0x0D, 0x0A];
        byte[] expected = empty ? [] : Enumerable.Repeat(literal, 1025).SelectMany(static bytes => bytes).ToArray();

        SourceSafeOutputFile.WriteAllTextTransactionally(output, contents, [], TestContext.Current.CancellationToken);

        Assert.Equal(expected, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(temp.Path)));
    }

    /// <summary>A Japanese surname's supplementary letter survives a split UTF-16 pair at the bounded encoder's chunk boundary.</summary>
    [Fact]
    public void WriteAllTextTransactionally_EncodesSupplementaryLetterAcrossChunkBoundary()
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        var contents = new string(' ', 2047) + "\uD842\uDFB7田";
        var expected = Enumerable.Repeat((byte)0x20, 2047)
            .Concat(new byte[] { 0xF0, 0xA0, 0xAE, 0xB7, 0xE7, 0x94, 0xB0 }).ToArray();

        SourceSafeOutputFile.WriteAllTextTransactionally(output, contents, [], TestContext.Current.CancellationToken);

        Assert.Equal(expected, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(temp.Path)));
    }

    /// <summary>Both malformed UTF-16 forms retain the previous destination rather than silently substituting text.</summary>
    /// <param name="highSurrogate">Whether the unmatched code unit is high rather than low.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteAllTextTransactionally_RejectsInvalidSurrogatesWithoutPublication(bool highSurrogate)
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        File.WriteAllBytes(output, [1, 2, 3]);
        var contents = "invalid text " + (highSurrogate ? '\uD800' : '\uDC00');

        Assert.Throws<EncoderFallbackException>(() => SourceSafeOutputFile.WriteAllTextTransactionally(
            output, contents, [], TestContext.Current.CancellationToken));

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(temp.Path)));
    }

    /// <summary>Pre-cancellation keeps its original token and performs no output or temporary publication.</summary>
    [Fact]
    public void WriteAllTextTransactionally_PreCancellationPreservesDestinationAndToken()
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        File.WriteAllBytes(output, [1, 2, 3]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = Assert.Throws<OperationCanceledException>(() => SourceSafeOutputFile.WriteAllTextTransactionally(
            output, "complete text", [], cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(temp.Path)));
    }

    /// <summary>Text publication preserves both the original source and an independent byte-identical protected destination.</summary>
    /// <param name="independentCopy">Whether the destination is a separate copy rather than the original source path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteAllTextTransactionally_RejectsProtectedSourceAliases(bool independentCopy)
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.bin");
        File.WriteAllBytes(source, [1, 2, 3]);
        var output = independentCopy ? Path.Combine(temp.Path, "copy.bin") : source;
        if (independentCopy)
        {
            File.Copy(source, output);
        }

        Assert.Throws<InvalidDataException>(() => SourceSafeOutputFile.WriteAllTextTransactionally(
            output, "replacement", [source], TestContext.Current.CancellationToken));

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(source));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    /// <summary>A synchronous UI caller completes even when its context does not pump Shared's yielded cleanup continuation.</summary>
    /// <param name="empty">Whether the stage has no writes before its asynchronous cleanup.</param>
    /// <returns>Completion after the writer and every queued fallback continuation have retired.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAllTextTransactionally_DoesNotRequireCallerContextPumping(bool empty)
    {
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "manifest.json");
        var context = new SourceSafeOutputTestContext();
        var write = Task.Run(() =>
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                SourceSafeOutputFile.WriteAllTextTransactionally(output, empty ? string.Empty : "René", [],
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }, CancellationToken.None);
        try
        {
            await write.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.Equal(0, context.Posts);
            byte[] expected = empty ? [] : [0x52, 0x65, 0x6E, 0xC3, 0xA9];
            Assert.Equal(expected, await File.ReadAllBytesAsync(output,
                TestContext.Current.CancellationToken));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(temp.Path)));
        }
        finally
        {
            // A regression must fail the deadline without stranding its blocked writer or output owner.
            context.Release();
            await write.WaitAsync(TimeSpan.FromSeconds(8), CancellationToken.None);
        }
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